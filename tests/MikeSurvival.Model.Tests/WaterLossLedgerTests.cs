using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WaterLossLedgerTests
{
    private const int Side = 17, Count = Side * Side;
    private const float WinterLoss = 307.375f;

    private static UnifiedBasinStaticGrid Flat(int number, double soil)
    {
        var area = AreaM2.SquareMeters(4 * Count);
        var d = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(number, 3), Meter.Create(number * 100), Meter.Zero, Side, Side,
            WorldGrid.L0Meters, area, area, Count, Side - 1, Side - 1, Meter.Create(2600),
            Meter.Create(2600), Meter.Create(2600));
        return new UnifiedBasinStaticGrid(d, Enumerable.Repeat(WatershedExperiment.Bed(2600, soil), Count).ToArray());
    }

    private static UnifiedCell2mDynamic Water(double soil, double surface, double loss) =>
        new(Meter.Zero, Meter.Create(soil), Meter.Create(surface), Meter.Zero,
            Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Create(loss));

    [Fact]
    public void ShallowOutflow_ClosesAgainstDrawdownAfterWinterDrainage()
    {
        var grid = Flat(1, 0);
        using var gpu = new GpuWatershedCompute();
        // One compact cell has no partner. Its outlet releases small increments
        // over many steps, all charged against a large seasonal loss.
        var initial = Enumerable.Repeat(Water(0, 1.0 / 512, 0), Count).ToArray();
        initial[^1] = Water(0, 1.0 / 512, WinterLoss);
        gpu.LoadSubBasin(grid, initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        var result = gpu.ReadBackFullDynamicState();
        double export = result[^1].LossAccumMeters.Meters().ToDisplayDouble() - WinterLoss;
        double drawdown = initial.Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble())
            - result.Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble());
        double ulp = MathF.BitIncrement(WinterLoss) - WinterLoss;
        Assert.True(drawdown > 10 * ulp);
        Assert.InRange(Math.Abs(drawdown - export), 0, ulp);
        Assert.All(result[..^1], cell => Assert.Equal(Meter.Zero, cell.LossAccumMeters));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DryAtmosphericLoss_PreservesSubUlpIncrementsThroughEvictionAndResume(bool mapped)
    {
        var weather = WatershedExperiment.SummerNoon();
        var grid = Flat(1, 1);
        var extra = Flat(2, 1);
        var start = Enumerable.Range(0, Count).Select(i =>
            Water(0.1875, 0, i % 2 == 0 ? WinterLoss : MathF.BitDecrement(256))).ToArray();
        using var gpu = new GpuWatershedCompute { ExerciseMappedPublication = mapped };
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            gpu.LoadSubBasin(grid, start);
            gpu.AdvanceCanonicalMinutes(9, weather, WorldTimeSeconds.Zero);
            Assert.True(gpu.SaveToDiskCache(path, 20260412, 170, 12, weather.Override, 540));
            gpu.AdvanceCanonicalMinutes(23, weather, WorldTimeSeconds.Seconds(540));
            var continuous = gpu.ReadBackFullDynamicState();
            for (int i = 0; i < Count; ++i)
            {
                var end = continuous[i];
                Assert.Equal(Meter.Zero, end.SurfaceDepthMeters);
                double loss = (end.LossAccumMeters - start[i].LossAccumMeters).Meters().ToDisplayDouble();
                double depletion = (start[i].SoilWaterMeters - end.SoilWaterMeters).Meters().ToDisplayDouble();
                double ulp = MathF.BitIncrement(WinterLoss) - WinterLoss;
                Assert.True(loss > 0);
                Assert.InRange(Math.Abs(depletion - loss), 0, ulp);
            }
            Assert.True(gpu.TryLoadFromDiskCache(path, 20260412, 170, 12, weather.Override,
                Meter.Create(101), Meter.Create(1), out _, out double elapsed));
            gpu.LoadAdditionalSubBasin(extra, start);
            Assert.True(gpu.TrySetPrimaryResidentSubBasin(extra.Descriptor.Id));
            gpu.TrimResidentBasins([grid.Descriptor.Id, extra.Descriptor.Id], 201, 1, 0);
            Assert.False(gpu.HasResidentSubBasin(grid.Descriptor.Id));
            Assert.True(gpu.TrySetPrimaryResidentSubBasin(grid.Descriptor.Id));
            gpu.AdvanceCanonicalMinutes(23, weather, WorldTimeSeconds.Seconds(elapsed));
            Assert.Equal(continuous, gpu.ReadBackFullDynamicState());
            gpu.ResetDynamicStateToZero();
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            Assert.All(gpu.ReadBackFullDynamicState(), cell => Assert.Equal(Meter.Zero, cell.LossAccumMeters));
        }
        finally { File.Delete(path); }
    }
}
