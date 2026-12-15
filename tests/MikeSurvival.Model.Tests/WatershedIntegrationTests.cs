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
        var area = AreaM2.SquareMeters(4 * Count);
        var descriptor = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(1, 8), Meter.Zero, Meter.Zero, Side, Side, WorldGrid.L0Meters,
            area, area, Count, 0, 0, Meter.Create(2600), Meter.Create(2608), Meter.Create(2608), outletStepX: -1);
        var cells = Enumerable.Repeat(WatershedExperiment.Bed(2600, porous ? 1 : 0), Count).ToArray();
        cells[0] = WatershedExperiment.Bed(2608);
        return new UnifiedBasinStaticGrid(descriptor, cells);
    }

    private static UnifiedCell2mDynamic[] Fill(double depth)
    {
        var state = Enumerable.Repeat(WatershedExperiment.Store(depth), Count).ToArray();
        state[0] = UnifiedCell2mDynamic.Dry;
        return state;
    }

    private static RockiesWeatherModel Storm() => new(Seed, startDayOfYear: Fraction.Of(200),
        startHourOfDay: HourOfDay.Hours(15)) { Override = RockiesWeatherOverride.SummerMonsoonStorm };

    // A bilinear forcing integrates exactly to its value at the square's centroid.
    // Include precipitation on the lip. The water ledger also includes outflow.
    private static double PrecipitationM3(RockiesWeatherModel weather)
    {
        var pitch = WorldGrid.L6Meters;
        double f = Side / pitch.Meters().ToDisplayDouble();
        double Rate(Meter x, Meter z) => weather.SampleAt(x, z, Meter.Create(2800), WorldTimeSeconds.Zero)
            .PrecipRateMmPerHour.ToDisplayDouble();
        double mean = (1-f)*(1-f)*Rate(Meter.Zero,Meter.Zero)
            + f*(1-f)*(Rate(pitch,Meter.Zero)+Rate(Meter.Zero,pitch)) + f*f*Rate(pitch,pitch);
        return mean * 4 * Count / 60000;
    }

    [Fact]
    public void RainVolume_IsIndependentOfStandingWaterAndHydraulicSubdivision()
    {
        using var gpu = new GpuWatershedCompute();
        var weather = Storm();
        double input = PrecipitationM3(weather);
        Assert.True(input > 0);
        var grid = Lake();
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
            if (depth == 3.2628) Assert.InRange(gpu.LastHydraulicSteps, 961, 1919);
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
        var basin = new WatershedExperiment((x,z) => (x-16,z-16) switch
        {
            (0,0) => WatershedExperiment.Bed(3121.480,soil,d50:grain),
            (0,-1) => WatershedExperiment.Bed(3122.631,4.924),
            (1,0) => WatershedExperiment.Bed(3122.775,4.342),
            (-1,0) => WatershedExperiment.Bed(3120.799,2.196),
            (0,1) => WatershedExperiment.Bed(3121.217,2.002),
            _ => WatershedExperiment.Bed(3124)
        });
        var weather = WatershedExperiment.SummerNoon();
        using var gpu = new GpuWatershedCompute();
        var changes = new Meter[16];
        foreach (int steps in new[] { 960, 1920 })
        foreach (double pond in new[] { 0.0, 0.011 })
        {
            basin.Initial[center] = WatershedExperiment.Store(pond, soil*0.412);
            basin.Initial[center-32] = WatershedExperiment.Store(soil: 1.951);
            basin.Initial[center+1] = WatershedExperiment.Store(soil: 1.690);
            basin.Initial[center-1] = WatershedExperiment.Store(soil: 0.897);
            basin.Initial[center+32] = WatershedExperiment.Store(soil: 0.778);
            gpu.LoadSubBasin(basin.Grid,basin.Initial);
            gpu.AdvanceCanonicalMinutes(1,weather,WorldTimeSeconds.Zero,steps);
            var end = gpu.ReadBackFullDynamicState();
            basin.AssertWaterBalance(end);
            Assert.True(end[center].SurfaceDepthMeters > Meter.Zero);
            Assert.True(end[center-1].SurfaceDepthMeters > Meter.Zero);
            gpu.PublishResidentHydrology();
            Assert.True(gpu.TryReadBedChanges(Meter.Create(33),Meter.Create(33),changes));
            // The same saturated slope can scour if a pond is initially there.
            if (pond == 0) Assert.All(changes,z => Assert.Equal(Meter.Zero,z));
            else Assert.Contains(changes,z => z < Meter.Zero);
        }
    }

    [Fact]
    public void FirstPondOnDisplacedBed_FillsTheSameLowColumnsAndConservesWater()
    {
        // Translate the survey datum and compensate in every child. These
        // basins have identical current beds despite opposite displacements.
        // A fresh pond covers half the footprint, below the high sill.
        var grid = Lake();
        var patches = new Dictionary<int, RefinedBedPatch>();
        var initial = new UnifiedCell2mDynamic[Count];
        var cells = Enumerable.Repeat(WatershedExperiment.Bed(2608), Count).ToArray();
        const int low = 6 * Side + 6, high = 10 * Side + 10;
        foreach (int i in new[] { low, high })
        {
            double shift = i == low ? -0.25 : 0.25;
            cells[i] = WatershedExperiment.Bed(2600 - shift);
            initial[i] = WatershedExperiment.Store(1.0 / 64);
            var profile = Enumerable.Range(0, 16).Select(k => new BedDeparture(
                Meter.Create(shift + (k % 4 < 2 ? -1 : 1) / 16.0), Meter.Zero)).ToArray();
            patches.Add(i, new RefinedBedPatch(4, profile));
        }
        // The separate porous pocket must also account for water withdrawn
        // from the surface during the same exchange intervals.
        const int porous = 6 * Side + 10;
        cells[porous] = WatershedExperiment.Bed(2600, 1);
        initial[porous] = WatershedExperiment.Store(1.0 / 64, soil: 0.125);
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(new UnifiedBasinStaticGrid(grid.Descriptor, cells, new RefinedBed(patches)), initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();
        var end = gpu.ReadBackFullDynamicState();
        Assert.True(end[porous].SoilWaterMeters > initial[porous].SoilWaterMeters);
        double error = WatershedExperiment.AccountedWaterM3(end) - WatershedExperiment.AccountedWaterM3(initial);
        Assert.InRange(Math.Abs(error), 0, 4 * (MathF.BitIncrement(0.25f) - 0.25f));
        var h = new Meter[16];
        foreach (int i in new[] { low, high })
        {
            Assert.True(gpu.TryReadWetDepths(grid.Descriptor.CellCenterWorldXMeters(i % Side),
                grid.Descriptor.CellCenterWorldZMeters(i / Side), h));
            for (int k = 0; k < h.Length; ++k)
                Assert.Equal(Meter.Create(k % 4 < 2 ? 1.0 / 32 : 0), h[k]);
        }
    }

    [Fact]
    public void PondedInfiltration_SoilGainEqualsLiquidWithdrawal()
    {
        using var gpu = new GpuWatershedCompute();
        var initial = Fill(2);
        for (int i = 1; i < Count; i++)
            initial[i] = new UnifiedCell2mDynamic(Meter.Zero, Meter.Create(0.1), Meter.Create(2),
                Meter.Create(1), Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);
        gpu.LoadSubBasin(Lake(porous: true), initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        var end = gpu.ReadBackFullDynamicState();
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
        var grid = Lake();
        var weather = WatershedExperiment.SummerNoon();
        var initial = Fill(4);
        initial[100] = WatershedExperiment.Store(4.001);
        foreach (int requested in new[] { 960, 961 })
        {
            gpu.LoadSubBasin(grid, initial);
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero, requested);
            var result = gpu.ReadBackFullDynamicState();
            Assert.All(result.Skip(1), c => Assert.InRange(c.SurfaceDepthMeters.Meters().ToDisplayDouble(), 3.999, 4.001));
            gpu.LoadSubBasin(grid, initial);
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero, 2 * requested);
            Assert.Equal(result, gpu.ReadBackFullDynamicState());
        }
    }

    [Fact]
    public void PlaneChannel_AcceleratesPastTwoMetersPerSecondInEitherAxisAndSign()
    {
        // Uniform depth gives du/dt = g S - g n² u² / h^(4/3).
        // Both ends are more than one minute of wave travel from the gauge.
        const double slope = 0.006, depth = 2;
        const int length = 512, width = 4, count = length * width;
        double roughness = UnifiedWatershedConstants.ManningN.N().ToDisplayDouble();
        double gravity = UnifiedWatershedConstants.GravityMps2.ToDisplayDouble();
        double terminal = Math.Pow(depth, 2.0 / 3) * Math.Sqrt(slope) / roughness;
        double target = terminal * Math.Tanh(gravity * slope * 60 / terminal);
        var area = AreaM2.SquareMeters(4 * count);
        using var gpu = new GpuWatershedCompute();
        var initial = Enumerable.Repeat(WatershedExperiment.Store(depth), count).ToArray();
        var weather = WatershedExperiment.SummerNoon();
        foreach (bool south in new[] { false, true })
        foreach (int sign in new[] { -1, 1 })
        {
            int w = south ? width : length, outlet = sign > 0 ? count - 1 : 0;
            var cells = Enumerable.Range(0, count).Select(i =>
                WatershedExperiment.Bed(2600 - sign * 2 * slope * (south ? i / w : i % w))).ToArray();
            var descriptor = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(1, 1), Meter.Zero, Meter.Zero, w, count / w, WorldGrid.L0Meters,
                area, area, count, outlet % w, outlet / w, Meter.Create(2590), Meter.Create(2610),
                cells[outlet].ElevAslMeters, outletStepX: south ? 0 : sign, outletStepZ: south ? sign : 0);
            foreach (int steps in new[] { 960, 1920 })
            {
                gpu.LoadSubBasin(new UnifiedBasinStaticGrid(descriptor, cells), initial);
                gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero, steps);
                var end = gpu.ReadBackFullDynamicState();
                var gauge = end[south ? w * (length / 2) + 1 : w + length / 2];
                double flux = (south ? gauge.QzM2PerSec : gauge.QxM2PerSec).ToDisplayDouble();
                double speed = sign * flux / gauge.SurfaceDepthMeters.Meters().ToDisplayDouble();
                Assert.InRange(Math.Abs(speed - target), 0, target * 0.01);
                double volume = WatershedExperiment.AccountedWaterM3(end);
                Assert.InRange(Math.Abs(volume / (4 * count * depth) - 1), 0, 1e-5);
            }
        }
    }

    [Fact]
    public void OneTileLake_AfterRefinementReloadsAndContinuesExactly()
    {
        using var gpu = new GpuWatershedCompute();
        var state = Fill(3.1);
        state[100] = WatershedExperiment.Store(3.6);
        var weather = Storm();
        gpu.LoadSubBasin(Lake(), state);
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
            Assert.Equal(1920, gpu.LastHydraulicSteps);
            Assert.True(gpu.SaveToDiskCache(path, Seed, 200, 15, weather.Override, 60));
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
            Assert.Equal(960, gpu.LastHydraulicSteps);
            var reference = gpu.ReadBackFullDynamicState();
            Assert.True(gpu.TryLoadFromDiskCache(path, Seed, 200, 15, weather.Override,
                Meter.Zero, Meter.Zero, out _, out double seconds));
            Assert.Equal(60, seconds);
            gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(seconds));
            Assert.Equal(reference, gpu.ReadBackFullDynamicState());
        }
        finally { File.Delete(path); }
    }
}
