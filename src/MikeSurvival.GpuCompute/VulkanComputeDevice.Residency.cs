using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MikeSurvival.GpuCompute;

internal sealed unsafe partial class VulkanComputeDevice
{
    internal sealed class SparseBacking(MemoryRequirements requirements)
    {
        internal readonly MemoryRequirements Requirements = requirements;
        internal readonly Dictionary<ulong,DeviceMemory> Blocks = new();
        internal ulong LocalBytes;
    }

    internal bool SupportsResidency { get; private set; }
    internal bool SparseSupportsHostFallback { get; private set; }
    private bool _budgetAvailable;

    private void ProbeResidency(ref PhysicalDeviceFeatures enabled)
    {
        ProbeMemoryBudget();
        _vk.GetPhysicalDeviceFeatures(_physicalDevice,out var available);
        if (!available.SparseBinding || !available.SparseResidencyBuffer) return;
        uint n=0;
        _vk.GetPhysicalDeviceQueueFamilyProperties(_physicalDevice,ref n,null);
        var queues=new QueueFamilyProperties[n];
        fixed (QueueFamilyProperties* p=queues)
            _vk.GetPhysicalDeviceQueueFamilyProperties(_physicalDevice,ref n,p);
        if ((queues[_computeQueueFamily].QueueFlags&QueueFlags.SparseBindingBit)==0) return;
        enabled.SparseBinding=enabled.SparseResidencyBuffer=true;
        SupportsResidency=true;
    }

    private void ProbeMemoryBudget()
    {
        uint n=0;
        CheckVk(_vk.EnumerateDeviceExtensionProperties(_physicalDevice,(byte*)null,ref n,null),"enumerate memory support");
        var extensions=new ExtensionProperties[n];
        fixed (ExtensionProperties* p=extensions)
        {
            CheckVk(_vk.EnumerateDeviceExtensionProperties(_physicalDevice,(byte*)null,ref n,p),"read memory support");
            for (int i=0;i<n;i++)
                if (Marshal.PtrToStringAnsi((IntPtr)p[i].ExtensionName)=="VK_EXT_memory_budget")
                    _budgetAvailable=true;
        }
    }

