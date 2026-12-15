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

    public StageBShaderTile(int w=TileSize,int h=TileSize)
    {
        F = new float[FloatFields*w*h];
        U = new uint[UintFields*w*h];
        Columns = new float[w*h*8*8*4];
        Parameters = BuildStepParams(w,h,w*h,(w+15)/16,(h+15)/16,0);
        Stats[13]=StageBPhysicsConstants.ErosionSteps;
        const string file = "stageb_basin_step.glsl";
        _pipeline = _device.CompileComputeShader(LoadStepShader(), 10, 16, file);
    }

    public readonly float[] Columns;

    public void Run(params (uint Pass, uint Ping, uint Option)[] passes)
    {
        VulkanComputeDevice.GpuBuffer Upload<T>(T[] values) where T : unmanaged
        {
            var bytes = MemoryMarshal.AsBytes(values.AsSpan());
            return _device.CreateStorageBuffer((ulong)bytes.Length, bytes);
        }
        void Read<T>(VulkanComputeDevice.GpuBuffer buffer, T[] values) where T : unmanaged =>
            _device.BufferGetData(buffer).AsSpan().CopyTo(MemoryMarshal.AsBytes(values.AsSpan()));

        int tiles = (int)(Parameters.TilesX*Parameters.TilesY);
        int slots = Count*tiles;
        int width = (int)Parameters.W, logical = width*(int)Parameters.H;
        var parameters = Parameters;
        parameters.Total=(uint)slots;
        // Reverse physical pages so crossing an edge actually exercises the
        // shader's logical-to-storage lookup in every multi-tile case.
        var directory = new uint[tiles];
        for (int k=0; k<tiles; ++k)
            directory[k]=(uint)((ReversePages ? tiles-1-k : k)*Count) | TileHasHalo | TileHasPfCell | TileHasInBasin;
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
        var buffers = new[]
        {
            Upload(permanent), Upload(flags), Upload(Stats), Upload(new[] { parameters }),
            Upload(directory), Upload(new uint[tiles]), Upload(new uint[tiles]),
            Upload(Columns), Upload(new uint[1]), Upload(temporary)
        };
        var set = _device.CreateDescriptorSet(_pipeline, buffers);
        _device.ComputeListBegin();
        _device.BindPipeline(_pipeline);
        _device.BindDescriptorSet(set);
        foreach (var (pass, ping, option) in passes)
        {
            _device.PushConstants(MemoryMarshal.AsBytes(new[] { pass, ping, option, 0u }.AsSpan()));
            _device.Dispatch(Parameters.TilesX, Parameters.TilesY, 1);
            _device.ComputeListAddBarrier();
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
