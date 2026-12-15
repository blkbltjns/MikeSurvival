using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class DivergingBedloadTests
{
    [Theory]
    // At the crest only grain resistance contributes to entrainment.
    [InlineData(0.01,0.0005,false)]
    [InlineData(0.025,0.0005,true)]
    [InlineData(0.01,0.0021,false)]
    [InlineData(0.05,0.0021,true)]
    [InlineData(0.05,0.0005,true,9.0542446e-5f,true)]
    [InlineData(0.05,0.0005,true,9.0542446e-5f / 8)]
    public void FloodedDivide_SeparatesIncipientMotionFromOutwardWaterFlow(double grade,double grainMeters,bool mobile,
        float mobileStock = 0.25f, bool partialCrest = false)
    {
        const int width = 65, height = 17, mid = width / 2, row = height / 2;
        const int count = width * height;
        var area = AreaM2.SquareMeters(4 * count);
        var basin = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(1,1),
            Meter.Create(-1), Meter.Create(-1), width, height, WorldGrid.L0Meters, area, area,
            count, 0, 0, Meter.Create(2844), Meter.Create(2850), Meter.Create(2850));
        var cells = new UnifiedCell2mStatic[count];
        var initial = new UnifiedCell2mDynamic[count];
        // Two identical closed flumes meet on a crest. Only the crest has loose sediment.
        for (int i = 0; i < count; ++i)
        {
            int dx = i % width - mid;
            bool wet = i / width == row && Math.Abs(dx) < mid;
            cells[i] = new UnifiedCell2mStatic(Meter.Create(wet ? 2848 - 2*grade * Math.Abs(dx) : 2850),
                Meter.Create(wet && dx == 0 ? mobileStock : 0), Fraction.Zero, Fraction.One, Fraction.Zero,
                Fraction.Zero, Fraction.One, LeafAreaIndex.Zero, Meter.Zero, true, Meter.Create(grainMeters));
            if (wet)
                initial[i] = new UnifiedCell2mDynamic(Meter.Zero, Meter.Zero, Meter.Create(0.30),
                    Meter.Zero, Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);
        }
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(basin, cells), initial);
        gpu.AdvanceCanonicalMinutes(1, new RockiesWeatherModel(), WorldTimeSeconds.Seconds(0));
        gpu.PublishResidentHydrology();
        double Change(int x)
        {
            Assert.True(gpu.TrySampleMeanBedDeltaMeters(basin.CellCenterWorldXMeters(x),
                basin.CellCenterWorldZMeters(row), out var dz));
            return dz.Meters().ToDisplayDouble();
        }
        var state = gpu.ReadBackFullDynamicState();
        var peak = state[row*width+mid];
        double left = Enumerable.Range(0, mid).Sum(Change);
        double right = Enumerable.Range(mid + 1, mid).Sum(Change);
        double scoured = -Change(mid);
        if (!mobile)
        {
            // The gentler flume is still draining at one minute. In the
            // steeper experiment the early flood can already have receded.
            Assert.True(peak.QxM2PerSec > Fraction.Zero);
            Assert.True(state[row*width+mid-1].QxM2PerSec < Fraction.Zero);
            Assert.Equal(0,scoured);
            Assert.Equal(0,left);
            Assert.Equal(0,right);
            return;
        }
        Assert.True(left > 0 && right > 0, $"Deposits on either side of the crest were {left} and {right} m. h={peak.SurfaceDepthMeters} q={peak.QxM2PerSec}.");
        if (mobileStock < grainMeters)
        {
            // Residual mobile cover from the exhausted stock of a storm column.
            var fine = new Meter[16];
            Assert.True(gpu.TryReadBedChanges(basin.CellCenterWorldXMeters(mid),
                basin.CellCenterWorldZMeters(row), fine));
            // The outer columns drain down the flanks first. The middle two
            // start level and can retain some cover after the pulse recedes.
            for (int k = 0; k < fine.Length; k++)
            {
                double cut = -fine[k].Meters().ToDisplayDouble();
                if (partialCrest && (k % 4 == 1 || k % 4 == 2))
                    Assert.True(cut > 0 && cut < mobileStock, $"Interior cut {cut} m at lane {k}.");
                else
                    Assert.Equal((double)mobileStock, cut);
            }
            if (!partialCrest)
            {
                Assert.Equal((double)mobileStock, scoured);
                Assert.Equal(Meter.Zero, peak.SoilWaterMeters);
            }
            else
            {
                Assert.True(scoured > mobileStock / 2 && scoured < mobileStock);
                Assert.True(peak.SoilWaterMeters >= Meter.Zero);
            }
        }
        Assert.InRange(scoured, 0, mobileStock);
        Assert.InRange(Math.Abs(left + right - scoured) / scoured, 0, 1e-5);
    }
}
