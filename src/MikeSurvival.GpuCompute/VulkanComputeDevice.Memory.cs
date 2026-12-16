using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;

namespace MikeSurvival.GpuCompute;

internal sealed unsafe partial class VulkanComputeDevice
{
    // Each worker is the sole owner of its Vulkan handles. The budget can
    // span several logical devices, whose handle values may coincide.
    private readonly Dictionary<ulong, long> _localAllocations = new();

    // During a foreground load, protect the upcoming wave of allocations
    // before it becomes visible in the driver's process-wide usage sample.
    private sealed class LoadPlan(VulkanComputeDevice vk, long bytes) : IDisposable
    {
        private long _left = bytes;
        internal void Consume(long allocated)
        {
            long used = Math.Min(allocated, _left);
            _left -= used;
            vk._budget!.PlanMemory(-used);
        }
        public void Dispose()
        {
            vk._loadPlan = null;
            vk._budget!.PlanMemory(-_left);
        }
    }
    private LoadPlan? _loadPlan;
    internal IDisposable? PlanLoad(ulong bytes, ulong commit = 0, ulong host = 0)
    {
        if (_budget == null) return null;
        if (_loadPlan != null) throw new InvalidOperationException("Nested watershed storage plan.");
        var plan = new LoadPlan(this, checked((long)bytes));
        SampleMemoryHeap();
        MemoryStatus status = new() { Size = (uint)sizeof(MemoryStatus) };
        bool hostPressure = OperatingSystem.IsWindows() && GlobalMemoryStatusEx(ref status)
            && (status.AvailableCommit < commit + (1UL << 30) || status.AvailablePhysical < host + (1UL << 30));
        _budget.PlanForeground((long)bytes, hostPressure);
        return _loadPlan = plan;
    }

    internal void SampleMemoryHeap()
    {
        if (_budget == null) return;
        uint type = FindMemoryType(uint.MaxValue, MemoryPropertyFlags.DeviceLocalBit);
        uint heap = _memProps.MemoryTypes[(int)type].HeapIndex;
        PhysicalDeviceMemoryBudgetPropertiesEXT budget = new() { SType = StructureType.PhysicalDeviceMemoryBudgetPropertiesExt };
        if (_budgetAvailable)
        {
            PhysicalDeviceMemoryProperties2 memory = new() { SType = StructureType.PhysicalDeviceMemoryProperties2, PNext = &budget };
            _vk.GetPhysicalDeviceMemoryProperties2(_physicalDevice, &memory);
        }
        _budget.SampleHeap((long)_memProps.MemoryHeaps[(int)heap].Size,
            (long)budget.HeapBudget[heap], (long)budget.HeapUsage[heap], _budgetAvailable);
    }

    internal void PreflightMemory(long bytes)
    {
        if (_budget == null) return;
        SampleMemoryHeap();
        _budget.CheckMemory(bytes, true, false);
        if (OperatingSystem.IsWindows())
        {
            MemoryStatus status = new() { Size = (uint)sizeof(MemoryStatus) };
            if (GlobalMemoryStatusEx(ref status) && status.AvailableCommit < (ulong)bytes + (1UL << 30))
                throw _budget.DeferMemory(bytes, $"Watershed needs {bytes} commit bytes plus 1 GiB reserve.");
        }
    }

    private void CheckStorage(Result result, string operation, long bytes)
    {
        if (Background && _budget != null && (result == Result.ErrorOutOfDeviceMemory || result == Result.ErrorOutOfHostMemory))
            throw _budget.DeferMemory(bytes, $"{operation} deferred by {result} for {bytes} bytes.");
        CheckVk(result, operation);
    }

    private DeviceMemory AllocateMemory(in MemoryAllocateInfo info, string operation)
    {
        bool local = (_memProps.MemoryTypes[(int)info.MemoryTypeIndex].PropertyFlags & MemoryPropertyFlags.DeviceLocalBit) != 0;
        long bytes = checked((long)info.AllocationSize);
        if (local)
        {
            _localAllocations.EnsureCapacity(_localAllocations.Count + 1);
            if (Background) SampleMemoryHeap();
            _budget?.CheckMemory(bytes, Background, true);
        }
        bool success = false;
        try
        {
            var result = _vk.AllocateMemory(_device, in info, null, out var memory);
            CheckStorage(result, operation, bytes);
            if (local)
            {
                _localAllocations.Add(memory.Handle, bytes);
                TotalAllocatedVramBytes += bytes;
                _loadPlan?.Consume(bytes);
            }
            success = true;
            return memory;
        }
        finally
        {
            if (local) _budget?.CompleteAllocation(bytes, success);
        }
    }

    private void ReleaseMemory(DeviceMemory memory)
    {
        _vk.FreeMemory(_device, memory, null);
        if (!_localAllocations.Remove(memory.Handle, out long bytes)) return;
        TotalAllocatedVramBytes -= bytes;
        _budget?.ReleaseMemory(bytes);
    }
}
