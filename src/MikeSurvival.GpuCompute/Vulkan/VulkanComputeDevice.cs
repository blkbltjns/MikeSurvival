using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Silk.NET.Core;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;
using VkResult = Silk.NET.Vulkan.Result;

namespace MikeSurvival.GpuCompute;

/// <summary>
/// Standalone, zero-Godot-dependency Vulkan 1.1+ compute wrapper built on Silk.NET.Vulkan and Silk.NET.Shaderc.
/// Single-thread-owned: every method must be called from the owning worker thread.
/// Supports interleaved transfer/compute recording, indirect dispatch, push constants, chunked descriptor pools,
/// sparse storage residency, and bounded staging uploads/readbacks.
/// </summary>
internal sealed unsafe partial class VulkanComputeDevice : IDisposable
{
    private const ulong StagingCapacityBytes = 32UL * 1024UL * 1024UL; // 32 MiB persistent host-visible staging buffer
    private const ulong MinStorageBufferBytes = 16UL;
    private const int InlineUpdateMaxBytes = 65536;
    private const ulong StagingAlignmentMask = 15UL;
    private const ulong IndirectDispatchStructBytes = 12UL;
    private const ulong FenceTimeoutNanoseconds = 120_000_000_000UL; // 120 seconds
    private const uint DescriptorPoolMaxSets = 256u;
    private const uint DescriptorPoolStorageBuffers = 2048u;

    internal uint MaxStorageBufferRangeBytes { get; private set; }
    private uint _maxPushConstantsSizeBytes;

    internal readonly record struct ComputeShaderSpec(
        string Source,
        int StorageBindingCount,
        uint PushConstantBytes,
        string DebugName);

    internal sealed class GpuBuffer
    {
        public VkBuffer Handle { get; init; }
        public DeviceMemory Memory { get; init; }
        public ulong VirtualSizeBytes { get; init; }
        public ulong CommittedBytes { get; internal set; }
        public SparseBacking? Pages { get; internal set; }
        public bool DeviceLocal { get; init; }
        public bool Freed { get; internal set; }
        public ulong LocalBytes => Pages?.LocalBytes ?? (DeviceLocal ? CommittedBytes : 0UL);
        public ulong HostFallbackBytes => CommittedBytes >= LocalBytes ? CommittedBytes - LocalBytes : 0UL;
        public bool IsValid => !Freed && Handle.Handle != 0UL;
    }

    internal sealed class GpuComputePipeline
    {
        public Pipeline Pipeline { get; init; }
        public PipelineLayout PipelineLayout { get; init; }
        public DescriptorSetLayout DescriptorSetLayout { get; init; }
        public int StorageBindingCount { get; init; }
        public uint PushConstantBytes { get; init; }
        public bool Freed { get; internal set; }
        public bool IsValid => !Freed && Pipeline.Handle != 0UL;
    }

    internal sealed class GpuDescriptorSet
    {
        public DescriptorSet Handle { get; init; }
        public DescriptorPool OwningPool { get; init; }
        public bool Freed { get; internal set; }
        public bool IsValid => !Freed && Handle.Handle != 0UL;
    }

    private sealed class DescriptorPoolEntry
    {
        public DescriptorPool Pool;
        public int Count;
    }

    private readonly Vk _vk;
    private readonly SpirvShaderCompiler _shaderCompiler = new();
    private Instance _instance;
    private PhysicalDevice _physicalDevice;
    private Device _device;
    private Queue _computeQueue;
    private uint _computeQueueFamily;
    private CommandPool _commandPool;
    private CommandBuffer _cmdBuf;
    private Fence _fence;

    private readonly List<DescriptorPoolEntry> _descriptorPools = new();
    private readonly HashSet<GpuBuffer> _liveBuffers = new();
    private readonly HashSet<GpuComputePipeline> _livePipelines = new();
    private readonly HashSet<GpuDescriptorSet> _liveDescriptorSets = new();

    private VkBuffer _stagingBuffer;
    private DeviceMemory _stagingMemory;
    private byte* _stagingPtr;
    private ulong _stagingOffsetBytes;

    private bool _isRecording;
    private bool _isSubmitted;
    private bool _inComputeList;
    private ExceptionDispatchInfo? _commandFailure;
    private bool _deviceLost;
    private bool _timedOut;
    private bool _deviceIdleAfterFailure;
    private bool _loggedDeferredCleanupAfterTimeout;
    private GpuComputePipeline? _boundPipeline;
    private bool _disposed;

    internal bool HasCommandFailure => _commandFailure is not null;
    internal bool IsDisposed => _disposed;

    public string DeviceName { get; }
    public string VendorName { get; }
    public string BackendName => $"Vulkan ({VendorName} / {DeviceName})";

