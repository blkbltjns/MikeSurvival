using System.Diagnostics;

namespace MikeSurvival.Model.Tests;

public class DynamicWaterFieldTests
{
    private static (double X, double Z, WaterSample Sample) FindActiveCreekSite(
        TerrainField field,
        double minSpeedMps = 0.35,
        double maxSlopeFrac = double.PositiveInfinity,
        double minDepthM = 0.08,
        bool preferMaxShear = false)
    {
        IReadOnlyList<(Meter XMeters, Meter ZMeters)> centers = TestTerrainCache.SampleOriginBasinStreamCenterlines(field);
        // Restrict preferMaxShear search to the inner 60% of centroid-sorted basin centerlines so
        // DynamicWater focus windows stay strictly inside the solved origin sub-basin.
        int maxScan = preferMaxShear ? Math.Max(32, (centers.Count * 3) / 5) : centers.Count;
        double bestScore = -1.0;
        (double X, double Z, WaterSample Sample) best = default;
        for (int i = 0; i < maxScan; i++)
        {
            (Meter xm, Meter zm) = centers[i];
            WaterSample ws = field.Hydrology.SampleAt(xm, zm);
            double depth = ws.WaterDepthMeters.Meters().ToDisplayDouble();
            double speed = ws.CurrentSpeedMps.Mps().ToDisplayDouble();
            double slope = ws.SlopeFrac.RiseOverRun().ToDisplayDouble();
            if (ws.Kind is WaterKind.Creek or WaterKind.River
                && depth >= minDepthM
                && speed >= minSpeedMps
                && slope <= maxSlopeFrac)
            {
                if (!preferMaxShear)
                    return (xm.Meters().ToDisplayDouble(), zm.Meters().ToDisplayDouble(), ws);

                double score = speed * speed / Math.Cbrt(Math.Max(0.05, depth));
                if (score > bestScore)
                {
                    bestScore = score;
                    best = (xm.Meters().ToDisplayDouble(), zm.Meters().ToDisplayDouble(), ws);
                }
            }
        }
        if (bestScore >= 0.0)
            return best;
        throw new InvalidOperationException("Expected at least one active creek centerline in the origin sub-basin.");
    }

    [Fact]
    public void ActiveCreekFocusWindow_StaysWetAndFlowingUnder5MsPerStep()
    {
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        (double cx, double cz, _) = FindActiveCreekSite(field);

        field.DynamicWater.UpdateFocus(Meter.Create(cx), Meter.Create(cz), Meter.Create(48.0), Meter.Create(80.0));
        Assert.True(field.DynamicWater.HasActiveBlocks);
        Assert.True(field.DynamicWater.ActiveBlockCount > 0);

        // Warm JIT first.
        field.DynamicWater.Step(Second.Create(0.05));

        var sw = Stopwatch.StartNew();
        const int steps = 60; // 3.0 s simulated
        for (int i = 0; i < steps; i++)
            field.DynamicWater.Step(Second.Create(0.05));
        sw.Stop();

        double avgStepMs = sw.Elapsed.TotalMilliseconds / steps;
        DynamicWaterStats stats = field.DynamicWater.GetStats();
        WaterSample creekAfter = field.WaterAt(Meter.Create(cx), Meter.Create(cz));

        Assert.True(stats.WetCellCount > 20, $"Expected wet creek cells to remain active, got {stats.WetCellCount}.");
        Assert.True(creekAfter.IsSubmerged, "Real creek should remain wet after 3 s of open-boundary coupled stepping.");
        Assert.True(creekAfter.CurrentSpeedMps.Mps().ToDisplayDouble() > 0.05,
            $"Expected sustained creek flow, got {creekAfter.CurrentSpeedMps}.");
        Assert.True(double.IsFinite(stats.MaxSpeedMps.Mps().ToDisplayDouble())
            && stats.MaxSpeedMps.Mps().ToDisplayDouble() <= 12.01,
            $"Max speed must stay physical and finite, got {stats.MaxSpeedMps}.");
#if DEBUG
        const double maxAvgStepMs = 15.0;
#else
        const double maxAvgStepMs = 5.0;
#endif
        Assert.True(avgStepMs < maxAvgStepMs, $"Expected < {maxAvgStepMs:0.0} ms per 20 Hz step, got {avgStepMs:0.00} ms (blocks={stats.AllocatedBlocks}, awake={stats.AwakeBlocks}).");

        // Snapshot & visual buffer fill API must work with zero exceptions.
        var snapshots = new List<DynamicWaterBlockSnapshot>();
        field.DynamicWater.CopyActiveBlockSnapshots(snapshots);
        Assert.Equal(field.DynamicWater.ActiveBlockCount, snapshots.Count);

        int gridSide = DynamicWaterField.BlockCells + 1;
        int count = gridSide * gridSide;
        var surf = new float[count];
        var depth = new float[count];
        var vx = new float[count];
        var vz = new float[count];
        var turb = new float[count];
        var fr = new float[count];
        Assert.True(field.DynamicWater.FillBlockVisualGrid65(
            snapshots[0].Bx, snapshots[0].Bz, surf, depth, vx, vz, fr, turb));
    }

    [Fact]
    public void SubmergedBoulderInRealCreek_ProducesTurbulenceEmitters()
    {
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        (double cx, double cz, _) = FindActiveCreekSite(field);

        field.DynamicWater.UpdateFocus(Meter.Create(cx), Meter.Create(cz), Meter.Create(40.0), Meter.Create(72.0));
        field.DynamicWater.AddBoulder(
            Meter.Create(cx), Meter.Create(cz),
            Meter.Create(0.95), Meter.Create(0.42),
            sourceTag: 0);

        for (int i = 0; i < 60; i++)
            field.DynamicWater.Step(Second.Create(0.05));

        var emitters = new List<DynamicWaterTurbulenceEmitter>();
        field.DynamicWater.CollectTurbulenceEmitters(emitters, maxCount: 256, minIntensityFrac: 0.12f);

        Assert.True(emitters.Count > 0, "Expected turbulent pour-over emitters around submerged creek boulder.");
        Assert.Contains(emitters, e => e.TurbulenceFrac >= Fraction.Of(0.12) && e.DepthMeters > Meter.Create(0.01) && e.SpeedMps > SpeedMps.Mps(Fraction.Of(0.2)));
    }

    [Fact]
    public void LogAcrossRealCreek_RaisesUpstreamDepthAndDivertsFlow()
    {
        (double cx, double cz, WaterSample hydro) = FindActiveCreekSite(TestTerrainCache.CreateWithCachedStageB(20260412));
        double fx = hydro.FlowDirX.ToDisplayDouble();
        double fz = hydro.FlowDirZ.ToDisplayDouble();
        double perpX = -fz;
        double perpZ = fx;

        // Baseline unobstructed creek depth 1.2 m upstream of target point.
        var baselineField = TestTerrainCache.CreateWithCachedStageB(20260412);
        baselineField.DynamicWater.UpdateFocus(Meter.Create(cx), Meter.Create(cz), Meter.Create(40.0), Meter.Create(72.0));
        for (int i = 0; i < 60; i++)
            baselineField.DynamicWater.Step(Second.Create(0.05));
        double upX = cx - fx * 1.2;
        double upZ = cz - fz * 1.2;
        double baselineUpDepth = baselineField.WaterAt(Meter.Create(upX), Meter.Create(upZ)).WaterDepthMeters.Meters().ToDisplayDouble();

        // Now drop a tight log across the creek channel.
        var damField = TestTerrainCache.CreateWithCachedStageB(20260412);
        damField.DynamicWater.UpdateFocus(Meter.Create(cx), Meter.Create(cz), Meter.Create(40.0), Meter.Create(72.0));
        damField.DynamicWater.AddLog(
            Meter.Create(cx - perpX * 3.5), Meter.Create(cz - perpZ * 3.5),
            Meter.Create(cx + perpX * 3.5), Meter.Create(cz + perpZ * 3.5),
            Meter.Create(0.32),
            Fraction.Zero,
            sourceTag: 0);

        for (int i = 0; i < 60; i++)
            damField.DynamicWater.Step(Second.Create(0.05));

        double damUpDepth = damField.WaterAt(Meter.Create(upX), Meter.Create(upZ)).WaterDepthMeters.Meters().ToDisplayDouble();
        Assert.True(damUpDepth > baselineUpDepth + 0.02,
            $"Expected log across creek to pool water upstream (baseline={baselineUpDepth:0.000} m, dammed={damUpDepth:0.000} m).");
    }

