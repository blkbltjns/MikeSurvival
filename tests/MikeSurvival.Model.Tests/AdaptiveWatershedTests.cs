using MikeSurvival.GpuCompute;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class AdaptiveWatershedTests(ITestOutputHelper output)
{
    private const int Seed = 20260412;
    private const double SolidArea = 0.5 * 0.5 * (1.0 - 0.35);

    private static double BilinearRainM3(RockiesWeatherModel weather, int side, WorldTimeSeconds startTime)
    {
        var pitch = WorldGrid.L6Meters;
        double f = side / pitch.Meters().ToDisplayDouble();
        double Rate(Meter x, Meter z) => weather.SampleAt(x, z, Meter.Create(2800), startTime)
            .PrecipRateMmPerHour.ToDisplayDouble();
        double mean = (1 - f) * (1 - f) * Rate(Meter.Zero, Meter.Zero)
            + f * (1 - f) * (Rate(pitch, Meter.Zero) + Rate(Meter.Zero, pitch))
            + f * f * Rate(pitch, pitch);
        return mean * 4.0 * side * side / 60000.0;
    }

    private static double[] ReadAllBedChanges(GpuWatershedCompute gpu, UnifiedBasinStaticGrid grid)
    {
        var basin = grid.Descriptor;
        var values = new double[grid.Count * 16];
        var changes = new Meter[16];
        for (int i = 0; i < grid.Count; i++)
        {
            int logical = grid.Logical(i);
            Meter x = basin.CellCenterWorldXMeters(logical % grid.GridWidth);
            Meter z = basin.CellCenterWorldZMeters(logical / grid.GridWidth);
            Assert.True(gpu.TryReadBedChanges(x, z, changes));
            for (int k = 0; k < 16; k++)
                values[16 * i + k] = changes[k].Meters().ToDisplayDouble();
        }
        return values;
    }

    [Fact]
    public void DisconnectedPond_CannotChangeFlowOrSedimentOnTheFarSideOfADryCrest()
    {
        // Two wave fronts in separate pools. The 8 m wide crest remains
        // dry, and its unsaturated cover cannot transmit groundwater.
        const int width = 54, height = 27, count = width * height;
        var area = AreaM2.SquareMeters(count * 4);
        var descriptor = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(0, 0),
            Meter.Create(-27), Meter.Create(-27), width, height, WorldGrid.L0Meters, area, area,
            count, 0, 0, Meter.Create(2500), Meter.Create(2501), Meter.Create(2500.9), outflowCells: []);
        var ground = new UnifiedCell2mStatic[count];
        var initial = new UnifiedCell2mDynamic[count];
        for (int i = 0; i < count; i++)
        {
            int x = i % width, z = i / width;
            bool rim = x < 2 || x > 51 || z < 5 || z > 21;
            bool crest = x is >= 25 and <= 28;
            double elevation = rim ? 2500.9 : crest ? 2500.7 : x < 27 ? 2500.15 : 2500.05;
            ground[i] = WatershedExperiment.Bed(elevation, 0.9, d50: 0.0015);
            double depth = rim || crest || x >= 27 ? 0 : x < 9 ? 0.46 : 0.20;
            initial[i] = WatershedExperiment.Store(depth, 0.12);
        }
        using var gpu = new GpuWatershedCompute();
        var grid = new UnifiedBasinStaticGrid(descriptor, ground);
        (UnifiedCell2mDynamic[] Water, double[] Bed) Run()
        {
            gpu.LoadSubBasin(grid, initial);
            double initialWater = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            var water = gpu.ReadBackFullDynamicState();
            var bed = ReadAllBedChanges(gpu, grid);
            Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(water) - initialWater), 0, 1e-6 * initialWater);
            Assert.InRange(Math.Abs(SolidArea * bed.Sum()), 0, 1e-8);
            for (int i = 0; i < count; i++)
                if (i % width is >= 25 and <= 28)
                {
                    Assert.Equal(Meter.Zero, water[i].SurfaceDepthMeters);
                    Assert.True(water[i].SoilWaterMeters < Meter.Create(0.9) * UnifiedWatershedConstants.ThetaFc);
                }
            return (water.Where((_, i) => i % width < 27).ToArray(),
                bed.Where((_, k) => k / 16 % width < 27).ToArray());
        }

        var alone = Run();
        for (int z = 5; z <= 21; z++)
        for (int x = 29; x <= 51; x++)
            initial[z * width + x] = WatershedExperiment.Store(x >= 44 ? 0.25 : 0.12, 0.12);
        var together = Run();
        Assert.True(alone.Bed.Any(v => v < 0) && alone.Bed.Any(v => v > 0), "No bed motion");
        Assert.Equal(alone.Water, together.Water);
        Assert.Equal(alone.Bed, together.Bed);
    }

    [Fact]
    public void ClosedSlosh_AcrossHalfMetreAndMetreCells_DoesNotGainWaveEnergy()
    {
        // The surveyed half has a flat 4×4 bed. Spatial balance admits
        // one-metre neighbours on the other half of this closed 4 m flume.
        var area = AreaM2.SquareMeters(8);
        var height = Meter.Create(2500);
        var d = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(0, 0),
            Meter.Zero, Meter.Zero, 2, 1, WorldGrid.L0Meters, area, area, 2, 0, 0,
            height, height, height, outflowCells: []);
        var flat = new RefinedBed(new Dictionary<int, RefinedBedPatch>
        {
            [0] = new(4, new BedDeparture[16])
        });
        var bed = WatershedExperiment.Bed(2500);
        var grid = new UnifiedBasinStaticGrid(d, [bed, bed], flat);
        using var gpu = new GpuWatershedCompute();
        const double amplitude = 0.0001;
        double gravity = UnifiedWatershedConstants.GravityMps2.ToDisplayDouble();
        double[] widths = [0.5, 0.5, 0.5, 0.5, 1, 1];
        foreach (double depth in new[] { 0.3, 0.5 })
        foreach (int ticks in new[] { 960, 1920 })
        {
            gpu.LoadSubBasin(grid, [WatershedExperiment.Store(depth + amplitude),
                WatershedExperiment.Store(depth - amplitude)]);
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero, ticks);
            gpu.PublishResidentHydrology();
            var stats = gpu.ReadAdaptiveStats();
            Assert.Equal(16u, stats.Levels[0]);
            Assert.Equal(4u, stats.Levels[1]);
            var sample = new WaterControlSample[64];
            gpu.CaptureWaterControls()(Meter.Zero, Meter.Zero, 8, sample);
            double energy = 0;
            for (int z = 0; z < 4; z++)
            {
                // Divide the linearized wave energy by rho*g/2. The last term
                // centers the staggered discharge and surface measurements.
                double Departure(int x) => sample[z * 8 + x].MeanDepthMeters.Meters().ToDisplayDouble() - depth;
                int x = 0;
                for (int i = 0; i < widths.Length; i++)
                {
                    var column = sample[z * 8 + x];
                    Assert.True(column.Available);
                    double h = Departure(x);
                    energy += widths[i] * h * h;
                    if (i + 1 == widths.Length) continue;
                    x += (int)(2 * widths[i]);
                    double q = column.VelXMps.Mps().ToDisplayDouble() * (depth + h);
                    double separation = (widths[i] + widths[i + 1]) / 2;
                    energy += separation * q * q / (gravity * depth)
                        + (60.0 / ticks) * q * (h - Departure(x));
                }
            }
            // Four identical transverse samples, each 4 m across. Allow weak
            // drag and rounding of a perturbation only 0.1 mm in amplitude.
            double ratio = energy / (4 * 4 * amplitude * amplitude);
            output.WriteLine($"Depth {depth} m, ticks {ticks}, energy ratio {ratio:R}.");
            Assert.InRange(ratio, 0.9, 1.05);
        }
    }

    [Fact]
    public void CalmHillslopeSheet_CoarsensPastTwoMetersAndReducesActiveCells()
    {
        const int side = 64, count = side * side;
        const double slope = 1.0 / 64.0;
        const double depth = 0.001;
        var area = AreaM2.SquareMeters(4 * count);
        var descriptor = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(10, 10),
            Meter.Zero, Meter.Zero, side, side, WorldGrid.L0Meters,
            area, area, count, 0, 0,
            Meter.Create(2840), Meter.Create(2860), Meter.Create(2850),
            outflowCells: []);

        var cells = Enumerable.Range(0, count)
            .Select(i => WatershedExperiment.Bed(2850.0 - 2.0 * slope * (i % side)))
            .ToArray();
        var initial = Enumerable.Repeat(WatershedExperiment.Store(depth: depth), count).ToArray();
        var grid = new UnifiedBasinStaticGrid(descriptor, cells);

        using var gpu = new GpuWatershedCompute { ExerciseSparseStorage = true };
        gpu.LoadSubBasin(grid, initial);
        double initVol = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);

        var stats = gpu.ReadAdaptiveStats();
        var end = gpu.ReadBackFullDynamicState();
        double endVol = WatershedExperiment.AccountedWaterM3(end);

        output.WriteLine(
            $"CalmHillslopeSheet: activeParents={stats.ActiveParents} activeCells={gpu.ActiveCellsCount} " +
            $"committed={gpu.CommittedWetSlots} L=[{string.Join(",", stats.Levels)}]");

        // Verify genuine coarsening past 2 m into 4..16 m supercells (dramatically fewer than 16 * wetParents).
        Assert.Equal((uint)count, stats.ActiveParents);
        Assert.True(stats.Levels[3] + stats.Levels[4] + stats.Levels[5] > 0u,
            $"Expected 4..16 m supercell coarsening, got L=[{string.Join(",", stats.Levels)}].");
        Assert.True(gpu.ActiveCellsCount > 0 && gpu.ActiveCellsCount < count / 4,
            $"Expected active cell count well below 2 m parent count ({count}), got {gpu.ActiveCellsCount}.");
        Assert.True(gpu.ActiveCellsCount * 64 < 16 * count,
            $"Expected dramatic cell reduction vs uniform 0.5 m ({16 * count}), got {gpu.ActiveCellsCount}.");
        if (gpu.SupportsSparseStorage)
        {
            Assert.True(gpu.CommittedWetSlots < 16 * count / 4,
                $"Expected sparse committed slots well below uniform 0.5 m ({16 * count}), got {gpu.CommittedWetSlots}.");
        }

        // Exact water balance within 1 float32 depth ULP per parent.
        double precisionM3 = 4.0 * count * (MathF.BitIncrement((float)depth) - (float)depth);
        Assert.InRange(Math.Abs(endVol - initVol), 0.0, precisionM3);

        // Flow speed at the interior gauge matches Manning equilibrium on the smooth slope.
        double roughness = UnifiedWatershedConstants.ManningN.N().ToDisplayDouble();
        double gravity = UnifiedWatershedConstants.GravityMps2.ToDisplayDouble();
        double terminal = Math.Pow(depth, 2.0 / 3.0) * Math.Sqrt(slope) / roughness;
        double expectedSpeed = terminal * Math.Tanh(gravity * slope * 60.0 / terminal);

        var gauge = end[(side / 2) * side + (side / 2)];
        double gaugeH = gauge.SurfaceDepthMeters.Meters().ToDisplayDouble();
        double speedX = gauge.QxM2PerSec.ToDisplayDouble() / gaugeH;
        double speedZ = gauge.QzM2PerSec.ToDisplayDouble() / gaugeH;
        Assert.InRange(Math.Abs(speedX - expectedSpeed), 0.0, expectedSpeed * 0.02);
        Assert.InRange(Math.Abs(speedZ), 0.0, expectedSpeed * 0.001);
    }

    [Fact]
    public void ValleyStormAndCreek_PromotesActiveErodingChannelWhileKeepingHillslopesCoarse()
    {
        const int side = 64, count = side * side, midX = side / 2;
        const double creekSlope = 0.04;
        const double hillSlope = 0.03;
        const double soilThickness = 0.50;
        double thetaE = UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
        var area = AreaM2.SquareMeters(4 * count);
        var descriptor = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(11, 11),
            Meter.Zero, Meter.Zero, side, side, WorldGrid.L0Meters,
            area, area, count, midX, side - 1,
            Meter.Create(2840), Meter.Create(2860), Meter.Create(2845),
            outflowCells: []);

        var cells = new UnifiedCell2mStatic[count];
        var initial = new UnifiedCell2mDynamic[count];
        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            int i = z * side + x;
            int dxCreek = Math.Abs(x - midX);
            double elev = 2850.0 - 2.0 * creekSlope * z + 2.0 * hillSlope * dxCreek;
            bool inCreekZone = dxCreek <= 2;
            double d50 = inCreekZone ? 0.001 : 0.05;
            cells[i] = WatershedExperiment.Bed(elev, soilThickness, d50: d50);
            double initH = (x == midX && z is >= 4 and <= 48) ? 0.12 : 0.001;
            initial[i] = WatershedExperiment.Store(depth: initH, soil: soilThickness * thetaE);
        }

        var grid = new UnifiedBasinStaticGrid(descriptor, cells);
        var storm = new RockiesWeatherModel(Seed, startDayOfYear: Fraction.Of(200), startHourOfDay: HourOfDay.Hours(15))
        {
            Override = RockiesWeatherOverride.SummerMonsoonStorm,
        };
        double rainMinute1 = BilinearRainM3(storm, side, WorldTimeSeconds.Zero);
        Assert.True(rainMinute1 > 0.0);

        string cachePath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using var gpu = new GpuWatershedCompute { ExerciseSparseStorage = true };
            gpu.LoadSubBasin(grid, initial);
            double startWater = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
            gpu.AdvanceCanonicalMinutes(1, storm, WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();

            var stats = gpu.ReadAdaptiveStats();
            var minute1Dyn = gpu.ReadBackFullDynamicState();
            double[] minute1Bed = ReadAllBedChanges(gpu, grid);

            output.WriteLine(
                $"ValleyStormAndCreek: activeParents={stats.ActiveParents} activeCells={gpu.ActiveCellsCount} " +
                $"L=[{string.Join(",", stats.Levels)}]");

            // The creek resolves the moving bed while calm slopes retain larger control volumes.
            Assert.True(stats.Levels[0] > 0u, "Expected eroding central creek to promote to L0 (0.5 m).");
            Assert.True(stats.Levels[3] + stats.Levels[4] + stats.Levels[5] > 0u,
                $"Expected calm hillslopes to stay coarse (L3..L5), got L=[{string.Join(",", stats.Levels)}].");
            Assert.True(gpu.ActiveCellsCount < 16 * count / 2,
                $"Expected mixed-resolution active cells well below uniform L0 ({16 * count}), got {gpu.ActiveCellsCount}.");
            Assert.Equal(UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute, gpu.LastHydraulicSteps);

            // Rain, infiltration and runoff must close over mixed spatial scales.
            double waterGain = WatershedExperiment.AccountedWaterM3(minute1Dyn) - startWater;
            Assert.InRange(Math.Abs(waterGain - rainMinute1) / rainMinute1, 0.0, 1e-4);
            Assert.InRange(Math.Abs((startWater + waterGain) - (startWater + rainMinute1)) / (startWater + rainMinute1), 0.0, 1e-5);

            // Real Wong-Parker bedload moves and conserves solids in the central creek; calm hillslopes remain untouched.
            double eroded = SolidArea * minute1Bed.Sum(v => Math.Max(0.0, -v));
            double deposited = SolidArea * minute1Bed.Sum(v => Math.Max(0.0, v));
            Assert.True(eroded > 0.001 && deposited > 0.001,
                $"Expected real bedload erosion & deposition in central creek, got eroded={eroded:F6} m3 deposited={deposited:F6} m3.");
            Assert.InRange(Math.Abs(eroded - deposited) / eroded, 0.0, 1e-5);

            for (int i = 0; i < count; i++)
            {
                int x = i % side;
                if (Math.Abs(x - midX) >= 10)
                {
                    for (int k = 0; k < 16; k++)
                        Assert.Equal(0.0, minute1Bed[16 * i + k]);
                }
            }

            // Bit-exact disk cache save & reload across mixed spatial resolutions.
            Assert.True(gpu.SaveToDiskCache(cachePath, Seed, 200, 15.0, storm.Override, cachedWorldTimeSec: 60.0));
            gpu.AdvanceCanonicalMinutes(1, storm, WorldTimeSeconds.Seconds(60));
            gpu.PublishResidentHydrology();
            var continuousDyn = gpu.ReadBackFullDynamicState();
            double[] continuousBed = ReadAllBedChanges(gpu, grid);

            using var restored = new GpuWatershedCompute { ExerciseMappedPublication = true, ExerciseSparseStorage = true };
            Assert.True(restored.TryLoadFromDiskCache(
                cachePath, Seed, 200, 15.0, storm.Override,
                descriptor.CellCenterWorldXMeters(midX), descriptor.CellCenterWorldZMeters(side / 2),
                out _, out double elapsed));
            Assert.Equal(60.0, elapsed);
            restored.AdvanceCanonicalMinutes(1, storm, WorldTimeSeconds.Seconds(elapsed));
            restored.PublishResidentHydrology();
            var reloadedDyn = restored.ReadBackFullDynamicState();
            double[] reloadedBed = ReadAllBedChanges(restored, grid);

            Assert.Equal(continuousDyn, reloadedDyn);
            Assert.Equal(continuousBed, reloadedBed);
        }
        finally
        {
            File.Delete(cachePath);
            File.Delete(cachePath + ".tmp");
        }
    }

    [Fact]
    public void DryRockOutsideTheFlood_CannotChangeChannelFlowOrErosion()
    {
        // Two 54 m pages along a valley with a 1:128 longitudinal slope.
        // Reverse the along-valley tilt of the dry outer rock only, keeping
        // its mean fixed. This reverses the mean page gradient while the inner
        // 30 m, all water, sediment and hydraulic contacts stay the same.
        const int width = 27, height = 54, count = width * height;
        const int mid = width / 2, seam = count / 2;
        const double coverMeters = 0.25;
        double fieldCapacity = UnifiedWatershedConstants.ThetaFc.ToDisplayDouble();
        var area = AreaM2.SquareMeters(4 * count);
        var descriptor = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(11, 11), Meter.Zero, Meter.Zero, width, height,
            WorldGrid.L0Meters, area, area, count, mid, 0,
            Meter.Create(2846), Meter.Create(2858), Meter.Create(2846), outflowCells: []);
        using var gpu = new GpuWatershedCompute();

        (UnifiedCell2mDynamic[] Water, double[] Bed) Flood(int sign)
        {
            var terrain = new UnifiedCell2mStatic[count];
            var initial = new UnifiedCell2mDynamic[count];
            for (int i = 0; i < count; i++)
            {
                int d = Math.Abs(i % width - mid);
                int z = i / width;
                double rockTilt = sign * 0.125 * (z - (height - 1) * 0.5) * Math.Max(0, d - 7) / 6;
                double ground = 2846 + z / 64.0 + Math.Min(4, d) / 16.0 + 0.75 * Math.Max(0, d - 4) + rockTilt;
                double cover = d <= 4 ? coverMeters : 0;
                terrain[i] = WatershedExperiment.Bed(ground, cover, d50: 0.0021);
                // A 30 cm standing pulse confined to the uphill half.
                initial[i] = WatershedExperiment.Store(d <= 1 && i >= seam ? 0.30 : 0, cover * fieldCapacity);
            }

            var grid = new UnifiedBasinStaticGrid(descriptor, terrain);
            gpu.LoadSubBasin(grid, initial);
            double start = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            var end = gpu.ReadBackFullDynamicState();
            var bed = ReadAllBedChanges(gpu, grid);
            double waterError = Math.Abs(WatershedExperiment.AccountedWaterM3(end) - start);
            double removed = -SolidArea * bed.Where(h => h < 0).Sum();
            double downstreamSolids = SolidArea * bed.Take(16 * seam).Sum();
            double downstreamWater = 4 * end.Take(seam).Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble());
            output.WriteLine($"Tilt {sign}, downstream water {downstreamWater} m³, solids {downstreamSolids} m³, scour {removed} m³.");
            Assert.InRange(waterError, 0, 1e-6 * start);
            Assert.True(downstreamWater > 1 && downstreamSolids > 0.001);
            Assert.InRange(Math.Abs(SolidArea * bed.Sum()), 0, 1e-5 * removed);
            for (int i = 0; i < count; i++)
            {
                bool rock = Math.Abs(i % width - mid) > 4;
                if (rock) Assert.Equal(Meter.Zero, end[i].SurfaceDepthMeters);
                for (int k = 0; k < 16; k++)
                    Assert.True(bed[16 * i + k] >= (rock ? 0 : -coverMeters));
            }
            return (end, bed);
        }

        var first = Flood(1);
        var second = Flood(-1);
        Assert.Equal(first.Water, second.Water);
        Assert.Equal(first.Bed, second.Bed);
    }

    [Fact]
    public void LakeAtRest_AcrossMixedResolutions_HasZeroSpuriousFlow()
    {
        const int side = 64, count = side * side, midX = side / 2;
        const double bedElev = 2800.0;
        const double lakeDepth = 1.0;
        const double expectedStage = bedElev + lakeDepth;
        var area = AreaM2.SquareMeters(4 * count);
        var descriptor = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(12, 12),
            Meter.Zero, Meter.Zero, side, side, WorldGrid.L0Meters,
            area, area, count, 0, 0,
            Meter.Create(2799), Meter.Create(2802), Meter.Create(2800),
            outflowCells: []);

        var cells = Enumerable.Repeat(WatershedExperiment.Bed(bedElev), count).ToArray();
        var initial = Enumerable.Repeat(WatershedExperiment.Store(depth: lakeDepth), count).ToArray();

        // Surveyed 0.5 m micro-channel forcing L0 along x=32, z=16..47 with zero-mean dyadic bed departures.
        var patches = new Dictionary<int, RefinedBedPatch>();
        for (int z = 16; z < 48; z++)
        {
            var columns = new BedDeparture[16];
            for (int k = 0; k < 16; k++)
                columns[k] = new BedDeparture(Meter.Create((k & 3) == 1 ? -0.375 : 0.125), Meter.Zero);
            patches.Add(z * side + midX, new RefinedBedPatch(4, columns));
        }

        var grid = new UnifiedBasinStaticGrid(descriptor, cells, new RefinedBed(patches));
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(grid, initial);
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();

        var stats = gpu.ReadAdaptiveStats();
        var end = gpu.ReadBackFullDynamicState();

        output.WriteLine(
            $"LakeAtRest: activeParents={stats.ActiveParents} activeCells={gpu.ActiveCellsCount} " +
            $"L=[{string.Join(",", stats.Levels)}]");

        // Verify coarse and fine levels coexist across the mixed-resolution lake.
        Assert.True(stats.Levels[0] > 0u, "Expected surveyed micro-channel cells at L0 (0.5 m).");
        Assert.True(stats.Levels[1] > 0u, "Expected 2:1 transition collar at L1 (1 m).");
        Assert.True(stats.Levels[2] > 0u, "Expected 2:1 transition collar at L2 (2 m).");
        Assert.True(stats.Levels[3] + stats.Levels[4] + stats.Levels[5] > 0u,
            $"Expected outer calm lake to coarsen to L3..L5, got L=[{string.Join(",", stats.Levels)}].");

        // Exact hydrostatic lake-at-rest: zero spurious discharge and unchanged depth everywhere.
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(0.0, end[i].QxM2PerSec.ToDisplayDouble());
            Assert.Equal(0.0, end[i].QzM2PerSec.ToDisplayDouble());
            Assert.Equal(lakeDepth, end[i].SurfaceDepthMeters.Meters().ToDisplayDouble(), 6);
        }

        // Exact TryReadWetDepths and TrySampleSurfaceStageAt on L0 micro-channel and L1..L5 coarse lake cells.
        var depths = new Meter[16];
        Meter patchX = descriptor.CellCenterWorldXMeters(midX);
        Meter patchZ = descriptor.CellCenterWorldZMeters(32);
        Assert.True(gpu.TryReadWetDepths(patchX, patchZ, depths));
        for (int k = 0; k < 16; k++)
        {
            double expectedH = (k & 3) == 1 ? 1.375 : 0.875;
            Assert.Equal(expectedH, depths[k].Meters().ToDisplayDouble(), 6);
            Meter subX = patchX + Meter.Create(0.5 * (k & 3) - 0.75);
            Meter subZ = patchZ + Meter.Create(0.5 * (k >> 2) - 0.75);
            Assert.True(gpu.TrySampleSurfaceStageAt(subX, subZ, out Meter subStage));
            Assert.Equal(expectedStage, subStage.Meters().ToDisplayDouble(), 6);
        }

        // Sample L1 (midX + 1), L2 (midX + 2), L3/L4/L5 (midX + 4, 8, 20) coarse neighbors.
        foreach (int offset in new[] { 1, 2, 4, 8, 20 })
        {
            Meter cx = descriptor.CellCenterWorldXMeters(midX + offset);
            Meter cz = descriptor.CellCenterWorldZMeters(32);
            Assert.True(gpu.TryReadWetDepths(cx, cz, depths));
            Assert.All(depths, h => Assert.Equal(lakeDepth, h.Meters().ToDisplayDouble(), 6));
            Assert.True(gpu.TrySampleSurfaceStageAt(cx, cz, out Meter stage));
            Assert.Equal(expectedStage, stage.Meters().ToDisplayDouble(), 6);
        }
    }
}