    // Initialization probe order:
    //   1. CreateInstance
    //   2. SelectPhysicalDevice (ranks compute/sparse queue families and caches limits, timestamps, and memory properties)
    //   3. CreateLogicalDeviceAndQueue (probes VK_EXT_memory_budget and sparse features before vkCreateDevice,
    //      samples initial heap budget, creates device, then probes sparse host-fallback memory compatibility)
    //   4. CreateCommandAndSyncObjects -> CreateTimer -> CreateStagingBuffer -> AllocateNewDescriptorPool
    public VulkanComputeDevice(WatershedGpuBudget? budget = null)
    {
        _budget = budget;
        _vk = Vk.GetApi();
        try
        {
            CreateInstance();
            SelectPhysicalDevice(out string vendorName, out string deviceName);
            VendorName = vendorName;
            DeviceName = deviceName;
            CreateLogicalDeviceAndQueue();
            CreateCommandAndSyncObjects();
            CreateTimer();
            CreateStagingBuffer();
            AllocateNewDescriptorPool();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void CheckComputeLimits(uint workgroupX, uint workgroupY, uint sharedMemoryBytes, uint storageBindingCount)
    {
        ThrowIfDisposed();
        _vk.GetPhysicalDeviceProperties(_physicalDevice, out PhysicalDeviceProperties props);
        PhysicalDeviceLimits limits = props.Limits;
        if (limits.MaxComputeWorkGroupSize[0] < workgroupX
            || limits.MaxComputeWorkGroupSize[1] < workgroupY
            || limits.MaxComputeWorkGroupInvocations < workgroupX * workgroupY
            || limits.MaxComputeSharedMemorySize < sharedMemoryBytes
            || limits.MaxPerStageDescriptorStorageBuffers < storageBindingCount
            || limits.MaxDescriptorSetStorageBuffers < storageBindingCount
            || limits.MaxPerStageResources < storageBindingCount)
        {
            throw new NotSupportedException(
                $"GPU '{DeviceName}' cannot run a {workgroupX}x{workgroupY} compute workgroup with " +
                $"{sharedMemoryBytes} bytes of GPU shared memory and {storageBindingCount} storage buffers.");
        }
    }

    private void CreateInstance()
    {
        ReadOnlySpan<byte> appNameUtf8 = "MikeSurvival.GpuCompute\0"u8;
        ReadOnlySpan<byte> engineNameUtf8 = "MikeSurvival\0"u8;
        fixed (byte* pAppName = appNameUtf8)
        fixed (byte* pEngineName = engineNameUtf8)
        {
            var appInfo = new ApplicationInfo
            {
                SType = StructureType.ApplicationInfo,
                PApplicationName = pAppName,
                ApplicationVersion = new Version32(1, 0, 0),
                PEngineName = pEngineName,
                EngineVersion = new Version32(1, 0, 0),
                ApiVersion = Vk.Version11,
            };

            var createInfo = new InstanceCreateInfo
            {
                SType = StructureType.InstanceCreateInfo,
                PApplicationInfo = &appInfo,
            };

            CheckVk(_vk.CreateInstance(in createInfo, null, out _instance), "create Vulkan instance");
        }
    }

    private void SelectPhysicalDevice(out string vendorName, out string deviceName)
    {
        uint deviceCount = 0u;
        CheckVk(_vk.EnumeratePhysicalDevices(_instance, ref deviceCount, null), "count Vulkan GPUs");
        if (deviceCount == 0u)
            throw new InvalidOperationException("No Vulkan-compatible GPU devices were found.");

        var devices = new PhysicalDevice[deviceCount];
        fixed (PhysicalDevice* pDevices = devices)
            CheckVk(_vk.EnumeratePhysicalDevices(_instance, ref deviceCount, pDevices), "enumerate Vulkan GPUs");

        PhysicalDevice bestDevice = default;
        uint bestQueueFamily = uint.MaxValue;
        bool bestQueueSupportsSparse = false;
        int bestScore = int.MinValue;
        PhysicalDeviceProperties bestProps = default;

        for (int i = 0; i < devices.Length; i++)
        {
            PhysicalDevice candidate = devices[i];
            _vk.GetPhysicalDeviceProperties(candidate, out PhysicalDeviceProperties props);
            if (props.ApiVersion < Vk.Version11)
                continue;

            uint queueFamilyCount = 0u;
            _vk.GetPhysicalDeviceQueueFamilyProperties(candidate, ref queueFamilyCount, null);
            if (queueFamilyCount == 0u)
                continue;

            var queueFamilies = new QueueFamilyProperties[queueFamilyCount];
            fixed (QueueFamilyProperties* pQueues = queueFamilies)
                _vk.GetPhysicalDeviceQueueFamilyProperties(candidate, ref queueFamilyCount, pQueues);

            uint chosenFamily = uint.MaxValue;
            int chosenTier = 0;
            bool chosenSupportsSparse = false;
            for (uint q = 0u; q < queueFamilyCount; q++)
            {
                QueueFlags flags = queueFamilies[q].QueueFlags;
                if ((flags & QueueFlags.ComputeBit) == 0)
                    continue;
                bool hasSparse = (flags & QueueFlags.SparseBindingBit) != 0;
                bool dedicatedCompute = (flags & QueueFlags.GraphicsBit) == 0;
                int tier = (hasSparse ? 2 : 0) + (dedicatedCompute ? 1 : 0) + 1;
                if (tier > chosenTier)
                {
                    chosenTier = tier;
                    chosenFamily = q;
                    chosenSupportsSparse = hasSparse;
                    if (chosenTier == 4)
                        break;
                }
            }
            if (chosenFamily == uint.MaxValue)
                continue;

            int score = props.DeviceType switch
            {
                PhysicalDeviceType.DiscreteGpu => 1000,
                PhysicalDeviceType.IntegratedGpu => 500,
                PhysicalDeviceType.VirtualGpu => 200,
                PhysicalDeviceType.Cpu => 100,
                _ => 50,
            };

            if (score > bestScore)
            {
                bestScore = score;
                bestDevice = candidate;
                bestQueueFamily = chosenFamily;
                bestQueueSupportsSparse = chosenSupportsSparse;
                _timestampValidBits = queueFamilies[chosenFamily].TimestampValidBits;
                _timestampPeriodNs = props.Limits.TimestampPeriod;
                bestProps = props;
            }
        }

        if (bestDevice.Handle == 0 || bestQueueFamily == uint.MaxValue)
            throw new InvalidOperationException("No Vulkan 1.1+ GPU with a compute-capable queue family was found.");

        _physicalDevice = bestDevice;
        _computeQueueFamily = bestQueueFamily;
        _computeQueueSupportsSparse = bestQueueSupportsSparse;
        MaxStorageBufferRangeBytes = bestProps.Limits.MaxStorageBufferRange;
        _maxPushConstantsSizeBytes = bestProps.Limits.MaxPushConstantsSize;
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out _memProps);

        deviceName = Marshal.PtrToStringAnsi((IntPtr)bestProps.DeviceName)?.Trim() ?? "Unknown GPU";
        vendorName = bestProps.VendorID switch
        {
            0x10DE => "NVIDIA",
            0x1002 => "AMD",
            0x8086 => "Intel",
            0x1414 => "Microsoft",
            0x13B5 => "ARM",
            0x5143 => "Qualcomm",
            0x106B => "Apple",
            _ => $"Vendor 0x{bestProps.VendorID:X4}",
        };
    }

    private void CreateLogicalDeviceAndQueue()
    {
        float priority = 1.0f;
        var queueInfo = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = _computeQueueFamily,
            QueueCount = 1u,
            PQueuePriorities = &priority,
        };

        var enabledFeatures = new PhysicalDeviceFeatures();
        ProbeSparseResidency(ref enabledFeatures);
        SampleMemoryHeap();

        ReadOnlySpan<byte> budgetExtensionUtf8 = "VK_EXT_memory_budget\0"u8;
        fixed (byte* pBudgetExtension = budgetExtensionUtf8)
        {
            byte* enabledExtensionPtr = pBudgetExtension;
            var deviceInfo = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo,
                QueueCreateInfoCount = 1u,
                PQueueCreateInfos = &queueInfo,
                EnabledExtensionCount = _budgetAvailable ? 1u : 0u,
                PpEnabledExtensionNames = _budgetAvailable ? &enabledExtensionPtr : null,
                PEnabledFeatures = &enabledFeatures,
            };

            CheckVk(_vk.CreateDevice(_physicalDevice, in deviceInfo, null, out _device), "create Vulkan logical device");
        }