    [Fact]
    public void ModifyBedTrench_UpdatesTerrainElevationAndRoutesWaterIntoTrench()
    {
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        (double cx, double cz, WaterSample hydro) = FindActiveCreekSite(field);
        double fx = hydro.FlowDirX.ToDisplayDouble();
        double fz = hydro.FlowDirZ.ToDisplayDouble();
        double perpX = -fz;
        double perpZ = fx;

        field.DynamicWater.UpdateFocus(Meter.Create(cx), Meter.Create(cz), Meter.Create(40.0), Meter.Create(72.0));

        // Pick a dry bank point 4 m laterally beside the creek.
        double trenchX = cx + perpX * 3.8;
        double trenchZ = cz + perpZ * 3.8;
        double beforeElev = field.ElevationAt(Meter.Create(trenchX), Meter.Create(trenchZ)).Meters().ToDisplayDouble();
        int revBefore = field.DynamicWater.BedRevision;

        // Carve a deep channel connecting the creek laterally out to (trenchX, trenchZ).
        for (int s = 0; s <= 4; s++)
        {
            double f = s / 4.0;
            field.DynamicWater.ModifyBed(
                Meter.Create(cx + perpX * (f * 4.2)),
                Meter.Create(cz + perpZ * (f * 4.2)),
                Meter.Create(1.4),
                Meter.Create(-1.2));
        }

        Assert.True(field.DynamicWater.HasBedEdits);
        Assert.True(field.DynamicWater.BedRevision > revBefore);

        double afterElev = field.ElevationAt(Meter.Create(trenchX), Meter.Create(trenchZ)).Meters().ToDisplayDouble();
        Assert.True(afterElev < beforeElev - 0.5,
            $"Expected TerrainField.ElevationAt to drop in dug trench (before={beforeElev:0.00}, after={afterElev:0.00}).");

        var dirtyCells = new List<CellCoord>();
        field.DynamicWater.GetAndClearDirtyBedCells(dirtyCells);
        Assert.NotEmpty(dirtyCells);

        for (int i = 0; i < 80; i++)
            field.DynamicWater.Step(Second.Create(0.05));

        WaterSample trenchWater = field.WaterAt(Meter.Create(trenchX), Meter.Create(trenchZ));
        Assert.True(trenchWater.WaterDepthMeters.Meters().ToDisplayDouble() > 0.02,
            $"Expected water to route into dug trench, got depth {trenchWater.WaterDepthMeters}.");
    }

    [Fact]
    public void ClosedBasin_ConservesMassAndHoldsLakeAtRest()
    {
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        // Find a dry highland flat region and dig a closed flat-rimmed basin.
        double cx = 100.0, cz = 100.0;
        field.DynamicWater.EnsureBlocksInBounds(Meter.Create(88.0), Meter.Create(88.0), Meter.Create(112.0), Meter.Create(112.0));
        field.DynamicWater.ModifyBed(Meter.Create(cx), Meter.Create(cz), Meter.Create(6.0), Meter.Create(-2.5));

        double centerBed = field.ElevationAt(Meter.Create(cx), Meter.Create(cz)).Meters().ToDisplayDouble();
        double surfaceElev = centerBed + 0.65;
        field.DynamicWater.FillToSurfaceElevation(
            Meter.Create(cx - 4.0), Meter.Create(cz - 4.0),
            Meter.Create(cx + 4.0), Meter.Create(cz + 4.0),
            Meter.Create(surfaceElev));

        double vol0 = field.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        Assert.True(vol0 > 0.1, "Expected positive water volume in closed basin.");

        for (int i = 0; i < 40; i++)
            field.DynamicWater.Step(Second.Create(0.05));

        double vol1 = field.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        double relMassErr = Math.Abs(vol1 - vol0) / vol0;
        Assert.True(relMassErr < 1e-6, $"Expected exact closed-basin mass conservation, got rel err {relMassErr:e3}.");

        DynamicWaterStats stats = field.DynamicWater.GetStats();
        Assert.True(stats.MaxSpeedMps.Mps().ToDisplayDouble() < 1e-6,
            $"Expected lake-at-rest zero velocity, got max speed {stats.MaxSpeedMps}.");
    }

    [Fact]
    public void ContinentalDivideSpineCreek_MaintainsContinuousWetFlowWithoutDryCheckering()
    {
        TerrainField field = TestTerrainCache.CreateWithCachedStageB(20260412);

        var segments = new List<StreamReachSegment>(1024);
        StageBSubBasinOutput originBasin = field.LocalFluvialErosion.StageBCoverage.GetOrSolveBasinAt(Meter.Zero, Meter.Zero);
        foreach ((long l3x, long l3z) in originBasin.Basin.InteriorL3Cells)
        {
            if (field.LocalFluvialErosion.StageBCoverage.TryGetL3Container(l3x, l3z, out StageBL3Container? cont) && cont is not null)
                segments.AddRange(cont.StreamSegments);
        }

        var targets = new List<StreamReachSegment>();
        foreach (StreamReachSegment seg in segments)
        {
            double sdx = (seg.EndXMeters - seg.StartXMeters).Meters().ToDisplayDouble();
            double sdz = (seg.EndZMeters - seg.StartZMeters).Meters().ToDisplayDouble();
            double segLen = Math.Sqrt(sdx * sdx + sdz * sdz);
            double d = 0.5 * (seg.StartMeanDepthMeters.Meters().ToDisplayDouble() + seg.EndMeanDepthMeters.Meters().ToDisplayDouble());
            double w = 0.5 * (seg.StartWidthMeters.Meters().ToDisplayDouble() + seg.EndWidthMeters.Meters().ToDisplayDouble());
            if (d >= 0.05 && w >= 0.50 && segLen >= 3.0)
            {
                targets.Add(seg);
                if (targets.Count >= 8)
                    break;
            }
        }
        Assert.True(targets.Count >= 1, "Expected at least one creek segment on ContinentalDivideSpine.");

        foreach (StreamReachSegment reach in targets)
        {
            double midX = 0.5 * (reach.StartXMeters.Meters().ToDisplayDouble() + reach.EndXMeters.Meters().ToDisplayDouble());
            double midZ = 0.5 * (reach.StartZMeters.Meters().ToDisplayDouble() + reach.EndZMeters.Meters().ToDisplayDouble());

            field.DynamicWater.UpdateFocus(Meter.Create(midX), Meter.Create(midZ), Meter.Create(48.0), Meter.Create(80.0));
            for (int i = 0; i < 60; i++)
                field.DynamicWater.Step(Second.Create(0.05));

            // Sample along the reach centerline at 0.25 m intervals.
            double sx = reach.StartXMeters.Meters().ToDisplayDouble();
            double sz = reach.StartZMeters.Meters().ToDisplayDouble();
            double ex = reach.EndXMeters.Meters().ToDisplayDouble();
            double ez = reach.EndZMeters.Meters().ToDisplayDouble();
            double len = Math.Sqrt((ex - sx) * (ex - sx) + (ez - sz) * (ez - sz));
            int sampleCount = Math.Max(12, (int)Math.Floor(len / 0.25));

            int drySamples = 0;
            int alternatingFlips = 0;
            bool? prevWet = null;
            for (int i = 0; i <= sampleCount; i++)
            {
                double f = i / (double)sampleCount;
                double wx = sx + (ex - sx) * f;
                double wz = sz + (ez - sz) * f;

                // Check max depth within ±0.25 m across channel width to account for sub-cell centerline offset.
                double maxLocalDepth = 0.0;
                for (double ox = -0.25; ox <= 0.25; ox += 0.25)
                {
                    for (double oz = -0.25; oz <= 0.25; oz += 0.25)
                    {
                        WaterSample ws = field.WaterAt(Meter.Create(wx + ox), Meter.Create(wz + oz));
                        double d = ws.WaterDepthMeters.Meters().ToDisplayDouble();
                        if (d > maxLocalDepth) maxLocalDepth = d;
                    }
                }

                bool isWet = maxLocalDepth > 0.005;
                if (!isWet) drySamples++;
                if (prevWet.HasValue && prevWet.Value != isWet) alternatingFlips++;
                prevWet = isWet;
            }

            Assert.True(drySamples == 0,
                $"Expected continuous creek flow along reach ({sx:0.0},{sz:0.0})->({ex:0.0},{ez:0.0}), " +
                $"but found {drySamples}/{sampleCount + 1} dry samples and {alternatingFlips} wet/dry flips.");
        }
    }

