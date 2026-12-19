using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public class IntegratedWorldSystemsTests
{
    private static IEnumerable<(Meter XMeters, Meter ZMeters, WaterSample Sample)> EnumerateActiveCreekStations(
        LiveFlood flood,
        double minDepthMeters = 0.08,
        double minSpeedMps = 0.35)
    {
        Meter minDepth = Meter.Create(minDepthMeters);
        SpeedMps minSpeed = SpeedMps.Mps(Fraction.Of(minSpeedMps));
        foreach ((Meter xm, Meter zm, WaterSample ws) in flood.Stations)
        {
            if (ws.IsSubmerged && ws.WaterDepthMeters >= minDepth && ws.CurrentSpeedMps >= minSpeed)
                yield return (xm, zm, ws);
        }
    }

    [Fact]
    public void WaterArrival_ColdObserverWalkingUpToCreekMatchesResidentObserverWithoutSurge()
    {
        using TerrainField resident = TestTerrainCache.CreateWithCachedStageB(42);
        using TerrainField arriving = TestTerrainCache.CreateWithCachedStageB(42);
        using var a = new LiveFlood(resident);
        using var b = new LiveFlood(arriving);
        var (x, z, _) = EnumerateActiveCreekStations(a)
            .Where(s => s.Sample.DischargeM3PerSec > DischargeM3PerSec.Zero)
            .OrderByDescending(s => s.Sample.DischargeM3PerSec.CubicMetersPerSec().ToDisplayDouble())
            .First();

        resident.DynamicWater.UpdateFocus(x, z);
        arriving.DynamicWater.UpdateFocus(x + Meter.Create(52), z, Meter.Create(16), Meter.Create(32));
        a.Advance(1);
        b.Advance(1);

        WaterSample before = arriving.WaterAt(x, z);
        arriving.DynamicWater.UpdateFocus(x, z);
        WaterSample after = arriving.WaterAt(x, z);
        Assert.Equal(before, after);

        int wet = 0;
        for (int dz = -12; dz <= 12; dz++)
        {
            for (int dx = -12; dx <= 12; dx++)
            {
                Meter px = x + Meter.Create(dx), pz = z + Meter.Create(dz);
                WaterSample expected = resident.WaterAt(px, pz);
                Assert.Equal(expected, arriving.WaterAt(px, pz));
                Assert.Equal(resident.ElevationAt(px, pz), arriving.ElevationAt(px, pz));
                if (expected.IsSubmerged) ++wet;
            }
        }
        Assert.True(wet >= 10);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void ObserverIndependence_VisitedVsUnvisitedHydrologyEcologyCompactionAnd2mSnow_Match()
    {
        // Discover an active creek and a forested L3 cell inside the same Stage B sub-basin on a probe field.
        // Seed 42's unanchored origin sits in forested montane/subalpine Rockies (~3,040 m ASL).
        const int testSeed = 42;
        Meter creekX = Meter.Zero, creekZ = Meter.Zero;
        int upSubX = 0, upSubZ = 0;
        bool foundUpstreamForest = false;

        using (TerrainField probe = TestTerrainCache.CreateWithCachedStageB(testSeed))
        using (var flood = new LiveFlood(probe))
        {
            StageBCoverageManager probeStageB = probe.StageBCoverage;
            foreach ((Meter xm, Meter zm, WaterSample _) in EnumerateActiveCreekStations(flood))
            {
                int sx = WorldGrid.WorldToCoord(WorldGridLevel.L3, xm);
                int sz = WorldGrid.WorldToCoord(WorldGridLevel.L3, zm);
                probeStageB.GetL7SubBasins(xm, zm, out _, out UnifiedSubBasinDescriptor activeBasin);
                foreach ((long ix, long iz) in activeBasin.InteriorL3Cells)
                {
                    if (ix == sx && iz == sz)
                        continue;
                    int wsx = (int)ix;
                    int wsz = (int)iz;
                    EcoCellFeaturesView view = probe.GetCellFeatures(wsx, wsz);
                    if (view.Trees.Length >= 8 && view.ConiferLai > LeafAreaIndex.Of(0.4))
                    {
                        creekX = xm;
                        creekZ = zm;
                        upSubX = wsx;
                        upSubZ = wsz;
                        foundUpstreamForest = true;
                        break;
                    }
                }
                if (foundUpstreamForest)
                    break;
            }
        }
        Assert.True(foundUpstreamForest, "Expected at least one forested L3 cell in the active Stage B sub-basin.");

        Meter upX = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, upSubX);
        Meter upZ = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, upSubZ);

        // 1. Strict Observer Independence (Visited early vs. NEVER visited until Day 5, with lockstep live GPU hydrology):
        using TerrainField fieldVisited = TestTerrainCache.CreateWithCachedStageB(testSeed);
        using TerrainField fieldUnvisited = TestTerrainCache.CreateWithCachedStageB(testSeed);
        using var floodVisited = new LiveFlood(fieldVisited);
        using var floodUnvisited = new LiveFlood(fieldUnvisited);
        var weatherVisited = new RockiesWeatherModel(testSeed, startDayOfYear: Fraction.Of(135.0), startHourOfDay: HourOfDay.Hours(12.0))
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };
        var weatherUnvisited = new RockiesWeatherModel(testSeed, startDayOfYear: Fraction.Of(135.0), startHourOfDay: HourOfDay.Hours(12.0))
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };
        fieldVisited.AttachWeather(weatherVisited);
        fieldUnvisited.AttachWeather(weatherUnvisited);

        // World A visits the upstream forest cell BEFORE stepping; World B never visits it until Day 5.
        EcoCellFeaturesView earlyVisit = fieldVisited.GetCellFeatures(upSubX, upSubZ);
        Assert.True(earlyVisit.Trees.Length >= 8);
        Assert.False(fieldUnvisited.HasEcohydrologyCell(upSubX, upSubZ));

        for (int day = 1; day <= 5; day++)
        {
            weatherVisited.Advance(Second.Create(86400.0), TempDeltaC.DeltaC(7.0));
            weatherUnvisited.Advance(Second.Create(86400.0), TempDeltaC.DeltaC(7.0));
            floodVisited.Advance(5, weatherVisited);
            floodUnvisited.Advance(5, weatherUnvisited);
            WorldTimeSeconds now = WorldTimeSeconds.Seconds(weatherVisited.SimTimeSeconds.Seconds());
            fieldVisited.Ecohydrology.JumpCellToWorldTime(upSubX, upSubZ, now);
        }

        WorldTimeSeconds day5Time = WorldTimeSeconds.Seconds(weatherVisited.SimTimeSeconds.Seconds());
        Fraction flowVisited = fieldVisited.WaterAt(creekX, creekZ).DischargeM3PerSec.CubicMetersPerSec();
        Fraction flowUnvisited = fieldUnvisited.WaterAt(creekX, creekZ).DischargeM3PerSec.CubicMetersPerSec();

        // Materialize upstream cell in World B at Day 5 and verify bit-exact parity across hydrology and ecology.
        fieldUnvisited.Ecohydrology.JumpCellToWorldTime(upSubX, upSubZ, day5Time);
        EcohydrologySubCellState visitedDay5 = fieldVisited.Ecohydrology.EnsureMaterialized(upSubX, upSubZ);
        EcohydrologySubCellState unvisitedDay5 = fieldUnvisited.Ecohydrology.EnsureMaterialized(upSubX, upSubZ);

        Assert.Equal(flowVisited.ToDisplayDouble(), flowUnvisited.ToDisplayDouble(), precision: 12);
        Assert.Equal(fieldVisited.SampleSoilSaturationFrac(upX, upZ).ToDisplayDouble(),
            fieldUnvisited.SampleSoilSaturationFrac(upX, upZ).ToDisplayDouble(), precision: 12);
        Assert.True(visitedDay5.BitExactEquals(unvisitedDay5),
            "Visited-early and late-materialized upstream forest cells must be bit-identical at Day 5.");

        // 2. Compaction + Late Historical Catch-Up: compacting visited cell on Day 5, advancing BOTH worlds to Day 8,
        //    and catching up must match the uncompacted control bit-identically at Day 8.
        Assert.True(fieldVisited.Ecohydrology.CompactCell(upSubX, upSubZ));
        for (int day = 6; day <= 8; day++)
        {
            weatherVisited.Advance(Second.Create(86400.0), TempDeltaC.DeltaC(7.0));
            weatherUnvisited.Advance(Second.Create(86400.0), TempDeltaC.DeltaC(7.0));
            floodVisited.Advance(5, weatherVisited);
            floodUnvisited.Advance(5, weatherUnvisited);
        }
        WorldTimeSeconds day8Time = WorldTimeSeconds.Seconds(weatherVisited.SimTimeSeconds.Seconds());
        EcohydrologySubCellState rebuiltUp = fieldVisited.Ecohydrology.EnsureMaterialized(upSubX, upSubZ);
        Assert.True(rebuiltUp.LastUpdatedWorldTimeSeconds < day8Time);
        fieldVisited.Ecohydrology.JumpCellToWorldTime(upSubX, upSubZ, day8Time);
        fieldUnvisited.Ecohydrology.JumpCellToWorldTime(upSubX, upSubZ, day8Time);
        EcohydrologySubCellState controlDay8 = fieldUnvisited.Ecohydrology.EnsureMaterialized(upSubX, upSubZ);
        Assert.True(rebuiltUp.LastUpdatedWorldTimeSeconds >= WorldTimeSeconds.FromDays(Fraction.Of(day8Time.Days().FloorToLong())));
        Assert.True(rebuiltUp.BitExactEquals(controlDay8),
            "Compacted-and-rebuilt cell caught up to Day 8 must be bit-identical to uncompacted control.");

        // 3. TerrainWorld routes real 2 m GPU watershed snow water equivalent cleanly on a snow-free summer date:
        //    zero SWE yields zero snow depth; loading 0.38 m SWE into the same real GPU grid produces positive snow depth.
        using TerrainField summerField = TestTerrainCache.CreateWithCachedStageB(testSeed);
        using var summerWorld = new TerrainWorld(summerField, new BodyState(), new TerrainWorldState(),
            new WorldClock(HourOfDay.Hours(12.0)), WorldSeconds.Seconds(0.25))
        {
            UseDynamicWeather = true,
        };
        summerWorld.Weather.Reset(startDayOfYear: Fraction.Of(195.0), startHourOfDay: HourOfDay.Hours(12.0));
        summerField.AttachWeather(summerWorld.Weather);
        summerWorld.State.PositionXMeters = upX;
        summerWorld.State.PositionZMeters = upZ;

        const int patchSide = 16;
        Meter elevAsl = summerField.Geology.SampleEffectiveAslMeters(summerField.ElevationAt(upX, upZ));
        Meter originX = upX - Meter.Create(patchSide);
        Meter originZ = upZ - Meter.Create(patchSide);
        var staticCells = new UnifiedCell2mStatic[patchSide * patchSide];
        for (int i = 0; i < staticCells.Length; i++)
        {
            staticCells[i] = new UnifiedCell2mStatic(
                elevAslMeters: elevAsl,
                regolithDepthMeters: Meter.Create(1.0),
                normalXFrac: Fraction.Zero,
                normalYFrac: Fraction.One,
                normalZFrac: Fraction.Zero,
                canopyShadeFrac: Fraction.Zero,
                canopySnowPassFrac: Fraction.One,
                treeLai: LeafAreaIndex.Zero,
                rootDepthMeters: Meter.Zero,
                inBasin: true,
                d50Meters: Meter.Create(0.025));
        }
        var descriptor = new UnifiedSubBasinDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(upSubX, upSubZ),
            grid: new UnifiedSubBasinGridBounds(originX, originZ, patchSide, patchSide, WorldGrid.L0Meters),
            drainageAreaM2: AreaM2.SquareMeters(WorldGrid.L0AreaM2.SquareMeters() * Fraction.Of(staticCells.Length)),
            inBasinCellCount: staticCells.Length,
            pourPointCellX: 0,
            pourPointCellZ: 0,
            minElevAslMeters: elevAsl,
            maxElevAslMeters: elevAsl,
            pourPointElevAslMeters: elevAsl,
            outletFaces: Array.Empty<UnifiedOutletFace>());
        var grid = new UnifiedBasinStaticGrid(descriptor, staticCells);

        static UnifiedCell2mDynamic[] MakeUniformSnowState(int count, Meter sweMeters)
        {
            var dyn = new UnifiedCell2mDynamic[count];
            var cell = new UnifiedCell2mDynamic(
                snowWaterEquivalentMeters: sweMeters,
                soilWaterMeters: Meter.Create(0.25),
                surfaceDepthMeters: Meter.Zero,
                cumInfilMeters: Meter.Zero,
                qxM2PerSec: UnitDischargeM2PerSec.Zero,
                qzM2PerSec: UnitDischargeM2PerSec.Zero,
                canopyStoreMeters: Meter.Zero,
                lossAccumMeters: Meter.Zero);
            Array.Fill(dyn, cell);
            return dyn;
        }

        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(grid, MakeUniformSnowState(staticCells.Length, Meter.Zero));
        gpu.PublishResidentHydrology();
        summerField.AttachUnified2mHydrology(gpu);
        summerWorld.SyncDynamicEnvironment();
        Assert.True(summerField.TrySampleWatershedSnowSweMeters(upX, upZ, out Meter zeroWsSwe));
        Assert.Equal(Meter.Zero, zeroWsSwe);
        Assert.Equal(Meter.Zero, summerWorld.CurrentSnowSupport.SnowDepthMeters);

        gpu.LoadSubBasin(grid, MakeUniformSnowState(staticCells.Length, Meter.Create(0.38)));
        gpu.PublishResidentHydrology();
        summerWorld.SyncDynamicEnvironment();
        Assert.True(summerField.TrySampleWatershedSnowSweMeters(upX, upZ, out Meter snowWsSwe));
        Assert.Equal(0.38, snowWsSwe.Meters().ToDisplayDouble(), precision: 6);
        Assert.True(summerWorld.CurrentSnowSupport.SnowDepthMeters > Meter.Zero,
            "Expected TerrainWorld.CurrentSnowSupport to reflect authoritative 2 m GPU hydrology snow depth on a snow-free summer date.");
    }
}
