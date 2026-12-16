using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Silk.NET.Core;
using Silk.NET.Core.Contexts;
using Silk.NET.Core.Native;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;
using VkResult = Silk.NET.Vulkan.Result;

namespace MikeSurvival.GpuCompute;

/// <summary>
/// Standalone, zero-Godot-dependency Vulkan 1.1+ compute wrapper built on Silk.NET.Vulkan and Silk.NET.Shaderc.
/// Single-thread-owned: every method must be called from the owning worker thread.
/// Supports interleaved transfer/compute recording, indirect dispatch, push constants, chunked descriptor pools,
/// and bounded staging uploads/readbacks.
/// </summary>
internal sealed unsafe partial class VulkanComputeDevice : IDisposable
{
    internal uint MaxStorageBufferRange { get; private set; }
    internal void CheckComputeLimits(uint x, uint y, uint sharedBytes, uint storageBindings)
    {
        _vk.GetPhysicalDeviceProperties(_physicalDevice, out PhysicalDeviceProperties props);
        var limits = props.Limits;
        if (limits.MaxComputeWorkGroupSize[0] < x || limits.MaxComputeWorkGroupSize[1] < y ||
            limits.MaxComputeWorkGroupInvocations < x * y || limits.MaxComputeSharedMemorySize < sharedBytes ||
            limits.MaxPerStageDescriptorStorageBuffers < storageBindings || limits.MaxDescriptorSetStorageBuffers < storageBindings ||
            limits.MaxPerStageResources < storageBindings)
            throw new NotSupportedException($"{DeviceName} cannot run a {x} x {y} workgroup with {sharedBytes} shared bytes and {storageBindings} storage buffers.");
    }

    private const ulong StagingCapacityBytes = 32UL * 1024UL * 1024UL; // 32 MiB persistent host-visible staging buffer
    private const uint DescriptorPoolMaxSets = 256u;
    private const uint DescriptorPoolStorageBuffers = 2048u;

    internal sealed class GpuBuffer
    {
        public VkBuffer Handle;
        public DeviceMemory Memory;
        public ulong SizeBytes;
        public ulong AllocatedBytes;
        public SparseBacking? Pages;
        public ulong LocalBytes => Pages?.LocalBytes ?? (DeviceLocal ? AllocatedBytes : 0);
        public bool DeviceLocal;
        public bool Freed;
        public bool IsValid => !Freed && Handle.Handle != 0UL;
    }

    internal sealed class GpuComputePipeline
    {
        public Pipeline Pipeline;
        public PipelineLayout PipelineLayout;
        public DescriptorSetLayout DescriptorSetLayout;
        public int StorageBindingCount;
        public uint PushConstantBytes;
        public bool Freed;
        public bool IsValid => !Freed && Pipeline.Handle != 0UL;
    }

    internal sealed class GpuDescriptorSet
    {
        public DescriptorSet Handle;
        public DescriptorPool OwningPool;
        public bool Freed;
        public bool IsValid => !Freed && Handle.Handle != 0UL;
    }

    private readonly Vk _vk;
    private Shaderc? _shaderc;
    private Instance _instance;
    private PhysicalDevice _physicalDevice;
    private Device _device;
    private Queue _computeQueue;
    private uint _computeQueueFamily;
    private CommandPool _commandPool;
    private CommandBuffer _cmdBuf;
    private Fence _fence;
    private PhysicalDeviceMemoryProperties _memProps;

    private readonly List<DescriptorPool> _descriptorPools = new();
    private readonly HashSet<GpuBuffer> _liveBuffers = new();
    private readonly HashSet<GpuComputePipeline> _livePipelines = new();
    private readonly HashSet<GpuDescriptorSet> _liveDescriptorSets = new();

    private VkBuffer _stagingBuffer;
    private DeviceMemory _stagingMemory;
    private byte* _stagingPtr;
    private ulong _stagingOffset;

    private bool _isRecording;
    private bool _isSubmitted;
    private ExceptionDispatchInfo? _commandFailure;
    private GpuComputePipeline? _boundPipeline;
    private bool _disposed;

    public string DeviceName { get; }
    public string VendorName { get; }
    public string BackendName => $"Vulkan ({VendorName} / {DeviceName})";
    public long TotalAllocatedVramBytes { get; private set; }

