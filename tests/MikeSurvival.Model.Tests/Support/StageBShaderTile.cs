using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MikeSurvival.GpuCompute;
using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

/// <summary>A controlled grid of the production geological solver with explicit boundary data.</summary>
internal sealed class StageBShaderTile : IDisposable
{
    public const int Count = TileSize * TileSize;
    public const int MaxColumnsPerCell = 8 * 8;
    public const int ColumnFloatStride = 4;
    public const int ColumnsPerCellFloats = MaxColumnsPerCell * ColumnFloatStride;

    // Named sub-cell column channels within each 4-float column record.
    public const int ColumnBedrockOffsetChannel = 0;
    public const int ColumnRegolithDepthChannel = 1;
    public const int ColumnWorkOrProductionChannel = 2;
    public const int ColumnUnusedChannel = 3;

    public bool ReversePages { get; set; } = true;
    public readonly float[] F;
    public readonly uint[] U;
    public readonly uint[] Stats = new uint[StageBStatIndex.ExportSeriesStart + 2 * StageBPhysicsConstants.ErosionSteps];
    public readonly float[] Columns;
    public GpuStepParams Parameters;

    private readonly VulkanComputeDevice _device;
    private readonly VulkanComputeDevice.GpuComputePipeline _pipeline;
    private readonly bool _creep;

    public StageBShaderTile(
        int w = TileSize,
        int h = TileSize,
        bool creep = false,
        double? valleyDatumAslMeters = null)
    {
        F = new float[FloatFields * w * h];
        U = new uint[UintFields * w * h];
        Columns = new float[w * h * ColumnsPerCellFloats];
        double datumMeters = valleyDatumAslMeters
            ?? VoronoiRockiesTerrain.DefaultValleyDatumAslMeters.Meters().ToDisplayDouble();
        Parameters = BuildStepParams(w, h, w * h, (w + TileSize - 1) / TileSize, (h + TileSize - 1) / TileSize, 0.0, datumMeters);
        Stats[StageBStatIndex.ErosionSteps] = StageBPhysicsConstants.ErosionSteps;
        _creep = creep;
        _device = new VulkanComputeDevice();
        try
        {
            string file = creep ? "stageb_creep.glsl" : "stageb_basin_step.glsl";
            string shaderSource = creep ? EmbeddedShaders.Load(file) : LoadStepShader();
            _pipeline = _device.CompileComputeShader(shaderSource, 11, 16, file);
        }
        catch
        {
            _device.Dispose();
            throw;
        }
    }

    public static uint PackColumnFlags(uint baseFlags, int chunkIndexOneBased, bool fine8x8)
        => baseFlags
            | (fine8x8 ? StageBLayout.FlagFinePatch8x8 : 0u)
            | ((uint)chunkIndexOneBased << StageBLayout.ColumnChunkShift);

