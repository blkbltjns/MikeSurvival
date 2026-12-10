using MikeSurvival.WalkSim;

namespace MikeSurvival.Model.Tests;

public class TerrainWorldTests
{
    [Fact]
    public void InfiniteTerrainFieldCoversAllEightModeledSurfaces()
    {
        var field = new TerrainField();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int x = -1200; x <= 1200; x += 24)
        {
            for (int z = -1200; z <= 1200; z += 24)
                seen.Add(field.SurfaceAt(Meter.Create(x), Meter.Create(z)));
        }

        string[] expected = { "grass", "dirt", "rock", "snow", "gravel", "road", "sand", "mud" };
        foreach (string surface in expected)
            Assert.Contains(surface, seen);
    }

    [Fact]
    public void TerrainFieldIsContinuousAndFiniteAtMultiKilometerCoordinates()
    {
        var field = new TerrainField();
        Meter xFar = Meter.Create(48_320.0);
        Meter zFar = Meter.Create(-73_910.0);
        double h0 = field.ElevationAt(xFar, zFar).Meters().ToDisplayDouble();
        double h1 = field.ElevationAt(Meter.Create(48_321.0), zFar).Meters().ToDisplayDouble();

        Assert.True(double.IsFinite(h0) && h0 >= 1.0 && h0 < 200.0);
        Assert.True(Math.Abs(h1 - h0) < 2.0, "Adjacent 1 m points should stay geologically continuous.");
        // Deterministic repeat query at the exact same far coordinate.
        Assert.Equal(h0, field.ElevationAt(xFar, zFar).Meters().ToDisplayDouble(), precision: 9);
    }

    [Fact]
    public void GradeAlongIsOddSymmetricWhenDirectionFlips()
    {
        var field = new TerrainField();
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
        var field = new TerrainField();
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
        var field = new TerrainField();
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
    public void ForestStandExpansionPacksDenseNonOverlappingTreesAndRespectsClearingsAndSurfaces()
    {
        var field = new TerrainField();

        // Locate a predominantly grass/dirt woodland chunk within a small search window.
        ChunkCoord woodlandCoord = default;
        bool foundWoodland = false;
        for (int cz = -8; cz <= 8 && !foundWoodland; cz++)
        {
            for (int cx = -8; cx <= 8 && !foundWoodland; cx++)
            {
                var c = new ChunkCoord(cx, cz);
                (Meter ox, Meter oz) = c.OriginMeters();
                double minX = ox.Meters().ToDisplayDouble();
                double minZ = oz.Meters().ToDisplayDouble();
                int good = 0;
                for (int iz = 0; iz < 4; iz++)
                {
                    for (int ix = 0; ix < 4; ix++)
                    {
                        Meter xm = Meter.Create(minX + 8.0 + ix * 16.0);
                        Meter zm = Meter.Create(minZ + 8.0 + iz * 16.0);
                        string s = field.SurfaceAt(xm, zm);
                        double e = field.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                        double sl = field.SteepnessPctAt(xm, zm).Percent().ToDisplayDouble();
                        if ((s is "grass" or "dirt") && e < 130.0 && sl < 22.0)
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
        Assert.True(foundWoodland, "Expected a dense woodland chunk near origin.");

        var state = new ChunkState(woodlandCoord, ChunkDetailLevel.LlmAuthored, "Dense woodland test");
        var stands = new List<ForestStand>
        {
            new ForestStand { OffsetXMeters = Meter.Create(18.0), OffsetZMeters = Meter.Create(18.0), RadiusMeters = Meter.Create(18.0), StemsPerHectare = 1200, ConiferFrac = Fraction.Of(0.75), MinHeightMeters = Meter.Create(7.5), MaxHeightMeters = Meter.Create(15.0), DeadnessFrac = Fraction.Of(0.15) },
            new ForestStand { OffsetXMeters = Meter.Create(46.0), OffsetZMeters = Meter.Create(18.0), RadiusMeters = Meter.Create(18.0), StemsPerHectare = 1200, ConiferFrac = Fraction.Of(0.75), MinHeightMeters = Meter.Create(7.5), MaxHeightMeters = Meter.Create(15.0), DeadnessFrac = Fraction.Of(0.15) },
            new ForestStand { OffsetXMeters = Meter.Create(18.0), OffsetZMeters = Meter.Create(46.0), RadiusMeters = Meter.Create(18.0), StemsPerHectare = 1200, ConiferFrac = Fraction.Of(0.75), MinHeightMeters = Meter.Create(7.5), MaxHeightMeters = Meter.Create(15.0), DeadnessFrac = Fraction.Of(0.15) },
            new ForestStand { OffsetXMeters = Meter.Create(46.0), OffsetZMeters = Meter.Create(46.0), RadiusMeters = Meter.Create(18.0), StemsPerHectare = 1200, ConiferFrac = Fraction.Of(0.75), MinHeightMeters = Meter.Create(7.5), MaxHeightMeters = Meter.Create(15.0), DeadnessFrac = Fraction.Of(0.15) },
        };
        var clearing = new ForestClearing
        {
            OffsetXMeters = Meter.Create(32.0),
            OffsetZMeters = Meter.Create(32.0),
            RadiusMeters = Meter.Create(6.5),
            Summary = "Central windthrow gap",
        };

        WorldChunkStore.ExpandForestStands(field, state, stands, new[] { clearing });

        int treeCount = state.Features.Count(f => f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree);
        Assert.True(treeCount > 150, $"Expected > 150 expanded woodland trees, got {treeCount}.");

        (Meter ox0, Meter oz0) = woodlandCoord.OriginMeters();
        double baseX = ox0.Meters().ToDisplayDouble();
        double baseZ = oz0.Meters().ToDisplayDouble();

        for (int i = 0; i < state.Features.Count; i++)
        {
            WorldFeature a = state.Features[i];
            string surf = field.SurfaceAt(a.XMeters, a.ZMeters);
            Assert.False(surf is "rock" or "snow" or "road" or "mud" or "sand",
                $"Tree placed on disallowed surface '{surf}'.");

            double ax = a.XMeters.Meters().ToDisplayDouble() - baseX;
            double az = a.ZMeters.Meters().ToDisplayDouble() - baseZ;
            double clearDist = Math.Sqrt((ax - 32.0) * (ax - 32.0) + (az - 32.0) * (az - 32.0));
            Assert.True(clearDist >= 6.5 - 1.25,
                $"Tree placed inside clearing core at dist={clearDist:0.2} m.");

            for (int j = i + 1; j < state.Features.Count; j++)
            {
                WorldFeature b = state.Features[j];
                double bx = b.XMeters.Meters().ToDisplayDouble() - baseX;
                double bz = b.ZMeters.Meters().ToDisplayDouble() - baseZ;
                double distSq = (ax - bx) * (ax - bx) + (az - bz) * (az - bz);
                Assert.True(distSq >= 2.1 * 2.1 - 1e-6,
                    $"Trees overlap at distance {Math.Sqrt(distSq):0.2} m.");
            }
        }
    }

    [Fact]
    public void AlpineStrataAndCragsStayContinuousWithStrongerLocalSlopeThanLowValleys()
    {
        var field = new TerrainField();
        var alpineSlopes = new List<double>();
        var valleySlopes = new List<double>();
        double maxAlpineFineStepJump = 0.0;
        double maxAlpineMeterStepJump = 0.0;
        int jumpX = 0, jumpZ = 0;

        for (int x = -1500; x <= 1500; x += 25)
        {
            for (int z = -1500; z <= 1500; z += 25)
            {
                Meter xm = Meter.Create(x);
                Meter zm = Meter.Create(z);
                double h = field.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                (Fraction dhdx, Fraction dhdz) = field.GradientAt(xm, zm);
                double gx = dhdx.ToDisplayDouble();
                double gz = dhdz.ToDisplayDouble();
                double slopePct = Math.Sqrt(gx * gx + gz * gz) * 100.0;

                if (h > 140.0)
                {
                    alpineSlopes.Add(slopePct);
                    double hfx = field.ElevationAt(Meter.Create(x + 0.01), zm).Meters().ToDisplayDouble();
                    double hfz = field.ElevationAt(xm, Meter.Create(z + 0.01)).Meters().ToDisplayDouble();
                    maxAlpineFineStepJump = Math.Max(maxAlpineFineStepJump, Math.Max(Math.Abs(hfx - h), Math.Abs(hfz - h)));

                    double hx = field.ElevationAt(Meter.Create(x + 1.0), zm).Meters().ToDisplayDouble();
                    double hz = field.ElevationAt(xm, Meter.Create(z + 1.0)).Meters().ToDisplayDouble();
                    double jump = Math.Max(Math.Abs(hx - h), Math.Abs(hz - h));
                    if (jump > maxAlpineMeterStepJump)
                    {
                        maxAlpineMeterStepJump = jump;
                        jumpX = x;
                        jumpZ = z;
                    }
                }
                else if (h < 50.0)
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
        double alpineVariance = alpineSlopes.Average(s => (s - alpineMean) * (s - alpineMean));
        double valleyVariance = valleySlopes.Average(s => (s - valleyMean) * (s - valleyMean));

        Assert.True(alpineMean > valleyMean * 1.5,
            $"Expected stronger alpine slope ({alpineMean:0.00}%) than low valley ({valleyMean:0.00}%).");
        Assert.True(alpineVariance > valleyVariance,
            $"Expected stronger alpine slope variance ({alpineVariance:0.00}) than low valley ({valleyVariance:0.00}).");
    }

    [Fact]
    public void ProceduralChunks_MaintainClearanceBetweenTreesAndRockLandmarksAcrossChunks()
    {
        foreach (TerrainTopographyProfile profile in new[]
        {
            TerrainTopographyProfile.RepeatingMassifs,
            TerrainTopographyProfile.ContinentalDivideSpine,
        })
        {
            var field = new TerrainField(20260412, profile);
            var store = new WorldChunkStore();
            var trees = new List<WorldFeature>();
            var rocks = new List<WorldFeature>();

            for (int cz = -3; cz <= 3; cz++)
            {
                for (int cx = -3; cx <= 3; cx++)
                {
                    ChunkState chunk = store.GetOrCreateProcedural(field, new ChunkCoord(cx, cz));
                    foreach (WorldFeature f in chunk.Features)
                    {
                        if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
                            trees.Add(f);
                        else if (f.Kind is FeatureKind.Boulder or FeatureKind.RockOverhang)
                            rocks.Add(f);
                    }
                }
            }

            Assert.True(trees.Count > 200, $"Expected > 200 trees for {profile}, got {trees.Count}.");
            Assert.True(rocks.Count > 20, $"Expected > 20 rock landmarks for {profile}, got {rocks.Count}.");

            foreach (WorldFeature tree in trees)
            {
                double treeH = tree.HeightMeters.Meters().ToDisplayDouble();
                double trunkR = WorldChunkStore.EstimateTreeTrunkClearanceRadiusMeters(tree.HeightMeters).Meters().ToDisplayDouble();
                double tx = tree.XMeters.Meters().ToDisplayDouble();
                double tz = tree.ZMeters.Meters().ToDisplayDouble();

                foreach (WorldFeature rock in rocks)
                {
                    double rockR = WorldChunkStore.EstimateRockLandmarkRadiusMeters(
                        rock.Kind, rock.HeightMeters, rock.ScaleFrac).Meters().ToDisplayDouble();
                    double rx = rock.XMeters.Meters().ToDisplayDouble();
                    double rz = rock.ZMeters.Meters().ToDisplayDouble();
                    double dx = tx - rx;
                    double dz = tz - rz;
                    double dist = Math.Sqrt(dx * dx + dz * dz);
                    double minClear = trunkR + rockR;

                    Assert.True(dist >= minClear - 1e-6,
                        $"[{profile}] Tree {tree.Id} (h={treeH:0.1} m) overlaps {rock.Kind} {rock.Id} " +
                        $"(rockR={rockR:0.2} m): dist={dist:0.2} m < min={minClear:0.2} m.");
                }
            }
        }
    }

    [Fact]
    public void ProceduralForestChunks_PopulateTreesAcrossChunkBorderWithoutCorridor()
    {
        var field = new TerrainField(20260412);
        var store = new WorldChunkStore();

        static bool IsWoodlandChunk(TerrainField f, ChunkCoord c)
        {
            (Meter ox, Meter oz) = c.OriginMeters();
            double minX = ox.Meters().ToDisplayDouble();
            double minZ = oz.Meters().ToDisplayDouble();
            int good = 0;
            for (int iz = 0; iz < 4; iz++)
            {
                for (int ix = 0; ix < 4; ix++)
                {
                    Meter xm = Meter.Create(minX + 8.0 + ix * 16.0);
                    Meter zm = Meter.Create(minZ + 8.0 + iz * 16.0);
                    string s = f.SurfaceAt(xm, zm);
                    double e = f.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                    double sl = f.SteepnessPctAt(xm, zm).Percent().ToDisplayDouble();
                    if ((s is "grass" or "dirt") && e < 130.0 && sl < 22.0)
                        good++;
                }
            }
            return good >= 12;
        }

        ChunkCoord? northCoord = null;
        ChunkCoord? southCoord = null;
        for (int cz = -8; cz <= 7 && northCoord is null; cz++)
        {
            for (int cx = -8; cx <= 8 && northCoord is null; cx++)
            {
                var a = new ChunkCoord(cx, cz);
                var b = new ChunkCoord(cx, cz + 1);
                if (IsWoodlandChunk(field, a) && IsWoodlandChunk(field, b))
                {
                    northCoord = a;
                    southCoord = b;
                }
            }
        }

        Assert.NotNull(northCoord);
        Assert.NotNull(southCoord);

        ChunkState northChunk = store.GetOrCreateProcedural(field, northCoord!.Value);
        ChunkState southChunk = store.GetOrCreateProcedural(field, southCoord!.Value);

        double borderZ = southCoord.Value.ChunkZ * WorldChunkStore.ChunkSizeMeters.Meters().ToDisplayDouble();
        List<WorldFeature> northTrees = northChunk.Features
            .Where(f => f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
            .ToList();
        List<WorldFeature> southTrees = southChunk.Features
            .Where(f => f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree)
            .ToList();

        Assert.Contains(northTrees, t => borderZ - t.ZMeters.Meters().ToDisplayDouble() <= 1.5);
        Assert.Contains(southTrees, t => t.ZMeters.Meters().ToDisplayDouble() - borderZ <= 1.5);
    }
}
