using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WatershedTerrainFlowTests
{
    [Fact]
    public void EditedSurveyedPool_AgreesAcrossTerrainLayoutsAndDisplay()
    {
        // One isolated dry corner has a coarse boulder pavement in the
        // wide-range case. The two ponds must evolve identically.
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        using var gpu = new GpuWatershedCompute();

        (UnifiedCell2mDynamic[] State, Meter[] Wet, byte[] View, long Bytes) Pool(bool wide)
        {
            var experiment = new WatershedExperiment((x, z) => new UnifiedCell2mStatic(
                Meter.Create(z == 15 && x is 15 or 16 ? 2800 : 2802),
                Meter.Create(0.4),
                Fraction.Zero,
                Fraction.One,
                Fraction.Zero,
                Fraction.Of((x % 4) * 0.2),
                Fraction.Of(0.6),
                LeafAreaIndex.Of(2),
                Meter.Create(0.2),
                true,
                Meter.Create(wide && x == 31 && z == 31 ? 0.4 : 0.025)));
            var survey = new Dictionary<int, RefinedBedPatch>();
            foreach (int x in new[] { 16, 15 })
            {
                int i = 32 * 15 + x;
                int n = x == 16 ? 8 : 4;
                BedDeparture[] data = Enumerable.Range(0, n * n).Select(k =>
                    new BedDeparture(Meter.Create(k / n < n / 2 ? 0.01 : -0.01), Meter.Zero)).ToArray();
                survey.Add(i, new RefinedBedPatch(n, data));
                experiment.Initial[i] = WatershedExperiment.Store(surfaceDepthMeters: 0.03);
            }

            var grid = new UnifiedBasinStaticGrid(experiment.Grid.Descriptor, experiment.Grid.Cells, new RefinedBed(survey));
            gpu.LoadSubBasin(grid, experiment.Initial);
            long bytes = gpu.AllocatedVramBytes;
            Assert.True(gpu.UploadTerrainDelta2m(Meter.Create(31), Meter.Create(31), Meter.Create(0.0125)));
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
            experiment.AssertWaterBalance(end);
            var wet = new Meter[16];
            Assert.True(gpu.TryReadWetDepths(Meter.Create(33), Meter.Create(31), wet));
            Assert.True(wet[12] > wet[0]);
            Assert.True(end[32 * 15 + 16].SurfaceDepthMeters > end[32 * 15 + 15].SurfaceDepthMeters);
            return (end, wet, gpu.PackClipmap256Snapshot(32, 32, 1).Rgba16fBytes, bytes);
        }

        (UnifiedCell2mDynamic[] State, Meter[] Wet, byte[] View, long Bytes) compact = Pool(false);
        (UnifiedCell2mDynamic[] State, Meter[] Wet, byte[] View, long Bytes) full = Pool(true);
        Assert.True(compact.Bytes < full.Bytes);
        Assert.Equal(compact.State, full.State);
        Assert.Equal(compact.Wet, full.Wet);
        Assert.Equal(compact.View, full.View);
    }
}