        ProbeSparseHostFallback();
        _vk.GetDeviceQueue(_device, _computeQueueFamily, 0u, out _computeQueue);
    }

    private void CreateCommandAndSyncObjects()
    {
        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _computeQueueFamily,
        };
        CheckVk(_vk.CreateCommandPool(_device, in poolInfo, null, out _commandPool), "create Vulkan command pool");

        var allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _commandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1u,
        };
        CheckVk(_vk.AllocateCommandBuffers(_device, in allocInfo, out _cmdBuf), "allocate Vulkan command buffer");

        var fenceInfo = new FenceCreateInfo
        {
            SType = StructureType.FenceCreateInfo,
        };
        CheckVk(_vk.CreateFence(_device, in fenceInfo, null, out _fence), "create Vulkan fence");
    }

    private void CreateStagingBuffer()
    {
        var bufferInfo = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = StagingCapacityBytes,
            Usage = BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
        };
        CheckVk(_vk.CreateBuffer(_device, in bufferInfo, null, out _stagingBuffer), "create staging buffer");
        _vk.GetBufferMemoryRequirements(_device, _stagingBuffer, out MemoryRequirements memReqs);

        // Staging memory is used for both uploads and full-field readbacks; prefer cached host memory
        // so CPU readbacks do not stall on uncached write-combined mappings.
        const MemoryPropertyFlags hostVisibleCoherent = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        uint memoryTypeIndex = FindMemoryType(
            memReqs.MemoryTypeBits,
            hostVisibleCoherent | MemoryPropertyFlags.HostCachedBit,
            hostVisibleCoherent);

        var allocInfo = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = memoryTypeIndex,
        };
        _stagingMemory = AllocateMemory(in allocInfo, "allocate staging buffer memory");
        CheckVk(_vk.BindBufferMemory(_device, _stagingBuffer, _stagingMemory, 0UL), "bind staging buffer memory");

        void* mappedPtr = null;
        CheckVk(_vk.MapMemory(_device, _stagingMemory, 0UL, StagingCapacityBytes, 0u, &mappedPtr), "map staging buffer memory");
        _stagingPtr = (byte*)mappedPtr;
        _stagingOffsetBytes = 0UL;
    }

    private DescriptorPool AllocateNewDescriptorPool()
    {
        var poolSize = new DescriptorPoolSize
        {
            Type = DescriptorType.StorageBuffer,
            DescriptorCount = DescriptorPoolStorageBuffers,
        };
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit,
            MaxSets = DescriptorPoolMaxSets,
            PoolSizeCount = 1u,
            PPoolSizes = &poolSize,
        };
        CheckVk(_vk.CreateDescriptorPool(_device, in poolInfo, null, out DescriptorPool pool), "create descriptor pool");
        _descriptorPools.Add(new DescriptorPoolEntry { Pool = pool });
        return pool;
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags requiredProps, MemoryPropertyFlags fallbackProps = 0)
    {
        if ((requiredProps & MemoryPropertyFlags.HostVisibleBit) == 0)
        {
            uint bestPureDeviceType = uint.MaxValue;
            ulong bestPureHeapBytes = 0UL;
            uint bestAnyType = uint.MaxValue;
            ulong bestAnyHeapBytes = 0UL;
            for (uint i = 0u; i < _memProps.MemoryTypeCount; i++)
            {
                if ((typeFilter & (1u << (int)i)) == 0u)
                    continue;
                MemoryType type = _memProps.MemoryTypes[(int)i];
                if ((type.PropertyFlags & requiredProps) != requiredProps)
                    continue;
                ulong heapBytes = _memProps.MemoryHeaps[(int)type.HeapIndex].Size;
                if ((type.PropertyFlags & MemoryPropertyFlags.HostVisibleBit) == 0)
                {
                    if (bestPureDeviceType == uint.MaxValue || heapBytes > bestPureHeapBytes)
                    {
                        bestPureDeviceType = i;
                        bestPureHeapBytes = heapBytes;
                    }
                }
                else if (bestAnyType == uint.MaxValue || heapBytes > bestAnyHeapBytes)
                {
                    bestAnyType = i;
                    bestAnyHeapBytes = heapBytes;
                }
            }
            if (bestPureDeviceType != uint.MaxValue)
                return bestPureDeviceType;
            if (bestAnyType != uint.MaxValue)
                return bestAnyType;
        }
        else
        {
            for (uint i = 0u; i < _memProps.MemoryTypeCount; i++)
            {
                if ((typeFilter & (1u << (int)i)) != 0u
                    && (_memProps.MemoryTypes[(int)i].PropertyFlags & requiredProps) == requiredProps)
                {
                    return i;
                }
            }
        }

        if (fallbackProps != 0)
        {
            for (uint i = 0u; i < _memProps.MemoryTypeCount; i++)
            {
                if ((typeFilter & (1u << (int)i)) != 0u
                    && (_memProps.MemoryTypes[(int)i].PropertyFlags & fallbackProps) == fallbackProps)
                {
                    return i;
                }
            }
        }

        throw new InvalidOperationException(
            $"No compatible Vulkan memory type found for required flags [{requiredProps}] " +
            $"(fallback [{fallbackProps}], available type mask 0x{typeFilter:X}).");
    }

    private bool TryFindHostFallbackMemoryType(
        uint memoryTypeBits,
        ulong minBudgetBytes,
        bool checkHeapBudget,
        out uint memoryTypeIndex)
    {
        const MemoryPropertyFlags hostVisibleCoherent =
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        for (uint i = 0u; i < _memProps.MemoryTypeCount; i++)
        {
            if ((memoryTypeBits & (1u << (int)i)) == 0u)
                continue;
            MemoryType type = _memProps.MemoryTypes[(int)i];
            if ((type.PropertyFlags & (hostVisibleCoherent | MemoryPropertyFlags.DeviceLocalBit)) != hostVisibleCoherent)
                continue;
            if (checkHeapBudget && QueryHeapBudgetRemainingBytes(type.HeapIndex) < minBudgetBytes)
                continue;
            memoryTypeIndex = i;
            return true;
        }

        memoryTypeIndex = uint.MaxValue;
        return false;
    }

    private uint SelectMemoryTypeWithHostFallback(uint memoryTypeBits, bool preferHost)
    {
        if (preferHost && TryFindHostFallbackMemoryType(memoryTypeBits, minBudgetBytes: 0UL, checkHeapBudget: false, out uint hostTypeIndex))
            return hostTypeIndex;

        return FindMemoryType(
            memoryTypeBits,
            MemoryPropertyFlags.DeviceLocalBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
    }

    public GpuComputePipeline CompileComputeShader(
        string glslSource,
        int storageBindingCount,
        uint pushConstantBytes = 0u,
        string debugName = "compute.glsl")
    {
        ThrowIfDisposed();
        byte[] spirv = _shaderCompiler.CompileSingle(glslSource, debugName);
        return CreateComputePipelineFromSpirv(spirv, storageBindingCount, pushConstantBytes, debugName);
    }

    public GpuComputePipeline[] CompileComputeShadersParallel(ReadOnlySpan<ComputeShaderSpec> specs)
    {
        ThrowIfDisposed();
        byte[][] spirvs = _shaderCompiler.CompileBatch(specs);
        var pipelines = new GpuComputePipeline[specs.Length];
        try
        {
            for (int i = 0; i < specs.Length; i++)
            {
                pipelines[i] = CreateComputePipelineFromSpirv(
                    spirvs[i],
                    specs[i].StorageBindingCount,
                    specs[i].PushConstantBytes,
                    specs[i].DebugName);
            }
            return pipelines;
        }
        catch
        {
            for (int i = 0; i < pipelines.Length; i++)
            {
                if (pipelines[i] is not null)
                    FreePipeline(pipelines[i]);
            }
            throw;
        }
    }

    private GpuComputePipeline CreateComputePipelineFromSpirv(
        byte[] spirv,
        int storageBindingCount,
        uint pushConstantBytes,
        string debugName)
    {
        if (storageBindingCount < 0)
            throw new ArgumentOutOfRangeException(nameof(storageBindingCount), "Storage binding count cannot be negative.");
        if ((pushConstantBytes & 3u) != 0u)
            throw new ArgumentException($"Push constant size ({pushConstantBytes} bytes) must be 4-byte aligned.", nameof(pushConstantBytes));
        if (pushConstantBytes > _maxPushConstantsSizeBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pushConstantBytes),
                $"Push constant size ({pushConstantBytes} bytes) exceeds device limit ({_maxPushConstantsSizeBytes} bytes).");
        }

        ShaderModule shaderModule = default;
        DescriptorSetLayout descriptorSetLayout = default;
        PipelineLayout pipelineLayout = default;
        Pipeline pipeline = default;

        try
        {
            fixed (byte* pSpirv = spirv)
            {
                var moduleInfo = new ShaderModuleCreateInfo
                {
                    SType = StructureType.ShaderModuleCreateInfo,
                    CodeSize = (nuint)spirv.Length,
                    PCode = (uint*)pSpirv,
                };
                CheckVk(_vk.CreateShaderModule(_device, in moduleInfo, null, out shaderModule), $"create shader module ({debugName})");
            }

            var bindings = new DescriptorSetLayoutBinding[storageBindingCount];
            for (int i = 0; i < storageBindingCount; i++)
            {
                bindings[i] = new DescriptorSetLayoutBinding
                {
                    Binding = (uint)i,
                    DescriptorType = DescriptorType.StorageBuffer,
                    DescriptorCount = 1u,
                    StageFlags = ShaderStageFlags.ComputeBit,
                };
            }

            fixed (DescriptorSetLayoutBinding* pBindings = bindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = (uint)storageBindingCount,
                    PBindings = pBindings,
                };
                CheckVk(
                    _vk.CreateDescriptorSetLayout(_device, in layoutInfo, null, out descriptorSetLayout),
                    $"create descriptor set layout ({debugName})");
            }

            var pushConstantRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0u,
                Size = pushConstantBytes,
            };

            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1u,
                PSetLayouts = &descriptorSetLayout,
                PushConstantRangeCount = pushConstantBytes > 0u ? 1u : 0u,
                PPushConstantRanges = pushConstantBytes > 0u ? &pushConstantRange : null,
            };
            CheckVk(
                _vk.CreatePipelineLayout(_device, in pipelineLayoutInfo, null, out pipelineLayout),
                $"create pipeline layout ({debugName})");

            ReadOnlySpan<byte> entryPointUtf8 = "main\0"u8;
            fixed (byte* pEntryPoint = entryPointUtf8)
            {
                var stageInfo = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = shaderModule,
                    PName = pEntryPoint,
                };
                var computePipelineInfo = new ComputePipelineCreateInfo
                {
                    SType = StructureType.ComputePipelineCreateInfo,
                    Stage = stageInfo,
                    Layout = pipelineLayout,
                };
                CheckVk(
                    _vk.CreateComputePipelines(_device, default, 1u, in computePipelineInfo, null, out pipeline),
                    $"create compute pipeline ({debugName})");
            }

            _vk.DestroyShaderModule(_device, shaderModule, null);
            shaderModule = default;

            var result = new GpuComputePipeline
            {
                Pipeline = pipeline,
                PipelineLayout = pipelineLayout,
                DescriptorSetLayout = descriptorSetLayout,
                StorageBindingCount = storageBindingCount,
                PushConstantBytes = pushConstantBytes,
            };
            _livePipelines.Add(result);
            return result;
        }
        catch
        {
            if (pipeline.Handle != 0UL) _vk.DestroyPipeline(_device, pipeline, null);
            if (pipelineLayout.Handle != 0UL) _vk.DestroyPipelineLayout(_device, pipelineLayout, null);
            if (descriptorSetLayout.Handle != 0UL) _vk.DestroyDescriptorSetLayout(_device, descriptorSetLayout, null);
            if (shaderModule.Handle != 0UL) _vk.DestroyShaderModule(_device, shaderModule, null);
            throw;
        }
    }

    public GpuBuffer CreateStorageBuffer(
        ulong sizeBytes,
        ReadOnlySpan<byte> initialData = default,
        bool indirect = false,
        bool preferHost = false)
    {
        ThrowIfDisposed();
        ulong requestedBytes = Math.Max(sizeBytes, (ulong)initialData.Length);
        if (requestedBytes > ulong.MaxValue - 3UL)
            throw new ArgumentOutOfRangeException(nameof(sizeBytes), "Requested storage buffer size overflows 4-byte alignment.");
        ulong actualSizeBytes = Math.Max(MinStorageBufferBytes, (requestedBytes + 3UL) & ~3UL);
        if (actualSizeBytes > MaxStorageBufferRangeBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sizeBytes),
                $"Requested storage buffer size ({actualSizeBytes} bytes) exceeds device max storage range ({MaxStorageBufferRangeBytes} bytes).");
        }

        BufferUsageFlags usage = BufferUsageFlags.StorageBufferBit
            | BufferUsageFlags.TransferSrcBit
            | BufferUsageFlags.TransferDstBit
            | (indirect ? BufferUsageFlags.IndirectBufferBit : 0);

        var bufferInfo = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = actualSizeBytes,
            Usage = usage,
            SharingMode = SharingMode.Exclusive,
        };

        VkBuffer handle = default;
        DeviceMemory memory = default;
        GpuBuffer buffer;
        try
        {
            CheckStorageResult(_vk.CreateBuffer(_device, in bufferInfo, null, out VkBuffer created), "create storage buffer", checked((long)actualSizeBytes));
            handle = created;
            _vk.GetBufferMemoryRequirements(_device, handle, out MemoryRequirements memReqs);

            uint memoryTypeIndex = SelectMemoryTypeWithHostFallback(memReqs.MemoryTypeBits, preferHost);
            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = memoryTypeIndex,
            };
            memory = AllocateMemory(in allocInfo, "allocate storage buffer memory");
            CheckStorageResult(_vk.BindBufferMemory(_device, handle, memory, 0UL), "bind storage buffer memory", checked((long)memReqs.Size));

            buffer = new GpuBuffer
            {
                Handle = handle,
                Memory = memory,
                VirtualSizeBytes = actualSizeBytes,
                CommittedBytes = memReqs.Size,
                DeviceLocal = (_memProps.MemoryTypes[(int)memoryTypeIndex].PropertyFlags & MemoryPropertyFlags.DeviceLocalBit) != 0,
            };
            _liveBuffers.Add(buffer);
        }
        catch
        {
            if (handle.Handle != 0UL) _vk.DestroyBuffer(_device, handle, null);
            if (memory.Handle != 0UL) ReleaseMemory(memory);
            throw;
        }

        if (!initialData.IsEmpty)
        {
            try
            {
                BufferUpdate(buffer, 0UL, initialData);
                ulong initialBytes = (ulong)initialData.Length;
                if (initialBytes < actualSizeBytes)
                {
                    ulong alignedStart = (initialBytes + 3UL) & ~3UL;
                    int unalignedPad = (int)(alignedStart - initialBytes);
                    if (unalignedPad > 0)
                    {
                        Span<byte> padZeros = stackalloc byte[unalignedPad];
                        padZeros.Clear();
                        BufferUpdate(buffer, initialBytes, padZeros);
                    }
                    if (alignedStart < actualSizeBytes)
                    {
                        BufferClear(buffer, alignedStart, actualSizeBytes - alignedStart);
                    }
                }
            }
            catch
            {
                FreeBuffer(buffer);
                throw;
            }
        }
        return buffer;
    }

    public GpuDescriptorSet CreateDescriptorSet(GpuComputePipeline pipeline, params GpuBuffer[] buffers)
    {
        ThrowIfDisposed();
        if (pipeline is null || !pipeline.IsValid)
            throw new ArgumentException("Compute pipeline is invalid or already freed.", nameof(pipeline));
        if (buffers is null)
            throw new ArgumentNullException(nameof(buffers));
        if (buffers.Length != pipeline.StorageBindingCount)
            throw new ArgumentException($"Expected {pipeline.StorageBindingCount} storage buffers, got {buffers.Length}.", nameof(buffers));
        for (int i = 0; i < buffers.Length; i++)
        {
            if (buffers[i] is null || !buffers[i].IsValid)
                throw new ArgumentException($"Storage buffer at binding {i} is invalid or already freed.", nameof(buffers));
        }

        DescriptorSetLayout descriptorSetLayout = pipeline.DescriptorSetLayout;
        DescriptorPool usedPool = default;
        DescriptorSet descriptorSet = default;
        int usedPoolIndex = -1;

        var allocInfo = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorSetCount = 1u,
            PSetLayouts = &descriptorSetLayout,
        };

        for (int i = 0; i < _descriptorPools.Count; i++)
        {
            if (_descriptorPools[i].Count >= (int)DescriptorPoolMaxSets)
                continue;
            allocInfo.DescriptorPool = _descriptorPools[i].Pool;
            VkResult res = _vk.AllocateDescriptorSets(_device, in allocInfo, out descriptorSet);
            if (res == VkResult.Success)
            {
                usedPool = _descriptorPools[i].Pool;
                usedPoolIndex = i;
                break;
            }
            if (res != VkResult.ErrorOutOfPoolMemory && res != VkResult.ErrorFragmentedPool)
                CheckVk(res, "allocate descriptor set");
        }

        if (usedPoolIndex < 0)
        {
            usedPool = AllocateNewDescriptorPool();
            usedPoolIndex = _descriptorPools.Count - 1;
            allocInfo.DescriptorPool = usedPool;
            CheckVk(_vk.AllocateDescriptorSets(_device, in allocInfo, out descriptorSet), "allocate descriptor set from new pool");
        }
        _descriptorPools[usedPoolIndex].Count++;

        var bufferInfos = new DescriptorBufferInfo[buffers.Length];
        var writes = new WriteDescriptorSet[buffers.Length];
        fixed (DescriptorBufferInfo* pBufferInfos = bufferInfos)
        fixed (WriteDescriptorSet* pWrites = writes)
        {
            for (int i = 0; i < buffers.Length; i++)
            {
                pBufferInfos[i] = new DescriptorBufferInfo
                {
                    Buffer = buffers[i].Handle,
                    Offset = 0UL,
                    Range = Vk.WholeSize,
                };
                pWrites[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = descriptorSet,
                    DstBinding = (uint)i,
                    DstArrayElement = 0u,
                    DescriptorCount = 1u,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &pBufferInfos[i],
                };
            }
            _vk.UpdateDescriptorSets(_device, (uint)writes.Length, pWrites, 0u, null);
        }

        var set = new GpuDescriptorSet
        {
            Handle = descriptorSet,
            OwningPool = usedPool,
        };
        _liveDescriptorSets.Add(set);
        return set;
    }

    public void BufferUpdate(GpuBuffer buffer, ulong offsetBytes, ReadOnlySpan<byte> data)
    {
        ThrowIfDisposed();
        if (buffer is null || !buffer.IsValid)
            throw new ArgumentException("Target buffer is invalid or already freed.", nameof(buffer));
        if (data.IsEmpty)
            return;

        ulong lengthBytes = (ulong)data.Length;
        if (offsetBytes > buffer.VirtualSizeBytes || lengthBytes > buffer.VirtualSizeBytes - offsetBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(data),
                $"BufferUpdate range [{offsetBytes}..+{lengthBytes}) exceeds buffer size {buffer.VirtualSizeBytes} bytes.");
        }

        // Fast inline path: vkCmdUpdateBuffer for <= 64 KiB, 4-byte aligned updates.
        // Intentionally permitted inside open compute lists for small control/parameter updates.
        if (data.Length <= InlineUpdateMaxBytes && (offsetBytes & 3UL) == 0UL && (data.Length & 3) == 0)
        {
            EnsureRecording();
            EmitPreTransferWriteBarrier();
            fixed (byte* pData = data)
            {
                _vk.CmdUpdateBuffer(_cmdBuf, buffer.Handle, offsetBytes, lengthBytes, pData);
            }
            EmitPostTransferWriteBarrier();
            return;
        }

        // EnsureRecording() must run BEFORE computing alignedOff so any pending-submission
        // sync resets _stagingOffsetBytes first.
        EnsureRecording();
        ulong alignedOff = (_stagingOffsetBytes + StagingAlignmentMask) & ~StagingAlignmentMask;
        if (alignedOff <= StagingCapacityBytes && lengthBytes <= StagingCapacityBytes - alignedOff)
        {
            EmitPreTransferWriteBarrier();
            data.CopyTo(new Span<byte>(_stagingPtr + alignedOff, data.Length));
            var region = new BufferCopy
            {
                SrcOffset = alignedOff,
                DstOffset = offsetBytes,
                Size = lengthBytes,
            };
            _vk.CmdCopyBuffer(_cmdBuf, _stagingBuffer, buffer.Handle, 1u, in region);
            _stagingOffsetBytes = alignedOff + lengthBytes;
            EmitPostTransferWriteBarrier();
            return;
        }

        if (_inComputeList)
        {
            throw new InvalidOperationException(
                $"Staging upload of {lengthBytes} bytes exceeds remaining staging capacity while a compute list is active. " +
                "Call ComputeListEnd() before issuing large staging uploads.");
        }

        // Flush existing recorded work so the staging buffer can be reused from offset 0.
        if (_isRecording || _isSubmitted)
            SubmitAndSync();

        int pos = 0;
        while (pos < data.Length)
        {
            int chunkBytes = (int)Math.Min((ulong)(data.Length - pos), StagingCapacityBytes);
            EnsureRecording();
            EmitPreTransferWriteBarrier();
            data.Slice(pos, chunkBytes).CopyTo(new Span<byte>(_stagingPtr, chunkBytes));
            var region = new BufferCopy
            {
                SrcOffset = 0UL,
                DstOffset = offsetBytes + (ulong)pos,
                Size = (ulong)chunkBytes,
            };
            _vk.CmdCopyBuffer(_cmdBuf, _stagingBuffer, buffer.Handle, 1u, in region);
            EmitPostTransferWriteBarrier();
            pos += chunkBytes;

            if (pos < data.Length)
                SubmitAndSync();
            else
                _stagingOffsetBytes = (ulong)chunkBytes;
        }
    }

    public void BufferClear(GpuBuffer buffer, ulong offsetBytes, ulong sizeBytes)
    {
        ThrowIfDisposed();
        if (buffer is null || !buffer.IsValid)
            throw new ArgumentException("Target buffer is invalid or already freed.", nameof(buffer));
        if (sizeBytes == 0UL)
            return;
        if ((offsetBytes & 3UL) != 0UL || (sizeBytes & 3UL) != 0UL)
            throw new ArgumentException("BufferClear offset and size must be 4-byte aligned.");
        if (offsetBytes > buffer.VirtualSizeBytes || sizeBytes > buffer.VirtualSizeBytes - offsetBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sizeBytes),
                $"BufferClear range [{offsetBytes}..+{sizeBytes}) exceeds buffer size {buffer.VirtualSizeBytes} bytes.");
        }

        // Inline vkCmdFillBuffer is intentionally permitted inside open compute lists.
        EnsureRecording();
        EmitPreTransferWriteBarrier();
        _vk.CmdFillBuffer(_cmdBuf, buffer.Handle, offsetBytes, sizeBytes, 0u);
        EmitPostTransferWriteBarrier();
    }

    public void BufferCopy(GpuBuffer src, GpuBuffer dst, ulong srcOffsetBytes, ulong dstOffsetBytes, ulong sizeBytes)
    {
        ThrowIfDisposed();
        if (src is null || !src.IsValid)
            throw new ArgumentException("Source buffer is invalid or already freed.", nameof(src));
        if (dst is null || !dst.IsValid)
            throw new ArgumentException("Destination buffer is invalid or already freed.", nameof(dst));
        if (sizeBytes == 0UL)
            return;
        if (srcOffsetBytes > src.VirtualSizeBytes || sizeBytes > src.VirtualSizeBytes - srcOffsetBytes
            || dstOffsetBytes > dst.VirtualSizeBytes || sizeBytes > dst.VirtualSizeBytes - dstOffsetBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(sizeBytes), "BufferCopy range exceeds source or destination buffer size.");
        }

        EnsureRecording();
        EmitBarrier(
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.TransferBit,
            PipelineStageFlags.TransferBit,
            AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit | AccessFlags.TransferWriteBit,
            AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);

        var region = new BufferCopy
        {
            SrcOffset = srcOffsetBytes,
            DstOffset = dstOffsetBytes,
            Size = sizeBytes,
        };
        _vk.CmdCopyBuffer(_cmdBuf, src.Handle, dst.Handle, 1u, in region);
        EmitPostTransferWriteBarrier();
    }

    public byte[] BufferGetData(GpuBuffer buffer, ulong offsetBytes = 0UL, ulong sizeBytes = 0UL)
    {
        ThrowIfDisposed();
        if (buffer is null || !buffer.IsValid)
            throw new ArgumentException("Source buffer is invalid or already freed.", nameof(buffer));

        if (offsetBytes > buffer.VirtualSizeBytes)
            throw new ArgumentOutOfRangeException(nameof(offsetBytes));
        ulong readSizeBytes = sizeBytes == 0UL ? (buffer.VirtualSizeBytes - offsetBytes) : sizeBytes;
        if (readSizeBytes == 0UL)
            return Array.Empty<byte>();
        if (readSizeBytes > buffer.VirtualSizeBytes - offsetBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sizeBytes),
                $"BufferGetData range [{offsetBytes}..+{readSizeBytes}) exceeds buffer size {buffer.VirtualSizeBytes} bytes.");
        }
        if (readSizeBytes > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(sizeBytes), "BufferGetData size exceeds 2 GiB.");

        var result = new byte[(int)readSizeBytes];
        BufferGetData(buffer, offsetBytes, result.AsSpan());
        return result;
    }

    /// <summary>Read GPU buffer bytes into caller-provided host storage without allocating an intermediate array.</summary>
    public void BufferGetData(GpuBuffer buffer, ulong offsetBytes, Span<byte> destination)
    {
        ThrowIfDisposed();
        if (buffer is null || !buffer.IsValid)
            throw new ArgumentException("Source buffer is invalid or already freed.", nameof(buffer));
        ulong readSizeBytes = (ulong)destination.Length;
        if (offsetBytes > buffer.VirtualSizeBytes || readSizeBytes > buffer.VirtualSizeBytes - offsetBytes)
            throw new ArgumentOutOfRangeException(nameof(destination));
        if (destination.IsEmpty)
            return;

        if (_isRecording || _isSubmitted)
            SubmitAndSync();

        ulong copiedBytes = 0UL;
        while (copiedBytes < readSizeBytes)
        {
            ulong chunkBytes = Math.Min(readSizeBytes - copiedBytes, StagingCapacityBytes);
            EnsureRecording();
            // Required under strict Vulkan memory semantics: vkWaitForFences guarantees host
            // visibility, not device TRANSFER_READ visibility across a fresh command buffer.
            EmitBarrier(
                PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit,
                PipelineStageFlags.TransferBit,
                AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit,
                AccessFlags.TransferReadBit);

            var region = new BufferCopy
            {
                SrcOffset = offsetBytes + copiedBytes,
                DstOffset = 0UL,
                Size = chunkBytes,
            };
            _vk.CmdCopyBuffer(_cmdBuf, buffer.Handle, _stagingBuffer, 1u, in region);

            EmitBarrier(
                PipelineStageFlags.TransferBit,
                PipelineStageFlags.HostBit,
                AccessFlags.TransferWriteBit,
                AccessFlags.HostReadBit);

            SubmitAndSync();
            new ReadOnlySpan<byte>(_stagingPtr, (int)chunkBytes).CopyTo(destination.Slice((int)copiedBytes, (int)chunkBytes));
            copiedBytes += chunkBytes;
        }
    }

    internal void SubmitAndReadBuffer(GpuBuffer src, ulong offsetBytes, Span<byte> destination)
    {
        ThrowIfDisposed();
        if (src is null || !src.IsValid)
            throw new ArgumentException("Source buffer is invalid or already freed.", nameof(src));
        SubmitAndReadBuffersCore(src, offsetBytes, destination, null, 0UL, Span<byte>.Empty);
    }

    internal void SubmitAndReadBufferPair(
        GpuBuffer srcA, ulong offsetABytes, Span<byte> dstA,
        GpuBuffer srcB, ulong offsetBBytes, Span<byte> dstB)
    {
        ThrowIfDisposed();
        if (srcA is null || !srcA.IsValid)
            throw new ArgumentException("First readback buffer is invalid or already freed.", nameof(srcA));
        if (srcB is null || !srcB.IsValid)
            throw new ArgumentException("Second readback buffer is invalid or already freed.", nameof(srcB));
        SubmitAndReadBuffersCore(srcA, offsetABytes, dstA, srcB, offsetBBytes, dstB);
    }

    private void SubmitAndReadBuffersCore(
        GpuBuffer srcA, ulong offsetABytes, Span<byte> dstA,
        GpuBuffer? srcB, ulong offsetBBytes, Span<byte> dstB)
    {
        ulong sizeABytes = (ulong)dstA.Length;
        ulong sizeBBytes = (ulong)dstB.Length;
        if (offsetABytes > srcA.VirtualSizeBytes || sizeABytes > srcA.VirtualSizeBytes - offsetABytes)
            throw new ArgumentOutOfRangeException(nameof(dstA));
        if (srcB is not null && (offsetBBytes > srcB.VirtualSizeBytes || sizeBBytes > srcB.VirtualSizeBytes - offsetBBytes))
            throw new ArgumentOutOfRangeException(nameof(dstB));

        ulong alignedSizeABytes = (sizeABytes + StagingAlignmentMask) & ~StagingAlignmentMask;
        ulong totalNeededBytes = alignedSizeABytes + sizeBBytes;

        // Even when both readback spans are empty, submit and synchronize any recorded work
        // so callers never silently drop commands queued in the current list.
        if (totalNeededBytes == 0UL)
        {
            if (_isRecording)
                ComputeListEnd();
            if (_isRecording || _isSubmitted)
                SubmitAndSync();
            return;
        }

        if (_isRecording && totalNeededBytes <= StagingCapacityBytes)
        {
            ulong alignedOff = (_stagingOffsetBytes + StagingAlignmentMask) & ~StagingAlignmentMask;
            ulong stagingOffA = alignedOff <= StagingCapacityBytes && totalNeededBytes <= StagingCapacityBytes - alignedOff
                ? alignedOff
                : 0UL;
            ulong stagingOffB = stagingOffA + alignedSizeABytes;

            EmitBarrier(
                PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit,
                PipelineStageFlags.TransferBit,
                AccessFlags.ShaderWriteBit | AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit,
                AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);

            if (sizeABytes > 0UL)
            {
                var regionA = new BufferCopy { SrcOffset = offsetABytes, DstOffset = stagingOffA, Size = sizeABytes };
                _vk.CmdCopyBuffer(_cmdBuf, srcA.Handle, _stagingBuffer, 1u, in regionA);
            }
            if (srcB is not null && sizeBBytes > 0UL)
            {
                var regionB = new BufferCopy { SrcOffset = offsetBBytes, DstOffset = stagingOffB, Size = sizeBBytes };
                _vk.CmdCopyBuffer(_cmdBuf, srcB.Handle, _stagingBuffer, 1u, in regionB);
            }

            EmitBarrier(
                PipelineStageFlags.TransferBit,
                PipelineStageFlags.HostBit,
                AccessFlags.TransferWriteBit,
                AccessFlags.HostReadBit);

            _boundPipeline = null;
            _inComputeList = false;
            SubmitAndSync();

            if (sizeABytes > 0UL)
                new ReadOnlySpan<byte>(_stagingPtr + stagingOffA, dstA.Length).CopyTo(dstA);
            if (srcB is not null && sizeBBytes > 0UL)
                new ReadOnlySpan<byte>(_stagingPtr + stagingOffB, dstB.Length).CopyTo(dstB);
            return;
        }

        if (_isRecording)
            ComputeListEnd();
        if (sizeABytes > 0UL)
            BufferGetData(srcA, offsetABytes, dstA);
        if (srcB is not null && sizeBBytes > 0UL)
            BufferGetData(srcB, offsetBBytes, dstB);
    }

    public void ComputeListBegin()
    {
        ThrowIfDisposed();
        EnsureRecording();
        _inComputeList = true;
        _boundPipeline = null;
    }

    public void BindPipeline(GpuComputePipeline pipeline)
    {
        ThrowIfDisposed();
        EnsureRecordingActive(nameof(BindPipeline));
        if (pipeline is null || !pipeline.IsValid)
            throw new ArgumentException("Compute pipeline is invalid or already freed.", nameof(pipeline));
        _vk.CmdBindPipeline(_cmdBuf, PipelineBindPoint.Compute, pipeline.Pipeline);
        _boundPipeline = pipeline;
    }

    public void BindDescriptorSet(GpuDescriptorSet descriptorSet)
    {
        ThrowIfDisposed();
        EnsureRecordingActive(nameof(BindDescriptorSet));
        if (_boundPipeline is null)
            throw new InvalidOperationException("BindPipeline must be called before BindDescriptorSet.");
        if (descriptorSet is null || !descriptorSet.IsValid)
            throw new ArgumentException("Descriptor set is invalid or already freed.", nameof(descriptorSet));
        DescriptorSet handle = descriptorSet.Handle;
        _vk.CmdBindDescriptorSets(_cmdBuf, PipelineBindPoint.Compute, _boundPipeline.PipelineLayout, 0u, 1u, &handle, 0u, null);
    }

    public void PushConstants(ReadOnlySpan<byte> data)
    {
        ThrowIfDisposed();
        EnsureRecordingActive(nameof(PushConstants));
        if (_boundPipeline is null)
            throw new InvalidOperationException("BindPipeline must be called before PushConstants.");
        if (data.IsEmpty)
            return;
        if ((data.Length & 3) != 0)
            throw new ArgumentException($"Push constant payload ({data.Length} bytes) must be 4-byte aligned.", nameof(data));
        if ((uint)data.Length > _boundPipeline.PushConstantBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(data),
                $"Push constant payload ({data.Length} bytes) exceeds pipeline push constant range ({_boundPipeline.PushConstantBytes} bytes).");
        }
        fixed (byte* pData = data)
        {
            _vk.CmdPushConstants(_cmdBuf, _boundPipeline.PipelineLayout, ShaderStageFlags.ComputeBit, 0u, (uint)data.Length, pData);
        }
    }

    public void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ)
    {
        ThrowIfDisposed();
        EnsureRecordingActive(nameof(Dispatch));
        if (_boundPipeline is null)
            throw new InvalidOperationException("BindPipeline must be called before Dispatch.");
        _vk.CmdDispatch(_cmdBuf, groupCountX, groupCountY, groupCountZ);
    }

    public void DispatchIndirect(GpuBuffer indirectBuffer, ulong offsetBytes = 0UL)
    {
        ThrowIfDisposed();
        EnsureRecordingActive(nameof(DispatchIndirect));
        if (_boundPipeline is null)
            throw new InvalidOperationException("BindPipeline must be called before DispatchIndirect.");
        if (indirectBuffer is null || !indirectBuffer.IsValid)
            throw new ArgumentException("Indirect dispatch buffer is invalid or already freed.", nameof(indirectBuffer));
        if ((offsetBytes & 3UL) != 0UL)
            throw new ArgumentException("DispatchIndirect offset must be 4-byte aligned.", nameof(offsetBytes));
        if (offsetBytes > indirectBuffer.VirtualSizeBytes || IndirectDispatchStructBytes > indirectBuffer.VirtualSizeBytes - offsetBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(offsetBytes),
                $"DispatchIndirect range [{offsetBytes}..+{IndirectDispatchStructBytes}) exceeds buffer size {indirectBuffer.VirtualSizeBytes} bytes.");
        }
        _vk.CmdDispatchIndirect(_cmdBuf, indirectBuffer.Handle, offsetBytes);
    }

    public void ComputeListAddBarrier(bool afterIndirect = false)
    {
        ThrowIfDisposed();
        EnsureRecordingActive(nameof(ComputeListAddBarrier));
        // If the next pass rewrites an indirect dispatch command buffer, its previous
        // indirect command read must finish before subsequent shader writes.
        EmitBarrier(
            PipelineStageFlags.ComputeShaderBit | (afterIndirect ? PipelineStageFlags.DrawIndirectBit : 0),
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.DrawIndirectBit,
            AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit | (afterIndirect ? AccessFlags.IndirectCommandReadBit : 0),
            AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.IndirectCommandReadBit);
    }

    /// <summary>
    /// Emits a compute-to-transfer/compute visibility barrier and closes the logical compute list
    /// without ending the underlying primary Vulkan command buffer (that occurs in <see cref="Submit"/>).
    /// Guarded on active command-buffer recording so follow-up readback helpers can safely close a
    /// recording command buffer even after an earlier logical <see cref="ComputeListEnd"/>.
    /// </summary>
    public void ComputeListEnd()
    {
        ThrowIfDisposed();
        EnsureRecordingActive(nameof(ComputeListEnd));
        EmitBarrier(
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.DrawIndirectBit,
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.TransferBit,
            AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit,
            AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.IndirectCommandReadBit | AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);
        _inComputeList = false;
        _boundPipeline = null;
    }

    public void Submit()
    {
        ThrowIfDisposed();
        if (!_isRecording)
            return;

        EndTimer();
        CheckVk(_vk.EndCommandBuffer(_cmdBuf), "end Vulkan command buffer", command: true);
        _isRecording = false;
        _inComputeList = false;
        _boundPipeline = null;

        CommandBuffer commandBuffer = _cmdBuf;
        var submitInfo = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1u,
            PCommandBuffers = &commandBuffer,
        };
        if (_budget is not null)
            _submissionStartTicks = Stopwatch.GetTimestamp();
        CheckVk(_vk.QueueSubmit(_computeQueue, 1u, in submitInfo, _fence), "submit compute command buffer", command: true);
        _isSubmitted = true;
    }

    public void Sync()
    {
        ThrowIfDisposed();
        if (!_isSubmitted)
            return;

        Fence fence = _fence;
        VkResult waitResult = _vk.WaitForFences(_device, 1u, &fence, true, FenceTimeoutNanoseconds);
        if (waitResult == VkResult.Timeout)
        {
            _timedOut = true;
            _isSubmitted = false;
            _isRecording = false;
            _inComputeList = false;
            _boundPipeline = null;
            var timeoutEx = new TimeoutException("Vulkan GPU fence wait timed out after 120 seconds.");
            _commandFailure = ExceptionDispatchInfo.Capture(timeoutEx);
            throw timeoutEx;
        }

        CheckVk(waitResult, "wait for GPU fence", command: true);
        CheckVk(_vk.ResetFences(_device, 1u, &fence), "reset GPU fence", command: true);
        CheckVk(_vk.ResetCommandBuffer(_cmdBuf, 0u), "reset GPU command buffer", command: true);
        _isSubmitted = false;
        _stagingOffsetBytes = 0UL;
        RecordElapsedGpuTime();
    }

    public void SubmitAndSync()
    {
        Submit();
        Sync();
    }

    internal void DiscardPendingCommands()
    {
        if (_disposed || _device.Handle == 0 || !_isRecording)
            return;

        if (!_deviceLost && !_timedOut)
        {
            VkResult result = _vk.ResetCommandBuffer(_cmdBuf, 0u);
            if (result != VkResult.Success)
            {
                var err = new InvalidOperationException($"Failed to discard pending GPU commands ({result}).");
                if (result == VkResult.ErrorDeviceLost)
                    _deviceLost = true;
                _commandFailure ??= ExceptionDispatchInfo.Capture(err);
            }
        }
        _isRecording = false;
        _inComputeList = false;
        _boundPipeline = null;
        _stagingOffsetBytes = 0UL;
    }

    private bool PrepareForResourceCleanup()
    {
        if (_commandFailure is null)
        {
            if (_inComputeList)
            {
                DiscardPendingCommands();
                return true;
            }
            if (_isRecording || _isSubmitted)
            {
                try
                {
                    SubmitAndSync();
                    return true;
                }
                catch (Exception ex)
                {
                    _commandFailure ??= ExceptionDispatchInfo.Capture(ex);
                    _isRecording = _isSubmitted = _inComputeList = false;
                    _boundPipeline = null;
                }
            }
            else
            {
                return true;
            }
        }

        if (_deviceLost)
            return true;

        if (_timedOut)
        {
            VkResult status = _fence.Handle == 0UL ? VkResult.NotReady : _vk.GetFenceStatus(_device, _fence);
            if (status == VkResult.ErrorDeviceLost)
            {
                _deviceLost = true;
                return true;
            }
            if (status != VkResult.Success)
            {
                if (!_loggedDeferredCleanupAfterTimeout)
                {
                    _loggedDeferredCleanupAfterTimeout = true;
                    Console.Error.WriteLine(
                        $"[VulkanComputeDevice] Deferring native resource destruction because the GPU fence is still busy ({status}) after timeout.");
                }
                return false;
            }
            if (!_deviceIdleAfterFailure)
            {
                _vk.DeviceWaitIdle(_device);
                _deviceIdleAfterFailure = true;
            }
            return true;
        }

        if (!_deviceIdleAfterFailure)
        {
            _vk.DeviceWaitIdle(_device);
            _deviceIdleAfterFailure = true;
        }
        return true;
    }

    /// <summary>
    /// Destroys a GPU buffer and releases its backing memory. If commands are recorded or in flight,
    /// non-compute transfers are synchronized (or an open compute list is discarded) before destruction.
    /// If the GPU previously timed out and its fence is still busy, native destruction is deferred to <see cref="Dispose"/>.
    /// </summary>
    public void FreeBuffer(GpuBuffer? buffer)
    {
        if (buffer is null || buffer.Freed || _disposed || _device.Handle == 0)
            return;
        if (!PrepareForResourceCleanup())
            return;

        buffer.Freed = true;
        _liveBuffers.Remove(buffer);
        if (buffer.Handle.Handle != 0UL)
            _vk.DestroyBuffer(_device, buffer.Handle, null);
        if (buffer.Memory.Handle != 0UL)
            ReleaseMemory(buffer.Memory);
        ReleasePages(buffer);
    }

    /// <summary>
    /// Releases a descriptor set back to its owning pool after synchronizing or discarding pending GPU commands.
    /// Deferred to <see cref="Dispose"/> if a hung GPU fence is still busy after timeout.
    /// </summary>
    public void FreeDescriptorSet(GpuDescriptorSet? descriptorSet)
    {
        if (descriptorSet is null || descriptorSet.Freed || _disposed || _device.Handle == 0)
            return;
        if (!PrepareForResourceCleanup())
            return;

        descriptorSet.Freed = true;
        _liveDescriptorSets.Remove(descriptorSet);
        if (descriptorSet.Handle.Handle != 0UL && descriptorSet.OwningPool.Handle != 0UL)
        {
            DescriptorSet handle = descriptorSet.Handle;
            _vk.FreeDescriptorSets(_device, descriptorSet.OwningPool, 1u, &handle);
            for (int i = 0; i < _descriptorPools.Count; i++)
            {
                if (_descriptorPools[i].Pool.Handle == descriptorSet.OwningPool.Handle)
                {
                    int remaining = --_descriptorPools[i].Count;
                    if (i > 0 && remaining <= 0)
                    {
                        _vk.DestroyDescriptorPool(_device, _descriptorPools[i].Pool, null);
                        _descriptorPools.RemoveAt(i);
                    }
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Destroys a compute pipeline and its layouts after synchronizing or discarding pending GPU commands.
    /// Deferred to <see cref="Dispose"/> if a hung GPU fence is still busy after timeout.
    /// </summary>
    public void FreePipeline(GpuComputePipeline? pipeline)
    {
        if (pipeline is null || pipeline.Freed || _disposed || _device.Handle == 0)
            return;
        if (!PrepareForResourceCleanup())
            return;

        pipeline.Freed = true;
        _livePipelines.Remove(pipeline);
        if (pipeline.Pipeline.Handle != 0UL)
            _vk.DestroyPipeline(_device, pipeline.Pipeline, null);
        if (pipeline.PipelineLayout.Handle != 0UL)
            _vk.DestroyPipelineLayout(_device, pipeline.PipelineLayout, null);
        if (pipeline.DescriptorSetLayout.Handle != 0UL)
            _vk.DestroyDescriptorSetLayout(_device, pipeline.DescriptorSetLayout, null);
    }

    private void EnsureRecording()
    {
        _commandFailure?.Throw();
        if (_isSubmitted)
            Sync();
        if (_isRecording)
            return;

        var beginInfo = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        CheckVk(_vk.BeginCommandBuffer(_cmdBuf, in beginInfo), "begin Vulkan command buffer", command: true);
        _isRecording = true;
        StartTimer();
    }

    private void EnsureRecordingActive(string operation)
    {
        if (!_isRecording)
            throw new InvalidOperationException($"{operation} requires an active recorded command buffer. Call ComputeListBegin() first.");
    }

    private void EmitPreTransferWriteBarrier()
    {
        EmitBarrier(
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.TransferBit,
            PipelineStageFlags.TransferBit,
            AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit,
            AccessFlags.TransferWriteBit);
    }

    private void EmitPostTransferWriteBarrier()
    {
        EmitBarrier(
            PipelineStageFlags.TransferBit,
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.TransferBit,
            AccessFlags.TransferWriteBit,
            AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.IndirectCommandReadBit | AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);
    }

    private void EmitBarrier(
        PipelineStageFlags srcStage,
        PipelineStageFlags dstStage,
        AccessFlags srcAccess,
        AccessFlags dstAccess)
    {
        var barrier = new MemoryBarrier
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
        };
        _vk.CmdPipelineBarrier(
            _cmdBuf,
            srcStage,
            dstStage,
            0u,
            1u, in barrier,
            0u, null,
            0u, null);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(VulkanComputeDevice));
        _commandFailure?.Throw();
    }

    private void CheckVk(VkResult result, string operation, bool command = false)
    {
        if (result == VkResult.Success)
            return;

        _commandFailure?.Throw();
        var error = new InvalidOperationException($"Vulkan failed to {operation} ({result}).");
        if (result == VkResult.ErrorDeviceLost)
            _deviceLost = true;
        if (command || result == VkResult.ErrorDeviceLost)
        {
            // Submission state is no longer trustworthy; latch the error so Dispose drains
            // the device once without further fence retries.
            _commandFailure = ExceptionDispatchInfo.Capture(error);
            _isRecording = _isSubmitted = _inComputeList = false;
            _boundPipeline = null;
        }
        throw error;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_device.Handle != 0)
        {
            if (!_deviceLost && _timedOut)
            {
                VkResult status = _fence.Handle == 0UL ? VkResult.NotReady : _vk.GetFenceStatus(_device, _fence);
                if (status == VkResult.ErrorDeviceLost)
                {
                    _deviceLost = true;
                }
                else if (status != VkResult.Success)
                {
                    Console.Error.WriteLine(
                        $"[VulkanComputeDevice] Skipping Vulkan teardown during Dispose because the GPU fence is still busy ({status}) after timeout.");
                    foreach (GpuDescriptorSet ds in _liveDescriptorSets)
                        ds.Freed = true;
                    _liveDescriptorSets.Clear();
                    foreach (GpuBuffer buf in _liveBuffers)
                    {
                        buf.Freed = true;
                        buf.Pages = null;
                    }
                    _liveBuffers.Clear();
                    foreach (GpuComputePipeline pipe in _livePipelines)
                        pipe.Freed = true;
                    _livePipelines.Clear();
                    _descriptorPools.Clear();
                    ReleaseTrackedMemoryWithoutFree();
                    _timer = default;
                    _stagingPtr = null;
                    _stagingBuffer = default;
                    _stagingMemory = default;
                    _fence = default;
                    _commandPool = default;
                    _device = default;
                    _instance = default;
                    _shaderCompiler.Dispose();
                    // Intentionally skip _vk.Dispose() on hung-device timeout exit: unloading
                    // the Vulkan loader/ICD while driver threads are still hung can crash the process.
                    return;
                }
            }

            if (!_deviceLost)
                _vk.DeviceWaitIdle(_device);

            if (_timer.Handle != 0UL)
            {
                _vk.DestroyQueryPool(_device, _timer, null);
                _timer = default;
            }

            // Destroying every descriptor pool below frees all allocated sets in one step.
            foreach (GpuDescriptorSet ds in _liveDescriptorSets)
                ds.Freed = true;
            _liveDescriptorSets.Clear();

            foreach (GpuBuffer buf in _liveBuffers)
            {
                buf.Freed = true;
                if (buf.Handle.Handle != 0UL)
                    _vk.DestroyBuffer(_device, buf.Handle, null);
                if (buf.Memory.Handle != 0UL)
                    ReleaseMemory(buf.Memory);
                ReleasePages(buf);
            }
            _liveBuffers.Clear();

            foreach (GpuComputePipeline pipe in _livePipelines)
            {
                pipe.Freed = true;
                if (pipe.Pipeline.Handle != 0UL)
                    _vk.DestroyPipeline(_device, pipe.Pipeline, null);
                if (pipe.PipelineLayout.Handle != 0UL)
                    _vk.DestroyPipelineLayout(_device, pipe.PipelineLayout, null);
                if (pipe.DescriptorSetLayout.Handle != 0UL)
                    _vk.DestroyDescriptorSetLayout(_device, pipe.DescriptorSetLayout, null);
            }
            _livePipelines.Clear();

            for (int i = 0; i < _descriptorPools.Count; i++)
            {
                if (_descriptorPools[i].Pool.Handle != 0UL)
                    _vk.DestroyDescriptorPool(_device, _descriptorPools[i].Pool, null);
            }
            _descriptorPools.Clear();

            if (_stagingPtr != null && _stagingMemory.Handle != 0UL)
            {
                _vk.UnmapMemory(_device, _stagingMemory);
                _stagingPtr = null;
            }
            if (_stagingBuffer.Handle != 0UL)
            {
                _vk.DestroyBuffer(_device, _stagingBuffer, null);
                _stagingBuffer = default;
            }
            if (_stagingMemory.Handle != 0UL)
            {
                ReleaseMemory(_stagingMemory);
                _stagingMemory = default;
            }

            if (_fence.Handle != 0UL)
            {
                _vk.DestroyFence(_device, _fence, null);
                _fence = default;
            }
            if (_commandPool.Handle != 0UL)
            {
                _vk.DestroyCommandPool(_device, _commandPool, null);
                _commandPool = default;
            }

            _vk.DestroyDevice(_device, null);
            _device = default;
        }

        if (_instance.Handle != 0)
        {
            _vk.DestroyInstance(_instance, null);
            _instance = default;
        }

        _shaderCompiler.Dispose();
        _vk.Dispose();
    }
}
