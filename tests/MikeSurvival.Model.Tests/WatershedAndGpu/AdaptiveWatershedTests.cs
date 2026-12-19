using MikeSurvival.GpuCompute;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class AdaptiveWatershedTests(ITestOutputHelper output)
{
    private const int Seed = 20260412;

    private static double[] ReadAllBedChanges(GpuWatershedCompute gpu, UnifiedBasinStaticGrid grid)
    {
        UnifiedSubBasinDescriptor basin = grid.Descriptor;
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
        const int width = 54;
        const int height = 27;
        const int count = width * height;
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(0, 0),
            originXMeters: Meter.Create(-27),
            originZMeters: Meter.Create(-27),
            gridWidth: width,
            gridHeight: height,
            minElevAslMeters: Meter.Create(2500),
            maxElevAslMeters: Meter.Create(2501),
            pourPointElevAslMeters: Meter.Create(2500.9),
            outletFaces: []);
        var ground = new UnifiedCell2mStatic[count];
        var initial = new UnifiedCell2mDynamic[count];
        for (int i = 0; i < count; i++)
        {
            int x = i % width;
            int z = i / width;
            bool rim = x < 2 || x > 51 || z < 5 || z > 21;
            bool crest = x is >= 25 and <= 28;
            double elevation = rim ? 2500.9 : crest ? 2500.7 : x < 27 ? 2500.15 : 2500.05;
            ground[i] = WatershedExperiment.Bed(elevation, regolithDepthMeters: 0.9, d50Meters: 0.0015);
            double depth = rim || crest || x >= 27 ? 0 : x < 9 ? 0.46 : 0.20;
            initial[i] = WatershedExperiment.Store(surfaceDepthMeters: depth, soilWaterMeters: 0.12);
        }

        using var gpu = new GpuWatershedCompute();
        var grid = new UnifiedBasinStaticGrid(descriptor, ground);

        (UnifiedCell2mDynamic[] Water, double[] Bed) Run()
        {
            gpu.LoadSubBasin(grid, initial);
            double initialWater = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            UnifiedCell2mDynamic[] water = gpu.ReadBackFullDynamicState();
            double[] bed = ReadAllBedChanges(gpu, grid);
            Assert.InRange(Math.Abs(WatershedExperiment.AccountedWaterM3(water) - initialWater), 0, 1e-6 * initialWater);
            Assert.InRange(Math.Abs(WatershedExperiment.SubcellSolidAreaM2 * bed.Sum()), 0, 1e-8);
            for (int i = 0; i < count; i++)
            {
                if (i % width is >= 25 and <= 28)
                {
                    Assert.Equal(Meter.Zero, water[i].SurfaceDepthMeters);
                    Assert.True(water[i].SoilWaterMeters < Meter.Create(0.9) * UnifiedWatershedConstants.ThetaFcFrac);
                }
            }
            return (
                water.Where((_, i) => i % width < 27).ToArray(),
                bed.Where((_, k) => k / 16 % width < 27).ToArray());
        }

        (UnifiedCell2mDynamic[] Water, double[] Bed) alone = Run();
        for (int z = 5; z <= 21; z++)
        {
            for (int x = 29; x <= 51; x++)
                initial[z * width + x] = WatershedExperiment.Store(surfaceDepthMeters: x >= 44 ? 0.25 : 0.12, soilWaterMeters: 0.12);
        }

        (UnifiedCell2mDynamic[] Water, double[] Bed) together = Run();
        Assert.True(alone.Bed.Any(v => v < 0) && alone.Bed.Any(v => v > 0), "No bed motion");
        Assert.Equal(alone.Water, together.Water);
        Assert.Equal(alone.Bed, together.Bed);
    }

    [Fact]
    public void ClosedSlosh_AcrossHalfMeterAndMeterCells_DoesNotGainWaveEnergy()
    {
        // The surveyed half has a flat 4x4 bed. Spatial balance admits
        // one-meter neighbors on the other half of this closed 4 m flume.
        Meter height = Meter.Create(2500);
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(0, 0),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: 2,
            gridHeight: 1,
            minElevAslMeters: height,
            maxElevAslMeters: height,
            pourPointElevAslMeters: height,
            outletFaces: []);
        var flat = new RefinedBed(new Dictionary<int, RefinedBedPatch>
        {
            [0] = new(4, new BedDeparture[16]),
        });
        UnifiedCell2mStatic bed = WatershedExperiment.Bed(2500);
        var grid = new UnifiedBasinStaticGrid(descriptor, [bed, bed], flat);
        using var gpu = new GpuWatershedCompute();
        const double amplitude = 0.0001;
        double gravity = UnifiedWatershedConstants.GravityMps2.Mps2().ToDisplayDouble();
        double[] widths = [0.5, 0.5, 0.5, 0.5, 1, 1];

        foreach (double depth in new[] { 0.3, 0.5 })
        {
            foreach (int ticks in new[] { 960, 1920 })
            {
                gpu.LoadSubBasin(
                    grid,
                    [
                        WatershedExperiment.Store(surfaceDepthMeters: depth + amplitude),
                        WatershedExperiment.Store(surfaceDepthMeters: depth - amplitude),
                    ]);
                gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero, ticks);
                gpu.PublishResidentHydrology();
                var stats = gpu.ReadAdaptiveStats();
                Assert.Equal(16u, stats.Levels[0]);
                Assert.Equal(4u, stats.Levels[1]);
                var sample = new WaterControlSample[64];
                WaterControlReader? read = gpu.CaptureWaterControls();
                Assert.NotNull(read);
                read(Meter.Zero, Meter.Zero, 8, sample);

                double energy = 0;
                for (int z = 0; z < 4; z++)
                {
                    // Divide the linearized wave energy by rho*g/2. The last term
                    // centers the staggered discharge and surface measurements.
                    double Departure(int col) => sample[z * 8 + col].MeanDepthMeters.Meters().ToDisplayDouble() - depth;
                    int x = 0;
                    for (int i = 0; i < widths.Length; i++)
                    {
                        WaterControlSample column = sample[z * 8 + x];
                        Assert.True(column.Available);
                        double h = Departure(x);
                        energy += widths[i] * h * h;
                        if (i + 1 == widths.Length)
                            continue;
                        x += (int)(2 * widths[i]);
                        double q = column.VelXMps.Mps().ToDisplayDouble() * (depth + h);
                        double separation = (widths[i] + widths[i + 1]) / 2;
                        energy += separation * q * q / (gravity * depth)
                            + (60.0 / ticks) * q * (h - Departure(x));
                    }
                }

                // Four identical transverse samples, each 4 m across. Upper bound allows
                // float32 discretization rounding on a 0.1 mm perturbation without masking instability.
                double ratio = energy / (4 * 4 * amplitude * amplitude);
                output.WriteLine($"Depth {depth} m, ticks {ticks}, energy ratio {ratio:R}.");
                Assert.InRange(ratio, 0.9, 1.02);
            }
        }
    }

    [Fact]
    public void CalmHillslopeSheet_CoarsensPastTwoMetersAndReducesActiveCells()
    {
        const int side = 64;
        const int count = side * side;
        const double slope = 1.0 / 64.0;
        const double depth = 0.001;
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(10, 10),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: side,
            gridHeight: side,
            minElevAslMeters: Meter.Create(2840),
            maxElevAslMeters: Meter.Create(2860),
            pourPointElevAslMeters: Meter.Create(2850),
            outletFaces: []);

        UnifiedCell2mStatic[] cells = Enumerable.Range(0, count)
            .Select(i => WatershedExperiment.Bed(2850.0 - 2.0 * slope * (i % side)))
            .ToArray();
        UnifiedCell2mDynamic[] initial = Enumerable.Repeat(
            WatershedExperiment.Store(surfaceDepthMeters: depth), count).ToArray();
        var grid = new UnifiedBasinStaticGrid(descriptor, cells);

        using var gpu = new GpuWatershedCompute { ExerciseSparseStorage = true };
        gpu.LoadSubBasin(grid, initial);
        double initVol = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
        gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);

        var stats = gpu.ReadAdaptiveStats();
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
        double endVol = WatershedExperiment.AccountedWaterM3(end);

        output.WriteLine(
            $"CalmHillslopeSheet: activeParents={stats.ActiveParents} activeCells={gpu.ActiveCellsCount} " +
            $"committed={gpu.CommittedSurfaceCells} adaptiveLevels=[{string.Join(",", stats.Levels)}]");

        // Adaptive mesh levels run from AdaptiveLevel0 (0.5 m) to AdaptiveLevel5 (16 m), distinct from WorldGrid levels.
        Assert.Equal((uint)count, stats.ActiveParents);
        Assert.True(stats.Levels[3] + stats.Levels[4] + stats.Levels[5] > 0u,
            $"Expected 4..16 m supercell coarsening (adaptive levels 3..5), got [{string.Join(",", stats.Levels)}].");
        Assert.True(gpu.ActiveCellsCount > 0 && gpu.ActiveCellsCount < count / 4,
            $"Expected active cell count well below 2 m parent count ({count}), got {gpu.ActiveCellsCount}.");
        Assert.True(gpu.ActiveCellsCount * 64 < 16 * count,
            $"Expected dramatic cell reduction vs uniform 0.5 m ({16 * count}), got {gpu.ActiveCellsCount}.");
        if (gpu.SupportsSparseStorage)
        {
            Assert.True(gpu.CommittedSurfaceCells < 16 * count / 4,
                $"Expected sparse committed slots well below uniform 0.5 m ({16 * count}), got {gpu.CommittedSurfaceCells}.");
        }

        // Exact water balance within 1 float32 depth ULP per parent.
        double precisionM3 = 4.0 * count * (MathF.BitIncrement((float)depth) - (float)depth);
        Assert.InRange(Math.Abs(endVol - initVol), 0.0, precisionM3);

        // Flow speed at the interior gauge matches Manning equilibrium on the smooth slope.
        double expectedSpeed = WatershedExperiment.ManningTransientSpeedMps(depth, slope);

        UnifiedCell2mDynamic gauge = end[(side / 2) * side + (side / 2)];
        double gaugeH = gauge.SurfaceDepthMeters.Meters().ToDisplayDouble();
        double speedX = gauge.QxM2PerSec.M2PerSec().ToDisplayDouble() / gaugeH;
        double speedZ = gauge.QzM2PerSec.M2PerSec().ToDisplayDouble() / gaugeH;
        Assert.InRange(Math.Abs(speedX - expectedSpeed), 0.0, expectedSpeed * 0.02);
        Assert.InRange(Math.Abs(speedZ), 0.0, expectedSpeed * 0.001);
    }

    [Fact]
    public void ValleyStormAndCreek_PromotesActiveErodingChannelWhileKeepingHillslopesCoarse()
    {
        const int side = 64;
        const int count = side * side;
        const int midX = side / 2;
        const double creekSlope = 0.04;
        const double hillSlope = 0.03;
        const double soilThickness = 0.50;
        double thetaE = UnifiedWatershedConstants.ThetaEFrac.ToDisplayDouble();
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(11, 11),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: side,
            gridHeight: side,
            minElevAslMeters: Meter.Create(2840),
            maxElevAslMeters: Meter.Create(2860),
            pourPointElevAslMeters: Meter.Create(2845),
            pourPointCellX: midX,
            pourPointCellZ: side - 1,
            outletFaces: []);

        var cells = new UnifiedCell2mStatic[count];
        var initial = new UnifiedCell2mDynamic[count];
        for (int z = 0; z < side; z++)
        {
            for (int x = 0; x < side; x++)
            {
                int i = z * side + x;
                int dxCreek = Math.Abs(x - midX);
                double elev = 2850.0 - 2.0 * creekSlope * z + 2.0 * hillSlope * dxCreek;
                bool inCreekZone = dxCreek <= 2;
                double d50 = inCreekZone ? 0.001 : 0.05;
                cells[i] = WatershedExperiment.Bed(elev, regolithDepthMeters: soilThickness, d50Meters: d50);
                double initH = (x == midX && z is >= 4 and <= 48) ? 0.12 : 0.001;
                initial[i] = WatershedExperiment.Store(
                    surfaceDepthMeters: initH,
                    soilWaterMeters: soilThickness * thetaE);
            }
        }

        var grid = new UnifiedBasinStaticGrid(descriptor, cells);
        var storm = new RockiesWeatherModel(Seed, startDayOfYear: Fraction.Of(200), startHourOfDay: HourOfDay.Hours(15))
        {
            Override = RockiesWeatherOverride.SummerMonsoonStorm,
        };
        double rainMinute1 = WatershedExperiment.ExpectedBilinearRainM3(storm, side, WorldTimeSeconds.Zero);
        Assert.True(rainMinute1 > 0.0);

        using var cache = new TempCacheFile();
        using var gpu = new GpuWatershedCompute { ExerciseSparseStorage = true };
        gpu.LoadSubBasin(grid, initial);
        double startWater = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
        gpu.AdvanceCanonicalMinutes(1, storm, WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();

        var stats = gpu.ReadAdaptiveStats();
        UnifiedCell2mDynamic[] minute1Dyn = gpu.ReadBackFullDynamicState();
        double[] minute1Bed = ReadAllBedChanges(gpu, grid);

        output.WriteLine(
            $"ValleyStormAndCreek: activeParents={stats.ActiveParents} activeCells={gpu.ActiveCellsCount} " +
            $"adaptiveLevels=[{string.Join(",", stats.Levels)}]");

        // The creek resolves the moving bed at adaptive level 0 (0.5 m) while calm slopes stay at adaptive levels 3..5 (4..16 m).
        Assert.True(stats.Levels[0] > 0u, "Expected eroding central creek to promote to adaptive level 0 (0.5 m).");
        Assert.True(stats.Levels[3] + stats.Levels[4] + stats.Levels[5] > 0u,
            $"Expected calm hillslopes to stay coarse (adaptive levels 3..5), got [{string.Join(",", stats.Levels)}].");
        Assert.True(gpu.ActiveCellsCount < 16 * count / 2,
            $"Expected mixed-resolution active cells well below uniform 0.5 m ({16 * count}), got {gpu.ActiveCellsCount}.");
        Assert.Equal(UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute, gpu.LastHydraulicSteps);

        // Rain, infiltration and runoff must close over mixed spatial scales.
        double waterGain = WatershedExperiment.AccountedWaterM3(minute1Dyn) - startWater;
        Assert.InRange(Math.Abs(waterGain - rainMinute1) / rainMinute1, 0.0, 1e-4);

        // Real bedload moves and conserves solids in the central creek; calm hillslopes remain untouched.
        double eroded = WatershedExperiment.SubcellSolidAreaM2 * minute1Bed.Sum(v => Math.Max(0.0, -v));
        double deposited = WatershedExperiment.SubcellSolidAreaM2 * minute1Bed.Sum(v => Math.Max(0.0, v));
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
        Assert.True(gpu.SaveToDiskCache(cache.Path, Seed, 200, 15.0, storm.Override, cachedWorldTimeSec: 60.0));
        gpu.AdvanceCanonicalMinutes(1, storm, WorldTimeSeconds.Seconds(60));
        gpu.PublishResidentHydrology();
        UnifiedCell2mDynamic[] continuousDyn = gpu.ReadBackFullDynamicState();
        double[] continuousBed = ReadAllBedChanges(gpu, grid);

        using var restored = new GpuWatershedCompute { ExerciseMappedPublication = true, ExerciseSparseStorage = true };
        Assert.True(restored.TryLoadFromDiskCache(
            cache.Path,
            Seed,
            200,
            15.0,
            storm.Override,
            descriptor.CellCenterWorldXMeters(midX),
            descriptor.CellCenterWorldZMeters(side / 2),
            out _,
            out double elapsed));
        Assert.Equal(60.0, elapsed);
        restored.AdvanceCanonicalMinutes(1, storm, WorldTimeSeconds.Seconds(elapsed));
        restored.PublishResidentHydrology();
        UnifiedCell2mDynamic[] reloadedDyn = restored.ReadBackFullDynamicState();
        double[] reloadedBed = ReadAllBedChanges(restored, grid);

        Assert.Equal(continuousDyn, reloadedDyn);
        Assert.Equal(continuousBed, reloadedBed);
    }

    [Fact]
    public void DryRockOutsideTheFlood_CannotChangeChannelFlowOrErosion()
    {
        // Two 54 m pages along a valley with a 1:128 longitudinal slope.
        // Reverse the along-valley tilt of the dry outer rock only, keeping
        // its mean fixed. This reverses the mean page gradient while the inner
        // 30 m, all water, sediment and hydraulic contacts stay the same.
        const int width = 27;
        const int height = 54;
        const int count = width * height;
        const int mid = width / 2;
        const int seam = count / 2;
        const double coverMeters = 0.25;
        double fieldCapacity = UnifiedWatershedConstants.ThetaFcFrac.ToDisplayDouble();
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(11, 11),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: width,
            gridHeight: height,
            minElevAslMeters: Meter.Create(2846),
            maxElevAslMeters: Meter.Create(2858),
            pourPointElevAslMeters: Meter.Create(2846),
            pourPointCellX: mid,
            pourPointCellZ: 0,
            outletFaces: []);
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
                terrain[i] = WatershedExperiment.Bed(ground, regolithDepthMeters: cover, d50Meters: 0.0021);
                // A 30 cm standing pulse confined to the uphill half.
                initial[i] = WatershedExperiment.Store(
                    surfaceDepthMeters: d <= 1 && i >= seam ? 0.30 : 0,
                    soilWaterMeters: cover * fieldCapacity);
            }

            var grid = new UnifiedBasinStaticGrid(descriptor, terrain);
            gpu.LoadSubBasin(grid, initial);
            double start = WatershedExperiment.AccountedWaterM3(gpu.ReadBackFullDynamicState());
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero);
            gpu.PublishResidentHydrology();
            UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();
            double[] bed = ReadAllBedChanges(gpu, grid);
            double waterError = Math.Abs(WatershedExperiment.AccountedWaterM3(end) - start);
            double removed = -WatershedExperiment.SubcellSolidAreaM2 * bed.Where(h => h < 0).Sum();
            double downstreamSolids = WatershedExperiment.SubcellSolidAreaM2 * bed.Take(16 * seam).Sum();
            double downstreamWater = 4 * end.Take(seam).Sum(c => c.SurfaceDepthMeters.Meters().ToDisplayDouble());
            output.WriteLine($"Tilt {sign}, downstream water {downstreamWater} m^3, solids {downstreamSolids} m^3, scour {removed} m^3.");
            Assert.InRange(waterError, 0, 1e-6 * start);
            Assert.True(downstreamWater > 1 && downstreamSolids > 0.001);
            Assert.InRange(Math.Abs(WatershedExperiment.SubcellSolidAreaM2 * bed.Sum()), 0, 1e-5 * removed);
            for (int i = 0; i < count; i++)
            {
                bool rock = Math.Abs(i % width - mid) > 4;
                if (rock)
                    Assert.Equal(Meter.Zero, end[i].SurfaceDepthMeters);
                for (int k = 0; k < 16; k++)
                    Assert.True(bed[16 * i + k] >= (rock ? 0 : -coverMeters));
            }
            return (end, bed);
        }

        (UnifiedCell2mDynamic[] Water, double[] Bed) first = Flood(1);
        (UnifiedCell2mDynamic[] Water, double[] Bed) second = Flood(-1);
        Assert.Equal(first.Water, second.Water);
        Assert.Equal(first.Bed, second.Bed);
    }

    [Fact]
    public void LakeAtRest_AcrossMixedResolutions_HasZeroSpuriousFlow()
    {
        const int side = 64;
        const int count = side * side;
        const int midX = side / 2;
        const double bedElev = 2800.0;
        const double lakeDepth = 1.0;
        const double expectedStage = bedElev + lakeDepth;
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(12, 12),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: side,
            gridHeight: side,
            minElevAslMeters: Meter.Create(2799),
            maxElevAslMeters: Meter.Create(2802),
            pourPointElevAslMeters: Meter.Create(2800),
            outletFaces: []);

        UnifiedCell2mStatic[] cells = Enumerable.Repeat(WatershedExperiment.Bed(bedElev), count).ToArray();
        UnifiedCell2mDynamic[] initial = Enumerable.Repeat(
            WatershedExperiment.Store(surfaceDepthMeters: lakeDepth), count).ToArray();

        // Surveyed 0.5 m micro-channel forcing adaptive level 0 along x=32, z=16..47 with zero-mean dyadic bed departures.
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
        UnifiedCell2mDynamic[] end = gpu.ReadBackFullDynamicState();

        output.WriteLine(
            $"LakeAtRest: activeParents={stats.ActiveParents} activeCells={gpu.ActiveCellsCount} " +
            $"adaptiveLevels=[{string.Join(",", stats.Levels)}]");

        // Verify coarse and fine adaptive mesh levels (0.5 m through 16 m) coexist across the lake.
        Assert.True(stats.Levels[0] > 0u, "Expected surveyed micro-channel cells at adaptive level 0 (0.5 m).");
        Assert.True(stats.Levels[1] > 0u, "Expected 2:1 transition collar at adaptive level 1 (1 m).");
        Assert.True(stats.Levels[2] > 0u, "Expected 2:1 transition collar at adaptive level 2 (2 m).");
        Assert.True(stats.Levels[3] + stats.Levels[4] + stats.Levels[5] > 0u,
            $"Expected outer calm lake to coarsen to adaptive levels 3..5 (4..16 m), got [{string.Join(",", stats.Levels)}].");

        // Exact hydrostatic lake-at-rest: zero spurious discharge and unchanged depth everywhere.
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(UnitDischargeM2PerSec.Zero, end[i].QxM2PerSec);
            Assert.Equal(UnitDischargeM2PerSec.Zero, end[i].QzM2PerSec);
            Assert.Equal(lakeDepth, end[i].SurfaceDepthMeters.Meters().ToDisplayDouble(), 6);
        }

        // Exact TryReadWetDepths and TrySampleSurfaceStageAt on adaptive level 0 micro-channel and coarse lake cells.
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

        // Sample progressively coarser neighbors across adaptive levels 1..5.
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
