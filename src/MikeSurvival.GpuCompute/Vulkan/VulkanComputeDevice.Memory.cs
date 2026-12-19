using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MikeSurvival.GpuCompute;

internal sealed unsafe partial class VulkanComputeDevice
{
    // [D] Keep 1 GiB of OS commit and physical RAM headroom so background or sparse
    // GPU allocations fail cleanly before starving the graphics driver or host process.
    private const ulong HostMemoryReserveBytes = 1UL << 30;

    private PhysicalDeviceMemoryProperties _memProps;
    private bool _budgetAvailable;

    // Each worker is the sole owner of its Vulkan handles. The shared budget can
    // span multiple logical devices whose raw handle values may coincide.
    private readonly Dictionary<ulong, long> _localAllocations = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsMemoryStatus
    {
        public uint Size;
        public uint MemoryLoadPercent;
        public ulong TotalPhysicalBytes;
        public ulong AvailablePhysicalBytes;
        public ulong TotalCommitBytes;
        public ulong AvailableCommitBytes;
        public ulong TotalVirtualBytes;
        public ulong AvailableVirtualBytes;
        public ulong AvailableExtendedVirtualBytes;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref WindowsMemoryStatus status);

    private static bool TryGetWindowsMemoryStatus(out WindowsMemoryStatus status)
    {
        status = new WindowsMemoryStatus { Size = (uint)sizeof(WindowsMemoryStatus) };
        return OperatingSystem.IsWindows() && GlobalMemoryStatusEx(ref status);
    }

    private static bool HasSufficientWindowsMemory(ulong availableBytes, ulong requiredBytes)
        => availableBytes >= HostMemoryReserveBytes && requiredBytes <= availableBytes - HostMemoryReserveBytes;

    // During a foreground load, reserve planned memory before driver-wide usage reflects it.
    private sealed class LoadPlan(VulkanComputeDevice device, long plannedBytes) : IDisposable
    {
        private long _remainingBytes = plannedBytes;

        internal void Consume(long allocatedBytes)
        {
            long usedBytes = Math.Min(allocatedBytes, _remainingBytes);
            if (usedBytes <= 0L)
                return;
            _remainingBytes -= usedBytes;
            device._budget!.PlanMemory(-usedBytes);
        }

        public void Dispose()
        {
            long remaining = _remainingBytes;
            _remainingBytes = 0L;
            if (ReferenceEquals(device._loadPlan, this))
                device._loadPlan = null;
            if (remaining != 0L)
                device._budget!.PlanMemory(-remaining);
        }
    }

    private LoadPlan? _loadPlan;

    internal IDisposable? PlanLoad(ulong localBytes, ulong commitBytes = 0UL, ulong hostBytes = 0UL)
    {
        ThrowIfDisposed();
        if (_budget is null)
            return null;
        if (_loadPlan is not null)
            throw new InvalidOperationException("Cannot start a nested GPU memory load plan.");

        long plannedBytes = checked((long)localBytes);
        var plan = new LoadPlan(this, plannedBytes);
        SampleMemoryHeap();

        bool hostPressure = TryGetWindowsMemoryStatus(out WindowsMemoryStatus status)
            && (!HasSufficientWindowsMemory(status.AvailableCommitBytes, commitBytes)
                || (hostBytes > 0UL && !HasSufficientWindowsMemory(status.AvailablePhysicalBytes, hostBytes)));
        _budget.PlanForeground(plannedBytes, hostPressure);
        return _loadPlan = plan;
    }

    internal void CheckBackgroundMemoryAdmission(long requestedBytes)
    {
        ThrowIfDisposed();
        if (requestedBytes < 0L)
            throw new ArgumentOutOfRangeException(nameof(requestedBytes), "Requested memory size cannot be negative.");
        if (_budget is null)
            return;

        SampleMemoryHeap();
        _budget.CheckBackgroundMemory(requestedBytes, reserve: false);
        if (TryGetWindowsMemoryStatus(out WindowsMemoryStatus status)
            && !HasSufficientWindowsMemory(status.AvailableCommitBytes, (ulong)requestedBytes))
        {
            throw _budget.DeferMemory(
                requestedBytes,
                $"Background GPU allocation requires {requestedBytes} commit bytes plus 1 GiB system reserve.");
        }
    }

    internal void CheckDeviceAndHostMemoryBudget(ulong localBytes, ulong committedBytes, ulong hostBytes)
    {
        ThrowIfDisposed();
        if (_budgetAvailable)
        {
            ulong availableBytes = LocalBudgetRemainingBytes();
            if (localBytes > availableBytes)
            {
                throw new InsufficientMemoryException(
                    $"GPU storage requires at least {localBytes} device-local bytes, but Vulkan budget has {availableBytes} bytes remaining.");
            }
        }
        EnsureHostMemoryBudget(committedBytes, hostBytes);
    }

    private void SampleMemoryHeap()
    {
        if (_budget is null)
            return;

        uint typeIndex = FindMemoryType(uint.MaxValue, MemoryPropertyFlags.DeviceLocalBit);
        uint heapIndex = _memProps.MemoryTypes[(int)typeIndex].HeapIndex;
        PhysicalDeviceMemoryBudgetPropertiesEXT budget = new()
        {
            SType = StructureType.PhysicalDeviceMemoryBudgetPropertiesExt,
        };
        if (_budgetAvailable)
        {
            PhysicalDeviceMemoryProperties2 memory = new()
            {
                SType = StructureType.PhysicalDeviceMemoryProperties2,
                PNext = &budget,
            };
            _vk.GetPhysicalDeviceMemoryProperties2(_physicalDevice, &memory);
        }

        _budget.SampleHeap(
            (long)_memProps.MemoryHeaps[(int)heapIndex].Size,
            (long)budget.HeapBudget[heapIndex],
            (long)budget.HeapUsage[heapIndex],
            _budgetAvailable);
    }

