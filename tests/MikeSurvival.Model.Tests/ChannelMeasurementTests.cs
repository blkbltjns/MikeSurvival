namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public class ChannelMeasurementTests
{
    private static (Meter X, Meter Z, WaterSample Flow) Gauge(LiveFlood flood)
        => flood.Stations.First(s => s.Flow.WaterDepthMeters > Meter.Create(0.08)
            && s.Flow.CurrentSpeedMps > SpeedMps.Mps(Fraction.Of(0.35))
            && s.Flow.DischargeM3PerSec > DischargeM3PerSec.Zero);

    private static (double AreaM2, double FluxM3PerSec)[] Survey(
        TerrainField field, Meter x, Meter z, WaterSample center)
    {
        double u = center.FlowDirX.ToDisplayDouble(), v = center.FlowDirZ.ToDisplayDouble();
        var transects = new List<(double, double)>();
        foreach (int offset in new[] { -6, -3, 0, 3, 6 })
        {
            // Sample the same physical transects in every run. Counterflow
            // subtracts from net transport through the normal to a section.
            double area = 0, flux = 0;
            for (int j = -40; j <= 40; j++)
            {
                var at = field.WaterAt(x + Meter.Create(offset * u - 0.25 * j * v), z + Meter.Create(offset * v + 0.25 * j * u));
                double strip = 0.25 * at.WaterDepthMeters.Meters().ToDisplayDouble();
                area += strip;
                flux += strip * at.CurrentSpeedMps.Mps().ToDisplayDouble()
                    * (u * at.FlowDirX.ToDisplayDouble() + v * at.FlowDirZ.ToDisplayDouble());
            }
            Assert.True(double.IsFinite(flux));
            transects.Add((area, flux));
        }
        return transects.ToArray();
    }

    [Fact]
    public void MovingView_CannotCreateWaterOrChangeCrossSectionOrSignedFlux()
    {
        using var field = TestTerrainCache.CreateWithCachedStageB();
        using var flood = new LiveFlood(field);
        var (x, z, flow) = Gauge(flood);
        var before = Survey(field, x, z, flow);
        double original = WatershedExperiment.AccountedWaterM3(flood.Gpu.ReadBackFullDynamicState());
        // Opposing currents in a wide transect can outweigh the velocity at its gauge.
        Assert.True(before[2].AreaM2 > 0 && Math.Abs(before[2].FluxM3PerSec) > 0.001,
            $"Station cross section and signed discharge {before[2]}");
        foreach (int offset in new[] { 0, 8, 80, -80, 0 })
        {
            field.DynamicWater.UpdateFocus(x + Meter.Create(offset), z, Meter.Create(30), Meter.Create(50));
            Assert.Equal(flow, field.WaterAt(x, z));
            Assert.Equal(before, Survey(field, x, z, flow));
        }
        Assert.Equal(original, WatershedExperiment.AccountedWaterM3(flood.Gpu.ReadBackFullDynamicState()));
    }

    [Fact]
    public void FloodAndAddedWater_ConserveStorageAcrossObserverChanges()
    {
        using var field = TestTerrainCache.CreateWithCachedStageB();
        using var flood = new LiveFlood(field);
        var (x, z, flow) = Gauge(flood);
        var view = field.DynamicWater;
        double Volume() => WatershedExperiment.AccountedWaterM3(flood.Gpu.ReadBackFullDynamicState());
        double original = Volume();
        view.AddWaterVolume(x, z, Meter.Create(3), Meter.Create(0.05));
        double afterPulse = Volume();
        Assert.InRange(afterPulse - original, 1.35, 1.48);
        Assert.True(field.WaterAt(x, z).WaterDepthMeters > flow.WaterDepthMeters);
        var added = Survey(field, x, z, flow);

        var weather = WatershedExperiment.SummerNoon();
        view.UpdateFocus(x + Meter.Create(80), z, Meter.Create(30), Meter.Create(50));
        flood.Advance(1, weather);
        var away = Survey(field, x, z, flow);
        Assert.NotEqual(added[2].AreaM2, away[2].AreaM2);
        view.UpdateFocus(x, z, Meter.Create(30), Meter.Create(50));
        Assert.Equal(away, Survey(field, x, z, flow));
        Assert.InRange(Math.Abs(Volume() - afterPulse), 0, afterPulse * 1e-5);
    }
}
