using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WatershedIntegrationTests
{
    private const int Seed = 20260412;
    private const int Side = 16;
    private const int Count = Side * Side;

    // One 32 m square. The open face is on a rock lip 8 m above the floor.
    private static UnifiedBasinStaticGrid Lake(bool porous = false)
    {
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 8),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: Side,
            gridHeight: Side,
            minElevAslMeters: Meter.Create(2600),
            maxElevAslMeters: Meter.Create(2608),
            pourPointElevAslMeters: Meter.Create(2608),
            outletFaces: [new UnifiedOutletFace(0, -1, 0, null, Meter.Zero)]);
        UnifiedCell2mStatic[] cells = Enumerable.Repeat(
            WatershedExperiment.Bed(2600, regolithDepthMeters: porous ? 1 : 0), Count).ToArray();
        cells[0] = WatershedExperiment.Bed(2608);
        return new UnifiedBasinStaticGrid(descriptor, cells);
    }

    private static UnifiedCell2mDynamic[] Fill(double depthMeters)
    {
        UnifiedCell2mDynamic[] state = Enumerable.Repeat(
            WatershedExperiment.Store(surfaceDepthMeters: depthMeters), Count).ToArray();
        state[0] = UnifiedCell2mDynamic.Dry;
        return state;
    }

    private static RockiesWeatherModel Storm() => new(
        Seed,
        startDayOfYear: Fraction.Of(200),
        startHourOfDay: HourOfDay.Hours(15))
    {
        Override = RockiesWeatherOverride.SummerMonsoonStorm,
    };

    [Fact]
    public void RainVolume_IsIndependentOfStandingWaterAndHydraulicSubdivision()
    {
        using var gpu = new GpuWatershedCompute();
        RockiesWeatherModel weather = Storm();
        double input = WatershedExperiment.ExpectedBilinearRainM3(weather, Side, WorldTimeSeconds.Zero);
        Assert.True(input > 0);
        UnifiedBasinStaticGrid grid = Lake();
        foreach (double depth in new[] { 0.125, 1.0, 1.9998, 2.0, 3.2628, 4.0 })
        {
            gpu.LoadSubBasin(grid, Fill(depth));
            double initial = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            double received = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState()) - initial;
            // Bound error by one depth ULP over the footprint, independent of step count.
            float h = (float)(depth + input / (4 * Count));
            double precisionM3 = 4 * Count * (MathF.BitIncrement(h) - h);
            Assert.InRange(Math.Abs(received - input), 0, precisionM3);
        }
    }

    [Fact]
    public void SaturatedSlope_SeepageFeedsThinFlowWithoutLaunchingAPond()
    {
        // Two exits on a steep two-metre contact. The lower terrace has
        // insufficient head to return liquid to the loaded column.
        const int center = 16 * WatershedExperiment.Side + 16;
        const double soil = 3.033;
        const double grain = 0.023877;
        var basin = new WatershedExperiment((x, z) => (x - 16, z - 16) switch
        {
            (0, 0) => WatershedExperiment.Bed(3121.480, regolithDepthMeters: soil, d50Meters: grain),
            (0, -1) => WatershedExperiment.Bed(3122.631, regolithDepthMeters: 4.924),
            (1, 0) => WatershedExperiment.Bed(3122.775, regolithDepthMeters: 4.342),
            (-1, 0) => WatershedExperiment.Bed(3120.799, regolithDepthMeters: 2.196),
            (0, 1) => WatershedExperiment.Bed(3121.217, regolithDepthMeters: 2.002),
            _ => WatershedExperiment.Bed(3124),
        });
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        using var gpu = new GpuWatershedCompute();
        var changes = new Meter[16];
        foreach (int steps in new[] { 960, 1920 })
        {
            foreach (double pond in new[] { 0.0, 0.011 })
            {
                basin.Initial[center] = WatershedExperiment.Store(surfaceDepthMeters: pond, soilWaterMeters: soil * 0.412);
                basin.Initial[center - 32] = WatershedExperiment.Store(soilWaterMeters: 1.951);
                basin.Initial[center + 1] = WatershedExperiment.Store(soilWaterMeters: 1.690);
                basin.Initial[center - 1] = WatershedExperiment.Store(soilWaterMeters: 0.897);
                basin.Initial[center + 32] = WatershedExperiment.Store(soilWaterMeters: 0.778);
                gpu.LoadSubBasin(basin.Grid, basin.Initial);
                gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero, steps);
                UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
                basin.AssertWaterBalance(end);
                Assert.True(end[center].SurfaceDepthMeters > Meter.Zero);
                Assert.True(end[center - 1].SurfaceDepthMeters > Meter.Zero);
                gpu.PublishResidentHydrology();
                Assert.True(gpu.TryReadBedChanges(Meter.Create(33), Meter.Create(33), changes));
                // The same saturated slope can scour if a pond is initially there.
                if (pond == 0)
                    Assert.All(changes, z => Assert.Equal(Meter.Zero, z));
                else
                    Assert.Contains(changes, z => z < Meter.Zero);
            }
        }
    }

    [Fact]
    public void FirstPondOnDisplacedBed_FillsTheSameLowColumnsAndConservesWater()
    {
        // Translate the survey datum and compensate in every child. These
        // basins have identical current beds despite opposite displacements.
        // A fresh pond covers half the footprint, below the high sill.
        UnifiedBasinStaticGrid grid = Lake();
        var patches = new Dictionary<int, RefinedBedPatch>();
        var initial = new UnifiedCell2mDynamic[Count];
        UnifiedCell2mStatic[] cells = Enumerable.Repeat(WatershedExperiment.Bed(2608), Count).ToArray();
        const int low = 6 * Side + 6;
        const int high = 10 * Side + 10;
        foreach (int i in new[] { low, high })
        {
            double shift = i == low ? -0.25 : 0.25;
            cells[i] = WatershedExperiment.Bed(2600 - shift);
            initial[i] = WatershedExperiment.Store(surfaceDepthMeters: 1.0 / 64);
            BedDeparture[] profile = Enumerable.Range(0, 16).Select(k => new BedDeparture(
                Meter.Create(shift + (k % 4 < 2 ? -1 : 1) / 16.0), Meter.Zero)).ToArray();
            patches.Add(i, new RefinedBedPatch(4, profile));
        }

        // The separate porous pocket must also account for water withdrawn
        // from the surface during the same exchange intervals.
        const int porous = 6 * Side + 10;
        cells[porous] = WatershedExperiment.Bed(2600, regolithDepthMeters: 1);
        initial[porous] = WatershedExperiment.Store(surfaceDepthMeters: 1.0 / 64, soilWaterMeters: 0.125);
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(grid.Descriptor, cells, new RefinedBed(patches)), initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        Assert.True(end[porous].SoilWaterMeters > initial[porous].SoilWaterMeters);
        double error = WatershedExperiment.AccountedWaterM3(end) - WatershedExperiment.AccountedWaterM3(initial);
        Assert.InRange(Math.Abs(error), 0, 4 * (MathF.BitIncrement(0.25f) - 0.25f));

        var depths = new Meter[16];
        foreach (int i in new[] { low, high })
        {
            Assert.True(gpu.TryReadWetDepths(
                grid.Descriptor.CellCenterWorldXMeters(i % Side),
                grid.Descriptor.CellCenterWorldZMeters(i / Side),
                depths));
            for (int k = 0; k < depths.Length; ++k)
                Assert.Equal(Meter.Create(k % 4 < 2 ? 1.0 / 32 : 0), depths[k]);
        }
    }

    [Fact]
    public void PondedInfiltration_SoilGainEqualsLiquidWithdrawal()
    {
        using var gpu = new GpuWatershedCompute();
        var initial = new UnifiedCell2mDynamic[Count];
        initial[0] = UnifiedCell2mDynamic.Dry;
        for (int i = 1; i < Count; i++)
        {
            initial[i] = new UnifiedCell2mDynamic(
                snowWaterEquivalentMeters: Meter.Zero,
                soilWaterMeters: Meter.Create(0.1),
                surfaceDepthMeters: Meter.Create(2),
                cumInfilMeters: Meter.Create(1),
                qxM2PerSec: UnitDischargeM2PerSec.Zero,
                qzM2PerSec: UnitDischargeM2PerSec.Zero,
                canopyStoreMeters: Meter.Zero,
                lossAccumMeters: Meter.Zero);
        }

        gpu.LoadSubBasin(Lake(porous: true), initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        double uptake = 4 * end.Sum(c => (c.SoilWaterMeters + c.LossAccumMeters).Meters().ToDisplayDouble())
            - 4 * (Count - 1) * 0.1;
        double removed = 4 * (Count - 1) * 2 - 4 * end.Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble());
        Assert.True(uptake > 0 && removed > 0);
        Assert.InRange(Math.Abs(removed - uptake), 0, 4 * Count * (MathF.BitIncrement(2) - 2));
    }

    [Fact]
    public void DeepWater_PerturbationStaysBoundedAndMatchesFinerClock()
    {
        using var gpu = new GpuWatershedCompute();
        UnifiedBasinStaticGrid grid = Lake();
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        UnifiedCell2mDynamic[] initial = Fill(4);
        initial[100] = WatershedExperiment.Store(surfaceDepthMeters: 4.001);
        foreach (int requested in new[] { 960, 961 })
        {
            // At 4 m depth the gravity wave speed triggers automatic 2x substep refinement, so both
            // `requested` and `2 * requested` converge to the same state.
            gpu.LoadSubBasin(grid, initial);
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero, requested);
            UnifiedCell2mDynamic[] result = gpu.ReadBackFullDynamicState();
            Assert.All(result.Skip(1), c => Assert.InRange(c.SurfaceDepthMeters.Meters().ToDisplayDouble(), 3.999, 4.001));

            gpu.LoadSubBasin(grid, initial);
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero, 2 * requested);
            Assert.Equal(result, gpu.ReadBackFullDynamicState());
        }
    }

    [Fact]
    public void PlaneChannel_AcceleratesPastTwoMetersPerSecondInEitherAxisAndSign()
    {
        // Uniform depth gives du/dt = g S - g n^2 u^2 / h^(4/3).
        // Both ends are more than one minute of wave travel from the gauge.
        const double slope = 0.006;
        const double depth = 2;
        const int length = 512;
        const int width = 4;
        const int count = length * width;
        double target = WatershedExperiment.ManningTransientSpeedMps(depth, slope);
        using var gpu = new GpuWatershedCompute();
        UnifiedCell2mDynamic[] initial = Enumerable.Repeat(
            WatershedExperiment.Store(surfaceDepthMeters: depth), count).ToArray();
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();

        foreach (bool south in new[] { false, true })
        {
            foreach (int sign in new[] { -1, 1 })
            {
                int w = south ? width : length;
                int outlet = sign > 0 ? count - 1 : 0;
                UnifiedCell2mStatic[] cells = Enumerable.Range(0, count).Select(i =>
                    WatershedExperiment.Bed(2600 - sign * 2 * slope * (south ? i / w : i % w))).ToArray();
                UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
                    id: UnifiedSubBasinId.FromPourPoint(1, 1),
                    originXMeters: Meter.Zero,
                    originZMeters: Meter.Zero,
                    gridWidth: w,
                    gridHeight: count / w,
                    minElevAslMeters: Meter.Create(2590),
                    maxElevAslMeters: Meter.Create(2610),
                    pourPointElevAslMeters: cells[outlet].ElevAslMeters,
                    pourPointCellX: outlet % w,
                    pourPointCellZ: outlet / w,
                    outletFaces: [new UnifiedOutletFace(outlet, south ? 0 : sign, south ? sign : 0, null, Meter.Zero)]);

                foreach (int steps in new[] { 960, 1920 })
                {
                    gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor, cells), initial);
                    gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero, steps);
                    UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
                    UnifiedCell2mDynamic gauge = end[south ? w * (length / 2) + 1 : w + length / 2];
                    double flux = (south ? gauge.QzM2PerSec : gauge.QxM2PerSec).M2PerSec().ToDisplayDouble();
                    double speed = sign * flux / gauge.SurfaceDepthMeters.Meters().ToDisplayDouble();
                    Assert.InRange(Math.Abs(speed - target), 0, target * 0.01);
                    double volume = WatershedExperiment.AccountedWaterM3(end);
                    Assert.InRange(Math.Abs(volume / (4 * count * depth) - 1), 0, 1e-5);
                }
            }
        }
    }

    [Fact]
    public void ConcaveLShapedBasin_AdaptiveGridLevel3CornerTJunction_ConservesWaterMass()
    {
        // L-shaped concave basin on a 16x16 (32 m x 32 m) grid with NE cutout (x >= 8, z < 7) out-of-basin.
        // The aligned 2x2 parent (4 m x 4 m) wet block (x in 6..7, z in 6..7) merges to adaptive level 3;
        // its east edge borders (8, 6) outside the basin and (8, 7) inside the basin at adaptive level 2 (2 m).
        const int side = 16;
        const int count = side * side;
        var cells = new UnifiedCell2mStatic[count];
        var initial = new UnifiedCell2mDynamic[count];
        int inBasinCount = 0;

        for (int z = 0; z < side; z++)
        {
            for (int x = 0; x < side; x++)
            {
                int idx = z * side + x;
                bool inBasin = !(x >= 8 && z < 7);
                cells[idx] = new UnifiedCell2mStatic(
                    Meter.Create(2600.0),
                    Meter.Zero,
                    Fraction.Zero,
                    Fraction.One,
                    Fraction.Zero,
                    Fraction.Zero,
                    Fraction.One,
                    LeafAreaIndex.Zero,
                    Meter.Zero,
                    inBasin,
                    Meter.Create(0.025));
                if (inBasin)
                {
                    inBasinCount++;
                    double depth = x < 8 ? 0.20 : 0.1995;
                    initial[idx] = WatershedExperiment.Store(surfaceDepthMeters: depth);
                }
                else
                {
                    initial[idx] = UnifiedCell2mDynamic.Dry;
                }
            }
        }

        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 9),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: side,
            gridHeight: side,
            minElevAslMeters: Meter.Create(2600),
            maxElevAslMeters: Meter.Create(2600),
            pourPointElevAslMeters: Meter.Create(2600),
            pourPointCellX: 0,
            pourPointCellZ: side - 1,
            inBasinCellCount: inBasinCount,
            outletFaces: []);
        var grid = new UnifiedBasinStaticGrid(descriptor, cells);

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(grid, initial);
        double totalBefore = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
        Assert.True(totalBefore > 0.0);

        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);

        var stats = gpu.ReadAdaptiveStats();
        Assert.True(stats.Levels[3] > 0u,
            $"Expected aligned 2x2 parent (4 m) blocks in concave L-shaped basin to merge to adaptive level 3, got [{string.Join(",", stats.Levels)}].");

        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        double totalAfter = WatershedExperiment.AccountedWaterM3(end);
        double relErr = Math.Abs(totalAfter - totalBefore) / totalBefore;
        Assert.True(relErr < 0.0005,
            $"Expected water mass conservation across adaptive level 3/level 2 concave T-junction (< 0.0005), got relErr={relErr} (before={totalBefore}, after={totalAfter}).");
        Assert.All(end, c => Assert.True(
            double.IsFinite(c.QxM2PerSec.M2PerSec().ToDisplayDouble())
            && double.IsFinite(c.QzM2PerSec.M2PerSec().ToDisplayDouble())));
    }
}
