using MikeSurvival.GpuCompute;
using Cell = MikeSurvival.GpuCompute.GpuWatershedCompute.GpuStaticCell;
using Layout = MikeSurvival.GpuCompute.GpuWatershedCompute.TerrainUpload;

namespace MikeSurvival.Model.Tests;

public sealed class WatershedTerrainStorageTests
{
    [Fact]
    public void TerrainWords_KeepEachFloatAndAllVegetationAndRockBits()
    {
        const uint first = 0x3c000001u;
        var cells = new Cell[257];
        for (int i = 0; i < cells.Length; ++i)
            cells[i] = new Cell
            {
                Elev = MathF.BitIncrement(2510f + i),
                Regolith = MathF.BitDecrement(0.04f * (i + 1)),
                D50Meters = BitConverter.UInt32BitsToSingle(first + (i == 0 ? 0xffffffu : 0u)),
                PackedBioFlags = ((uint)i << 24) | (i % 3 == 0 ? 0x784512u : 0x1254abu),
                PackedNormShade = ((uint)(i & 1) << 23) | (uint)(i * 253)
            };
        var layout = Layout.Plan(cells);
        Assert.Equal(4, layout.Stride);
        Assert.Equal(4, layout.Palette.Length);
        var words = new uint[4 * cells.Length];
        layout.Pack(cells, words);
        for (int i = 0; i < cells.Length; ++i)
        {
            var c = cells[i];
            uint n = words[4*i+2], flags = words[4*i+3], pair = layout.Palette[n >> 16];
            Assert.Equal(BitConverter.SingleToUInt32Bits(c.Elev), words[4*i]);
            Assert.Equal(BitConverter.SingleToUInt32Bits(c.Regolith), words[4*i+1]);
            Assert.Equal(BitConverter.SingleToUInt32Bits(c.D50Meters), first + (flags & 0xffffffu));
            Assert.Equal(c.PackedNormShade, (n & 65535u) | ((pair >> 24) << 16));
            Assert.Equal(c.PackedBioFlags, (flags & 0xff000000u) | (pair & 0xffffffu));
        }
        cells[0].D50Meters = BitConverter.UInt32BitsToSingle(first + 0x1000000u);
        Assert.Equal(5, Layout.Plan(cells).Stride);
    }

    [Fact]
    public void AllPaletteIndicesAreUsable_AdditionalCombinationFallsBack()
    {
        var cells = new Cell[65537];
        for (int i = 0; i < 65536; ++i) cells[i].PackedBioFlags = (uint)i;
        var layout = Layout.Plan(cells);
        Assert.Equal(4, layout.Stride);
        Assert.Equal(65536, layout.Palette.Length);
        cells[^1].PackedBioFlags = 65536;
        Assert.Equal(5, Layout.Plan(cells).Stride);
    }
}

[Collection("VulkanGpu")]
public sealed class WatershedTerrainFlowTests
{
    [Fact]
    public void EditedSurveyedPool_AgreesAcrossTerrainLayoutsAndDisplay()
    {
        // One isolated dry corner has a coarse boulder pavement in the
        // wide-range case. The two ponds must evolve identically.
        var weather = WatershedExperiment.SummerNoon();
        using var gpu = new GpuWatershedCompute();
        (UnifiedCell2mDynamic[] State, Meter[] Wet, byte[] View, long Bytes) Pool(bool wide)
        {
            var e = new WatershedExperiment((x,z) => new UnifiedCell2mStatic(
                Meter.Create(z == 15 && x is 15 or 16 ? 2800 : 2802), Meter.Create(0.4),
                Fraction.Zero, Fraction.One, Fraction.Zero, Fraction.Of((x % 4) * 0.2),
                Fraction.Of(0.6), LeafAreaIndex.Of(2), Meter.Create(0.2), true,
                Meter.Create(wide && x == 31 && z == 31 ? 0.4 : 0.025)));
            var survey = new Dictionary<int,RefinedBedPatch>();
            foreach (int x in new[] {16, 15})
            {
                int i = 32 * 15 + x;
                int n = x == 16 ? 8 : 4;
                var data = Enumerable.Range(0,n*n).Select(k =>
                    new BedDeparture(Meter.Create(k / n < n/2 ? 0.01 : -0.01), Meter.Zero)).ToArray();
                survey.Add(i,new RefinedBedPatch(n,data));
                e.Initial[i] = WatershedExperiment.Store(0.03);
            }
            var grid = new UnifiedBasinStaticGrid(e.Grid.Descriptor, e.Grid.Cells, new RefinedBed(survey));
            gpu.LoadSubBasin(grid,e.Initial);
            long bytes = gpu.AllocatedVramBytes;
            Assert.True(gpu.UploadTerrainDelta2m(Meter.Create(31), Meter.Create(31), Meter.Create(0.0125)));
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            var end = gpu.ReadBackFullDynamicState();
            e.AssertWaterBalance(end);
            var wet = new Meter[16];
            Assert.True(gpu.TryReadWetDepths(Meter.Create(33),Meter.Create(31),wet));
            Assert.True(wet[12] > wet[0]);
            Assert.True(end[32*15+16].SurfaceDepthMeters > end[32*15+15].SurfaceDepthMeters);
            return (end,wet,gpu.PackClipmap256Snapshot(32,32,1).Rgba16fBytes,bytes);
        }
        var compact = Pool(false);
        var full = Pool(true);
        Assert.True(compact.Bytes < full.Bytes);
        Assert.Equal(compact.State, full.State);
        Assert.Equal(compact.Wet, full.Wet);
        Assert.Equal(compact.View, full.View);
    }
}
