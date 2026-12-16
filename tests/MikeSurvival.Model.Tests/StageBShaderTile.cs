using System.Runtime.InteropServices;
using MikeSurvival.GpuCompute;
using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

/// <summary>A controlled grid of the production geological solver with explicit boundary data.</summary>
internal sealed class StageBShaderTile : IDisposable
{
    public const int Count = TileSize * TileSize;
    public bool ReversePages { get; set; } = true;
    public readonly float[] F;
    public readonly uint[] U;
    public readonly uint[] Stats = new uint[16 + 2*StageBPhysicsConstants.ErosionSteps];
    public GpuStepParams Parameters;
    private readonly VulkanComputeDevice _device = new();
    private readonly VulkanComputeDevice.GpuComputePipeline _pipeline;

    private readonly bool _creep;

    public StageBShaderTile(int w=TileSize,int h=TileSize,bool creep=false)
    {
        F = new float[FloatFields*w*h];
        U = new uint[UintFields*w*h];
        Columns = new float[w*h*8*8*4];
        Parameters = BuildStepParams(w,h,w*h,(w+15)/16,(h+15)/16,0);
        Stats[13]=StageBPhysicsConstants.ErosionSteps;
        _creep = creep;
        string file = creep ? "stageb_creep.glsl" : "stageb_basin_step.glsl";
        _pipeline = _device.CompileComputeShader(creep ? EmbeddedShaders.Load(file) : LoadStepShader(), 11, 16, file);
    }

    public readonly float[] Columns;

    public void Run(params (uint Pass, uint Ping, uint Option)[] passes)
    {
        VulkanComputeDevice.GpuBuffer Upload<T>(T[] values, bool indirect = false) where T : unmanaged
        {
            var bytes = MemoryMarshal.AsBytes(values.AsSpan());
            return _device.CreateStorageBuffer((ulong)bytes.Length, bytes, indirect: indirect);
        }
        void Read<T>(VulkanComputeDevice.GpuBuffer buffer, T[] values) where T : unmanaged =>
            _device.BufferGetData(buffer, 0, MemoryMarshal.AsBytes(values.AsSpan()));

        int tiles = (int)(Parameters.TilesX*Parameters.TilesY);
        int slots = Count*tiles;
        int width = (int)Parameters.W, logical = width*(int)Parameters.H;
        var parameters = Parameters;
        parameters.Total=(uint)slots;
        parameters.InBasinTileCount=(uint)tiles;
        // Reverse physical pages so crossing an edge actually exercises the
        // shader's logical-to-storage lookup in every multi-tile case.
        var directory = new uint[tiles];
        var tileLists = new uint[tiles * 3];
        for (int k=0; k<tiles; ++k)
        {
            directory[k]=(uint)((ReversePages ? tiles-1-k : k)*Count) | TileHasHalo | TileHasPfCell | TileHasInBasin;
            tileLists[2 * tiles + k] = (uint)k;
        }
        int Slot(int i)
        {
            int x=i%width, z=i/width;
            int page=(z/TileSize)*(int)parameters.TilesX+x/TileSize;
            return ((int)directory[page]&-Count) + z%TileSize*TileSize+x%TileSize;
        }
        var permanent = new float[PlanesPerBank*slots];
        var temporary = new float[PlanesPerBank*slots];
        var flags = new uint[UintFields*slots];
        void Copy<T>(T[] dense,T[] packed,int first,int fields,bool unpack)
        {
            for (int cell=0; cell<logical; ++cell)
            for (int k=0; k<fields; ++k)
            {
                int j=Slot(cell)+k*slots, i=cell+(k+first)*logical;
                if (unpack) dense[i]=packed[j]; else packed[j]=dense[i];
            }
        }
        Copy(F, permanent, 0, PlanesPerBank, false);
        Copy(F, temporary, PlanesPerBank, PlanesPerBank, false);
        Copy(U, flags, 0, UintFields, false);
        Stats[13]=StageBPhysicsConstants.ErosionSteps;
        int indirectWord = (16 + 2 * StageBPhysicsConstants.ErosionSteps + 3) & ~3;
        ulong indirectOffset = (ulong)indirectWord * sizeof(uint);
        var gpuStats = new uint[indirectWord + 5];
        Array.Copy(Stats, gpuStats, Stats.Length);
        var buffers = new[]
        {
            Upload(permanent), Upload(flags), Upload(gpuStats, indirect: true), Upload(new[] { parameters }),
            Upload(directory), Upload(new uint[tiles]), Upload(new uint[tiles]),
            Upload(Columns), Upload(new uint[1]), Upload(temporary), Upload(tileLists)
        };
        ulong dirtyBytes = (ulong)tiles * sizeof(uint);
        var set = _device.CreateDescriptorSet(_pipeline, buffers);
        _device.ComputeListBegin();
        _device.BindPipeline(_pipeline);
        _device.BindDescriptorSet(set);
        foreach (var (pass, ping, option) in passes)
        {
            if (_creep)
            {
                _device.PushConstants(MemoryMarshal.AsBytes(new[] { pass, ping, option, 0u }.AsSpan()));
                if (ping is >= 4 and < 8)
                {
                    // Deliberately exercise padded rows on the small test domain.
                    var groups = CreepInteriorGrid(pass, rowLimit: 5);
                    _device.Dispatch(groups.X, groups.Y, 1);
                }
                else _device.Dispatch(Parameters.TilesX, Parameters.TilesY, 1);
                _device.ComputeListAddBarrier();
                continue;
            }
            if (pass is 5u or 7u or 11u or 20u)
            {
                _device.BufferClear(buffers[5], 0, dirtyBytes);
                _device.BufferClear(buffers[6], 0, dirtyBytes);
                _device.BufferClear(buffers[2], (ulong)(indirectWord + 3) * sizeof(uint), 8UL);
            }
            if (pass is 6u or 8u or 10u or 12u)
            {
                _device.PushConstants(MemoryMarshal.AsBytes(new[] { 27u, ping, 0u, 0u }.AsSpan()));
                _device.Dispatch(1, 1, 1);
                _device.ComputeListAddBarrier();
                _device.PushConstants(MemoryMarshal.AsBytes(new[] { pass, ping, option, 0u }.AsSpan()));
                _device.DispatchIndirect(buffers[2], indirectOffset);
                _device.ComputeListAddBarrier(afterIndirect: true);
            }
            else
            {
                _device.PushConstants(MemoryMarshal.AsBytes(new[] { pass, ping, option, 0u }.AsSpan()));
                _device.Dispatch(Parameters.TilesX, Parameters.TilesY, 1);
                _device.ComputeListAddBarrier();
            }
        }
        _device.ComputeListEnd();
        _device.SubmitAndSync();
        Read(buffers[0], permanent);
        Read(buffers[9], temporary);
        Read(buffers[1], flags);
        Copy(F, permanent, 0, PlanesPerBank, true);
        Copy(F, temporary, PlanesPerBank, PlanesPerBank, true);
        Copy(U, flags, 0, UintFields, true);
        Read(buffers[2], Stats); Read(buffers[7], Columns);
        _device.FreeDescriptorSet(set);
        foreach (var buffer in buffers) _device.FreeBuffer(buffer);
    }

    public void Dispose() => _device.Dispose();
}