    public VulkanComputeDevice(WatershedGpuBudget? budget=null)
    {
        _budget=budget;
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

    private void CreateInstance()
    {
        byte* appName = (byte*)Marshal.StringToHGlobalAnsi("MikeSurvival.GpuCompute");
        byte* engName = (byte*)Marshal.StringToHGlobalAnsi("MikeSurvival");
        try
        {
            var appInfo = new ApplicationInfo
            {
                SType = StructureType.ApplicationInfo,
                PApplicationName = appName,
                ApplicationVersion = new Version32(1, 0, 0),
                PEngineName = engName,
                EngineVersion = new Version32(1, 0, 0),
                ApiVersion = Vk.Version11,
            };

            var createInfo = new InstanceCreateInfo
            {
                SType = StructureType.InstanceCreateInfo,
                PApplicationInfo = &appInfo,
            };

            CheckVk(_vk.CreateInstance(in createInfo, null, out _instance), "vkCreateInstance");
        }
        finally
        {
            Marshal.FreeHGlobal((IntPtr)appName);
            Marshal.FreeHGlobal((IntPtr)engName);
        }
    }

    private void SelectPhysicalDevice(out string vendorName, out string deviceName)
    {
        uint count = 0;
        CheckVk(_vk.EnumeratePhysicalDevices(_instance, ref count, null), "vkEnumeratePhysicalDevices(count)");
        if (count == 0)
            throw new InvalidOperationException("No Vulkan physical devices found.");

        var devices = new PhysicalDevice[count];
        fixed (PhysicalDevice* pDevices = devices)
            CheckVk(_vk.EnumeratePhysicalDevices(_instance, ref count, pDevices), "vkEnumeratePhysicalDevices");

        PhysicalDevice bestDevice = default;
        uint bestQueueFamily = uint.MaxValue;
        int bestScore = int.MinValue;
        PhysicalDeviceProperties bestProps = default;

        for (int i = 0; i < devices.Length; i++)
        {
            PhysicalDevice dev = devices[i];
            _vk.GetPhysicalDeviceProperties(dev, out PhysicalDeviceProperties props);

            uint qCount = 0;
            _vk.GetPhysicalDeviceQueueFamilyProperties(dev, ref qCount, null);
            if (qCount == 0) continue;

            var qProps = new QueueFamilyProperties[qCount];
            fixed (QueueFamilyProperties* pQ = qProps)
                _vk.GetPhysicalDeviceQueueFamilyProperties(dev, ref qCount, pQ);

            uint chosenFamily = uint.MaxValue;
            for (uint q = 0; q < qCount; q++)
            {
                if ((qProps[q].QueueFlags & QueueFlags.ComputeBit) != 0)
                {
                    chosenFamily = q;
                    // Prefer dedicated compute queue if present, otherwise first compute-capable queue.
                    if ((qProps[q].QueueFlags & QueueFlags.GraphicsBit) == 0)
                        break;
                }
            }
            if (chosenFamily == uint.MaxValue) continue;

            int score = props.DeviceType switch
            {
                PhysicalDeviceType.DiscreteGpu => 1000,
                PhysicalDeviceType.IntegratedGpu => 500,
                PhysicalDeviceType.VirtualGpu => 200,
                PhysicalDeviceType.Cpu => 100,
                _ => 50,
            };
            if (props.ApiVersion >= Vk.Version11)
                score += 25;

            if (score > bestScore)
            {
                bestScore = score;
                bestDevice = dev;
                bestQueueFamily = chosenFamily;
                _timestampBits = qProps[chosenFamily].TimestampValidBits;
                _timestampPeriod = props.Limits.TimestampPeriod;
                bestProps = props;
            }
        }

        if (bestDevice.Handle == 0 || bestQueueFamily == uint.MaxValue)
            throw new InvalidOperationException("No Vulkan physical device with a compute-capable queue family found.");

        _physicalDevice = bestDevice;
        MaxStorageBufferRange = bestProps.Limits.MaxStorageBufferRange;
        _computeQueueFamily = bestQueueFamily;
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
            QueueCount = 1,
            PQueuePriorities = &priority,
        };

        var features = new PhysicalDeviceFeatures();
        ProbeResidency(ref features);
        SampleMemoryHeap();
        byte* budgetExt = _budgetAvailable ? (byte*)Marshal.StringToHGlobalAnsi("VK_EXT_memory_budget") : null;
        try
        {
            byte** enabledExts = &budgetExt;
            var deviceInfo = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo,
                QueueCreateInfoCount = 1,
                PQueueCreateInfos = &queueInfo,
                EnabledExtensionCount = _budgetAvailable ? 1u : 0u,
                PpEnabledExtensionNames = _budgetAvailable ? enabledExts : null,
                PEnabledFeatures = &features,
            };

            CheckVk(_vk.CreateDevice(_physicalDevice, in deviceInfo, null, out _device), "vkCreateDevice");
        }
        finally
        {
            if (budgetExt != null)
                Marshal.FreeHGlobal((IntPtr)budgetExt);
        }
        ProbeSparseHostFallback();
        _vk.GetDeviceQueue(_device, _computeQueueFamily, 0, out _computeQueue);
    }

    private void CreateCommandAndSyncObjects()
    {
        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _computeQueueFamily,
        };
        CheckVk(_vk.CreateCommandPool(_device, in poolInfo, null, out _commandPool), "vkCreateCommandPool");

        var allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _commandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1,
        };
        CheckVk(_vk.AllocateCommandBuffers(_device, in allocInfo, out _cmdBuf), "vkAllocateCommandBuffers");

        var fenceInfo = new FenceCreateInfo
        {
            SType = StructureType.FenceCreateInfo,
        };
        CheckVk(_vk.CreateFence(_device, in fenceInfo, null, out _fence), "vkCreateFence");
    }

    private void CreateStagingBuffer()
    {
        var bufInfo = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = StagingCapacityBytes,
            Usage = BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
        };
        CheckVk(_vk.CreateBuffer(_device, in bufInfo, null, out _stagingBuffer), "vkCreateBuffer(staging)");
        _vk.GetBufferMemoryRequirements(_device, _stagingBuffer, out MemoryRequirements memReqs);

        // This buffer is bidirectional. A write-combined mapping stalls
        // whole-watershed reads even when every Vulkan transfer is fast.
        const MemoryPropertyFlags host = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        uint memType = FindMemoryType(memReqs.MemoryTypeBits,host | MemoryPropertyFlags.HostCachedBit,host);

        var allocInfo = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = memType,
        };
        _stagingMemory = AllocateMemory(in allocInfo, "vkAllocateMemory(staging)");
        CheckVk(_vk.BindBufferMemory(_device, _stagingBuffer, _stagingMemory, 0), "vkBindBufferMemory(staging)");

        void* mapped = null;
        CheckVk(_vk.MapMemory(_device, _stagingMemory, 0, StagingCapacityBytes, 0, &mapped), "vkMapMemory(staging)");
        _stagingPtr = (byte*)mapped;
        _stagingOffset = 0;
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
            PoolSizeCount = 1,
            PPoolSizes = &poolSize,
        };
        CheckVk(_vk.CreateDescriptorPool(_device, in poolInfo, null, out DescriptorPool pool), "vkCreateDescriptorPool");
        _descriptorPools.Add(pool);
        return pool;
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags requiredProps, MemoryPropertyFlags fallbackProps = 0)
    {
        for (uint i = 0; i < _memProps.MemoryTypeCount; i++)
        {
            if ((typeFilter & (1u << (int)i)) != 0
                && (_memProps.MemoryTypes[(int)i].PropertyFlags & requiredProps) == requiredProps)
            {
                return i;
            }
        }
        if (fallbackProps != 0)
        {
            for (uint i = 0; i < _memProps.MemoryTypeCount; i++)
            {
                if ((typeFilter & (1u << (int)i)) != 0
                    && (_memProps.MemoryTypes[(int)i].PropertyFlags & fallbackProps) == fallbackProps)
                {
                    return i;
                }
            }
        }
        for (uint i = 0; i < _memProps.MemoryTypeCount; i++)
        {
            if ((typeFilter & (1u << (int)i)) != 0)
                return i;
        }
        throw new InvalidOperationException($"No compatible Vulkan memory type found for filter=0x{typeFilter:X}, props={requiredProps}.");
    }

    private static readonly ConcurrentDictionary<string, byte[]> s_spirvCache = new(StringComparer.Ordinal);

    internal readonly record struct ComputeShaderSpec(
        string Source,
        int StorageBindingCount,
        uint PushConstantBytes,
        string DebugName);

    private static string NormalizeGlslSource(string glslSource)
    {
        if (string.IsNullOrEmpty(glslSource))
            throw new ArgumentException("GLSL source cannot be empty.", nameof(glslSource));

        // Defensively strip UTF-8 BOM and Godot's leading #[compute] directive if present.
        string src = glslSource;
        if (src.Length > 0 && src[0] == '\uFEFF')
            src = src[1..];
        string trimmedStart = src.TrimStart();
        if (trimmedStart.StartsWith("#[compute]", StringComparison.Ordinal))
        {
            int nl = trimmedStart.IndexOf('\n');
            src = nl >= 0 ? trimmedStart[(nl + 1)..] : string.Empty;
        }
        return src;
    }

    public GpuComputePipeline CompileComputeShader(
        string glslSource,
        int storageBindingCount,
        uint pushConstantBytes = 0u,
        string debugName = "compute.glsl")
    {
        ThrowIfDisposed();
        string src = NormalizeGlslSource(glslSource);
        string cacheKey = debugName + "\0" + src;
        if (!s_spirvCache.TryGetValue(cacheKey, out byte[]? spirv))
        {
            _shaderc ??= CreateShadercApi();
            spirv = CompileGlslToSpirv(_shaderc, src, debugName);
            s_spirvCache.TryAdd(cacheKey, spirv);
        }
        return CreateComputePipelineFromSpirv(spirv, storageBindingCount, pushConstantBytes, debugName);
    }

    public GpuComputePipeline[] CompileComputeShadersParallel(ReadOnlySpan<ComputeShaderSpec> specs)
    {
        ThrowIfDisposed();
        int count = specs.Length;
        var normalized = new string[count];
        var keys = new string[count];
        var names = new string[count];
        var spirvs = new byte[count][];
        bool anyMiss = false;

        for (int i = 0; i < count; i++)
        {
            normalized[i] = NormalizeGlslSource(specs[i].Source);
            names[i] = specs[i].DebugName;
            keys[i] = names[i] + "\0" + normalized[i];
            if (s_spirvCache.TryGetValue(keys[i], out byte[]? cached))
                spirvs[i] = cached;
            else
                anyMiss = true;
        }

        if (anyMiss)
        {
            _shaderc ??= CreateShadercApi();
            Shaderc shaderc = _shaderc;
            Parallel.For(0, count, i =>
            {
                if (spirvs[i] != null) return;
                byte[] compiled = CompileGlslToSpirv(shaderc, normalized[i], names[i]);
                s_spirvCache.TryAdd(keys[i], compiled);
                spirvs[i] = compiled;
            });
        }

        var result = new GpuComputePipeline[count];
        try
        {
            for (int i = 0; i < count; i++)
            {
                result[i] = CreateComputePipelineFromSpirv(
                    spirvs[i], specs[i].StorageBindingCount, specs[i].PushConstantBytes, names[i]);
            }
            return result;
        }
        catch
        {
            for (int i = 0; i < count; i++)
                if (result[i] != null) FreePipeline(result[i]);
            throw;
        }
    }

    private GpuComputePipeline CreateComputePipelineFromSpirv(
        byte[] spirv,
        int storageBindingCount,
        uint pushConstantBytes,
        string debugName)
    {
        ShaderModule shaderModule = default;
        DescriptorSetLayout dsLayout = default;
        PipelineLayout pipeLayout = default;
        Pipeline pipeline = default;

        try
        {
            fixed (byte* pSpv = spirv)
            {
                var modInfo = new ShaderModuleCreateInfo
                {
                    SType = StructureType.ShaderModuleCreateInfo,
                    CodeSize = (nuint)spirv.Length,
                    PCode = (uint*)pSpv,
                };
                CheckVk(_vk.CreateShaderModule(_device, in modInfo, null, out shaderModule), $"vkCreateShaderModule({debugName})");
            }

            var bindings = new DescriptorSetLayoutBinding[storageBindingCount];
            for (int i = 0; i < storageBindingCount; i++)
            {
                bindings[i] = new DescriptorSetLayoutBinding
                {
                    Binding = (uint)i,
                    DescriptorType = DescriptorType.StorageBuffer,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit,
                };
            }

            fixed (DescriptorSetLayoutBinding* pBindings = bindings)
            {
                var dslInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = (uint)storageBindingCount,
                    PBindings = pBindings,
                };
                CheckVk(_vk.CreateDescriptorSetLayout(_device, in dslInfo, null, out dsLayout), $"vkCreateDescriptorSetLayout({debugName})");
            }

            var pcRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = pushConstantBytes,
            };

            var plInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &dsLayout,
                PushConstantRangeCount = pushConstantBytes > 0u ? 1u : 0u,
                PPushConstantRanges = pushConstantBytes > 0u ? &pcRange : null,
            };
            CheckVk(_vk.CreatePipelineLayout(_device, in plInfo, null, out pipeLayout), $"vkCreatePipelineLayout({debugName})");

            byte* entryName = (byte*)Marshal.StringToHGlobalAnsi("main");
            try
            {
                var stageInfo = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = shaderModule,
                    PName = entryName,
                };
                var cpInfo = new ComputePipelineCreateInfo
                {
                    SType = StructureType.ComputePipelineCreateInfo,
                    Stage = stageInfo,
                    Layout = pipeLayout,
                };
                CheckVk(_vk.CreateComputePipelines(_device, default, 1, in cpInfo, null, out pipeline), $"vkCreateComputePipelines({debugName})");
            }
            finally
            {
                Marshal.FreeHGlobal((IntPtr)entryName);
            }

            // ShaderModule is no longer needed once the compute pipeline is created.
            _vk.DestroyShaderModule(_device, shaderModule, null);
            shaderModule = default;

            var result = new GpuComputePipeline
            {
                Pipeline = pipeline,
                PipelineLayout = pipeLayout,
                DescriptorSetLayout = dsLayout,
                StorageBindingCount = storageBindingCount,
                PushConstantBytes = pushConstantBytes,
            };
            _livePipelines.Add(result);
            return result;
        }
        catch
        {
            if (pipeline.Handle != 0UL) _vk.DestroyPipeline(_device, pipeline, null);
            if (pipeLayout.Handle != 0UL) _vk.DestroyPipelineLayout(_device, pipeLayout, null);
            if (dsLayout.Handle != 0UL) _vk.DestroyDescriptorSetLayout(_device, dsLayout, null);
            if (shaderModule.Handle != 0UL) _vk.DestroyShaderModule(_device, shaderModule, null);
            throw;
        }
    }

    private static byte[] CompileGlslToSpirv(Shaderc shaderc, string glslSource, string debugName)
    {
        Compiler* compiler = shaderc.CompilerInitialize();
        if (compiler == null)
            throw new InvalidOperationException("shaderc_compiler_initialize returned null.");

        CompileOptions* options = shaderc.CompileOptionsInitialize();
        if (options == null)
        {
            shaderc.CompilerRelease(compiler);
            throw new InvalidOperationException("shaderc_compile_options_initialize returned null.");
        }

        CompilationResult* compResult = null;
        try
        {
            shaderc.CompileOptionsSetOptimizationLevel(options, OptimizationLevel.Performance);
            shaderc.CompileOptionsSetTargetEnv(options, TargetEnv.Vulkan, (uint)EnvVersion.Vulkan11);

            byte[] srcBytes = Encoding.UTF8.GetBytes(glslSource);
            byte[] fileBytes = Encoding.UTF8.GetBytes(debugName + "\0");
            byte[] entryBytes = Encoding.UTF8.GetBytes("main\0");

            fixed (byte* pSrc = srcBytes)
            fixed (byte* pFile = fileBytes)
            fixed (byte* pEntry = entryBytes)
            {
                compResult = shaderc.CompileIntoSpv(
                    compiler,
                    pSrc,
                    (nuint)srcBytes.Length,
                    ShaderKind.ComputeShader,
                    pFile,
                    pEntry,
                    options);
            }

            if (compResult == null)
                throw new InvalidOperationException($"shaderc_compile_into_spv returned null ({debugName}).");

            CompilationStatus status = shaderc.ResultGetCompilationStatus(compResult);
            if (status != CompilationStatus.Success)
            {
                string errMsg = shaderc.ResultGetErrorMessageS(compResult) ?? status.ToString();
                throw new InvalidOperationException($"Compute shader compile error ({debugName}, {status}):\n{errMsg}");
            }

            nuint len = shaderc.ResultGetLength(compResult);
            byte* bytesPtr = shaderc.ResultGetBytes(compResult);
            if (len == 0 || bytesPtr == null)
                throw new InvalidOperationException($"Compute shader produced empty SPIR-V ({debugName}).");

            var spirv = new byte[(int)len];
            Marshal.Copy((IntPtr)bytesPtr, spirv, 0, (int)len);
            return spirv;
        }
        finally
        {
            if (compResult != null) shaderc.ResultRelease(compResult);
            shaderc.CompileOptionsRelease(options);
            shaderc.CompilerRelease(compiler);
        }
    }

    public GpuBuffer CreateStorageBuffer(ulong sizeBytes, ReadOnlySpan<byte> initialData = default, bool indirect = false, bool preferHost = false)
    {
        ThrowIfDisposed();
        ulong reqSize = Math.Max(sizeBytes, (ulong)initialData.Length);
        ulong actualSize = Math.Max(16UL, (reqSize + 3UL) & ~3UL);

        BufferUsageFlags usage = BufferUsageFlags.StorageBufferBit
            | BufferUsageFlags.TransferSrcBit
            | BufferUsageFlags.TransferDstBit
            | (indirect ? BufferUsageFlags.IndirectBufferBit : 0);

        var bufInfo = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = actualSize,
            Usage = usage,
            SharingMode = SharingMode.Exclusive,
        };

        VkBuffer handle = default;
        DeviceMemory mem = default;
        GpuBuffer buf;
        try
        {
            CheckStorage(_vk.CreateBuffer(_device, in bufInfo, null, out var created), "vkCreateBuffer", checked((long)actualSize));
            handle = created;
            _vk.GetBufferMemoryRequirements(_device, handle, out MemoryRequirements memReqs);

            uint memType = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit);
            if (preferHost)
            {
                const MemoryPropertyFlags host = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
                for (int i=0;i<_memProps.MemoryTypeCount;i++)
                {
                    var props = _memProps.MemoryTypes[i].PropertyFlags;
                    if ((memReqs.MemoryTypeBits & (1u<<i))!=0 &&
                        (props & (host|MemoryPropertyFlags.DeviceLocalBit))==host)
                    {
                        memType=(uint)i;
                        break;
                    }
                }
            }
            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = memType,
            };
            mem = AllocateMemory(in allocInfo, "vkAllocateMemory");
            CheckStorage(_vk.BindBufferMemory(_device, handle, mem, 0), "vkBindBufferMemory", (long)memReqs.Size);

            buf = new GpuBuffer
            {
                Handle = handle,
                Memory = mem,
                SizeBytes = actualSize,
                AllocatedBytes = memReqs.Size,
                DeviceLocal = (_memProps.MemoryTypes[(int)memType].PropertyFlags & MemoryPropertyFlags.DeviceLocalBit)!=0,
            };
            _liveBuffers.Add(buf);
        }
        catch
        {
            if (handle.Handle != 0UL) _vk.DestroyBuffer(_device, handle, null);
            if (mem.Handle != 0UL) ReleaseMemory(mem);
            throw;
        }

        // Registration transferred ownership to the device. An upload
        // failure must not also destroy the registered native handles here.
        if (!initialData.IsEmpty)
            BufferUpdate(buf, 0UL, initialData);
        return buf;
    }

    public GpuDescriptorSet CreateDescriptorSet(GpuComputePipeline pipeline, params GpuBuffer[] buffers)
    {
        ThrowIfDisposed();
        if (pipeline is null || !pipeline.IsValid)
            throw new ArgumentException("Pipeline is invalid.", nameof(pipeline));
        if (buffers.Length != pipeline.StorageBindingCount)
            throw new ArgumentException($"Expected {pipeline.StorageBindingCount} storage buffers, got {buffers.Length}.", nameof(buffers));

        DescriptorSetLayout dsl = pipeline.DescriptorSetLayout;
        DescriptorPool usedPool = _descriptorPools[^1];
        DescriptorSet ds = default;

        var allocInfo = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = usedPool,
            DescriptorSetCount = 1,
            PSetLayouts = &dsl,
        };

        VkResult res = _vk.AllocateDescriptorSets(_device, in allocInfo, out ds);
        if (res == VkResult.ErrorOutOfPoolMemory || res == VkResult.ErrorFragmentedPool)
        {
            usedPool = AllocateNewDescriptorPool();
            allocInfo.DescriptorPool = usedPool;
            CheckVk(_vk.AllocateDescriptorSets(_device, in allocInfo, out ds), "vkAllocateDescriptorSets(retry)");
        }
        else
        {
            CheckVk(res, "vkAllocateDescriptorSets");
        }

        var bufInfos = new DescriptorBufferInfo[buffers.Length];
        var writes = new WriteDescriptorSet[buffers.Length];
        fixed (DescriptorBufferInfo* pBufInfos = bufInfos)
        fixed (WriteDescriptorSet* pWrites = writes)
        {
            for (int i = 0; i < buffers.Length; i++)
            {
                GpuBuffer b = buffers[i];
                if (b is null || !b.IsValid)
                    throw new ArgumentException($"Storage buffer at binding {i} is invalid.");
                pBufInfos[i] = new DescriptorBufferInfo
                {
                    Buffer = b.Handle,
                    Offset = 0,
                    Range = Vk.WholeSize,
                };
                pWrites[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = ds,
                    DstBinding = (uint)i,
                    DstArrayElement = 0,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &pBufInfos[i],
                };
            }
            _vk.UpdateDescriptorSets(_device, (uint)writes.Length, pWrites, 0, null);
        }

        var set = new GpuDescriptorSet
        {
            Handle = ds,
            OwningPool = usedPool,
        };
        _liveDescriptorSets.Add(set);
        return set;
    }

    public void BufferUpdate(GpuBuffer buffer, ulong offset, ReadOnlySpan<byte> data)
    {
        ThrowIfDisposed();
        if (buffer is null || !buffer.IsValid)
            throw new ArgumentException("Buffer is invalid.", nameof(buffer));
        if (data.IsEmpty)
            return;
        if (offset + (ulong)data.Length > buffer.SizeBytes)
            throw new ArgumentOutOfRangeException(nameof(data), $"BufferUpdate range [{offset}..{offset + (ulong)data.Length}) exceeds buffer size {buffer.SizeBytes}.");

        // Fast inline path: vkCmdUpdateBuffer for <= 64 KiB, 4-byte aligned updates.
        if (data.Length <= 65536 && (offset & 3UL) == 0UL && (data.Length & 3) == 0)
        {
            EnsureRecording();
            EmitPreTransferWriteBarrier();
            fixed (byte* pData = data)
            {
                _vk.CmdUpdateBuffer(_cmdBuf, buffer.Handle, offset, (ulong)data.Length, pData);
            }
            EmitPostTransferWriteBarrier();
            return;
        }

        // Staging buffer path: bump-allocate when it fits, or flush & chunk when larger than remaining staging space.
        ulong alignedOff = (_stagingOffset + 15UL) & ~15UL;
        if ((ulong)data.Length <= StagingCapacityBytes - alignedOff)
        {
            EnsureRecording();
            EmitPreTransferWriteBarrier();
            data.CopyTo(new Span<byte>(_stagingPtr + alignedOff, data.Length));
            var region = new BufferCopy
            {
                SrcOffset = alignedOff,
                DstOffset = offset,
                Size = (ulong)data.Length,
            };
            _vk.CmdCopyBuffer(_cmdBuf, _stagingBuffer, buffer.Handle, 1, in region);
            _stagingOffset = alignedOff + (ulong)data.Length;
            EmitPostTransferWriteBarrier();
            return;
        }

        // Flush existing recorded work so staging buffer can be reused from offset 0.
        if (_isRecording || _isSubmitted)
            SubmitAndSync();

        int pos = 0;
        while (pos < data.Length)
        {
            int chunk = (int)Math.Min((ulong)(data.Length - pos), StagingCapacityBytes);
            EnsureRecording();
            EmitPreTransferWriteBarrier();
            data.Slice(pos, chunk).CopyTo(new Span<byte>(_stagingPtr, chunk));
            var region = new BufferCopy
            {
                SrcOffset = 0,
                DstOffset = offset + (ulong)pos,
                Size = (ulong)chunk,
            };
            _vk.CmdCopyBuffer(_cmdBuf, _stagingBuffer, buffer.Handle, 1, in region);
            EmitPostTransferWriteBarrier();
            pos += chunk;

            if (pos < data.Length)
            {
                SubmitAndSync();
            }
            else
            {
                _stagingOffset = (ulong)chunk;
            }
        }
    }

    public void BufferClear(GpuBuffer buffer, ulong offset, ulong size)
    {
        ThrowIfDisposed();
        if (buffer is null || !buffer.IsValid)
            throw new ArgumentException("Buffer is invalid.", nameof(buffer));
        if (size == 0UL)
            return;
        if ((offset & 3UL) != 0UL || (size & 3UL) != 0UL)
            throw new ArgumentException("BufferClear offset and size must be 4-byte aligned.");
        if (offset + size > buffer.SizeBytes)
            throw new ArgumentOutOfRangeException(nameof(size), $"BufferClear range [{offset}..{offset + size}) exceeds buffer size {buffer.SizeBytes}.");

        EnsureRecording();
        EmitPreTransferWriteBarrier();
        _vk.CmdFillBuffer(_cmdBuf, buffer.Handle, offset, size, 0u);
        EmitPostTransferWriteBarrier();
    }

    public void BufferCopy(GpuBuffer src, GpuBuffer dst, ulong srcOffset, ulong dstOffset, ulong size)
    {
        ThrowIfDisposed();
        if (src is null || !src.IsValid)
            throw new ArgumentException("Source buffer is invalid.", nameof(src));
        if (dst is null || !dst.IsValid)
            throw new ArgumentException("Destination buffer is invalid.", nameof(dst));
        if (size == 0UL)
            return;
        if (srcOffset + size > src.SizeBytes || dstOffset + size > dst.SizeBytes)
            throw new ArgumentOutOfRangeException(nameof(size), "BufferCopy range exceeds buffer size.");

        EnsureRecording();
        EmitBarrier(
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit,
            PipelineStageFlags.TransferBit,
            AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit | AccessFlags.TransferWriteBit,
            AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);

        var region = new BufferCopy
        {
            SrcOffset = srcOffset,
            DstOffset = dstOffset,
            Size = size,
        };
        _vk.CmdCopyBuffer(_cmdBuf, src.Handle, dst.Handle, 1, in region);
        EmitPostTransferWriteBarrier();
    }

    public byte[] BufferGetData(GpuBuffer buffer, ulong offset = 0UL, ulong size = 0UL)
    {
        ThrowIfDisposed();
        if (buffer is null || !buffer.IsValid)
            throw new ArgumentException("Buffer is invalid.", nameof(buffer));

        if (offset > buffer.SizeBytes) throw new ArgumentOutOfRangeException(nameof(offset));
        ulong readSize = size == 0UL ? (buffer.SizeBytes - offset) : size;
        if (readSize == 0UL)
            return Array.Empty<byte>();
        if (readSize > buffer.SizeBytes - offset)
            throw new ArgumentOutOfRangeException(nameof(size), $"BufferGetData range [{offset}..{offset + readSize}) exceeds buffer size {buffer.SizeBytes}.");
        if (readSize > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(size), "BufferGetData size exceeds 2 GiB.");

        var result = new byte[(int)readSize];
        BufferGetData(buffer, offset, result.AsSpan());
        return result;
    }

    /// <summary>Read into reusable host storage without allocating another full field per interval.</summary>
    public void BufferGetData(GpuBuffer buffer, ulong offset, Span<byte> destination)
    {
        ThrowIfDisposed();
        if (buffer is null || !buffer.IsValid)
            throw new ArgumentException("Buffer is invalid.", nameof(buffer));
        ulong readSize = (ulong)destination.Length;
        if (offset > buffer.SizeBytes || readSize > buffer.SizeBytes-offset)
            throw new ArgumentOutOfRangeException(nameof(destination));
        if (destination.IsEmpty) return;

        // Ensure all previously recorded or submitted work finishes before reusing staging memory.
        if (_isRecording || _isSubmitted)
            SubmitAndSync();

        ulong copied = 0UL;
        while (copied < readSize)
        {
            ulong chunk = Math.Min(readSize - copied, StagingCapacityBytes);
            EnsureRecording();
            EmitBarrier(
                PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit,
                PipelineStageFlags.TransferBit,
                AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit,
                AccessFlags.TransferReadBit);

            var region = new BufferCopy
            {
                SrcOffset = offset + copied,
                DstOffset = 0UL,
                Size = chunk,
            };
            _vk.CmdCopyBuffer(_cmdBuf, buffer.Handle, _stagingBuffer, 1, in region);

            EmitBarrier(
                PipelineStageFlags.TransferBit,
                PipelineStageFlags.HostBit,
                AccessFlags.TransferWriteBit,
                AccessFlags.HostReadBit);

            SubmitAndSync();
            new ReadOnlySpan<byte>(_stagingPtr, (int)chunk).CopyTo(destination.Slice((int)copied, (int)chunk));
            copied += chunk;
        }
    }

    internal void EndListAndRead(GpuBuffer src, ulong offset, Span<byte> dst)
    {
        ThrowIfDisposed();
        if (src is null || !src.IsValid)
            throw new ArgumentException("Buffer is invalid.", nameof(src));
        ulong readSize = (ulong)dst.Length;
        if (offset > src.SizeBytes || readSize > src.SizeBytes - offset)
            throw new ArgumentOutOfRangeException(nameof(dst));
        if (dst.IsEmpty)
        {
            if (_isRecording) ComputeListEnd();
            return;
        }

        if (_isRecording && readSize <= StagingCapacityBytes)
        {
            ulong alignedOff = (_stagingOffset + 15UL) & ~15UL;
            ulong stagingOff = alignedOff + readSize <= StagingCapacityBytes ? alignedOff : 0UL;
            EmitBarrier(
                PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit,
                PipelineStageFlags.TransferBit,
                AccessFlags.ShaderWriteBit | AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit,
                AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);

            var region = new BufferCopy
            {
                SrcOffset = offset,
                DstOffset = stagingOff,
                Size = readSize,
            };
            _vk.CmdCopyBuffer(_cmdBuf, src.Handle, _stagingBuffer, 1, in region);

            EmitBarrier(
                PipelineStageFlags.TransferBit,
                PipelineStageFlags.HostBit,
                AccessFlags.TransferWriteBit,
                AccessFlags.HostReadBit);

            _boundPipeline = null;
            SubmitAndSync();
            new ReadOnlySpan<byte>(_stagingPtr + stagingOff, dst.Length).CopyTo(dst);
            return;
        }

        if (_isRecording)
            ComputeListEnd();
        BufferGetData(src, offset, dst);
    }

    internal void EndListAndReadPair(
        GpuBuffer srcA, ulong offsetA, Span<byte> dstA,
        GpuBuffer srcB, ulong offsetB, Span<byte> dstB)
    {
        ThrowIfDisposed();
        if (srcA is null || !srcA.IsValid)
            throw new ArgumentException("Buffer A is invalid.", nameof(srcA));
        if (srcB is null || !srcB.IsValid)
            throw new ArgumentException("Buffer B is invalid.", nameof(srcB));
        ulong sizeA = (ulong)dstA.Length;
        ulong sizeB = (ulong)dstB.Length;
        if (offsetA > srcA.SizeBytes || sizeA > srcA.SizeBytes - offsetA)
            throw new ArgumentOutOfRangeException(nameof(dstA));
        if (offsetB > srcB.SizeBytes || sizeB > srcB.SizeBytes - offsetB)
            throw new ArgumentOutOfRangeException(nameof(dstB));

        ulong alignedSizeA = (sizeA + 15UL) & ~15UL;
        ulong totalNeeded = alignedSizeA + sizeB;
        if (_isRecording && totalNeeded > 0UL && totalNeeded <= StagingCapacityBytes)
        {
            ulong alignedOff = (_stagingOffset + 15UL) & ~15UL;
            ulong stagingOffA = alignedOff + totalNeeded <= StagingCapacityBytes ? alignedOff : 0UL;
            ulong stagingOffB = stagingOffA + alignedSizeA;
            EmitBarrier(
                PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit,
                PipelineStageFlags.TransferBit,
                AccessFlags.ShaderWriteBit | AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit,
                AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);

            if (sizeA > 0UL)
            {
                var regionA = new BufferCopy { SrcOffset = offsetA, DstOffset = stagingOffA, Size = sizeA };
                _vk.CmdCopyBuffer(_cmdBuf, srcA.Handle, _stagingBuffer, 1, in regionA);
            }
            if (sizeB > 0UL)
            {
                var regionB = new BufferCopy { SrcOffset = offsetB, DstOffset = stagingOffB, Size = sizeB };
                _vk.CmdCopyBuffer(_cmdBuf, srcB.Handle, _stagingBuffer, 1, in regionB);
            }

            EmitBarrier(
                PipelineStageFlags.TransferBit,
                PipelineStageFlags.HostBit,
                AccessFlags.TransferWriteBit,
                AccessFlags.HostReadBit);

            _boundPipeline = null;
            SubmitAndSync();
            if (sizeA > 0UL)
                new ReadOnlySpan<byte>(_stagingPtr + stagingOffA, dstA.Length).CopyTo(dstA);
            if (sizeB > 0UL)
                new ReadOnlySpan<byte>(_stagingPtr + stagingOffB, dstB.Length).CopyTo(dstB);
            return;
        }

        if (_isRecording)
            ComputeListEnd();
        if (sizeA > 0UL) BufferGetData(srcA, offsetA, dstA);
        if (sizeB > 0UL) BufferGetData(srcB, offsetB, dstB);
    }

    public void ComputeListBegin()
    {
        ThrowIfDisposed();
        EnsureRecording();
        _boundPipeline = null;
    }

    public void BindPipeline(GpuComputePipeline pipeline)
    {
        if (pipeline is null || !pipeline.IsValid)
            throw new ArgumentException("Pipeline is invalid.", nameof(pipeline));
        _vk.CmdBindPipeline(_cmdBuf, PipelineBindPoint.Compute, pipeline.Pipeline);
        _boundPipeline = pipeline;
    }

    public void BindDescriptorSet(GpuDescriptorSet descriptorSet)
    {
        if (_boundPipeline is null)
            throw new InvalidOperationException("BindPipeline must be called before BindDescriptorSet.");
        if (descriptorSet is null || !descriptorSet.IsValid)
            throw new ArgumentException("DescriptorSet is invalid.", nameof(descriptorSet));
        DescriptorSet ds = descriptorSet.Handle;
        _vk.CmdBindDescriptorSets(_cmdBuf, PipelineBindPoint.Compute, _boundPipeline.PipelineLayout, 0, 1, &ds, 0, null);
    }

    public void PushConstants(ReadOnlySpan<byte> data)
    {
        if (_boundPipeline is null)
            throw new InvalidOperationException("BindPipeline must be called before PushConstants.");
        if (data.IsEmpty)
            return;
        fixed (byte* pData = data)
        {
            _vk.CmdPushConstants(_cmdBuf, _boundPipeline.PipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)data.Length, pData);
        }
    }

    public void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ)
    {
        _vk.CmdDispatch(_cmdBuf, groupCountX, groupCountY, groupCountZ);
    }

    public void DispatchIndirect(GpuBuffer indirectBuffer, ulong offset = 0UL)
    {
        if (indirectBuffer is null || !indirectBuffer.IsValid)
            throw new ArgumentException("Indirect buffer is invalid.", nameof(indirectBuffer));
        _vk.CmdDispatchIndirect(_cmdBuf, indirectBuffer.Handle, offset);
    }

    public void ComputeListAddBarrier(bool afterIndirect = false)
    {
        // If the next shader rewrites the dispatch command itself, its
        // indirect read must have completed as well as the shader work.
        EmitBarrier(
            PipelineStageFlags.ComputeShaderBit | (afterIndirect ? PipelineStageFlags.DrawIndirectBit : 0),
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.DrawIndirectBit,
            AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit | (afterIndirect ? AccessFlags.IndirectCommandReadBit : 0),
            AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.IndirectCommandReadBit);
    }

    public void ComputeListEnd()
    {
        // Ensure all compute writes in this list are visible to subsequent transfers, indirect dispatches, or compute lists.
        EmitBarrier(
            PipelineStageFlags.ComputeShaderBit,
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.TransferBit,
            AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit,
            AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.IndirectCommandReadBit | AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);
        _boundPipeline = null;
    }

    public void Submit()
    {
        ThrowIfDisposed();
        if (!_isRecording)
            return;

        EndTimer();
        CheckVk(_vk.EndCommandBuffer(_cmdBuf), "vkEndCommandBuffer", command:true);
        _isRecording = false;
        _boundPipeline = null;

        CommandBuffer cb = _cmdBuf;
        var submitInfo = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &cb,
        };
        if (_budget!=null && _timer.Handle==0) _submissionStart=System.Diagnostics.Stopwatch.GetTimestamp();
        CheckVk(_vk.QueueSubmit(_computeQueue, 1, in submitInfo, _fence), "vkQueueSubmit", command:true);
        _isSubmitted = true;
    }

    public void Sync()
    {
        ThrowIfDisposed();
        if (!_isSubmitted)
            return;

        Fence f = _fence;
        CheckVk(_vk.WaitForFences(_device, 1, &f, true, ulong.MaxValue), "vkWaitForFences", command:true);
        CheckVk(_vk.ResetFences(_device, 1, &f), "vkResetFences", command:true);
        CheckVk(_vk.ResetCommandBuffer(_cmdBuf, 0), "vkResetCommandBuffer", command:true);
        _isSubmitted = false;
        ChargeTimer();
        _stagingOffset = 0UL;
    }

    public void SubmitAndSync()
    {
        Submit();
        Sync();
    }

    public void FreeBuffer(GpuBuffer? buffer)
    {
        if (buffer is null || buffer.Freed || _commandFailure != null) return;
        if (_isRecording || _isSubmitted)
            SubmitAndSync();
        buffer.Freed = true;
        _liveBuffers.Remove(buffer);
        if (buffer.Handle.Handle != 0UL) _vk.DestroyBuffer(_device, buffer.Handle, null);
        if (buffer.Memory.Handle != 0UL) ReleaseMemory(buffer.Memory);
        ReleasePages(buffer);
        buffer.Handle = default;
        buffer.Memory = default;
    }

    public void FreeDescriptorSet(GpuDescriptorSet? descriptorSet)
    {
        if (descriptorSet is null || descriptorSet.Freed || _commandFailure != null) return;
        if (_isRecording || _isSubmitted)
            SubmitAndSync();
        descriptorSet.Freed = true;
        _liveDescriptorSets.Remove(descriptorSet);
        if (descriptorSet.Handle.Handle != 0UL && descriptorSet.OwningPool.Handle != 0UL)
        {
            DescriptorSet ds = descriptorSet.Handle;
            _vk.FreeDescriptorSets(_device, descriptorSet.OwningPool, 1, &ds);
        }
        descriptorSet.Handle = default;
    }

    public void FreePipeline(GpuComputePipeline? pipeline)
    {
        if (pipeline is null || pipeline.Freed || _commandFailure != null) return;
        if (_isRecording || _isSubmitted)
            SubmitAndSync();
        pipeline.Freed = true;
        _livePipelines.Remove(pipeline);
        if (pipeline.Pipeline.Handle != 0UL) _vk.DestroyPipeline(_device, pipeline.Pipeline, null);
        if (pipeline.PipelineLayout.Handle != 0UL) _vk.DestroyPipelineLayout(_device, pipeline.PipelineLayout, null);
        if (pipeline.DescriptorSetLayout.Handle != 0UL) _vk.DestroyDescriptorSetLayout(_device, pipeline.DescriptorSetLayout, null);
        pipeline.Pipeline = default;
        pipeline.PipelineLayout = default;
        pipeline.DescriptorSetLayout = default;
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
        CheckVk(_vk.BeginCommandBuffer(_cmdBuf, in beginInfo), "vkBeginCommandBuffer", command:true);
        _isRecording = true;
        StartTimer();
    }

    private void EmitPreTransferWriteBarrier()
    {
        EmitBarrier(
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit,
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
            0,
            1, in barrier,
            0, null,
            0, null);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(VulkanComputeDevice));
        _commandFailure?.Throw();
    }

    private static Shaderc CreateShadercApi()
    {
        try
        {
            return Shaderc.GetApi();
        }
        catch (FileNotFoundException)
        {
            string rid = OperatingSystem.IsWindows()
                ? (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64")
                : OperatingSystem.IsLinux()
                    ? (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64")
                    : (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64");
            string libName = OperatingSystem.IsWindows()
                ? "shaderc_shared.dll"
                : OperatingSystem.IsMacOS() ? "libshaderc_shared.dylib" : "libshaderc_shared.so";

            string? asmDir = Path.GetDirectoryName(typeof(VulkanComputeDevice).Assembly.Location);
            string[] probeDirs = !string.IsNullOrEmpty(asmDir)
                ? new[] { asmDir, AppContext.BaseDirectory }
                : new[] { AppContext.BaseDirectory };

            foreach (string dir in probeDirs)
            {
                string candidate = Path.Combine(dir, "runtimes", rid, "native", libName);
                if (File.Exists(candidate))
                    return new Shaderc(new DefaultNativeContext(candidate));
                string direct = Path.Combine(dir, libName);
                if (File.Exists(direct))
                    return new Shaderc(new DefaultNativeContext(direct));
            }
            throw;
        }
    }

    private void CheckVk(VkResult result, string operation, bool command = false)
    {
        if (result == VkResult.Success) return;
        _commandFailure?.Throw();
        var error = new InvalidOperationException($"Vulkan call {operation} failed with {result}.");
        if (command || result == VkResult.ErrorDeviceLost)
        {
            // Submission state is no longer trustworthy. Let Dispose drain
            // the device and destroy the registry once, without fence retries.
            _commandFailure = ExceptionDispatchInfo.Capture(error);
            _isRecording = _isSubmitted = false;
            _boundPipeline = null;
        }
        throw error;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_device.Handle != 0)
        {
            _vk.DeviceWaitIdle(_device);
            if (_timer.Handle!=0) _vk.DestroyQueryPool(_device,_timer,null);

            foreach (GpuDescriptorSet ds in new List<GpuDescriptorSet>(_liveDescriptorSets))
            {
                ds.Freed = true;
                if (ds.Handle.Handle != 0UL && ds.OwningPool.Handle != 0UL)
                {
                    DescriptorSet h = ds.Handle;
                    _vk.FreeDescriptorSets(_device, ds.OwningPool, 1, &h);
                }
            }
            _liveDescriptorSets.Clear();

            foreach (GpuBuffer buf in new List<GpuBuffer>(_liveBuffers))
            {
                buf.Freed = true;
                if (buf.Handle.Handle != 0UL) _vk.DestroyBuffer(_device, buf.Handle, null);
                if (buf.Memory.Handle != 0UL) ReleaseMemory(buf.Memory);
                ReleasePages(buf);
            }
            _liveBuffers.Clear();

            foreach (GpuComputePipeline pipe in new List<GpuComputePipeline>(_livePipelines))
            {
                pipe.Freed = true;
                if (pipe.Pipeline.Handle != 0UL) _vk.DestroyPipeline(_device, pipe.Pipeline, null);
                if (pipe.PipelineLayout.Handle != 0UL) _vk.DestroyPipelineLayout(_device, pipe.PipelineLayout, null);
                if (pipe.DescriptorSetLayout.Handle != 0UL) _vk.DestroyDescriptorSetLayout(_device, pipe.DescriptorSetLayout, null);
            }
            _livePipelines.Clear();

            for (int i = 0; i < _descriptorPools.Count; i++)
            {
                if (_descriptorPools[i].Handle != 0UL)
                    _vk.DestroyDescriptorPool(_device, _descriptorPools[i], null);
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

        _shaderc?.Dispose();
        _shaderc = null;
        _vk.Dispose();
    }
}