    public void Run(params (uint Pass, uint Ping, uint Option)[] passes)
    {
        int tiles = (int)(Parameters.TilesX * Parameters.TilesZ);
        int slots = Count * tiles;
        int width = (int)Parameters.W;
        int tilesX = (int)Parameters.TilesX;
        int logical = width * (int)Parameters.H;
        var parameters = Parameters;
        parameters.Total = (uint)slots;
        parameters.InBasinTileCount = (uint)tiles;

        // Reverse physical pages so crossing an edge actually exercises the
        // shader's logical-to-storage lookup in every multi-tile case.
        var directory = new uint[tiles];
        var tileLists = new uint[tiles * 3];
        for (int k = 0; k < tiles; ++k)
        {
            int packedBase = (ReversePages ? tiles - 1 - k : k) * Count;
            directory[k] = StageBLayout.EncodeTileDirectoryEntry(packedBase, TileHasHalo | TileHasInBasin);
            tileLists[2 * tiles + k] = (uint)k;
        }

        var permanent = new float[PlanesPerBank * slots];
        var temporary = new float[PlanesPerBank * slots];
        var flags = new uint[UintFields * slots];
        void Copy<T>(T[] dense, T[] packed, int first, int fields, bool unpack)
        {
            for (int cell = 0; cell < logical; ++cell)
            {
                int slot = PackedGrid.Pack(cell, width, tilesX, directory);
                for (int k = 0; k < fields; ++k)
                {
                    int j = slot + k * slots;
                    int i = cell + (k + first) * logical;
                    if (unpack) dense[i] = packed[j];
                    else packed[j] = dense[i];
                }
            }
        }

        Copy(F, permanent, 0, PlanesPerBank, false);
        Copy(F, temporary, PlanesPerBank, PlanesPerBank, false);
        Copy(U, flags, 0, UintFields, false);

        Stats[StageBStatIndex.ErosionSteps] = StageBPhysicsConstants.ErosionSteps;
        int indirectWord = BoundaryCommandWord;
        ulong indirectOffset = (ulong)indirectWord * sizeof(uint);
        var gpuStats = new uint[FirstControl];
        Array.Copy(Stats, gpuStats, Stats.Length);

        var allocatedBuffers = new List<VulkanComputeDevice.GpuBuffer>(11);
        VulkanComputeDevice.GpuDescriptorSet? descriptorSet = null;

        VulkanComputeDevice.GpuBuffer Upload<T>(T[] values, bool indirect = false) where T : unmanaged
        {
            var bytes = MemoryMarshal.AsBytes(values.AsSpan());
            var buffer = _device.CreateStorageBuffer((ulong)bytes.Length, bytes, indirect: indirect);
            allocatedBuffers.Add(buffer);
            return buffer;
        }

        void Read<T>(VulkanComputeDevice.GpuBuffer buffer, T[] values) where T : unmanaged
            => _device.BufferGetData(buffer, 0, MemoryMarshal.AsBytes(values.AsSpan()));

        try
        {
            var permanentBuffer = Upload(permanent);
            var flagsBuffer = Upload(flags);
            var statsBuffer = Upload(gpuStats, indirect: true);
            var paramsBuffer = Upload(new[] { parameters });
            var directoryBuffer = Upload(directory);
            var dirtyPingBuffer = Upload(new uint[tiles]);
            var dirtyPongBuffer = Upload(new uint[tiles]);
            var columnsBuffer = Upload(Columns);
            var columnCountBuffer = Upload(new uint[1]);
            var temporaryBuffer = Upload(temporary);
            var tileListsBuffer = Upload(tileLists);

            ulong dirtyBytes = (ulong)tiles * sizeof(uint);
            descriptorSet = _device.CreateDescriptorSet(
                _pipeline,
                permanentBuffer,
                flagsBuffer,
                statsBuffer,
                paramsBuffer,
                directoryBuffer,
                dirtyPingBuffer,
                dirtyPongBuffer,
                columnsBuffer,
                columnCountBuffer,
                temporaryBuffer,
                tileListsBuffer);

            _device.ComputeListBegin();
            _device.BindPipeline(_pipeline);
            _device.BindDescriptorSet(descriptorSet);
            foreach (var (pass, ping, option) in passes)
            {
                if (_creep)
                {
                    _device.PushConstants(MemoryMarshal.AsBytes(new[] { pass, ping, option, 0u }.AsSpan()));
                    if (ping is >= (uint)StageBCreepPass.InteriorMin and < StageBLayout.CreepInteriorMax)
                    {
                        // Deliberately exercise padded rows on the small test domain.
                        var groups = CreepInteriorGrid(pass, rowLimit: 5);
                        _device.Dispatch(groups.X, groups.Y, 1);
                    }
                    else
                    {
                        _device.Dispatch(Parameters.TilesX, Parameters.TilesZ, 1);
                    }
                    _device.ComputeListAddBarrier();
                    continue;
                }

                if (pass is (uint)StageBPass.FillInit or (uint)StageBPass.FlowInit or (uint)StageBPass.IncisionInit or (uint)StageBPass.SedimentInit)
                {
                    _device.BufferClear(dirtyPingBuffer, 0, dirtyBytes);
                    _device.BufferClear(dirtyPongBuffer, 0, dirtyBytes);
                    _device.BufferClear(statsBuffer, (ulong)(indirectWord + 3) * sizeof(uint), 8UL);
                }

                if (pass is (uint)StageBPass.FillSweep or (uint)StageBPass.FlowSweep or (uint)StageBPass.SedimentSweep or (uint)StageBPass.IncisionSweep)
                {
                    _device.PushConstants(MemoryMarshal.AsBytes(new[] { (uint)StageBPass.PrepareSweep, ping, 0u, 0u }.AsSpan()));
                    _device.Dispatch(1, 1, 1);
                    _device.ComputeListAddBarrier();
                    _device.PushConstants(MemoryMarshal.AsBytes(new[] { pass, ping, option, 0u }.AsSpan()));
                    _device.DispatchIndirect(statsBuffer, indirectOffset);
                    _device.ComputeListAddBarrier(afterIndirect: true);
                }
                else
                {
                    _device.PushConstants(MemoryMarshal.AsBytes(new[] { pass, ping, option, 0u }.AsSpan()));
                    _device.Dispatch(Parameters.TilesX, Parameters.TilesZ, 1);
                    _device.ComputeListAddBarrier();
                }
            }
            _device.ComputeListEnd();
            _device.SubmitAndSync();

            Read(permanentBuffer, permanent);
            Read(temporaryBuffer, temporary);
            Read(flagsBuffer, flags);
            Copy(F, permanent, 0, PlanesPerBank, true);
            Copy(F, temporary, PlanesPerBank, PlanesPerBank, true);
            Copy(U, flags, 0, UintFields, true);
            Read(statsBuffer, Stats);
            Read(columnsBuffer, Columns);
        }
        finally
        {
            if (descriptorSet is not null)
                _device.FreeDescriptorSet(descriptorSet);
            for (int i = allocatedBuffers.Count - 1; i >= 0; --i)
                _device.FreeBuffer(allocatedBuffers[i]);
        }
    }

    public void Dispose()
    {
        _device.FreePipeline(_pipeline);
        _device.Dispose();
    }
}