    [Fact]
    public void LiveSnowmelt_SouthSlopeMeltsFasterThanNorthAndFeedsSurfaceRunoff()
    {
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        var weather = new RockiesWeatherModel(seed: 42, startDayOfYear: Fraction.Of(135.0), startHourOfDay: HourOfDay.Hours(13.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;

        field.DynamicWater.AttachWeather(weather);
        field.DynamicWater.LiveWatershedSourcesEnabled = true;

        double cx = 120.0, cz = 120.0;
        field.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(104.0), Meter.Create(104.0),
            Meter.Create(136.0), Meter.Create(136.0),
            wake: true);

        // Build a steep mound so (120, 117) faces North (-Z) and (120, 123) faces South (+Z).
        field.DynamicWater.ModifyBed(Meter.Create(cx), Meter.Create(cz), Meter.Create(8.0), Meter.Create(6.0));
        // Clear ambient spring snow on surrounding blocks so only the r=10 m test mound feeds snowmelt.
        field.DynamicWater.ClearSnowOnAllocatedBlocks();
        // Seed uniform snowpack over impermeable bedrock so all meltwater stays as surface runoff.
        field.DynamicWater.ConfigureWatershedCircle(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(10.0),
            snowSweMeters: Meter.Create(0.25),
            soilThicknessMeters: Meter.Zero);

        Assert.True(field.DynamicWater.TrySampleSurfaceState(
            Meter.Create(cx), Meter.Create(cz - 3.0),
            out float northSnow0, out _, out _, out _));
        Assert.True(field.DynamicWater.TrySampleSurfaceState(
            Meter.Create(cx), Meter.Create(cz + 3.0),
            out float southSnow0, out _, out _, out _));
        double initialSweVol = field.DynamicWater.ComputeSnowSweVolumeInCircleM3(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(10.0)).ToDisplayDouble();
        int surfRevBefore = field.DynamicWater.SurfaceStateRevision;

        for (int i = 0; i < 400; i++)
            field.DynamicWater.Step(Second.Create(0.15)); // 60 s clear warm afternoon sun

        double afterSweVol = field.DynamicWater.ComputeSnowSweVolumeInCircleM3(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(10.0)).ToDisplayDouble();
        double surfaceVol = field.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();

        Assert.True(field.DynamicWater.TrySampleSurfaceState(
            Meter.Create(cx), Meter.Create(cz - 3.0),
            out float northSnow1, out _, out _, out _));
        Assert.True(field.DynamicWater.TrySampleSurfaceState(
            Meter.Create(cx), Meter.Create(cz + 3.0),
            out float southSnow1, out _, out _, out _));

        float northMelted = northSnow0 - northSnow1;
        float southMelted = southSnow0 - southSnow1;

        Assert.True(afterSweVol < initialSweVol, "Expected total snowpack SWE to decrease under clear warm afternoon sun.");
        Assert.True(northMelted > 0f && southMelted > northMelted * 1.15f,
            $"Expected south-facing slope to melt faster than north-facing slope (south={southMelted:0.00000} m, north={northMelted:0.00000} m).");
        Assert.True(surfaceVol > 0.005,
            $"Expected snowmelt over impermeable rock to feed surface runoff volume > 0.005 m^3, got {surfaceVol:0.00000} m^3.");
        Assert.True(field.DynamicWater.SurfaceStateRevision > surfRevBefore);
    }

    [Fact]
    public void LiveInfiltrationAndSeepage_BedrockShedsMoreRunoffAndSubsurfaceExfiltratesInHollow()
    {
        // Part A: Exposed bedrock (soil = 0) sheds more surface runoff than porous sandy loam soil.
        var bedrockField = TestTerrainCache.CreateWithCachedStageB(20260412);
        var soilField = TestTerrainCache.CreateWithCachedStageB(20260412);
        var weather = new RockiesWeatherModel(seed: 42, startDayOfYear: Fraction.Of(200.0), startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;

        double cx = 120.0, cz = 120.0;
        bedrockField.DynamicWater.EnsureBlocksInBounds(Meter.Create(112.0), Meter.Create(112.0), Meter.Create(128.0), Meter.Create(128.0), wake: true);
        soilField.DynamicWater.EnsureBlocksInBounds(Meter.Create(112.0), Meter.Create(112.0), Meter.Create(128.0), Meter.Create(128.0), wake: true);
        bedrockField.DynamicWater.ClearSoilAndSubsurfaceOnAllocatedBlocks();
        soilField.DynamicWater.ClearSoilAndSubsurfaceOnAllocatedBlocks();

        bedrockField.DynamicWater.ConfigureWatershedCircle(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(12.0),
            snowSweMeters: Meter.Zero,
            soilThicknessMeters: Meter.Zero);
        soilField.DynamicWater.ConfigureWatershedCircle(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(12.0),
            snowSweMeters: Meter.Zero,
            soilThicknessMeters: Meter.Create(1.0),
            subsurfaceSatFrac: Fraction.Of(0.25));

        double soilSubBefore = soilField.DynamicWater.ComputeTotalSubsurfaceVolumeM3().ToDisplayDouble();

        bedrockField.DynamicWater.AddWaterVolume(Meter.Create(cx), Meter.Create(cz), Meter.Create(5.5), Meter.Create(0.020));
        soilField.DynamicWater.AddWaterVolume(Meter.Create(cx), Meter.Create(cz), Meter.Create(5.5), Meter.Create(0.020));

        bedrockField.DynamicWater.AttachWeather(weather);
        soilField.DynamicWater.AttachWeather(weather);
        bedrockField.DynamicWater.LiveWatershedSourcesEnabled = true;
        soilField.DynamicWater.LiveWatershedSourcesEnabled = true;

        // Rawls (1983) sandy loam Ks = 1.09 cm/hr (3.03e-6 m/s) with psi = 0.1101 m infiltrates > 0.05 m^3
        // across the wetted patch over 90 s (600 x 0.15 s), while exposed bedrock retains surface runoff.
        for (int i = 0; i < 600; i++)
        {
            bedrockField.DynamicWater.Step(Second.Create(0.15));
            soilField.DynamicWater.Step(Second.Create(0.15));
        }

        double bedrockSurfVol = bedrockField.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        double soilSurfVol = soilField.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        double soilSubAfter = soilField.DynamicWater.ComputeTotalSubsurfaceVolumeM3().ToDisplayDouble();

        Assert.True(bedrockSurfVol > soilSurfVol + 0.05,
            $"Expected exposed bedrock to shed more surface runoff than sandy loam (bedrock={bedrockSurfVol:0.000} m^3, soil={soilSurfVol:0.000} m^3).");
        Assert.True(soilSubAfter > soilSubBefore + 0.05,
            $"Expected Green-Ampt infiltration to increase subsurface water (before={soilSubBefore:0.000} m^3, after={soilSubAfter:0.000} m^3).");

        // Part B: Lateral Darcy seepage converges into a hollow and exfiltrates as a natural spring.
        var hollowField = TestTerrainCache.CreateWithCachedStageB(20260412);
        hollowField.DynamicWater.EnsureBlocksInBounds(Meter.Create(112.0), Meter.Create(112.0), Meter.Create(128.0), Meter.Create(128.0), wake: true);
        hollowField.DynamicWater.ModifyBed(Meter.Create(cx), Meter.Create(cz), Meter.Create(5.0), Meter.Create(-1.2));
        hollowField.DynamicWater.ConfigureWatershedCircle(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(7.5),
            snowSweMeters: Meter.Zero,
            soilThicknessMeters: Meter.Create(0.80),
            subsurfaceSatFrac: Fraction.Of(0.99));
        hollowField.DynamicWater.ConfigureWatershedCircle(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(1.6),
            snowSweMeters: Meter.Zero,
            soilThicknessMeters: Meter.Create(0.25),
            subsurfaceSatFrac: Fraction.Of(0.96));

        hollowField.DynamicWater.AttachWeather(weather);
        hollowField.DynamicWater.LiveWatershedSourcesEnabled = true;

        Assert.Equal(0.0, hollowField.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble(), 6);

        for (int i = 0; i < 120; i++)
            hollowField.DynamicWater.Step(Second.Create(0.15));

        double springVol = hollowField.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        Assert.True(hollowField.DynamicWater.TrySampleDynamic(Meter.Create(cx), Meter.Create(cz), out DynamicWaterSample hollowSample));
        Assert.True(springVol > 0.005 && hollowSample.WaterDepthMeters.Meters().ToDisplayDouble() > 0.002,
            $"Expected lateral Darcy seepage to exfiltrate into hollow spring (vol={springVol:0.0000} m^3, depth={hollowSample.WaterDepthMeters}).");
    }

    [Fact]
    public void LiveDugDirtCarving_FreshTrenchScoursAndArmorsWhileMatureBedStaysStable()
    {
        // 1. Mature armored creek bed at real-time 1x Morfac stays steady.
        var matureField = TestTerrainCache.CreateWithCachedStageB(20260412);
        (double cx, double cz, _) = FindActiveCreekSite(matureField);
        matureField.DynamicWater.LiveDirtCarvingEnabled = true;
        matureField.DynamicWater.LiveCarvingMorfac = 1.0f;
        matureField.DynamicWater.UpdateFocus(Meter.Create(cx), Meter.Create(cz), Meter.Create(36.0), WorldGrid.L3Meters);

        Assert.True(matureField.DynamicWater.TrySampleSurfaceState(
            Meter.Create(cx), Meter.Create(cz),
            out _, out _, out float matureArmor0, out _));
        Assert.True(matureArmor0 >= 0.80f, $"Expected mature creek cell to initialize armored (>= 0.80), got {matureArmor0:0.00}.");

        double matureElev0 = matureField.ElevationAt(Meter.Create(cx), Meter.Create(cz)).Meters().ToDisplayDouble();
        for (int i = 0; i < 60; i++)
            matureField.DynamicWater.Step(Second.Create(0.05));
        double matureElev1 = matureField.ElevationAt(Meter.Create(cx), Meter.Create(cz)).Meters().ToDisplayDouble();
        Assert.True(Math.Abs(matureElev1 - matureElev0) < 0.005,
            $"Expected mature armored bed to remain steady at 1x real-time (delta={matureElev1 - matureElev0:0.0000} m).");

        // 2. Freshly dug unarmored dirt trench scours, arms, and triggers BedRevision + SurfaceStateRevision.
        var digField = TestTerrainCache.CreateWithCachedStageB(20260412);
        (double dcx, double dcz, _) = FindActiveCreekSite(digField, minSpeedMps: 0.65, maxSlopeFrac: 0.06, minDepthM: 0.14, preferMaxShear: true);

        digField.DynamicWater.LiveDirtCarvingEnabled = true;
        digField.DynamicWater.LiveCarvingMorfac = 120.0f;
        digField.DynamicWater.UpdateFocus(Meter.Create(dcx), Meter.Create(dcz), Meter.Create(40.0), Meter.Create(72.0));

        // Scrape cobble armor off a gentle patch along the active creek reach (no steep pit walls to slump in).
        digField.DynamicWater.ModifyBed(
            Meter.Create(dcx),
            Meter.Create(dcz),
            Meter.Create(2.0),
            Meter.Create(-0.08));

        double trenchX = dcx;
        double trenchZ = dcz;
        // Ensure plenty of erodible loose dirt remains if creek bank regolith was thin at this seed site.
        digField.DynamicWater.ConfigureWatershedCircle(
            Meter.Create(trenchX), Meter.Create(trenchZ), Meter.Create(1.5),
            soilThicknessMeters: Meter.Create(1.2),
            armorFrac: Fraction.Zero);

        Assert.True(digField.DynamicWater.TrySampleSurfaceState(
            Meter.Create(trenchX), Meter.Create(trenchZ),
            out _, out _, out float trenchArmorBefore, out float trenchSoilBefore));
        Assert.True(trenchArmorBefore < 0.01f, $"Expected dug trench armor to reset to 0, got {trenchArmorBefore:0.000}.");

        int bedRevAfterDig = digField.DynamicWater.BedRevision;
        int surfRevAfterDig = digField.DynamicWater.SurfaceStateRevision;

        for (int i = 0; i < 120; i++)
            digField.DynamicWater.Step(Second.Create(0.05));

        float maxPatchArmorAfter = 0f;
        float minPatchSoilAfter = float.MaxValue;
        for (double dz = -1.0; dz <= 1.0; dz += 0.5)
        {
            for (double dx = -1.0; dx <= 1.0; dx += 0.5)
            {
                if (digField.DynamicWater.TrySampleSurfaceState(
                    Meter.Create(trenchX + dx), Meter.Create(trenchZ + dz),
                    out _, out _, out float cellArm, out float cellSoil))
                {
                    if (cellArm > maxPatchArmorAfter) maxPatchArmorAfter = cellArm;
                    if (cellSoil < minPatchSoilAfter) minPatchSoilAfter = cellSoil;
                }
            }
        }
        Assert.True(digField.DynamicWater.BedRevision > bedRevAfterDig,
            "Expected live fluvial carving in dug trench to advance BedRevision.");
        Assert.True(digField.DynamicWater.SurfaceStateRevision > surfRevAfterDig,
            "Expected live fluvial carving in dug trench to advance SurfaceStateRevision.");
        Assert.True(maxPatchArmorAfter > trenchArmorBefore + 0.002f && minPatchSoilAfter < trenchSoilBefore - 0.002f,
            $"Expected dug trench patch to scour and build armor (armor {trenchArmorBefore:0.000}->{maxPatchArmorAfter:0.000}, soil {trenchSoilBefore:0.000}->{minPatchSoilAfter:0.000}).");

        // Verify zero-alloc surface state snapshot fill API.
        var snapshots = new List<DynamicWaterBlockSnapshot>();
        digField.DynamicWater.CopyActiveBlockSnapshots(snapshots);
        int cellCount = DynamicWaterField.BlockCells * DynamicWaterField.BlockCells;
        var snowOut = new float[cellCount];
        var soilOut = new float[cellCount];
        var armorOut = new float[cellCount];
        var subWetOut = new float[cellCount];
        var depositOut = new float[cellCount];
        Assert.True(digField.DynamicWater.FillBlockSurfaceStateArrays(
            snapshots[0].Bx, snapshots[0].Bz, snowOut, soilOut, armorOut, subWetOut, depositOut));
    }

    [Fact]
    public void WaterSinks_ClosedPondEvaporationAndSeepage_ReduceVolumeAndPreventRunawayFlooding()
    {
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        var weather = new RockiesWeatherModel(seed: 42, startDayOfYear: Fraction.Of(200.0), startHourOfDay: HourOfDay.Hours(13.0));
        weather.Override = RockiesWeatherOverride.ClearWarm;

        double cx = 100.0, cz = 100.0;
        field.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(88.0), Meter.Create(88.0),
            Meter.Create(112.0), Meter.Create(112.0),
            wake: true);
        field.DynamicWater.ModifyBed(Meter.Create(cx), Meter.Create(cz), Meter.Create(6.0), Meter.Create(-2.5));

        field.DynamicWater.AttachWeather(weather);
        field.DynamicWater.LiveWatershedSourcesEnabled = true;
        field.DynamicWater.ClearSnowOnAllocatedBlocks();
        field.DynamicWater.ClearSoilAndSubsurfaceOnAllocatedBlocks();

        double centerBed = field.ElevationAt(Meter.Create(cx), Meter.Create(cz)).Meters().ToDisplayDouble();
        field.DynamicWater.FillToSurfaceElevation(
            Meter.Create(cx - 4.0), Meter.Create(cz - 4.0),
            Meter.Create(cx + 4.0), Meter.Create(cz + 4.0),
            Meter.Create(centerBed + 0.65));

        double vol0 = field.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        Assert.True(vol0 > 1.0, $"Expected closed pond volume > 1.0 m^3, got {vol0:0.000}.");

        for (int i = 0; i < 400; i++)
            field.DynamicWater.Step(Second.Create(0.15)); // 60 s clear warm summer midday

        double vol1 = field.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        double volDrop = vol0 - vol1;
        Assert.True(volDrop > 1e-4,
            $"Expected Penman evaporation + Rosenberry lakebed seepage to reduce closed pond volume (before={vol0:0.000000}, after={vol1:0.000000}).");

        // Now add a steady small trickle inflow below the pond's combined sink rate; volume must remain bounded.
        double volBeforeTrickle = vol1;
        for (int cycle = 0; cycle < 4; cycle++)
        {
            // Trickle ~3.14e-5 m^3 every 30 s (~1.05e-6 m^3/s), well below midday pond sink (~6.5e-6 m^3/s).
            field.DynamicWater.AddWaterVolume(
                Meter.Create(cx), Meter.Create(cz),
                Meter.Create(1.0),
                Meter.Create(1.0e-5));
            for (int i = 0; i < 200; i++)
                field.DynamicWater.Step(Second.Create(0.15));
        }

        double volAfterTrickle = field.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        Assert.True(volAfterTrickle <= volBeforeTrickle,
            $"Expected pond sinks to bound volume under small steady trickle (before={volBeforeTrickle:0.000000}, after={volAfterTrickle:0.000000}).");
    }

    [Fact]
    public void WaterSinks_SnowSublimationAndGrowingSeasonET_ReduceSnowpackAndSoilMoisture()
    {
        double cx = 120.0, cz = 120.0;

        // 1. Cold dry freezing air: Hood et al. (1999) snow sublimation reduces SWE without liquid melt; ET is suppressed.
        var winterField = TestTerrainCache.CreateWithCachedStageB(20260412);
        var winterWeather = new RockiesWeatherModel(seed: 42, startDayOfYear: Fraction.Of(15.0), startHourOfDay: HourOfDay.Hours(2.0));
        winterWeather.Override = RockiesWeatherOverride.FreezingNight;

        winterField.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(112.0), Meter.Create(112.0),
            Meter.Create(128.0), Meter.Create(128.0),
            wake: true);
        winterField.DynamicWater.AttachWeather(winterWeather);
        winterField.DynamicWater.LiveWatershedSourcesEnabled = true;
        winterField.DynamicWater.ClearSnowOnAllocatedBlocks();
        winterField.DynamicWater.ConfigureWatershedCircle(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(7.5),
            snowSweMeters: Meter.Create(0.10),
            soilThicknessMeters: Meter.Create(1.0),
            subsurfaceSatFrac: Fraction.Of(0.50));

        double swe0 = winterField.DynamicWater.ComputeTotalSnowSweVolumeM3().ToDisplayDouble();
        double winterSub0 = winterField.DynamicWater.ComputeTotalSubsurfaceVolumeM3().ToDisplayDouble();

        for (int i = 0; i < 400; i++)
            winterField.DynamicWater.Step(Second.Create(0.15)); // 60 s freezing night

        double swe1 = winterField.DynamicWater.ComputeTotalSnowSweVolumeM3().ToDisplayDouble();
        double winterSub1 = winterField.DynamicWater.ComputeTotalSubsurfaceVolumeM3().ToDisplayDouble();
        double winterSurf = winterField.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();

        double sweLoss = swe0 - swe1;
        double winterSubLoss = winterSub0 - winterSub1;
        Assert.True(sweLoss > 1e-6,
            $"Expected freezing dry air to sublimate snowpack SWE (before={swe0:0.000000}, after={swe1:0.000000}).");
        Assert.Equal(0.0, winterSurf, 6);

        // 2. Warm sunny summer midday: Priestley-Taylor growing-season ET draws down soil moisture much faster.
        var summerField = TestTerrainCache.CreateWithCachedStageB(20260412);
        var summerWeather = new RockiesWeatherModel(seed: 42, startDayOfYear: Fraction.Of(200.0), startHourOfDay: HourOfDay.Hours(13.0));
        summerWeather.Override = RockiesWeatherOverride.ClearWarm;

        summerField.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(112.0), Meter.Create(112.0),
            Meter.Create(128.0), Meter.Create(128.0),
            wake: true);
        summerField.DynamicWater.AttachWeather(summerWeather);
        summerField.DynamicWater.LiveWatershedSourcesEnabled = true;
        summerField.DynamicWater.ClearSnowOnAllocatedBlocks();
        summerField.DynamicWater.ConfigureWatershedCircle(
            Meter.Create(cx), Meter.Create(cz), Meter.Create(7.5),
            snowSweMeters: Meter.Zero,
            soilThicknessMeters: Meter.Create(1.0),
            subsurfaceSatFrac: Fraction.Of(0.50));

