using System.Runtime.InteropServices;
using MikeSurvival.GpuCompute;
using static MikeSurvival.GpuCompute.GpuStageBCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class StageBInitialSurfaceTests
{
    [Fact]
    public void CarvedPages_RetainTheirSlopeAndAddressAnEditAcrossAStorageBoundary()
    {
        const int width = 64, height = 32, side = StageBL3Container.SideL0, n = side*side;
        var area = WorldGrid.L3AreaM2 * Fraction.Of(2);
        var datum = Meter.Create(2800);
        var basin = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(0,0), Meter.Zero, Meter.Zero, width, height, WorldGrid.L0Meters,
            area,area,2*n,53,13,datum,datum+Meter.Create(8),datum,
            minL3Ix:-1, originL3Ix:-1, interiorL3Cells:[(0,0),(-1,0)],outflowCells:[]);

        StageBL3Container Page(long x,long z,UnifiedSubBasinId owner)
        {
            var surface = Enumerable.Range(0,n).Select(j =>
                Meter.Create((53-((x+1)*side+j%side))*.125)).ToArray();
            return new StageBL3Container(x,z,owner,datum,surface,
                Enumerable.Repeat(Meter.Create(.39),n).ToArray(),
                Enumerable.Repeat(Meter.Create(.014),n).ToArray(),
                new Fraction[n],new Fraction[n],new DischargeM3PerSec[n],new Meter[n],0);
        }

        var grid = UnifiedWatershedPartition.AssembleRoutingGrid(basin,datum,Page);
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(grid);
        Meter z = basin.CellCenterWorldZMeters(13);
        foreach (int x in new[] {26,27})
        {
            int slot = grid.Pack(13*width+x);
            var cell = grid.GetCell(slot);
            Assert.Equal(.0625,(cell.NormalX/cell.NormalY).ToDisplayDouble(),8);
            Assert.True(gpu.ApplyWaterDepth2m(basin.CellCenterWorldXMeters(x),z,
                Meter.Create(x==26?.125:.25),null,Fraction.One));
        }
        Assert.False(gpu.ApplyWaterDepth2m(basin.CellCenterWorldXMeters(54),z,
            Meter.Create(.125),null,Fraction.One));
        var state = gpu.ReadBackFullDynamicState();
        Assert.Equal(Meter.Create(.125),state[n+13*side+26].SurfaceDepthMeters);
        Assert.Equal(Meter.Create(.25),state[13*side].SurfaceDepthMeters);
        Assert.Equal(.375,state.Sum(c=>c.SurfaceDepthMeters.Meters().ToDisplayDouble()),8);
    }

    [Fact]
    public void FaultedSlope_PreservesTheSurveyAndVariesStrengthWithoutPaintingAScar()
    {
        // The surveyed 25% slope crosses a narrow fault trace.
        const int count = TileSize * TileSize, width = 6, cells = width * width;
        var survey = new float[4 * cells];
        for (int i = 0; i < cells; ++i)
        {
            survey[i] = 3300 + (i % width - 2) * 4.5f;
            survey[2 * cells + i] = 1; // fully scoured survey, no microrelief
        }
        float[] fault = { 16, 0, 0, 32, 1f/1024, 1, 0, 0.5f, 0.8f, 0, 0, 0, 0, 32, 0, 32 };
        var geology = new RockiesGeologyField(7, (x, _) => Meter.Create(900) +
            (x - Meter.Create(16)) * Fraction.Of(0.25), Meter.Create(2400));
        var cfg = new uint[256];
        PopulatePrepConfig(cfg, TileSize, TileSize, count, 1, width, width,
            0, 0, 0, 1, geology.Seed, geology, 2, 4, 18,
            1, 0, 1, 0, 900, 3300, 2400, -2, -2, 0, 0);

        var data = Prepare(cfg, survey, fault);
        const int axis = 8 * TileSize + 8;
        Assert.Equal(0f, data[F_ZSURF * count + axis], 5);
        Assert.Equal(-3f, data[F_ZSURF * count + axis - 6], 5);
        Assert.True(data[F_ERODF * count + axis] > data[F_ERODF * count + axis - 6]);
        for (int i = 0; i < count; ++i)
        {
            float ground = data[F_ZBED * count + i] + data[F_HREG * count + i];
            Assert.Equal(ground, data[F_ZSURF * count + i]);
        }
    }

    [Fact]
    public void FlatValley_StockSensitivityAndWeatheringAreIndependentOfIntervalPartition()
    {
        // An inherited flat valley floor with no faults or free rock faces.
        // Keep the initial survey and lithology fixed as the cover is stripped.
        const int width = 6, cells = width * width, count = StageBShaderTile.Count;
        const int axis = 8 * TileSize + 8;
        var survey = new float[4 * cells];
        Array.Fill(survey, 2600f, 0, cells);
        Array.Fill(survey, 1f, 2 * cells, cells);
        var geology = new RockiesGeologyField(7, (_, _) => Meter.Create(200), Meter.Create(2400));
        var cfg = new uint[256];
        PopulatePrepConfig(cfg, TileSize, TileSize, count, 1, width, width,
            0, 0, 0, 0, geology.Seed, geology, 2, 4, 18,
            1, 0, 1, 0, 200, 2600, 2400, -2, -2, 0, 0);
        using var tile = new StageBShaderTile();
        tile.Parameters = BuildStepParams(TileSize, TileSize, count, 1, 1, 200, 2400, geology.Seed);
        Array.Fill(tile.U, FlagInBasin | FlagActiveHalo, 0, count);

        float Weather(float cover, int subdivisions)
        {
            cfg[CfgInitialMobileDepth] = BitConverter.SingleToUInt32Bits(cover);
            var prepared = Prepare(cfg, survey, new float[16]);
            Assert.Equal(0f, prepared[F_ZSURF * count + axis], 5);
            Assert.Equal(cover, prepared[F_HREG * count + axis]);
            prepared.CopyTo(tile.F, 0);
            tile.Parameters.BareProduction = .065f/subdivisions;
            float initial = tile.F[F_ZBED * count + axis];
            int steps = 10 * subdivisions;
            var passes = new (uint, uint, uint)[2*steps];
            for (int j=0; j<steps; ++j) passes[2*j] = (22,0,0);
            tile.Run(passes);
            float lowered = initial - tile.F[F_ZBED * count + axis];
            float produced = tile.F[F_HREG * count + axis] - cover;
            Assert.True(lowered > 0 && produced > 0);
            // Mineral dissolution leaves less solid than mechanical breakage.
            Assert.Equal(lowered * 1.35f * .76f, produced, 5);
            Assert.Equal(initial - lowered + cover + produced, tile.F[F_ZSURF * count + axis], 5);
            return lowered;
        }

        float thin = Weather(.10f,1);
        float mean = Weather(.39f,1);
        float thick = Weather(2f,1);
        Assert.True(thin > mean && mean > thick && thick > 0);
        Assert.Equal(mean, Weather(.39f,2), 5);
    }

    [Fact]
    public void TallFreeFace_ReleaseStopsAboveTheExposedToeAndPreservesSolidMass()
    {
        const int n = StageBShaderTile.Count, head = 8*TileSize+8, toe = head+TileSize;
        const float drop = 20.32642f;
        using var tile = new StageBShaderTile();
        tile.Parameters = BuildStepParams(TileSize,TileSize,n,1,1,1125,2400,7);
        tile.Parameters.StrikeCos = 1;
        tile.Parameters.StrikeSin = 0;
        tile.U[head] = tile.U[toe] = FlagInBasin | FlagActiveHalo;
        tile.F[F_ZBED*n+toe] = tile.F[F_ZSURF*n+toe] = -drop;
        tile.F[F_ERODF*n+head] = 1;
        tile.F[F_D50*n+head] = .024f;
        // A 2 m joint is already partly open. A full joint would
        // extend below the support line through the newly exposed toe.
        tile.F[F_JOINTS*n+head] = BitConverter.UInt32BitsToSingle(0x3c003c00);
        tile.F[F_FRACTURE*n+head] = 1.8f;
        tile.Run((22,0,0),(0,0,0));
        double lowered = -tile.F[F_ZBED*n+head];
        double broken = tile.F[F_SEDE*n+head];
        double ulp = MathF.BitIncrement(drop)-drop;
        Assert.InRange(Math.Abs(drop-2*Math.Tan(33*Math.PI/180)-lowered),0,ulp);
        Assert.InRange(lowered-broken,.055,.065);
        double stock = 1.35*(broken+.76*(lowered-broken));
        Assert.InRange(Math.Abs(stock-tile.F[F_HREG*n+head]),0,2*ulp);
    }

    [Fact]
    public void FreshFreeFace_CanReleaseSeveralJointsAfterItsToeIsRemoved()
    {
        const int count = StageBShaderTile.Count, axis = 8*TileSize+8;
        using var tile = new StageBShaderTile();
        tile.Parameters = BuildStepParams(TileSize, TileSize, count, 1, 1, 1350, 2400, 7);
        tile.Parameters.StrikeCos = 1;
        tile.Parameters.StrikeSin = 0;
        Array.Fill(tile.U, FlagInBasin | FlagActiveHalo, 0, count);
        Array.Fill(tile.F, 1f, F_ERODF*count, count);
        Array.Fill(tile.F, .014f, F_D50*count, count);
        // Two 0.5 m joint spacings stored as log2 lengths in half precision.
        tile.F[F_JOINTS*count+axis] = BitConverter.UInt32BitsToSingle(0xbc00bc00);
        tile.Run((22,0,0),(0,0,0));
        float before = tile.F[F_ZBED*count+axis];
        Assert.InRange(before,-.065f,0f);
        tile.F[F_ZBED*count+axis+1] -= 5;
        tile.F[F_ZSURF*count+axis+1] -= 5;
        tile.Run((22,0,0),(0,0,0));
        float cut = before-tile.F[F_ZBED*count+axis];
        Assert.InRange(cut,2.5f,3.7f);
        Assert.True(tile.F[F_HREG*count+axis] > 1.30f*cut);
    }

    private static float[] Prepare(uint[] cfg, float[] survey, float[] segments)
    {
        const int count = StageBShaderTile.Count;
        using var vk = new VulkanComputeDevice();
        const string shader = "stageb_basin_prepare.glsl";
        var pipeline = vk.CompileComputeShader(EmbeddedShaders.Load(shader), 6, 0, shader);
        VulkanComputeDevice.GpuBuffer Upload<T>(T[] data) where T : unmanaged
        {
            var bytes = MemoryMarshal.AsBytes(data.AsSpan());
            return vk.CreateStorageBuffer((ulong)bytes.Length, bytes);
        }
        var buffers = new[]
        {
            Upload(new float[FloatFields * count]),
            Upload(Enumerable.Repeat(FlagInBasin | FlagActiveHalo, count).ToArray()),
            Upload(cfg), Upload(survey), Upload(segments), Upload(new[] { TileHasHalo })
        };
        var set = vk.CreateDescriptorSet(pipeline, buffers);
        vk.ComputeListBegin();
        vk.BindPipeline(pipeline);
        vk.BindDescriptorSet(set);
        vk.Dispatch(1, 1, 1);
        vk.ComputeListEnd();
        vk.SubmitAndSync();
        var data = MemoryMarshal.Cast<byte, float>(vk.BufferGetData(buffers[0]).AsSpan()).ToArray();
        vk.FreeDescriptorSet(set);
        foreach (var buffer in buffers) vk.FreeBuffer(buffer);
        return data;
    }
}