    private ulong QueryHeapBudgetRemainingBytes(uint heapIndex)
    {
        if (!_budgetAvailable)
            return ulong.MaxValue;

        PhysicalDeviceMemoryBudgetPropertiesEXT budget = new()
        {
            SType = StructureType.PhysicalDeviceMemoryBudgetPropertiesExt,
        };
        PhysicalDeviceMemoryProperties2 memory = new()
        {
            SType = StructureType.PhysicalDeviceMemoryProperties2,
            PNext = &budget,
        };
        _vk.GetPhysicalDeviceMemoryProperties2(_physicalDevice, &memory);
        return budget.HeapBudget[heapIndex] - Math.Min(budget.HeapBudget[heapIndex], budget.HeapUsage[heapIndex]);
    }

    private ulong LocalBudgetRemainingBytes()
    {
        if (!_budgetAvailable)
            return ulong.MaxValue;

        uint localTypeIndex = FindMemoryType(uint.MaxValue, MemoryPropertyFlags.DeviceLocalBit);
        return QueryHeapBudgetRemainingBytes(_memProps.MemoryTypes[(int)localTypeIndex].HeapIndex);
    }

    private static void EnsureHostMemoryBudget(ulong committedBytes, ulong hostBytes)
    {
        if (!TryGetWindowsMemoryStatus(out WindowsMemoryStatus status))
            return;

        static bool ExceedsBudget(in WindowsMemoryStatus sample, ulong commitReq, ulong hostReq)
            => !HasSufficientWindowsMemory(sample.AvailableCommitBytes, commitReq)
                || (hostReq > 0UL && !HasSufficientWindowsMemory(sample.AvailablePhysicalBytes, hostReq));

        if (!ExceedsBudget(in status, committedBytes, hostBytes))
            return;

        ReclaimManagedMemoryForHostPressure();
        if (TryGetWindowsMemoryStatus(out status) && ExceedsBudget(in status, committedBytes, hostBytes))
        {
            throw new InsufficientMemoryException(
                $"GPU allocation requires {committedBytes} commit bytes, {hostBytes} host bytes, and {HostMemoryReserveBytes} reserve bytes " +
                $"(free commit {status.AvailableCommitBytes} bytes, available RAM {status.AvailablePhysicalBytes} bytes).");
        }
    }

    // Isolated blocking full-GC fallback invoked only when OS memory status indicates
    // commit or physical RAM is within the 1 GiB reserve prior to a native GPU allocation.
    private static void ReclaimManagedMemoryForHostPressure()
        => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

    private void CheckStorageResult(Result result, string operation, long allocationBytes)
    {
        if (Background && _budget is not null
            && (result == Result.ErrorOutOfDeviceMemory || result == Result.ErrorOutOfHostMemory))
        {
            throw _budget.DeferMemory(
                allocationBytes,
                $"Background GPU {operation} deferred after {result} for {allocationBytes} bytes.");
        }
        CheckVk(result, operation);
    }

    private Result TryAllocateMemory(in MemoryAllocateInfo info, out DeviceMemory memory)
    {
        bool isDeviceLocal = (_memProps.MemoryTypes[(int)info.MemoryTypeIndex].PropertyFlags & MemoryPropertyFlags.DeviceLocalBit) != 0;
        long allocationBytes = checked((long)info.AllocationSize);
        if (isDeviceLocal)
        {
            _localAllocations.EnsureCapacity(_localAllocations.Count + 1);
            if (Background)
            {
                SampleMemoryHeap();
                _budget?.CheckBackgroundMemory(allocationBytes, reserve: true);
            }
            else
            {
                _budget?.CheckForegroundMemory(allocationBytes, reserve: true);
            }
        }

        bool succeeded = false;
        try
        {
            Result result = _vk.AllocateMemory(_device, in info, null, out memory);
            if (result != Result.Success)
                return result;

            if (isDeviceLocal)
            {
                _localAllocations.Add(memory.Handle, allocationBytes);
                _loadPlan?.Consume(allocationBytes);
            }
            succeeded = true;
            return Result.Success;
        }
        finally
        {
            if (isDeviceLocal)
                _budget?.CompleteAllocation(allocationBytes, succeeded);
        }
    }

    private DeviceMemory AllocateMemory(in MemoryAllocateInfo info, string operation)
    {
        Result result = TryAllocateMemory(in info, out DeviceMemory memory);
        CheckStorageResult(result, operation, checked((long)info.AllocationSize));
        return memory;
    }

    private void ReleaseMemory(DeviceMemory memory)
    {
        _vk.FreeMemory(_device, memory, null);
        if (_localAllocations.Remove(memory.Handle, out long bytes))
            _budget?.ReleaseMemory(bytes);
    }

    private void ReleaseTrackedMemoryWithoutFree()
    {
        if (_localAllocations.Count == 0)
            return;

        long leakedBytes = 0L;
        foreach (long bytes in _localAllocations.Values)
            leakedBytes += bytes;
        _localAllocations.Clear();
        if (leakedBytes > 0L)
            _budget?.ReleaseMemory(leakedBytes);
    }
}
