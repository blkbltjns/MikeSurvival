using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WaterLossLedgerTests
{
    private const int Side = 17, Count = Side * Side;
    private const float WinterLossMeters = 307.375f;

    private static UnifiedBasinStaticGrid Flat(int number, double regolithDepthMeters)
    {
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(number, 3),
            originXMeters: Meter.Create(number * 100),
            originZMeters: Meter.Zero,
            gridWidth: Side,
            gridHeight: Side,
            minElevAslMeters: Meter.Create(2600),
            maxElevAslMeters: Meter.Create(2600),
            pourPointElevAslMeters: Meter.Create(2600),
            pourPointCellX: Side - 1,
            pourPointCellZ: Side - 1);
        return new UnifiedBasinStaticGrid(
            descriptor,
            Enumerable.Repeat(WatershedExperiment.Bed(2600, regolithDepthMeters), Count).ToArray());
    }

    [Fact]
    public void ShallowOutflow_ClosesAgainstDrawdownAfterWinterDrainage()
    {
        UnifiedBasinStaticGrid grid = Flat(1, 0);
        using var gpu = new GpuWatershedCompute();
        // A 17x17 grid has 289 cells (odd count), so the trailing outlet cell sits unpaired in packed
        // storage and releases small increments charged directly against a large seasonal loss ledger.
        UnifiedCell2mDynamic[] initial = Enumerable.Repeat(
            WatershedExperiment.Store(surfaceDepthMeters: 1.0 / 512), Count).ToArray();
        initial[^1] = WatershedExperiment.Store(surfaceDepthMeters: 1.0 / 512, lossAccumMeters: WinterLossMeters);

        gpu.LoadSubBasin(grid, initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] result = gpu.ReadBackFullDynamicState();

        double exportMeters = result[^1].LossAccumMeters.Meters().ToDisplayDouble() - WinterLossMeters;
        double drawdownMeters = initial.Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble())
            - result.Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble());
        double ulpMeters = MathF.BitIncrement(WinterLossMeters) - WinterLossMeters;
        Assert.True(drawdownMeters > 10 * ulpMeters);
        Assert.InRange(Math.Abs(drawdownMeters - exportMeters), 0, ulpMeters);
        Assert.All(result[..^1], cell => Assert.Equal(Meter.Zero, cell.LossAccumMeters));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DryAtmosphericLoss_PreservesSubUlpIncrementsThroughEvictionAndResume(bool mapped)
    {
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        UnifiedBasinStaticGrid grid = Flat(1, 1);
        UnifiedBasinStaticGrid extra = Flat(2, 1);
        // MathF.BitDecrement(256) sits just below the 2^8 float32 exponent boundary where ULP doubles,
        // exercising sub-ULP residual preservation across both exponent steps.
        UnifiedCell2mDynamic[] start = Enumerable.Range(0, Count).Select(i =>
            WatershedExperiment.Store(
                soilWaterMeters: 0.1875,
                lossAccumMeters: i % 2 == 0 ? WinterLossMeters : MathF.BitDecrement(256f))).ToArray();
        double ulpMeters = MathF.BitIncrement(WinterLossMeters) - WinterLossMeters;

        using var gpu = new GpuWatershedCompute { ExerciseMappedPublication = mapped };
        using var cacheFile = new TempCacheFile();

        gpu.LoadSubBasin(grid, start);
        gpu.AdvanceCanonicalMinutes(9, weather, WorldTimeSeconds.Zero);
        Assert.True(gpu.SaveToDiskCache(cacheFile, 20260412, 170, 12, weather.Override, 540));
        gpu.AdvanceCanonicalMinutes(23, weather, WorldTimeSeconds.Seconds(540));
        UnifiedCell2mDynamic[] continuous = gpu.ReadBackFullDynamicState();
        for (int i = 0; i < Count; ++i)
        {
            UnifiedCell2mDynamic end = continuous[i];
            Assert.Equal(Meter.Zero, end.SurfaceDepthMeters);
            double lossMeters = (end.LossAccumMeters - start[i].LossAccumMeters).Meters().ToDisplayDouble();
            double depletionMeters = (start[i].SoilWaterMeters - end.SoilWaterMeters).Meters().ToDisplayDouble();
            Assert.True(lossMeters > 0);
            Assert.InRange(Math.Abs(depletionMeters - lossMeters), 0, ulpMeters);
        }

        Meter gridOriginCenterX = grid.Descriptor.CellCenterWorldXMeters(0);
        Meter gridOriginCenterZ = grid.Descriptor.CellCenterWorldZMeters(0);
        double extraCenterX = extra.Descriptor.CellCenterWorldXMeters(0).Meters().ToDisplayDouble();
        double extraCenterZ = extra.Descriptor.CellCenterWorldZMeters(0).Meters().ToDisplayDouble();

        Assert.True(gpu.TryLoadFromDiskCache(cacheFile, 20260412, 170, 12, weather.Override,
            gridOriginCenterX, gridOriginCenterZ, out _, out double elapsedSeconds));
        gpu.LoadAdditionalSubBasin(extra, start);
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(extra.Descriptor.Id));
        gpu.TrimResidentBasins([grid.Descriptor.Id, extra.Descriptor.Id], extraCenterX, extraCenterZ, 0);
        Assert.False(gpu.HasResidentSubBasin(grid.Descriptor.Id));
        Assert.True(gpu.TrySetPrimaryResidentSubBasin(grid.Descriptor.Id));
        gpu.AdvanceCanonicalMinutes(23, weather, WorldTimeSeconds.Seconds(elapsedSeconds));
        Assert.Equal(continuous, gpu.ReadBackFullDynamicState());

        gpu.ResetDynamicStateToZero();
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        Assert.All(gpu.ReadBackFullDynamicState(), cell => Assert.Equal(Meter.Zero, cell.LossAccumMeters));
    }

    [Fact]
    public void IsolatedPools_TheSameWaterLeavesTheSurfaceAndEntersThePores()
    {
        const int side = WatershedExperiment.Side;
        // Four rock-walled pools have no lateral pathways. The starting soil
        // water depths are exactly representable. All have 5 mm pore space.
        double[] initialSoilStoresMeters = [0.125, 0.25, 0.5, 1.0];
        double porosityFrac = UnifiedWatershedConstants.ThetaEFrac.ToDisplayDouble();
        var basin = new WatershedExperiment((x, z) => z == 12 && x % 8 == 4
            ? WatershedExperiment.Bed(2800, (initialSoilStoresMeters[x / 8] + 0.005) / porosityFrac)
            : WatershedExperiment.Bed(2802));

        int Index(int j) => 12 * side + j * 8 + 4;
        for (int j = 0; j < initialSoilStoresMeters.Length; j++)
            basin.Initial[Index(j)] = WatershedExperiment.Store(
                surfaceDepthMeters: 0.015625,
                soilWaterMeters: initialSoilStoresMeters[j]);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(basin.Grid, basin.Initial);
        gpu.AdvanceCanonicalMinutes(3, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();

        double worstResidualMeters = 0d;
        for (int j = 0; j < initialSoilStoresMeters.Length; j++)
        {
            UnifiedCell2mDynamic c = end[Index(j)];
            double infiltratedMeters = c.CumInfilMeters.Meters().ToDisplayDouble();
            double leftSurfaceMeters = (basin.Initial[Index(j)].SurfaceDepthMeters - c.SurfaceDepthMeters).Meters().ToDisplayDouble();
            double reachedPoresMeters = (c.SoilWaterMeters + c.LossAccumMeters).Meters().ToDisplayDouble() - initialSoilStoresMeters[j];
            Assert.True(infiltratedMeters > 0 && leftSurfaceMeters > 0 && reachedPoresMeters > 0);
            worstResidualMeters = Math.Max(worstResidualMeters, Math.Max(
                Math.Abs(infiltratedMeters - leftSurfaceMeters),
                Math.Abs(infiltratedMeters - reachedPoresMeters)));
        }

        basin.AssertWaterBalance(end);
        // Check each ledger separately so opposite rounding errors cannot cancel.
        Assert.InRange(worstResidualMeters, 0, 1e-6);
    }
}
