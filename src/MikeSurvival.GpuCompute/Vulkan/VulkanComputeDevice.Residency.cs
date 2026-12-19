using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MikeSurvival.GpuCompute;

internal sealed unsafe partial class VulkanComputeDevice
{
    private const ulong SparseBindBlockBytes = 16UL << 20; // 16 MiB sparse backing block granularity
    private const ulong SparseProbeBufferBytes = 65536UL;

    internal sealed class SparseBacking(MemoryRequirements requirements)
    {
        internal readonly MemoryRequirements Requirements = requirements;
        internal readonly Dictionary<ulong, DeviceMemory> Blocks = new();
        internal ulong LocalBytes;
    }

    internal bool SupportsSparseBuffers { get; private set; }
    internal bool SparseSupportsHostFallback { get; private set; }
    private bool _computeQueueSupportsSparse;

    private void ProbeSparseResidency(ref PhysicalDeviceFeatures enabledFeatures)
    {
        ProbeMemoryBudgetExtension();
        if (!_computeQueueSupportsSparse)
            return;

        _vk.GetPhysicalDeviceFeatures(_physicalDevice, out PhysicalDeviceFeatures available);
        if (!available.SparseBinding || !available.SparseResidencyBuffer)
            return;

        enabledFeatures.SparseBinding = true;
        enabledFeatures.SparseResidencyBuffer = true;
        SupportsSparseBuffers = true;
    }

    private void ProbeMemoryBudgetExtension()
    {
        uint extensionCount = 0u;
        CheckVk(
            _vk.EnumerateDeviceExtensionProperties(_physicalDevice, (byte*)null, ref extensionCount, null),
            "enumerate Vulkan device extensions");

        var extensions = new ExtensionProperties[extensionCount];
        fixed (ExtensionProperties* pExtensions = extensions)
        {
            CheckVk(
                _vk.EnumerateDeviceExtensionProperties(_physicalDevice, (byte*)null, ref extensionCount, pExtensions),
                "read Vulkan device extensions");
            ReadOnlySpan<byte> budgetExtensionUtf8 = "VK_EXT_memory_budget"u8;
            for (int i = 0; i < extensionCount; i++)
            {
                ReadOnlySpan<byte> name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(pExtensions[i].ExtensionName);
                if (name.SequenceEqual(budgetExtensionUtf8))
                {
                    _budgetAvailable = true;
                    return;
                }
            }
        }
    }

    private void ProbeSparseHostFallback()
    {
        if (!SupportsSparseBuffers)
            return;

        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = SparseProbeBufferBytes,
            Flags = BufferCreateFlags.SparseBindingBit | BufferCreateFlags.SparseResidencyBit,
            Usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
        };
        if (_vk.CreateBuffer(_device, in info, null, out var probeBuffer) != Result.Success)
            return;