    private void ProbeSparseHostFallback()
    {
        if (!SupportsResidency) return;
        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = 65536UL,
            Flags = BufferCreateFlags.SparseBindingBit | BufferCreateFlags.SparseResidencyBit,
            Usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
        };
        if (_vk.CreateBuffer(_device, in info, null, out var probe) != Result.Success)
            return;
        try
        {
            _vk.GetBufferMemoryRequirements(_device, probe, out var req);
            SparseSupportsHostFallback = HasHostFallbackMemoryType(req.MemoryTypeBits);
        }
        finally
        {
            _vk.DestroyBuffer(_device, probe, null);
        }
    }

    private bool HasHostFallbackMemoryType(uint bits)
    {
        const MemoryPropertyFlags host = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        for (int j = 0; j < _memProps.MemoryTypeCount; j++)
        {
            var type = _memProps.MemoryTypes[j];
            if ((bits & (1u << j)) != 0 && (type.PropertyFlags & (host | MemoryPropertyFlags.DeviceLocalBit)) == host)
                return true;
        }
        return false;
    }

    internal GpuBuffer Reserve(ulong bytes)
    {
        if(!SupportsResidency || bytes<16 || bytes>MaxStorageBufferRange)
            throw new InvalidOperationException($"Unsupported Vulkan sparse storage size {bytes}.");
        var info=new BufferCreateInfo
        {
            SType=StructureType.BufferCreateInfo, Size=bytes,
            Flags=BufferCreateFlags.SparseBindingBit|BufferCreateFlags.SparseResidencyBit,
            Usage=BufferUsageFlags.StorageBufferBit|BufferUsageFlags.TransferSrcBit|BufferUsageFlags.TransferDstBit,
            SharingMode=SharingMode.Exclusive
        };
        CheckVk(_vk.CreateBuffer(_device,in info,null,out var handle),"reserve storage");
        _vk.GetBufferMemoryRequirements(_device,handle,out var requirements);
        SparseSupportsHostFallback = HasHostFallbackMemoryType(requirements.MemoryTypeBits);
        var b=new GpuBuffer { Handle=handle, SizeBytes=bytes, Pages=new SparseBacking(requirements) };
        _liveBuffers.Add(b);
        return b;
    }

    private ulong BudgetLeft(uint heap)
    {
        if (!_budgetAvailable) return ulong.MaxValue;
        PhysicalDeviceMemoryBudgetPropertiesEXT budget=new() { SType=StructureType.PhysicalDeviceMemoryBudgetPropertiesExt };
        PhysicalDeviceMemoryProperties2 memory=new() { SType=StructureType.PhysicalDeviceMemoryProperties2, PNext=&budget };
        _vk.GetPhysicalDeviceMemoryProperties2(_physicalDevice,&memory);
        return budget.HeapBudget[heap]-Math.Min(budget.HeapBudget[heap],budget.HeapUsage[heap]);
    }

    internal ulong LocalBudgetRemainingBytes()
    {
        if (!_budgetAvailable) return ulong.MaxValue;
        uint local = FindMemoryType(uint.MaxValue, MemoryPropertyFlags.DeviceLocalBit);
        return BudgetLeft(_memProps.MemoryTypes[(int)local].HeapIndex);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Size, Load;
        public ulong Physical, AvailablePhysical, Commit, AvailableCommit, Virtual, AvailableVirtual, Reserved;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    internal void CheckWatershedBudget(ulong localBytes,ulong committedBytes,ulong hostBytes)
    {
        if (_budgetAvailable)
        {
            ulong available = LocalBudgetRemainingBytes();
            if (localBytes>available)
                throw new InsufficientMemoryException($"Watershed requires at least {localBytes} local bytes. Vulkan budget has {available} remaining.");
        }
        CheckHostBudget(committedBytes,hostBytes);
    }

    private static void CheckHostBudget(ulong committedBytes,ulong hostBytes)
    {
        if (OperatingSystem.IsWindows())
        {
            MemoryStatus status=new() { Size=(uint)sizeof(MemoryStatus) };
            // [D] Leave process and graphics headroom. A budget failure is
            // reported before the corresponding dispatch can access this block.
            const ulong reserve=1UL<<30;
            if (GlobalMemoryStatusEx(ref status) &&
                (status.AvailableCommit<committedBytes+reserve || status.AvailablePhysical<hostBytes+reserve))
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                if (GlobalMemoryStatusEx(ref status) &&
                    (status.AvailableCommit<committedBytes+reserve || status.AvailablePhysical<hostBytes+reserve))
                    throw new InsufficientMemoryException($"Watershed requires {committedBytes} commit bytes, {hostBytes} host bytes and {reserve} reserve bytes. Free commit {status.AvailableCommit}, available RAM {status.AvailablePhysical}.");
            }
        }
    }

    private uint BackingHeap(uint bits,ulong bytes)
    {
        CheckHostBudget(bytes,bytes);
        uint local=FindMemoryType(bits,MemoryPropertyFlags.DeviceLocalBit);
        ulong localBudget=BudgetLeft(_memProps.MemoryTypes[(int)local].HeapIndex);
        if(localBudget>=bytes) return local;
        const MemoryPropertyFlags host=MemoryPropertyFlags.HostVisibleBit|MemoryPropertyFlags.HostCoherentBit;
        for (int j=0;j<_memProps.MemoryTypeCount;j++)
        {
            var type=_memProps.MemoryTypes[j];
            if ((bits&(1u<<j))!=0 && (type.PropertyFlags&(host|MemoryPropertyFlags.DeviceLocalBit))==host
                && BudgetLeft(type.HeapIndex)>=bytes) return (uint)j;
        }
        throw new InsufficientMemoryException($"Vulkan has no compatible heap with budget for {bytes} watershed bytes (localBudget={localBudget}, memoryTypeBits=0x{bits:X}).");
    }

    // Sparse binding and ordinary transfers share one worker queue. A block
    // is assigned once and stays resident until its whole buffer is released.
    internal void Commit(GpuBuffer b,ulong offset,ulong length)
    {
        if(offset>b.SizeBytes || length>b.SizeBytes-offset) throw new ArgumentOutOfRangeException(nameof(length));
        if(length==0 || b.Pages is not { } pages) return;
        var req=pages.Requirements;
        const ulong chunk=16UL<<20;
        ulong block=Math.Max(req.Alignment,chunk);
        bool changed=false;
        try
        {
            for(ulong start=(offset/block)*block;start<offset+length;start+=block)
            {
                if(pages.Blocks.ContainsKey(start)) continue;
                if(!changed && (_isRecording || _isSubmitted)) SubmitAndSync();
                ulong size=Math.Min(block,req.Size-start);
                uint type=BackingHeap(req.MemoryTypeBits,size);
                var allocation=new MemoryAllocateInfo
                {
                    SType=StructureType.MemoryAllocateInfo, AllocationSize=size, MemoryTypeIndex=type
                };
                pages.Blocks.EnsureCapacity(pages.Blocks.Count+1);
                var memory=AllocateMemory(in allocation,"back watershed block");
                var span=new SparseMemoryBind { ResourceOffset=start,Size=size,Memory=memory };
                var buffer=new SparseBufferMemoryBindInfo { Buffer=b.Handle,BindCount=1,PBinds=&span };
                var bind=new BindSparseInfo { SType=StructureType.BindSparseInfo,BufferBindCount=1,PBufferBinds=&buffer };
                try { CheckVk(_vk.QueueBindSparse(_computeQueue,1,&bind,default),"bind watershed block"); }
                catch { ReleaseMemory(memory); throw; }
                pages.Blocks.Add(start,memory);
                b.AllocatedBytes+=size;
                if((_memProps.MemoryTypes[(int)type].PropertyFlags&MemoryPropertyFlags.DeviceLocalBit)!=0)
                    pages.LocalBytes+=size;
                changed=true;
            }
        }
        finally
        {
            if(changed) CheckVk(_vk.QueueWaitIdle(_computeQueue),"finish watershed bindings");
        }
    }

    private void ReleasePages(GpuBuffer b)
    {
        if (b.Pages==null) return;
        foreach(var memory in b.Pages.Blocks.Values) ReleaseMemory(memory);
        b.Pages=null;
    }
}
