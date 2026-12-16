using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MikeSurvival.Model;
using GpuBuffer = MikeSurvival.GpuCompute.VulkanComputeDevice.GpuBuffer;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    private const int ColumnPageBytes = 64 * 1024 * 1024;

    // A single workspace lives on the Vulkan worker for the entire drainage.
    // The initial elevation is read before evolution and needs no live GPU plane.
    private StageBSubBasinOutput EvolveWatershed(StageBSubBasinInput input, PackedGrid grid,
        double baseM, double datum, uint[] config, float[] survey, float[] segments, GpuStepParams parameters)
    {
        var vk = _vk!;
        var basin = input.Basin;
        uint tx = (uint)grid.TilesX, ty = (uint)grid.TilesY;
        ulong plane = (ulong)grid.Count * sizeof(float);
        ulong tileBytes = (ulong)grid.Directory.Length * sizeof(uint);
        ulong bankBytes = PlanesPerBank * plane;
        if (bankBytes > vk.MaxStorageBufferRange)
            throw new InvalidOperationException($"One packed watershed field bank needs {bankBytes} bytes. Device range is {vk.MaxStorageBufferRange}.");

        var allocations = new List<GpuBuffer>();
        using var clasts = new ClastCapture(vk,input,grid.Count,baseM,grid.IsOwned,grid.Pack);
        long liveBytes = (long)clasts.Buffer.AllocatedBytes;
        LastAllocatedVramBytes = liveBytes;
        GpuBuffer Allocate(ulong bytes, ReadOnlySpan<byte> data = default, bool indirect = false)
        {
            if (bytes>vk.MaxStorageBufferRange)
                throw new InvalidOperationException("Historical watershed buffer exceeds the Vulkan storage descriptor range.");
            var buffer = vk.CreateStorageBuffer(bytes,data,indirect:indirect);
            allocations.Add(buffer);
            liveBytes += (long)buffer.AllocatedBytes;
            LastAllocatedVramBytes = Math.Max(LastAllocatedVramBytes,liveBytes);
            return buffer;
        }
        GpuBuffer Upload<T>(T[] values, bool indirect = false) where T:unmanaged
        {
            var bytes=MemoryMarshal.AsBytes(values.AsSpan());
            return Allocate((ulong)bytes.Length,bytes,indirect);
        }
        void Release(GpuBuffer buffer)
        {
            allocations.Remove(buffer);
            liveBytes -= (long)buffer.AllocatedBytes;
            vk.FreeBuffer(buffer);
        }
        void ReadInto<T>(GpuBuffer buffer, ulong offset, T[] target) where T:unmanaged
        {
            vk.BufferGetData(buffer,offset,MemoryMarshal.AsBytes(target.AsSpan()));
        }
        float[] ReadPlane(GpuBuffer buffer, int field)
        {
            var values=new float[grid.Count];
            ReadInto(buffer,(ulong)field*plane,values);
            return values;
        }
        List<byte[]> ReadColumns(GpuBuffer buffer, ulong used)
        {
            var pages = new List<byte[]>();
            for (ulong offset=0; offset<used; offset+=ColumnPageBytes)
                pages.Add(vk.BufferGetData(buffer,offset,Math.Min((ulong)ColumnPageBytes,used-offset)));
            return pages;
        }

        const int steps = StageBPhysicsConstants.ErosionSteps;
        int indirectWord = (16+2*steps+3)&~3;
        ulong indirectOffset = (ulong)indirectWord*sizeof(uint);
        var stats = new uint[indirectWord+5];
        stats[13]=steps;
        uint inBasinCount = (uint)grid.InBasinTiles.Length;
        uint inBasinGy = (inBasinCount + 65534u) / 65535u;
        uint inBasinGx = (inBasinCount + inBasinGy - 1u) / inBasinGy;
        float[] initial, bed, soil, grain, erod, fracture, discharge;
        List<byte[]> columnPages;
        RockHistory history;
        VulkanComputeDevice.GpuDescriptorSet? prepareSet = null, stepSet = null;
        try
        {
            var permanent=Allocate(bankBytes);
            var flags=Allocate(UintFields*plane);
            var directory=Upload(grid.Directory);
            var cfg=Upload(config);
            var heights=Upload(survey);
            var structures=Upload(segments);
            vk.BufferClear(permanent,0,bankBytes);
            vk.BufferClear(flags,0,UintFields*plane);
            vk.BufferUpdate(flags,0,MemoryMarshal.AsBytes(grid.Flags.AsSpan()));
            prepareSet=vk.CreateDescriptorSet(_plPrep!,permanent,flags,cfg,heights,structures,directory);
            vk.ComputeListBegin();
            vk.BindPipeline(_plPrep!);
            vk.BindDescriptorSet(prepareSet);
            vk.Dispatch(tx,ty,1);
            vk.ComputeListEnd();
            vk.SubmitAndSync();
            vk.FreeDescriptorSet(prepareSet);
            prepareSet=null;
            Release(cfg);
            Release(heights);
            Release(structures);
            initial=ReadPlane(permanent,F_ZSURF);

            int outlet=grid.Pack(basin.PourPointCellZ*grid.Width+basin.PourPointCellX);
            if (basin.OutletStepX!=0 || basin.OutletStepZ!=0)
            {
                for(int d=0; d<8; d+=2)
                    if (Dx8[d]==basin.OutletStepX && Dz8[d]==basin.OutletStepZ)
                        parameters.OutletAxis=(uint)d;
                if (parameters.OutletAxis>=8u)
                    throw new InvalidOperationException("The surveyed outlet must cross a cell face.");
            }
            parameters.OutletControl=initial[outlet];
            if (basin.OutletControlAslMeters is Meter control)
            {
                parameters.OutletControl=(float)(control.Meters().ToDisplayDouble()-datum-baseM);
                parameters.OutletDistance=(float)basin.OutletControlDistanceMeters.Meters().ToDisplayDouble();
            }
            parameters.InBasinTileCount = inBasinCount;
            var uniforms=Upload(new[]{parameters});
            var counters=Upload(stats,indirect:true);
            var dirtyA=Allocate(tileBytes);
            var dirtyB=Allocate(tileBytes);
            var temporary=Allocate(bankBytes);
            ulong activeListBytes = (ulong)grid.Directory.Length * 2UL * sizeof(uint);
            ulong inBasinBytes = (ulong)grid.InBasinTiles.Length * sizeof(uint);
            var tileLists=Allocate(activeListBytes + inBasinBytes);
            vk.BufferClear(dirtyA,0,tileBytes);
            vk.BufferClear(dirtyB,0,tileBytes);
            vk.BufferClear(temporary,0,bankBytes);
            vk.BufferClear(tileLists,0,activeListBytes);
            vk.BufferUpdate(tileLists,activeListBytes,MemoryMarshal.AsBytes(grid.InBasinTiles.AsSpan()));
            ulong initialColumns=Math.Max(256UL,Math.Min(16UL<<20,((ulong)grid.Count*4UL)&~255UL));
            var columns=Allocate(initialColumns);
            vk.BufferClear(columns,0,initialColumns);
            ulong used=0;
            void BindWorld()
            {
                stepSet=vk.CreateDescriptorSet(_plStep!,permanent,flags,counters,uniforms,directory,
                    dirtyA,dirtyB,columns,clasts.Buffer,temporary,tileLists);
            }
            BindWorld();
            void ResizeColumns()
            {
                ulong previousUsed=used;
                Span<byte> usedBytes=stackalloc byte[4];
                vk.EndListAndRead(counters,20,usedBytes);
                used=BitConverter.ToUInt32(usedBytes)*256UL;
                if (used<=columns.SizeBytes) return;
                ulong limit=Math.Min((ulong)basin.InBasinCellCount*1024UL,vk.MaxStorageBufferRange&~255u);
                if (used>limit)
                    throw new InvalidOperationException($"Resolved columns need {used} bytes. Physical/descriptor limit is {limit}.");
                ulong nextSize=Math.Min(limit,Math.Max(columns.SizeBytes*2,((used+used/4+255UL)&~255UL)));
                var oldColumns=columns;
                var nextColumns=Allocate(nextSize);
                if (previousUsed>0) vk.BufferCopy(oldColumns,nextColumns,0UL,0UL,previousUsed);
                vk.BufferClear(nextColumns,previousUsed,nextSize-previousUsed);
                vk.SubmitAndSync();
                vk.FreeDescriptorSet(stepSet);
                stepSet=null;
                columns=nextColumns;
                Release(oldColumns);
                BindWorld();
            }

            bool first=true;
            VulkanComputeDevice.GpuComputePipeline? activePipeline=null;
            void Begin()
            {
                vk.ComputeListBegin();
                activePipeline=null;
                first=true;
            }
            void UsePipeline(VulkanComputeDevice.GpuComputePipeline pipeline)
            {
                if (activePipeline==pipeline) return;
                vk.BindPipeline(pipeline);
                vk.BindDescriptorSet(stepSet!);
                activePipeline=pipeline;
            }
            void DispatchInBasin(uint pass,uint ping,uint option)
            {
                if (!first) vk.ComputeListAddBarrier();
                first=false;
                UsePipeline(_plStep!);
                vk.PushConstants(StepPushConstant(pass,ping,option));
                vk.Dispatch(inBasinGx,inBasinGy,1);
            }
            void DispatchCreep(uint ping,uint option)
            {
                if (!first) vk.ComputeListAddBarrier();
                first=false;
                UsePipeline(_plCreep!);
                vk.PushConstants(StepPushConstant(1,ping,option));
                vk.Dispatch(inBasinGx,inBasinGy,1);
            }
            void End()
            {
                vk.ComputeListEnd();
                vk.SubmitAndSync();
            }
            void RunIter(uint init,uint sweep,bool refreshSurf)
            {
                // An even batch returns the current result to the first plane.
                // A strictly descending simple path cannot revisit an owned cell.
                const int batch=32;
                Span<byte> countBytes=stackalloc byte[4];
                vk.BufferClear(dirtyA,0,tileBytes);
                vk.BufferClear(dirtyB,0,tileBytes);
                vk.BufferClear(counters,(ulong)(indirectWord+3)*sizeof(uint),8UL);
                for (long iterations=0; iterations<=basin.InBasinCellCount+batch; iterations+=batch)
                {
                    vk.BufferClear(counters,0,8);
                    Begin();
                    UsePipeline(_plStep!);
                    if (iterations==0) DispatchInBasin(init,0,refreshSurf ? 1u : 0u);
                    for (uint pass=0; pass<batch; ++pass)
                    {
                        if (!first) vk.ComputeListAddBarrier(afterIndirect:pass>0);
                        first=false;
                        vk.PushConstants(StepPushConstant(27,pass&1u,0));
                        vk.Dispatch(1,1,1);
                        vk.ComputeListAddBarrier();
                        vk.PushConstants(StepPushConstant(sweep,pass&1u,pass==batch-1 ? 1u : 0u));
                        vk.DispatchIndirect(counters,indirectOffset);
                    }
                    vk.EndListAndRead(counters,0,countBytes);
                    if (BitConverter.ToUInt32(countBytes)==0) return;
                }
                throw new InvalidOperationException($"Historical watershed sweep {sweep} failed to converge.");
            }

            void RelaxGravity()
            {
                vk.BufferClear(counters,0,8);
                Begin();
                if (used!=0) DispatchInBasin(16,0,0);
                DispatchInBasin(24,0,0);
                End();
                // Each batch returns the live work list to slot zero. Pass 26
                // writes the exact indirect dispatch count for each epoch.
                Span<byte> countBytes=stackalloc byte[4];
                uint remaining=(uint)basin.InBasinCellCount;
                for (uint epoch=1; remaining!=0; )
                {
                    Begin();
                    UsePipeline(_plStep!);
                    void SweepIndirect(uint color)
                    {
                        vk.ComputeListAddBarrier();
                        vk.PushConstants(StepPushConstant(25,color,epoch));
                        vk.DispatchIndirect(counters,indirectOffset);
                    }
                    for (int i=0;i<32;i++,epoch++)
                    {
                        if (!first) vk.ComputeListAddBarrier(afterIndirect:true);
                        first=false;
                        vk.PushConstants(StepPushConstant(26,0,epoch));
                        vk.Dispatch(1,1,1);
                        for (int phase=0;phase<4;phase++)
                        {
                            int face=(phase+(int)epoch-1)&3;
                            long origin=face<2 ? basin.OriginL3Ix : basin.OriginL3Iz;
                            SweepIndirect((uint)(face^(int)(origin&1)));
                        }
                        if (used!=0) SweepIndirect(4);
                    }
                    vk.EndListAndRead(counters,0,countBytes);
                    remaining=BitConverter.ToUInt32(countBytes);
                }
            }
            SolveEpochs(input,DispatchInBasin,DispatchCreep,RunIter,ResizeColumns,clasts,permanent,Begin,End,()=>used!=0,RelaxGravity);
            ReadInto(counters,0,stats);
            if (stats[11]!=0) throw new InvalidOperationException("Negative material store in bank relaxation.");
            float Value(int i) => BitConverter.UInt32BitsToSingle(stats[i]);
            LastOutletIncisionMeters=Meter.Create(Value(4));
            LastGeologicOutflowM3PerSec=DischargeM3PerSec.M3PerSec(Value(14));
            LastMaxFluvialUndershootMeters=Meter.Create(Value(15));
            LastBankExchange=new BankExchangeDiagnostics(stats[2],stats[6],stats[7],stats[8],Value(9),Value(10));
            history=clasts.Complete();
            vk.FreeDescriptorSet(stepSet);
            stepSet=null;
            Release(temporary);
            ReadInto(flags,0,grid.Flags);
            Release(flags);
            columnPages=ReadColumns(columns,used);
            Release(columns);
            bed=ReadPlane(permanent,F_ZBED);
            soil=ReadPlane(permanent,F_HREG);
            grain=ReadPlane(permanent,F_D50);
            erod=ReadPlane(permanent,F_ERODF);
            fracture=ReadPlane(permanent,F_FRACW);
            discharge=ReadPlane(permanent,F_Q);
        }
        finally
        {
            vk.FreeDescriptorSet(stepSet);
            vk.FreeDescriptorSet(prepareSet);
            foreach (var resource in allocations) vk.FreeBuffer(resource);
        }

        var result=PublishWatershed(input,grid,baseM,initial,bed,soil,grain,erod,fracture,
            discharge,grid.Flags,columnPages,history);
        for (int k=0;k<steps;++k)
        {
            result.SedimentExportVolumesM3[k]=VolumeM3.CubicMeters(BitConverter.UInt32BitsToSingle(stats[16+k]));
            result.SedimentExportSizesMeters[k]=Meter.Create(BitConverter.UInt32BitsToSingle(stats[16+steps+k]));
        }
        return result;
    }
}
