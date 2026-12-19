using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class CoupledWatershedWeatherTests
{
    [Fact]
    public void OpposingSlopes_SpringSunFeedsValleyRunoffWhileWinterSnowSublimates()
    {
        // Two 1:2 slopes drain to a common bed at the tile boundary (+Z is south, so z < 16 faces south
        // with positive normalZFrac and z >= 16 faces north with negative normalZFrac).
        // Snow is the sole initial water supply and both runs start at rest.
        using var gpu = new GpuWatershedCompute();
        var basin = new WatershedExperiment((_, z) => WatershedExperiment.Bed(
            elevAslMeters: 2500 + Math.Abs(z - 15.5),
            normalZFrac: z < 16 ? 1 / Math.Sqrt(5) : -1 / Math.Sqrt(5)));
        Array.Fill(basin.Initial, WatershedExperiment.Store(snowWaterEquivalentMeters: 0.12));

        UnifiedCell2mDynamic[] Run(int day, int hour, RockiesWeatherOverride forcing)
        {
            var weather = new RockiesWeatherModel(
                20260412,
                startDayOfYear: Fraction.Of(day),
                startHourOfDay: HourOfDay.Hours(hour))
            {
                Override = forcing,
            };
            gpu.LoadSubBasin(basin.Grid, basin.Initial);
            gpu.AdvanceCanonicalMinutes(30, weather, WorldTimeSeconds.Zero);
            UnifiedCell2mDynamic[] state = gpu.ReadBackFullDynamicState();
            basin.AssertWaterBalance(state);
            return state;
        }

        UnifiedCell2mDynamic[] winter = Run(20, 2, RockiesWeatherOverride.FreezingNight);
        UnifiedCell2mDynamic[] spring = Run(140, 12, RockiesWeatherOverride.ClearWarm);
        double SouthSnow(UnifiedCell2mDynamic[] cells) => cells.Take(cells.Length / 2)
            .Average(c => c.SnowWaterEquivalentMeters.Meters().ToDisplayDouble());
        double north = spring.Skip(spring.Length / 2)
            .Average(c => c.SnowWaterEquivalentMeters.Meters().ToDisplayDouble());

        Assert.True(SouthSnow(spring) < north && north < SouthSnow(winter));
        Assert.True(winter.Sum(c => c.LossAccumMeters.Meters().ToDisplayDouble()) > 0);
        Assert.All(winter, c => Assert.Equal(Meter.Zero, c.SurfaceDepthMeters));
        Assert.True(spring[WatershedExperiment.CellIndex(16, 15)].SurfaceDepthMeters > Meter.Create(0.001));
        Assert.True(spring[WatershedExperiment.CellIndex(16, 10)].QzM2PerSec > UnitDischargeM2PerSec.Zero);
        Assert.True(spring[WatershedExperiment.CellIndex(16, 20)].QzM2PerSec < UnitDischargeM2PerSec.Zero);
    }
}
