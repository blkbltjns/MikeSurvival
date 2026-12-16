using MikeSurvival.WalkSim;

namespace MikeSurvival.Model.Tests;

public class TerrainWorldTests
{
    [Fact]
    public void SamplingDistantTerrainWaterAndCanopyDoesNotExpandStageACoverage()
    {
        using var field = new TerrainField(42);
        long frozenBefore = field.VoronoiTerrain.CachedFrozenL3NodeCount;
        foreach (int cellX in new[] { -350, 370 })
        {
            const int cellZ = -120;
            Meter x = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, cellX);
            Meter z = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, cellZ);
            _ = field.SampleHorizonElevationMeters(x, z);
            _ = field.SampleHorizonSurfaceAt(x, z);
            _ = field.VoronoiTerrain.IsKnownHorizonTarn(x, z);
            _ = field.SampleFarCanopySummary(cellX, cellZ, useHorizonElevation: true);
        }
        Assert.Equal(frozenBefore, field.VoronoiTerrain.CachedFrozenL3NodeCount);
        Assert.Equal(0, field.VoronoiTerrain.PendingSolveQueueCount);
    }

    [Fact]
    public void InfiniteTerrainFieldCoversRealRockiesSurfaces()
    {
        TerrainField field = TestTerrainCache.CreateWithCachedStageB(42);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int x = -6000; x <= 6000; x += 150)
        {
            for (int z = -6000; z <= 6000; z += 150)
                seen.Add(field.SampleMacroSurfaceAt(Meter.Create(x), Meter.Create(z)));
        }

        // Also include real carved Stage B valley floor around origin for trail ("road") and wet creek ("gravel").
        TerrainField carved = TestTerrainCache.GetReadOnly(42);
        for (int x = -300; x <= 300; x += 12)
        {
            for (int z = -300; z <= 300; z += 12)
                seen.Add(carved.SurfaceAt(Meter.Create(x), Meter.Create(z)));
        }

        string[] expected = { "grass", "dirt", "rock", "snow", "gravel" };
        foreach (string surface in expected)
            Assert.Contains(surface, seen);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void TerrainFieldIsContinuousAndFiniteAtMultiKilometerCoordinates()
    {
        TerrainField field = TestTerrainCache.CreateWithCachedStageB();
        Meter xFar = Meter.Create(48_320.0);
        Meter zFar = Meter.Create(-73_910.0);
        double h0 = field.ElevationAt(xFar, zFar).Meters().ToDisplayDouble();
        double h1 = field.ElevationAt(Meter.Create(48_321.0), zFar).Meters().ToDisplayDouble();

        Assert.True(double.IsFinite(h0) && h0 >= 1.0 && h0 < 2500.0);
        Assert.True(Math.Abs(h1 - h0) < 3.0, "Adjacent 1 m points should stay geologically continuous.");
        // Deterministic repeat query at the exact same far coordinate.
        Assert.Equal(h0, field.ElevationAt(xFar, zFar).Meters().ToDisplayDouble(), precision: 9);
    }

    [Fact]
    public void GradeAlongIsOddSymmetricWhenDirectionFlips()
    {
        TerrainField field = TestTerrainCache.GetReadOnly();
        Meter x = Meter.Create(-30.0);
        Meter z = Meter.Create(-80.0);
        GradePct forward = field.GradeAlong(x, z, Fraction.Of(0.6), Fraction.Of(-0.8));
        GradePct backward = field.GradeAlong(x, z, Fraction.Of(-0.6), Fraction.Of(0.8));

        Assert.Equal(-forward.Percent().ToDisplayDouble(),
            backward.Percent().ToDisplayDouble(), precision: 6);
    }

    [Fact]
    public void WalkingAcrossUnboundedTerrainMovesFreelyAndDrainsBody()
    {
        TerrainField field = TestTerrainCache.CreateWithCachedStageB();
        var world = new TerrainWorld(field, WorldSeconds.Seconds(0.25));
        world.SetMovement(
            SpeedMps.Create(Meter.Create(1.4), Second.Create(1.0)),
            Fraction.Of(0.0), Fraction.Of(-1.0),
            LoadKg.Zero, LoadKg.From(Kilogram.Create(16.0)));

        world.Advance(Second.Create(300.0));

        Assert.True(world.PositionZMeters < Meter.Create(-280.0), "Should travel past old 250 m box without clamping.");
        Assert.True(world.State.OdometerMeters > Meter.Create(280.0));
        Assert.True(world.Body.State.GlycogenStorePct < GlycogenPct.Pct(100.0));

        WorldReadout readout = WorldReadout.Read(world, LoadKg.Zero, LoadKg.From(Kilogram.Create(16.0)));
        Assert.True(readout.IsTerrainWorld);
        Assert.True(readout.OdometerMeters > 280.0);
        Assert.True(readout.PositionZMeters < -280.0);
    }

    [Fact]
    public void TerrainWorldIsFrameRateInvariantForSameElapsedSpan()
    {
        TerrainField field = TestTerrainCache.CreateWithCachedStageB();
        var worldA = new TerrainWorld(field, WorldSeconds.Seconds(0.25));
        var worldB = new TerrainWorld(field, WorldSeconds.Seconds(0.25));

        SpeedMps pace = SpeedMps.Create(Meter.Create(1.5), Second.Create(1.0));
        worldA.SetMovement(pace, Fraction.Of(0.3), Fraction.Of(-0.95), LoadKg.Zero, LoadKg.Zero);
        worldB.SetMovement(pace, Fraction.Of(0.3), Fraction.Of(-0.95), LoadKg.Zero, LoadKg.Zero);

        for (int i = 0; i < 60; i++)
            worldA.Advance(Second.Create(0.5));
        for (int i = 0; i < 600; i++)
            worldB.Advance(Second.Create(0.05));

        Assert.Equal(worldA.State.PositionXMeters.Meters().ToDisplayDouble(),
            worldB.State.PositionXMeters.Meters().ToDisplayDouble(), precision: 5);
        Assert.Equal(worldA.State.PositionZMeters.Meters().ToDisplayDouble(),
            worldB.State.PositionZMeters.Meters().ToDisplayDouble(), precision: 5);
        Assert.Equal(worldA.Body.State.ReserveLegsPct.Percent().ToDisplayDouble(),
            worldB.Body.State.ReserveLegsPct.Percent().ToDisplayDouble(), precision: 5);
    }

    [Fact]
    public void EcohydrologyCellWoodlandPacksNonOverlappingTreesRespectingSurfacesAndChannels()
    {
        TerrainField field = TestTerrainCache.GetReadOnly();

        // Locate a predominantly grass/dirt woodland centered L3 (54 m) cell within a small search window.
        CellCoord woodlandCoord = default;
        bool foundWoodland = false;
        for (int cz = -5; cz <= 5 && !foundWoodland; cz++)
        {
            for (int cx = -5; cx <= 5 && !foundWoodland; cx++)
            {
                var c = new CellCoord(cx, cz);
                (Meter ox, Meter oz) = c.OriginMeters();
                double minX = ox.Meters().ToDisplayDouble();
                double minZ = oz.Meters().ToDisplayDouble();
                int good = 0;
                for (int iz = 0; iz < 4; iz++)
                {
                    for (int ix = 0; ix < 4; ix++)
                    {
                        Meter xm = Meter.Create(minX + 6.75 + ix * 13.5);
                        Meter zm = Meter.Create(minZ + 6.75 + iz * 13.5);
                        string s = field.SurfaceAt(xm, zm);
                        Meter asl = field.Geology.SampleEffectiveAslMeters(field.ElevationAt(xm, zm));
                        double sl = field.SteepnessPctAt(xm, zm).Percent().ToDisplayDouble();
                        if ((s is "grass" or "dirt") && asl < Meter.Create(3300.0) && sl < 22.0)
                            good++;
                    }
                }
                if (good >= 12)
                {
                    woodlandCoord = c;
                    foundWoodland = true;
                }
            }
        }
        Assert.True(foundWoodland, "Expected a dense woodland L3 (54 m) cell near origin.");

        EcoCellFeaturesView eco = field.GetCellFeatures(woodlandCoord.CellX, woodlandCoord.CellZ);
        ReadOnlySpan<EcoTree> trees = eco.Trees.Span;
        Assert.True(trees.Length >= 18, $"Expected >= 18 history-grown woodland trees in L3 (54 m) cell, got {trees.Length}.");
        Assert.True(eco.ConiferLai + eco.AspenLai > LeafAreaIndex.Of(0.5),
            $"Expected emergent woodland tree LAI > 0.5, got conifer={eco.ConiferLai}, aspen={eco.AspenLai}.");

        for (int i = 0; i < trees.Length; i++)
        {
            EcoTree a = trees[i];
            string surf = field.SurfaceAt(a.XMeters, a.ZMeters);
            Assert.False(surf is "rock" or "snow" or "road",
                $"Tree placed on disallowed surface '{surf}'.");
            Assert.True(field.IsClearOfFluvialChannel(a.XMeters, a.ZMeters, Meter.Create(0.5)),
                $"Tree at ({a.XMeters},{a.ZMeters}) intruded into active fluvial channel.");

            double ax = a.XMeters.Meters().ToDisplayDouble();
            double az = a.ZMeters.Meters().ToDisplayDouble();
            for (int j = i + 1; j < trees.Length; j++)
            {
                EcoTree b = trees[j];
                double bx = b.XMeters.Meters().ToDisplayDouble();
                double bz = b.ZMeters.Meters().ToDisplayDouble();
                double distSq = (ax - bx) * (ax - bx) + (az - bz) * (az - bz);
                Assert.True(distSq >= 0.90 * 0.90 - 1e-6,
                    $"History-grown trees overlap at distance {Math.Sqrt(distSq):0.2} m.");
            }
        }
    }

    [Fact]
    public void AlpineStrataAndCragsStayContinuousWithStrongerLocalSlopeThanLowValleys()
    {
        TerrainField field = TestTerrainCache.CreateWithCachedStageB(42);
        var alpineSlopes = new List<double>();
        var valleySlopes = new List<double>();
        double maxAlpineFineStepJump = 0.0;
        double maxAlpineMeterStepJump = 0.0;
        int jumpX = 0, jumpZ = 0;

        for (int x = -6000; x <= 6000; x += 250)
        {
            for (int z = -6000; z <= 6000; z += 250)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                double h = field.RawElevationAt(xm, zm).Meters().ToDisplayDouble();
                double asl = field.Geology.SampleEffectiveAslMeters(Meter.Create(h)).Meters().ToDisplayDouble();
                double hx1 = field.RawElevationAt(Meter.Create(x + 1.0), zm).Meters().ToDisplayDouble();
                double hx0 = field.RawElevationAt(Meter.Create(x - 1.0), zm).Meters().ToDisplayDouble();
                double hz1 = field.RawElevationAt(xm, Meter.Create(z + 1.0)).Meters().ToDisplayDouble();
                double hz0 = field.RawElevationAt(xm, Meter.Create(z - 1.0)).Meters().ToDisplayDouble();
                double gx = (hx1 - hx0) * 0.5;
                double gz = (hz1 - hz0) * 0.5;
                double slopePct = Math.Sqrt(gx * gx + gz * gz) * 100.0;

                if (asl > 3450.0)
                {
                    alpineSlopes.Add(slopePct);
                    double hfx = field.RawElevationAt(Meter.Create(x + 0.01), zm).Meters().ToDisplayDouble();
                    double hfz = field.RawElevationAt(xm, Meter.Create(z + 0.01)).Meters().ToDisplayDouble();
                    maxAlpineFineStepJump = Math.Max(maxAlpineFineStepJump, Math.Max(Math.Abs(hfx - h), Math.Abs(hfz - h)));

                    double jump = Math.Max(Math.Abs(hx1 - h), Math.Abs(hz1 - h));
                    if (jump > maxAlpineMeterStepJump)
                    {
                        maxAlpineMeterStepJump = jump;
                        jumpX = x;
                        jumpZ = z;
                    }
                }
                else if (asl < 2950.0)
                {
                    valleySlopes.Add(slopePct);
                }
            }
        }

        Assert.True(alpineSlopes.Count >= 20, $"Expected >= 20 alpine sample points, got {alpineSlopes.Count}.");
        Assert.True(valleySlopes.Count >= 20, $"Expected >= 20 valley sample points, got {valleySlopes.Count}.");
        Assert.True(maxAlpineFineStepJump < 0.15,
            $"Expected C1-continuous alpine terrain (< 0.15 m per 0.01 m step), got {maxAlpineFineStepJump:0.000} m.");
        Assert.True(maxAlpineMeterStepJump < 10.0,
            $"Expected bounded alpine 1 m step (< 10.0 m per 1 m step), got {maxAlpineMeterStepJump:0.00} m at ({jumpX}, {jumpZ}).");

        double alpineMean = alpineSlopes.Average();
        double valleyMean = valleySlopes.Average();
        Assert.True(alpineMean > valleyMean,
            $"Expected steeper alpine slopes ({alpineMean:0.00}%) than low valley ({valleyMean:0.00}%).");
    }

    [Fact]
    public void ProceduralCells_MaintainClearanceBetweenTreesAndRockLandmarksAcrossCells()
    {
        TerrainField field = TestTerrainCache.GetReadOnly(20260412);
        var store = new WorldCellStore();
        var trees = new List<WorldFeature>();
        var rocks = new List<WorldFeature>();

        for (int cz = -3; cz <= 3; cz++)
        {
            for (int cx = -3; cx <= 3; cx++)
            {
                CellState cell = store.GetOrCreateProcedural(field, new CellCoord(cx, cz));
                foreach (WorldFeature f in cell.Features)
                {
                    if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                        trees.Add(f);
                    else if (f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang)
                        rocks.Add(f);
                }
            }
        }

        Assert.True(trees.Count > 200, $"Expected > 200 trees, got {trees.Count}.");
        Assert.True(rocks.Count > 20, $"Expected > 20 rock landmarks, got {rocks.Count}.");

        foreach (WorldFeature tree in trees)
        {
            double treeH = tree.HeightMeters.Meters().ToDisplayDouble();
            double trunkR = WorldCellStore.EstimateTreeTrunkClearanceRadiusMeters(tree.HeightMeters).Meters().ToDisplayDouble();
            double tx = tree.XMeters.Meters().ToDisplayDouble();
            double tz = tree.ZMeters.Meters().ToDisplayDouble();

            foreach (WorldFeature rock in rocks)
            {
                double rockR = WorldCellStore.RockFootprintRadiusMeters(rock).Meters().ToDisplayDouble();
                double rx = rock.XMeters.Meters().ToDisplayDouble();
                double rz = rock.ZMeters.Meters().ToDisplayDouble();
                double dx = tx - rx;
                double dz = tz - rz;
                double dist = Math.Sqrt(dx * dx + dz * dz);
                double minClear = trunkR + rockR;

                Assert.True(dist >= minClear - 1e-6,
                    $"Tree {tree.Id} (h={treeH:0.1} m) overlaps {rock.Kind} {rock.Id} " +
                    $"(rockR={rockR:0.2} m): dist={dist:0.2} m < min={minClear:0.2} m.");
            }
        }
    }

    [Fact]
    public void ProceduralForestCells_PopulateTreesAcrossCellBorderWithoutCorridor()
    {
        TerrainField field = TestTerrainCache.GetReadOnly(20260412);
        var store = new WorldCellStore();

        static bool IsWoodlandCell(TerrainField f, CellCoord c)
        {
            (Meter ox, Meter oz) = c.OriginMeters();
            double minX = ox.Meters().ToDisplayDouble();
            double minZ = oz.Meters().ToDisplayDouble();
            int good = 0;
            for (int iz = 0; iz < 4; iz++)
            {
                for (int ix = 0; ix < 4; ix++)
                {
                    Meter xm = Meter.Create(minX + 6.75 + ix * 13.5);
                    Meter zm = Meter.Create(minZ + 6.75 + iz * 13.5);
                    string s = f.SurfaceAt(xm, zm);
                    Meter eM = f.ElevationAt(xm, zm);
                    double asl = f.Geology.SampleEffectiveAslMeters(eM).Meters().ToDisplayDouble();
                    double sl = f.SteepnessPctAt(xm, zm).Percent().ToDisplayDouble();
                    if ((s is "grass" or "dirt") && asl < 3150.0 && sl < 22.0)
                        good++;
                }
            }
            return good >= 12;
        }

        // Verify across adjacent woodland cell pairs that trees populate right up to both sides of L3 (54 m)
        // cell borders without any artificial dead-zone corridor.
        var northPairs = new List<(CellCoord North, CellCoord South)>();
        for (int cz = -8; cz <= 7 && northPairs.Count < 4; cz++)
        {
            for (int cx = -8; cx <= 8 && northPairs.Count < 4; cx++)
            {
                var a = new CellCoord(cx, cz);
                var b = new CellCoord(cx, cz + 1);
                if (IsWoodlandCell(field, a) && IsWoodlandCell(field, b))
                    northPairs.Add((a, b));
            }
        }

        Assert.NotEmpty(northPairs);

        double minNorthBorderDist = double.MaxValue;
        double minSouthBorderDist = double.MaxValue;
        foreach ((CellCoord nCoord, CellCoord sCoord) in northPairs)
        {
            CellState northCell = store.GetOrCreateProcedural(field, nCoord);
            CellState southCell = store.GetOrCreateProcedural(field, sCoord);
            double borderZ = sCoord.OriginMeters().MinZMeters.Meters().ToDisplayDouble();

            foreach (WorldFeature f in northCell.Features)
            {
                if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                    minNorthBorderDist = Math.Min(minNorthBorderDist, borderZ - f.ZMeters.Meters().ToDisplayDouble());
            }
            foreach (WorldFeature f in southCell.Features)
            {
                if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                    minSouthBorderDist = Math.Min(minSouthBorderDist, f.ZMeters.Meters().ToDisplayDouble() - borderZ);
            }
        }

        Assert.True(minNorthBorderDist <= 1.5, $"Expected trees within 1.5 m north of cell border, closest was {minNorthBorderDist:F2} m.");
        Assert.True(minSouthBorderDist <= 1.5, $"Expected trees within 1.5 m south of cell border, closest was {minSouthBorderDist:F2} m.");
    }

    [Fact]
    public async System.Threading.Tasks.Task AsyncWeatherWindWorker_StressWithAdvanceAndDynamicWaterLogs_DrainsCleanlyWithoutRaces()
    {
        using TerrainField field = TestTerrainCache.CreateWithCachedStageB(20260412);
        using var world = new TerrainWorld(field)
        {
            UseDynamicWeather = true,
        };
        world.ForceSyncDynamicEnvironmentNow();
        world.StartAsyncWeatherWindWorker();
        Assert.True(world.UseAsyncWeatherWindWorker);

        using var cts = new System.Threading.CancellationTokenSource();
        var waterTask = System.Threading.Tasks.Task.Run(() =>
        {
            int iter = 0;
            while (!cts.Token.IsCancellationRequested)
            {
                double offset = (iter % 12) * 1.5;
                field.DynamicWater.AddLog(
                    Meter.Create(offset - 2.0), Meter.Create(2.0),
                    Meter.Create(offset + 2.0), Meter.Create(2.0),
                    sourceTag: 0);
                field.DynamicWater.AddBoulder(
                    Meter.Create(offset), Meter.Create(-3.0),
                    sourceTag: 0);
                if (iter % 4 == 3)
                {
                    // The weather worker may still be reading a captured set
                    // when a later edit removes every player obstacle.
                    var captured = field.DynamicWater.SnapshotPlayerObstacles();
                    for (int i = 0; i < captured.Logs.Length + captured.Boulders.Length; i++)
                        Assert.True(field.DynamicWater.RemoveNearestPlayerObstacle(
                            Meter.Zero, Meter.Zero, Meter.Create(32)));
                    Assert.NotEmpty(captured.Logs);
                    Assert.NotEmpty(captured.Boulders);
                    var cleared = field.DynamicWater.SnapshotPlayerObstacles();
                    Assert.Empty(cleared.Logs);
                    Assert.Empty(cleared.Boulders);
                }
                iter++;
            }
        });

        try
        {
            const int steps = 120;
            Second dt = Second.Create(2.0);
            for (int i = 0; i < steps; i++)
            {
                LoadKg pack = (i % 20 < 10) ? LoadKg.Kg(Fraction.Of(12.0)) : LoadKg.Zero;
                LoadKg hand = (i % 15 < 5) ? LoadKg.Kg(Fraction.Of(4.0)) : LoadKg.Zero;
                world.SetMovement(SpeedMps.Mps(Fraction.Of(1.2)), Fraction.One, Fraction.Zero, hand, pack);
                world.WeatherTempOffsetC = (i % 30 < 15) ? TempC.C(0.0) : TempC.C(-3.0);
                world.Advance(dt);
                world.SyncDynamicEnvironment();
            }
        }
        finally
        {
            cts.Cancel();
            await waterTask;
        }

        world.ShutdownAsyncWeatherWindWorker();
        Assert.False(world.UseAsyncWeatherWindWorker);

        double simAfterShutdown = world.Weather.SimTimeSeconds.Seconds().ToDisplayDouble();
        Assert.True(simAfterShutdown >= 239.0,
            $"Expected ShutdownAsyncWeatherWindWorker to drain deferred weather advance (>= 239 s), got {simAfterShutdown:F2} s.");
        Assert.True(double.IsFinite(world.CurrentLocalWind.SpeedMps.Mps().ToDisplayDouble()));
        Assert.True(double.IsFinite(world.CurrentMicroShelter.EffectiveConvectiveWindMps.Mps().ToDisplayDouble()));
        Assert.True(double.IsFinite(world.Environment.AmbientTempC.Celsius().ToDisplayDouble()));
        Assert.True(double.IsFinite(world.CurrentSnowSupport.SnowDepthMeters.Meters().ToDisplayDouble()));
        Assert.True(double.IsFinite(world.CurrentPrecipitation.VisibilityMeters.Meters().ToDisplayDouble()));

        // Verify synchronous path continues advancing weather cleanly after shutdown.
        world.Advance(Second.Create(10.0));
        double simAfterSync = world.Weather.SimTimeSeconds.Seconds().ToDisplayDouble();
        Assert.True(simAfterSync >= simAfterShutdown + 9.5,
            $"Expected post-shutdown sync Advance to advance weather (+10 s), got {simAfterShutdown:F2} -> {simAfterSync:F2} s.");
    }
}