        try
        {
            _vk.GetBufferMemoryRequirements(_device, probeBuffer, out MemoryRequirements requirements);
            SparseSupportsHostFallback = TryFindHostFallbackMemoryType(
                requirements.MemoryTypeBits,
                minBudgetBytes: 0UL,
                checkHeapBudget: false,
                out _);
        }
        finally
        {
            _vk.DestroyBuffer(_device, probeBuffer, null);
        }
    }

    internal GpuBuffer CreateSparseStorageBuffer(ulong virtualSizeBytes)
    {
        ThrowIfDisposed();
        if (!SupportsSparseBuffers)
            throw new InvalidOperationException($"GPU '{DeviceName}' does not support Vulkan sparse storage buffers.");
        if (virtualSizeBytes < MinStorageBufferBytes || virtualSizeBytes > MaxStorageBufferRangeBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(virtualSizeBytes),
                $"Sparse storage buffer size ({virtualSizeBytes} bytes) must be within [{MinStorageBufferBytes}..{MaxStorageBufferRangeBytes}] bytes.");
        }

        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = virtualSizeBytes,
            Flags = BufferCreateFlags.SparseBindingBit | BufferCreateFlags.SparseResidencyBit,
            Usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
        };
        CheckVk(_vk.CreateBuffer(_device, in info, null, out var handle), "create sparse storage buffer");
        _vk.GetBufferMemoryRequirements(_device, handle, out MemoryRequirements requirements);
        SparseSupportsHostFallback = TryFindHostFallbackMemoryType(
            requirements.MemoryTypeBits,
            minBudgetBytes: 0UL,
            checkHeapBudget: false,
            out _);

        var buffer = new GpuBuffer
        {
            Handle = handle,
            VirtualSizeBytes = virtualSizeBytes,
            Pages = new SparseBacking(requirements),
        };
        _liveBuffers.Add(buffer);
        return buffer;
    }

    private uint SelectSparseBackingMemoryType(uint memoryTypeBits, ulong allocationBytes)
    {
        ThrowIfDisposed();
        uint localTypeIndex = FindMemoryType(memoryTypeBits, MemoryPropertyFlags.DeviceLocalBit);
        MemoryType localType = _memProps.MemoryTypes[(int)localTypeIndex];
        ulong localBudgetBytes = QueryHeapBudgetRemainingBytes(localType.HeapIndex);
        if (localBudgetBytes >= allocationBytes)
        {
            bool hostVisible = (localType.PropertyFlags & MemoryPropertyFlags.HostVisibleBit) != 0;
            EnsureHostMemoryBudget(allocationBytes, hostVisible ? allocationBytes : 0UL);
            return localTypeIndex;
        }

        if (TryFindHostFallbackMemoryType(memoryTypeBits, allocationBytes, checkHeapBudget: true, out uint hostTypeIndex))
        {
            EnsureHostMemoryBudget(allocationBytes, allocationBytes);
            return hostTypeIndex;
        }

        throw new InsufficientMemoryException(
            $"No compatible Vulkan memory heap has budget for a {allocationBytes}-byte sparse backing block " +
            $"(device-local budget remaining: {localBudgetBytes} bytes, memory type mask: 0x{memoryTypeBits:X}).");
    }

    // Sparse binding and compute transfers share the single worker queue. Each committed
    // block remains bound until its owning sparse buffer is freed.
    internal void BindSparseBufferRange(GpuBuffer buffer, ulong offsetBytes, ulong lengthBytes)
    {
        ThrowIfDisposed();
        if (buffer is null || !buffer.IsValid)
            throw new ArgumentException("Sparse storage buffer is invalid or already freed.", nameof(buffer));
        if (offsetBytes > buffer.VirtualSizeBytes || lengthBytes > buffer.VirtualSizeBytes - offsetBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lengthBytes),
                $"Sparse bind range [{offsetBytes}..+{lengthBytes}) exceeds virtual buffer size {buffer.VirtualSizeBytes} bytes.");
        }
        if (lengthBytes == 0UL || buffer.Pages is not { } pages)
            return;

        MemoryRequirements requirements = pages.Requirements;
        ulong blockBytes = Math.Max(requirements.Alignment, SparseBindBlockBytes);
        ulong endExclusive = offsetBytes + lengthBytes;
        bool boundAnyBlock = false;
        bool succeeded = false;
        try
        {
            for (ulong startBytes = (offsetBytes / blockBytes) * blockBytes; startBytes < endExclusive; )
            {
                if (!pages.Blocks.ContainsKey(startBytes))
                {
                    if (!boundAnyBlock && (_isRecording || _isSubmitted))
                        SubmitAndSync();

                    ulong allocationBytes = Math.Min(blockBytes, requirements.Size - startBytes);
                    if (Background && _budget is not null)
                    {
                        _budget.ThrowIfForegroundNeedsMemory();
                        CheckBackgroundMemoryAdmission(checked((long)allocationBytes));
                    }

                    uint memoryTypeIndex = SelectSparseBackingMemoryType(requirements.MemoryTypeBits, allocationBytes);
                    bool isDeviceLocal = (_memProps.MemoryTypes[(int)memoryTypeIndex].PropertyFlags & MemoryPropertyFlags.DeviceLocalBit) != 0;
                    var allocationInfo = new MemoryAllocateInfo
                    {
                        SType = StructureType.MemoryAllocateInfo,
                        AllocationSize = allocationBytes,
                        MemoryTypeIndex = memoryTypeIndex,
                    };

                    pages.Blocks.EnsureCapacity(pages.Blocks.Count + 1);
                    Result allocResult = TryAllocateMemory(in allocationInfo, out DeviceMemory memory);
                    if (allocResult != Result.Success)
                    {
                        if (isDeviceLocal && allocResult == Result.ErrorOutOfDeviceMemory)
                        {
                            if (Background && _budget is not null)
                            {
                                throw _budget.DeferMemory(
                                    checked((long)allocationBytes),
                                    $"Background sparse block allocation deferred after {allocResult} for {allocationBytes} bytes.");
                            }
                            if (TryFindHostFallbackMemoryType(
                                    requirements.MemoryTypeBits,
                                    allocationBytes,
                                    checkHeapBudget: true,
                                    out uint fallbackTypeIndex))
                            {
                                EnsureHostMemoryBudget(allocationBytes, allocationBytes);
                                memoryTypeIndex = fallbackTypeIndex;
                                allocationInfo.MemoryTypeIndex = memoryTypeIndex;
                                allocResult = TryAllocateMemory(in allocationInfo, out memory);
                            }
                        }
                        if (allocResult != Result.Success)
                            CheckStorageResult(allocResult, "allocate sparse backing block", checked((long)allocationBytes));
                    }

                    var bindRegion = new SparseMemoryBind
                    {
                        ResourceOffset = startBytes,
                        Size = allocationBytes,
                        Memory = memory,
                    };
                    var bufferBind = new SparseBufferMemoryBindInfo
                    {
                        Buffer = buffer.Handle,
                        BindCount = 1u,
                        PBinds = &bindRegion,
                    };
                    var bindInfo = new BindSparseInfo
                    {
                        SType = StructureType.BindSparseInfo,
                        BufferBindCount = 1u,
                        PBufferBinds = &bufferBind,
                    };

                    try
                    {
                        CheckVk(
                            _vk.QueueBindSparse(_computeQueue, 1u, &bindInfo, default),
                            "bind sparse backing block",
                            command: true);
                    }
                    catch
                    {
                        ReleaseMemory(memory);
                        throw;
                    }

                    pages.Blocks.Add(startBytes, memory);
                    buffer.CommittedBytes += allocationBytes;
                    if ((_memProps.MemoryTypes[(int)memoryTypeIndex].PropertyFlags & MemoryPropertyFlags.DeviceLocalBit) != 0)
                        pages.LocalBytes += allocationBytes;
                    boundAnyBlock = true;
                }

                if (endExclusive - startBytes <= blockBytes)
                    break;
                startBytes += blockBytes;
            }
            succeeded = true;
        }
        finally
        {
            if (boundAnyBlock)
            {
                if (succeeded)
                    CheckVk(_vk.QueueWaitIdle(_computeQueue), "wait for sparse buffer bindings", command: true);
                else if (!_deviceLost && !_timedOut)
                    _vk.QueueWaitIdle(_computeQueue);
            }
        }
    }

    private void ReleasePages(GpuBuffer buffer)
    {
        if (buffer.Pages is null)
            return;
        foreach (DeviceMemory memory in buffer.Pages.Blocks.Values)
            ReleaseMemory(memory);
        buffer.Pages = null;
    }
}
