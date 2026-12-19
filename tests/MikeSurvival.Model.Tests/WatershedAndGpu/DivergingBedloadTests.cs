using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class DivergingBedloadTests
{
    public enum CrestScourMode
    {
        Immobile,
        AbundantStock,
        PartialExhaustion,
        FullExhaustion,
    }

    // Thin sand veneer (0.0905 mm, well below the 0.5 mm grain diameter) sized so one 1-minute storm pulse
    // strips the sloped outer crest lanes while leaving residual cover on the level interior lanes;
    // one-eighth of that stock (~0.0113 mm) exhausts all 16 subcells completely.
    private const float ThinVeneerMeters = 9.0542446e-5f;

    [Theory]
    // At the crest only grain resistance contributes to entrainment.
    [InlineData(0.01, 0.0005, CrestScourMode.Immobile, 0.25f)]
    [InlineData(0.025, 0.0005, CrestScourMode.AbundantStock, 0.25f)]
    [InlineData(0.01, 0.0021, CrestScourMode.Immobile, 0.25f)]
    [InlineData(0.05, 0.0021, CrestScourMode.AbundantStock, 0.25f)]
    [InlineData(0.05, 0.0005, CrestScourMode.PartialExhaustion, ThinVeneerMeters)]
    [InlineData(0.05, 0.0005, CrestScourMode.FullExhaustion, ThinVeneerMeters / 8f)]
    public void FloodedDivide_SeparatesIncipientMotionFromOutwardWaterFlow(
        double grade,
        double grainMeters,
        CrestScourMode mode,
        float mobileStockMeters)
    {
        const int width = 65;
        const int height = 17;
        const int mid = width / 2;
        const int row = height / 2;
        const int count = width * height;
        UnifiedSubBasinDescriptor basin = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 1),
            originXMeters: Meter.Create(-1),
            originZMeters: Meter.Create(-1),
            gridWidth: width,
            gridHeight: height,
            minElevAslMeters: Meter.Create(2844),
            maxElevAslMeters: Meter.Create(2850),
            pourPointElevAslMeters: Meter.Create(2850));

        var cells = new UnifiedCell2mStatic[count];
        var initial = new UnifiedCell2mDynamic[count];
        // Two identical closed flumes meet on a crest. Only the crest has loose sediment.
        for (int i = 0; i < count; ++i)
        {
            int dx = i % width - mid;
            bool wet = i / width == row && Math.Abs(dx) < mid;
            cells[i] = WatershedExperiment.Bed(
                elevAslMeters: wet ? 2848 - 2 * grade * Math.Abs(dx) : 2850,
                regolithDepthMeters: wet && dx == 0 ? mobileStockMeters : 0,
                d50Meters: grainMeters);
            if (wet)
                initial[i] = WatershedExperiment.Store(surfaceDepthMeters: 0.30);
        }

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(basin, cells), initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();

        double Change(int x)
        {
            Assert.True(gpu.TrySampleMeanBedDeltaMeters(
                basin.CellCenterWorldXMeters(x),
                basin.CellCenterWorldZMeters(row),
                out Meter dz));
            return dz.Meters().ToDisplayDouble();
        }

        UnifiedCell2mDynamic[] state = gpu.ReadBackFullDynamicState();
        UnifiedCell2mDynamic peak = state[row * width + mid];
        double left = Enumerable.Range(0, mid).Sum(Change);
        double right = Enumerable.Range(mid + 1, mid).Sum(Change);
        double scoured = -Change(mid);

        if (mode == CrestScourMode.Immobile)
        {
            // QxM2PerSec is stored on each parent's staggered east face: peak.QxM2PerSec drains
            // east off the crest (+x), while cell (mid - 1)'s east face drains west (-x).
            // The gentler flume is still draining at one minute; steeper cases can recede sooner.
            Assert.True(peak.QxM2PerSec > UnitDischargeM2PerSec.Zero);
            Assert.True(state[row * width + mid - 1].QxM2PerSec < UnitDischargeM2PerSec.Zero);
            Assert.Equal(0, scoured);
            Assert.Equal(0, left);
            Assert.Equal(0, right);
            return;
        }

        Assert.True(left > 0 && right > 0,
            $"Deposits on either side of the crest were {left} and {right} m. h={peak.SurfaceDepthMeters} q={peak.QxM2PerSec}.");

        if (mode is CrestScourMode.PartialExhaustion or CrestScourMode.FullExhaustion)
        {
            bool partialCrest = mode == CrestScourMode.PartialExhaustion;
            var fine = new Meter[16];
            Assert.True(gpu.TryReadBedChanges(
                basin.CellCenterWorldXMeters(mid),
                basin.CellCenterWorldZMeters(row),
                fine));
            // The outer columns drain down the flanks first. The middle two
            // start level and retain some cover when only partially exhausted.
            for (int k = 0; k < fine.Length; k++)
            {
                double cut = -fine[k].Meters().ToDisplayDouble();
                if (partialCrest && (k % 4 == 1 || k % 4 == 2))
                    Assert.True(cut > 0 && cut < mobileStockMeters, $"Interior cut {cut} m at lane {k}.");
                else
                    Assert.Equal((double)mobileStockMeters, cut);
            }

            if (partialCrest)
            {
                Assert.True(scoured > mobileStockMeters / 2 && scoured < mobileStockMeters);
                Assert.True(peak.SoilWaterMeters >= Meter.Zero);
            }
            else
            {
                Assert.Equal((double)mobileStockMeters, scoured);
                Assert.Equal(Meter.Zero, peak.SoilWaterMeters);
            }
        }

        Assert.InRange(scoured, 0, mobileStockMeters);
        Assert.InRange(Math.Abs(left + right - scoured) / scoured, 0, 1e-5);
    }
}