        double summerSub0 = summerField.DynamicWater.ComputeTotalSubsurfaceVolumeM3().ToDisplayDouble();

        for (int i = 0; i < 400; i++)
            summerField.DynamicWater.Step(Second.Create(0.15)); // 60 s clear warm summer midday

        double summerSub1 = summerField.DynamicWater.ComputeTotalSubsurfaceVolumeM3().ToDisplayDouble();
        double summerSubLoss = summerSub0 - summerSub1;

        Assert.True(summerSubLoss > winterSubLoss * 5.0 && summerSubLoss > 1e-4,
            $"Expected warm summer growing-season ET to drain soil moisture much faster than freezing night (summerLoss={summerSubLoss:0.000000} m^3, winterLoss={winterSubLoss:0.000000} m^3).");
    }

    [Fact]
    public void MultiBlockClosedBasin_WakesSleepingNeighborAcrossSeamAndConservesMass()
    {
        var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        // Span the 16 m block seam at x = 128.0 between block (7, 7) and block (8, 7).
        field.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(112.0), Meter.Create(112.0),
            Meter.Create(144.0), Meter.Create(128.0),
            wake: true);
        field.DynamicWater.ModifyBed(Meter.Create(128.0), Meter.Create(120.0), Meter.Create(7.0), Meter.Create(-2.5));

        // Let both blocks settle to sleep before injecting water solely inside block (7, 7).
        for (int i = 0; i < 30; i++)
            field.DynamicWater.Step(Second.Create(0.10));

        Assert.Equal(0, field.DynamicWater.GetStats().AwakeBlocks);

        field.DynamicWater.AddWaterVolume(
            Meter.Create(125.5), Meter.Create(120.0),
            Meter.Create(2.0), Meter.Create(0.35));

        double vol0 = field.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        Assert.True(vol0 > 0.5);

        for (int i = 0; i < 120; i++)
            field.DynamicWater.Step(Second.Create(0.05));

        double vol1 = field.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        double relMassErr = Math.Abs(vol1 - vol0) / vol0;
        Assert.True(relMassErr < 1e-6,
            $"Expected multi-block closed basin across x=128 seam to conserve mass, got rel err {relMassErr:e3}.");

        Assert.True(field.DynamicWater.TrySampleDynamic(Meter.Create(129.0), Meter.Create(120.0), out DynamicWaterSample eastSample));
        Assert.True(eastSample.WaterDepthMeters.Meters().ToDisplayDouble() > 0.01,
            $"Expected water to spill across x=128 seam into woken neighbor block, got depth {eastSample.WaterDepthMeters}.");
    }

    [Fact]
    public void MultiBlockDarcyAndSlumping_ConserveMassAcrossBlockSeam()
    {
        // Part A: Lateral Darcy seepage across x = 128.0 into an initially dry-subsurface neighbor block.
        var darcyField = TestTerrainCache.CreateWithCachedStageB(20260412);
        var winterWeather = new RockiesWeatherModel(seed: 42, startDayOfYear: Fraction.Of(15.0), startHourOfDay: HourOfDay.Hours(2.0));
        winterWeather.Override = RockiesWeatherOverride.FreezingNight;

        darcyField.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(112.0), Meter.Create(112.0),
            Meter.Create(144.0), Meter.Create(128.0),
            wake: true);
        darcyField.DynamicWater.AttachWeather(winterWeather);
        darcyField.DynamicWater.LiveWatershedSourcesEnabled = true;
        darcyField.DynamicWater.ClearSnowOnAllocatedBlocks();
        darcyField.DynamicWater.ConfigureWatershedCircle(
            Meter.Create(128.0), Meter.Create(120.0), Meter.Create(12.0),
            snowSweMeters: Meter.Zero,
            soilThicknessMeters: Meter.Create(1.0),
            subsurfaceSatFrac: Fraction.Zero);
        // Saturate strictly on the west block (7, 7) right up to the x = 128.0 seam.
        darcyField.DynamicWater.ConfigureWatershedCircle(
            Meter.Create(126.0), Meter.Create(120.0), Meter.Create(2.0),
            subsurfaceSatFrac: Fraction.Of(0.85));

        double totalWater0 = darcyField.DynamicWater.ComputeTotalSubsurfaceVolumeM3().ToDisplayDouble()
            + darcyField.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();

        for (int i = 0; i < 80; i++)
            darcyField.DynamicWater.Step(Second.Create(0.15));

        double totalWater1 = darcyField.DynamicWater.ComputeTotalSubsurfaceVolumeM3().ToDisplayDouble()
            + darcyField.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();

        Assert.True(darcyField.DynamicWater.TrySampleSurfaceState(
            Meter.Create(128.125), Meter.Create(120.0),
            out _, out float eastWetness, out _, out _));
        Assert.True(eastWetness > 0.02f,
            $"Expected lateral Darcy seepage across x=128 seam into east block, got wetness {eastWetness:0.000}.");

        double relDarcyErr = Math.Abs(totalWater1 - totalWater0) / totalWater0;
        Assert.True(relDarcyErr < 1e-4,
            $"Expected multi-block Darcy seepage to conserve total water across seam, got rel err {relDarcyErr:e3}.");

        // Part B: 32-degree bank slumping across x = 128.0 when east block is sleeping and armored.
        var slumpField = TestTerrainCache.CreateWithCachedStageB(20260412);
        slumpField.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(112.0), Meter.Create(112.0),
            Meter.Create(144.0), Meter.Create(128.0),
            wake: true);
        slumpField.DynamicWater.ConfigureWatershedCircle(
            Meter.Create(128.0), Meter.Create(120.0), Meter.Create(12.0),
            snowSweMeters: Meter.Zero,
            soilThicknessMeters: Meter.Create(2.0),
            subsurfaceSatFrac: Fraction.Zero,
            armorFrac: Fraction.Of(0.9));
        // Dig solely inside west block (7, 7) right beside the x = 128.0 seam.
        slumpField.DynamicWater.ModifyBed(Meter.Create(126.8), Meter.Create(120.0), Meter.Create(1.15), Meter.Create(-1.5));

        for (int i = 0; i < 30; i++)
            slumpField.DynamicWater.Step(Second.Create(0.10));

        Assert.True(slumpField.DynamicWater.TrySampleSurfaceState(
            Meter.Create(128.125), Meter.Create(120.0),
            out _, out _, out _, out float eastSoil0));
        double totalSoil0 = slumpField.DynamicWater.ComputeTotalSoilVolumeM3().ToDisplayDouble();

        slumpField.DynamicWater.LiveDirtCarvingEnabled = true;
        slumpField.DynamicWater.LiveCarvingMorfac = 120.0f;

        for (int i = 0; i < 20; i++)
            slumpField.DynamicWater.Step(Second.Create(0.10));

        Assert.True(slumpField.DynamicWater.TrySampleSurfaceState(
            Meter.Create(128.125), Meter.Create(120.0),
            out _, out _, out _, out float eastSoil1));
        double totalSoil1 = slumpField.DynamicWater.ComputeTotalSoilVolumeM3().ToDisplayDouble();

        Assert.True(eastSoil1 < eastSoil0 - 0.01f,
            $"Expected bank soil on sleeping east block to slump across x=128 seam (before={eastSoil0:0.000}, after={eastSoil1:0.000}).");
        Assert.True(Math.Abs(totalSoil1 - totalSoil0) < 1e-8,
            $"Expected cross-seam bank slumping to conserve exact soil volume (before={totalSoil0:0.000000}, after={totalSoil1:0.000000}).");
    }

    [Fact]
    public void DeepPool4m_RespectsCflOnFirstStep_AndCarvedBlocksEvictAndExhumeOnDig()
    {
        // 1. 4 m deep pool filled via FillToSurfaceElevation must update MaxWaveSpeedMps and stay CFL-stable.
        var poolField = TestTerrainCache.CreateWithCachedStageB(20260412);
        poolField.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(88.0), Meter.Create(88.0),
            Meter.Create(112.0), Meter.Create(112.0),
            wake: true);
        poolField.DynamicWater.ModifyBed(Meter.Create(100.0), Meter.Create(100.0), Meter.Create(8.0), Meter.Create(-6.0));
        double bedCenter = poolField.ElevationAt(Meter.Create(100.0), Meter.Create(100.0)).Meters().ToDisplayDouble();
        poolField.DynamicWater.FillToSurfaceElevation(
            Meter.Create(95.0), Meter.Create(95.0),
            Meter.Create(105.0), Meter.Create(105.0),
            Meter.Create(bedCenter + 4.0));

        double vol0 = poolField.DynamicWater.ComputeTotalVolumeM3().ToDisplayDouble();
        poolField.DynamicWater.Step(Second.Create(0.15));
        DynamicWaterStats step1Stats = poolField.DynamicWater.GetStats();
        Assert.True(step1Stats.LastSubsteps > 1,
            $"Expected 4 m deep pool to take > 1 CFL substep on step 0, got {step1Stats.LastSubsteps}.");

        for (int i = 1; i < 40; i++)
            poolField.DynamicWater.Step(Second.Create(0.15));

        DynamicWaterStats finalStats = poolField.DynamicWater.GetStats();
        double vol1 = finalStats.TotalVolumeM3.ToDisplayDouble();
        double maxSpd = finalStats.MaxSpeedMps.Mps().ToDisplayDouble();
        Assert.True(double.IsFinite(vol1) && double.IsFinite(maxSpd) && maxSpd <= 12.01,
            $"Expected finite physical speeds in 4 m pool, got maxSpd={maxSpd}, vol={vol1}.");
        Assert.True(Math.Abs(vol1 - vol0) / vol0 < 1e-5,
            $"Expected 4 m pool mass conservation, got rel err {Math.Abs(vol1 - vol0) / vol0:e3}.");

        // 2. Eviction under LiveDirtCarvingEnabled must unload distant carved blocks from _blocks.
        var evictField = TestTerrainCache.CreateWithCachedStageB(20260412);
        (double cx, double cz, _) = FindActiveCreekSite(evictField);
        evictField.DynamicWater.LiveDirtCarvingEnabled = true;
        evictField.DynamicWater.LiveCarvingMorfac = 120.0f;
        evictField.DynamicWater.UpdateFocus(Meter.Create(cx), Meter.Create(cz), Meter.Create(32.0), Meter.Create(48.0));

        for (int i = 0; i < 60; i++)
            evictField.DynamicWater.Step(Second.Create(0.05));

        var initialSnapshots = new List<DynamicWaterBlockSnapshot>();
        evictField.DynamicWater.CopyActiveBlockSnapshots(initialSnapshots);
        var originalSet = initialSnapshots.Select(s => (s.Bx, s.Bz)).ToHashSet();
        Assert.NotEmpty(originalSet);

        evictField.DynamicWater.UpdateFocus(Meter.Create(cx + 500.0), Meter.Create(cz + 500.0), Meter.Create(32.0), Meter.Create(48.0));
        var afterSnapshots = new List<DynamicWaterBlockSnapshot>();
        evictField.DynamicWater.CopyActiveBlockSnapshots(afterSnapshots);
        Assert.DoesNotContain(afterSnapshots, s => originalSet.Contains((s.Bx, s.Bz)));

        // 3. ModifyBed must exhume buried geology boulders even when LiveDirtCarvingEnabled == false.
        var digField = TestTerrainCache.CreateWithCachedStageB(20260412);
        Assert.False(digField.DynamicWater.LiveDirtCarvingEnabled);
        var buried = new List<GeologyBuriedBoulder>();
        digField.Geology.CollectBuriedBouldersInBounds(
            Meter.Create(-120.0), Meter.Create(-120.0),
            Meter.Create(120.0), Meter.Create(120.0),
            buried);

        GeologyBuriedBoulder targetBoulder = default;
        bool foundBuried = false;
        foreach (GeologyBuriedBoulder gb in buried)
        {
            // DynamicWaterField exhumation rasterizes hydraulic obstacle boulders (R >= 0.45 m, H >= 0.38 m);
            // smaller cobbles are represented by Rickenmann & Recking bed roughness.
            if (gb.RadiusMeters < Meter.Create(0.45) || gb.HeightMeters < Meter.Create(0.38))
                continue;
            Meter surfBed = digField.ElevationAt(gb.XMeters, gb.ZMeters);
            if (!RockiesGeologyField.ShouldExhume(gb, surfBed) && gb.TopElevMeters <= surfBed)
            {
                targetBoulder = gb;
                foundBuried = true;
                break;
            }
        }
        Assert.True(foundBuried, "Expected at least one unexhumed buried boulder in [-120, 120]^2.");

        digField.DynamicWater.ModifyBed(targetBoulder.XMeters, targetBoulder.ZMeters, Meter.Create(2.0), Meter.Create(-3.0));
        Assert.True(digField.DynamicWater.ExhumedGeologyBoulderCount > 0,
            "Expected ModifyBed to exhume buried boulder even when LiveDirtCarvingEnabled == false.");
        Assert.NotEmpty(digField.DynamicWater.GeologyBoulders);
    }

    [Fact]
    public void RiverIce_GrowsInColdCalmPool_ResistsFastRapids_AndMeltsInWarmSpringSun()
    {
        // 1. Calm pool freezing growth (Ashton 1989) & Sturm (1997) snow insulation slowdown.
        static TerrainField BuildCalmPool(bool withSnowCover)
        {
            var f = TestTerrainCache.CreateWithCachedStageB(20260412);
            var w = new RockiesWeatherModel(seed: 42, startDayOfYear: Fraction.Of(15.0), startHourOfDay: HourOfDay.Hours(2.0));
            w.Override = RockiesWeatherOverride.FreezingNight;

            f.DynamicWater.EnsureBlocksInBounds(
                Meter.Create(88.0), Meter.Create(88.0),
                Meter.Create(112.0), Meter.Create(112.0),
                wake: true);
            f.DynamicWater.ModifyBed(Meter.Create(100.0), Meter.Create(100.0), Meter.Create(6.0), Meter.Create(-2.5));
            f.DynamicWater.AttachWeather(w);
            f.DynamicWater.LiveWatershedSourcesEnabled = true;
            f.DynamicWater.ClearSnowOnAllocatedBlocks();
            f.DynamicWater.ClearIceOnAllocatedBlocks();
            f.DynamicWater.ClearSoilAndSubsurfaceOnAllocatedBlocks();
            if (withSnowCover)
            {
                f.DynamicWater.ConfigureWatershedCircle(
                    Meter.Create(100.0), Meter.Create(100.0), Meter.Create(5.5),
                    snowSweMeters: Meter.Create(0.10));
            }

            double centerBed = f.ElevationAt(Meter.Create(100.0), Meter.Create(100.0)).Meters().ToDisplayDouble();
            f.DynamicWater.FillToSurfaceElevation(
                Meter.Create(96.0), Meter.Create(96.0),
                Meter.Create(104.0), Meter.Create(104.0),
                Meter.Create(centerBed + 0.65));
            return f;
        }

        TerrainField barePool = BuildCalmPool(withSnowCover: false);
        TerrainField snowPool = BuildCalmPool(withSnowCover: true);

        for (int i = 0; i < 600; i++)
        {
            barePool.DynamicWater.Step(Second.Create(0.15)); // 90 s freezing night
            snowPool.DynamicWater.Step(Second.Create(0.15));
        }

        double bareIceM = barePool.DynamicWater.SampleIceThicknessMeters(Meter.Create(100.0), Meter.Create(100.0)).Meters().ToDisplayDouble();
        double snowIceM = snowPool.DynamicWater.SampleIceThicknessMeters(Meter.Create(100.0), Meter.Create(100.0)).Meters().ToDisplayDouble();
        Assert.True(bareIceM > 1e-5, $"Expected freezing air to grow ice on calm bare pool, got {bareIceM:e3} m.");
        Assert.True(bareIceM > snowIceM * 3.0,
            $"Expected Sturm snow cover to strongly insulate and slow ice growth (bare={bareIceM:e3} m, snow={snowIceM:e3} m).");

        // Verify 65x65 visual grid readout returns non-zero ice matching SampleIceThicknessMeters.
        const int vCount = 65 * 65;
        var sy = new float[vCount];
        var dp = new float[vCount];
        var vx = new float[vCount];
        var vz = new float[vCount];
        var fr = new float[vCount];
        var tb = new float[vCount];
        var iceGrid = new float[vCount];
        int bxPool = (int)Math.Floor(100.0 / DynamicWaterField.BlockSpanMeters);
        int bzPool = (int)Math.Floor(100.0 / DynamicWaterField.BlockSpanMeters);
        Assert.True(barePool.DynamicWater.FillBlockVisualGrid65(bxPool, bzPool, sy, dp, vx, vz, fr, tb, iceGrid));
        Assert.Contains(iceGrid, v => v > 1e-5f);

        // 2. Fast turbulent creek resists freezing compared to calm pool, and undercuts under warm water.
        var rapidField = TestTerrainCache.CreateWithCachedStageB(20260412);
        var tileSegs = new List<StreamReachSegment>();
        rapidField.Hydrology.CollectStreamSegmentsInBounds(
            Meter.Create(-728.0), Meter.Create(-728.0),
            Meter.Create(728.0), Meter.Create(728.0),
            tileSegs);
        double fastX = 0.0, fastZ = 0.0, bestSpd = -1.0;
        for (int i = 0; i < tileSegs.Count; i++)
        {
            StreamReachSegment seg = tileSegs[i];
            Meter xm = Meter.Create(0.5 * (seg.StartXMeters.Meters().ToDisplayDouble() + seg.EndXMeters.Meters().ToDisplayDouble()));
            Meter zm = Meter.Create(0.5 * (seg.StartZMeters.Meters().ToDisplayDouble() + seg.EndZMeters.Meters().ToDisplayDouble()));
            WaterSample ws = rapidField.Hydrology.SampleAt(xm, zm);
            double spd = ws.CurrentSpeedMps.Mps().ToDisplayDouble();
            if (ws.Kind is WaterKind.Creek or WaterKind.River
                && ws.WaterDepthMeters.Meters().ToDisplayDouble() >= 0.14
                && ws.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble() >= 0.15
                && spd > bestSpd)
            {
                bestSpd = spd;
                fastX = xm.Meters().ToDisplayDouble();
                fastZ = zm.Meters().ToDisplayDouble();
            }
        }
        Assert.True(bestSpd >= 0.55, $"Expected fast creek reach in the origin sub-basin, found max speed {bestSpd:0.00} m/s.");

        var winterWeather = new RockiesWeatherModel(seed: 42, startDayOfYear: Fraction.Of(15.0), startHourOfDay: HourOfDay.Hours(2.0));
        winterWeather.Override = RockiesWeatherOverride.FreezingNight;
        rapidField.DynamicWater.UpdateFocus(Meter.Create(fastX), Meter.Create(fastZ), Meter.Create(24.0), Meter.Create(48.0));
        rapidField.DynamicWater.AttachWeather(winterWeather);
        rapidField.DynamicWater.LiveWatershedSourcesEnabled = true;
        rapidField.DynamicWater.ClearSnowOnAllocatedBlocks();
        rapidField.DynamicWater.ClearIceOnAllocatedBlocks();

        for (int i = 0; i < 400; i++)
            rapidField.DynamicWater.Step(Second.Create(0.15));

        double rapidIceM = rapidField.DynamicWater.SampleIceThicknessMeters(Meter.Create(fastX), Meter.Create(fastZ)).Meters().ToDisplayDouble();
        Assert.True(rapidIceM < bareIceM * 0.55,
            $"Expected fast turbulent creek ({bestSpd:0.00} m/s) to resist freezing vs calm pool (rapid={rapidIceM:e3} m, calm={bareIceM:e3} m).");

        // 3. Winter seeded pool melts in warm sunny spring air (Bilello 1980 + solar + Ashton 1986).
        var springField = TestTerrainCache.CreateWithCachedStageB(20260412);
        var winterSeedWeather = new RockiesWeatherModel(seed: 42, startDayOfYear: Fraction.Of(20.0), startHourOfDay: HourOfDay.Hours(2.0));
        winterSeedWeather.Override = RockiesWeatherOverride.FreezingNight;
        springField.DynamicWater.EnsureBlocksInBounds(
            Meter.Create(88.0), Meter.Create(88.0),
            Meter.Create(112.0), Meter.Create(112.0),
            wake: true);
        springField.DynamicWater.ModifyBed(Meter.Create(100.0), Meter.Create(100.0), Meter.Create(6.0), Meter.Create(-2.5));
        double springBed = springField.ElevationAt(Meter.Create(100.0), Meter.Create(100.0)).Meters().ToDisplayDouble();
        springField.DynamicWater.FillToSurfaceElevation(
            Meter.Create(96.0), Meter.Create(96.0),
            Meter.Create(104.0), Meter.Create(104.0),
            Meter.Create(springBed + 0.65));
        springField.DynamicWater.AttachWeather(winterSeedWeather);
        springField.DynamicWater.ClearSnowOnAllocatedBlocks();

        double seededIce0 = springField.DynamicWater.SampleIceThicknessMeters(Meter.Create(100.0), Meter.Create(100.0)).Meters().ToDisplayDouble();
        Assert.True(seededIce0 >= 0.20, $"Expected winter calm pool to seed >= 0.20 m ice, got {seededIce0:0.000} m.");

        // Advance weather to warm sunny spring midday without re-seeding/overwriting the existing thick winter ice sheet.
        winterSeedWeather.Override = RockiesWeatherOverride.ClearWarm;
        winterSeedWeather.Advance(Second.Create(120.0 * 86400.0 + 11.0 * 3600.0));
        springField.DynamicWater.LiveWatershedSourcesEnabled = true;

        double iceBeforeMelt = springField.DynamicWater.SampleIceThicknessMeters(Meter.Create(100.0), Meter.Create(100.0)).Meters().ToDisplayDouble();
        for (int i = 0; i < 400; i++)
            springField.DynamicWater.Step(Second.Create(0.15)); // 60 s warm sunny melt

        double iceAfterMelt = springField.DynamicWater.SampleIceThicknessMeters(Meter.Create(100.0), Meter.Create(100.0)).Meters().ToDisplayDouble();
        Assert.True(iceAfterMelt < iceBeforeMelt - 1e-5,
            $"Expected warm sunny spring air to melt lake ice (before={iceBeforeMelt:0.000000} m, after={iceAfterMelt:0.000000} m).");
    }
}
