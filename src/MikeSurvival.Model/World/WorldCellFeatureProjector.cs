using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Deterministic projection of L3 (54 m) ecohydrology organisms, Stage B rock deposits,
/// stream-exhumed and hydraulic-lag granite boulders, exposed granite corestones, glacial-till
/// and frost-heave boulders, bedrock overhangs, and incidental wilderness signs into
/// <see cref="WorldFeature"/> snapshots.
/// </summary>
internal static class WorldCellFeatureProjector
{
    private static readonly Meter BoulderShelterMinExposedMeters = Meter.Create(0.35);
    private static readonly Meter BoulderShelterSpanMeters = Meter.Create(1.60);
    private static readonly Meter MinLandmarkChannelClearanceMeters = Meter.Create(0.5);

    internal static Meter RockFootprintRadiusMeters(WorldFeature feature)
    {
        if (feature.Kind == FeatureKind.Boulder) return feature.RadiusMeters;
        if (feature.Kind != FeatureKind.RockOverhang) return Meter.Zero;
        Meter height = Meter.Max(Meter.Create(2.0), feature.HeightMeters);
        return height * Fraction.Of(1.65) + Meter.Create(0.35) * Fraction.Max(Fraction.Of(0.5), feature.ScaleFrac);
    }

    internal static Meter EstimateTreeTrunkClearanceRadiusMeters(Meter heightMeters)
        => Meter.Meters(Fraction.Max(Fraction.Of(0.45), Fraction.Of(0.146) * Fraction.Max(Fraction.One, heightMeters.Meters())));

    internal static bool IsSiteClearOfWaterForWoody(TerrainField terrain, Meter xMeters, Meter zMeters, bool isRiparianShrub = false)
        => isRiparianShrub
            ? terrain.IsClearForRiparianPlant(xMeters, zMeters, Meter.Create(0.35))
            : terrain.IsClearOfFluvialChannel(xMeters, zMeters, Meter.Create(1.0));

    internal static bool IsAspenSiteClearOfRockslide(TerrainField terrain, Meter xMeters, Meter zMeters)
    {
        terrain.SampleSite(xMeters, zMeters, out _, out GradePct slopePct, out _, out string s0);
        if (s0 is "gravel" or "rock" or "snow" or "road" or "mud" or "sand")
            return false;
        if (slopePct >= GradePct.Pct(24.0))
            return false;

        Meter probe = Meter.Create(3.5);
        if (terrain.SurfaceAt(xMeters + probe, zMeters) is "gravel" or "rock") return false;
        if (terrain.SurfaceAt(xMeters - probe, zMeters) is "gravel" or "rock") return false;
        if (terrain.SurfaceAt(xMeters, zMeters + probe) is "gravel" or "rock") return false;
        if (terrain.SurfaceAt(xMeters, zMeters - probe) is "gravel" or "rock") return false;
        return true;
    }

    internal static Meter SamplePreHoloceneSurfaceMeters(TerrainField terrain, Meter xMeters, Meter zMeters)
        => terrain.RawElevationAt(xMeters, zMeters);

    private static Fraction ComputeBoulderWindShelterFrac(Meter exposedHeightMeters)
        => exposedHeightMeters <= BoulderShelterMinExposedMeters
            ? Fraction.Zero
            : ((exposedHeightMeters - BoulderShelterMinExposedMeters) / BoulderShelterSpanMeters).Limit01() * Fraction.Of(0.55);

    internal static void AppendDepositFeatures(StageBL3Container page, List<WorldFeature> features,
        List<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)> placedLandmarks)
    {
        foreach (RockDeposit deposit in page.Rocks)
        {
            GeologyBuriedBoulder b = deposit.Block;
            Meter exposedHeightMeters = Meter.Max(Meter.Zero, b.HeightMeters - b.BurialMeters);
            features.Add(new WorldFeature
            {
                Id = $"rock_{b.Id:x}",
                Kind = FeatureKind.Boulder,
                IsDepositedRock = true,
                BurialMeters = b.BurialMeters,
                XMeters = b.XMeters,
                ZMeters = b.ZMeters,
                RadiusMeters = b.RadiusMeters,
                HeightMeters = b.HeightMeters,
                ScaleFrac = b.RadiusMeters / Meter.Create(0.75),
                YawRadians = deposit.Parent.StrikeRad,
                WindShelterFrac = ComputeBoulderWindShelterFrac(exposedHeightMeters),
                Summary = deposit.History.HasFlag(RockTransport.Bedload) ? "Stream-transported rock." :
                    deposit.History.HasFlag(RockTransport.Quarrying) ? "Glacial erratic." :
                    deposit.History.HasFlag(RockTransport.Rockfall) ? "Angular rockfall block." : "Detached joint block."
            });
            placedLandmarks.Add((b.XMeters, b.ZMeters, b.RadiusMeters));
        }
    }

    internal static CellState BuildEcoCellState(TerrainField terrain, CellCoord coord)
    {
        (Meter minX, Meter minZ) = coord.OriginMeters();
        (Meter cx, Meter cz) = coord.CenterMeters();
        Meter size = WorldCellStore.CellSizeMeters;

        EcoCellFeaturesView eco = terrain.GetCellFeatures(coord.CellX, coord.CellZ);
        string centerSurf = terrain.SurfaceAt(cx, cz);

        var features = new List<WorldFeature>(64);
        var placedLandmarks = new List<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)>(32);

        // 1. Build 3x3 primary geological rock obstacles (Deposits, ExhumedLag, Corestones, Ledges) once.
        StageBL3Container centerPage = terrain.StageBCoverage.GetOrSolveL3Container(coord.CellX, coord.CellZ);
        int placed = CollectPrimaryRocksForCell(terrain, coord, centerPage, features, placedLandmarks) ? 1 : 0;

        var primaryRockObstacles = new List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>(placedLandmarks.Count + 48);
        AppendPrimaryRockObstacles3x3(terrain, coord, placedLandmarks, primaryRockObstacles);

        // 2. Build water- and live-vegetation-independent baseline tree obstacles from immutable spin-up BaselineTrees,
        //    excluding only stems overlapping 3x3 primary rock obstacles.
        List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)> baselineTreeObstacles =
            BuildBaselineTreeObstacles(eco.BaselineTrees.Span, primaryRockObstacles);

        // 3. Project secondary stream-lag and glacial-till boulders before eco features, culling against
        //    primary landmarks and immutable BaselineTrees so boulders never displace hero baseline trees.
        var centerSecondaryObstacles = new List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>(32);
        AppendStreamLagGraniteBoulders(
            terrain, coord, centerPage, minX, minZ, features, placedLandmarks,
            baselineTreeObstacles, centerSecondaryObstacles);
        AppendGlacialTillAndFrostHeaveBoulders(
            terrain, coord, centerPage, minX, minZ, features, placedLandmarks,
            baselineTreeObstacles, centerSecondaryObstacles);

        // 4. Project ecohydrology trees, shrubs, logs, stumps, and sticks: all trees yield to 3x3 primary rocks,
        //    while post-baseline recruited trees also yield to center and adjacent-border secondary boulders.
        var ecoFeatures = new List<WorldFeature>(eco.Trees.Length + eco.Shrubs.Length + eco.FallenLogs.Length + eco.Stumps.Length + eco.Sticks.Length);
        AppendEcoCellFeatures(terrain, coord, ecoFeatures, in eco, primaryRockObstacles, centerSecondaryObstacles);

        // 5. Preserve feature ordering: ecohydrology features followed by geological rocks and signs.
        var orderedFeatures = new List<WorldFeature>(ecoFeatures.Count + features.Count + 16);
        orderedFeatures.AddRange(ecoFeatures);
        orderedFeatures.AddRange(features);

        if (!ShouldSkipIncidentalLandmarkProbes(terrain, minX, minZ, size, centerSurf))
        {
            const int maxLandmarks = 14;
            const int attempts = 64;
            Meter landmarkMargin = Meter.Create(3.0);
            Meter landmarkSpan = size - Meter.Create(6.0);
            Fraction minLandmarkDistSq = Fraction.Of(9.0);
            ulong baseHash = HashCoordSeed(terrain.WorldSeed, coord.CellX, coord.CellZ);

            for (int i = 0; i < attempts && placed < maxLandmarks; i++)
            {
                ulong h = ModelMath.SplitMix64(baseHash ^ ((ulong)(uint)i * 0x9E3779B97F4A7C15UL));
                Meter xm = minX + landmarkMargin + landmarkSpan * HashUnit(h, 1UL);
                Meter zm = minZ + landmarkMargin + landmarkSpan * HashUnit(h, 2UL);
                string surf = terrain.SurfaceAt(xm, zm);

                if (surf == "road")
                {
                    if (HashUnit(h, 3UL) < Fraction.Of(0.16)
                        && terrain.IsClearOfFluvialChannel(xm, zm, MinLandmarkChannelClearanceMeters))
                    {
                        bool roadCrowded = false;
                        for (int k = 0; k < placedLandmarks.Count; k++)
                        {
                            Fraction dx = (placedLandmarks[k].XMeters - xm).Meters();
                            Fraction dz = (placedLandmarks[k].ZMeters - zm).Meters();
                            if (dx * dx + dz * dz < minLandmarkDistSq) { roadCrowded = true; break; }
                        }
                        if (roadCrowded) continue;

                        orderedFeatures.Add(new WorldFeature
                        {
                            Id = $"{coord.CellX}_{coord.CellZ}_geo_{placed}",
                            Kind = FeatureKind.TrailCairn,
                            XMeters = xm,
                            ZMeters = zm,
                            ScaleFrac = Fraction.Of(0.85) + HashUnit(h, 4UL) * Fraction.Of(0.35),
                            HeightMeters = Meter.Create(0.9) + Meter.Create(0.4) * HashUnit(h, 5UL),
                            YawRadians = AngleRad.TwoPi * HashUnit(h, 6UL),
                            Summary = "Stacked stone trail cairn along the old track.",
                        });
                        placedLandmarks.Add((xm, zm, Meter.Zero));
                        placed++;
                    }
                    continue;
                }

                WorldFeature? feature = PickGeologicalLandmarkForSite(coord, placed, xm, zm, surf, h);
                if (feature is null) continue;

                Meter candRockRadius = RockFootprintRadiusMeters(feature);
                Meter channelClearance = Meter.Max(MinLandmarkChannelClearanceMeters, candRockRadius);
                if (!terrain.IsClearOfFluvialChannel(xm, zm, channelClearance))
                    continue;

                bool crowded = false;
                for (int k = 0; k < placedLandmarks.Count; k++)
                {
                    Fraction dx = (placedLandmarks[k].XMeters - xm).Meters();
                    Fraction dz = (placedLandmarks[k].ZMeters - zm).Meters();
                    Fraction minSpacing = Fraction.Of(3.0).Max((candRockRadius + placedLandmarks[k].RockRadiusMeters).Meters());
                    if (dx * dx + dz * dz < minSpacing * minSpacing) { crowded = true; break; }
                }
                if (crowded) continue;

                orderedFeatures.Add(feature);
                placedLandmarks.Add((xm, zm, candRockRadius));
                placed++;
            }
        }

        return new CellState(coord, orderedFeatures, isEcoBacked: true, eco.CellFeatureRevision);
    }

    private static bool ShouldSkipIncidentalLandmarkProbes(
        TerrainField terrain, Meter minX, Meter minZ, Meter size, string centerSurf)
    {
        if (centerSurf is not ("snow" or "rock" or "gravel"))
            return false;

        Meter margin = Meter.Create(3.0);
        Meter hi = size - margin;
        return terrain.SurfaceAt(minX + margin, minZ + margin) is "snow" or "rock" or "gravel"
            && terrain.SurfaceAt(minX + hi, minZ + margin) is "snow" or "rock" or "gravel"
            && terrain.SurfaceAt(minX + margin, minZ + hi) is "snow" or "rock" or "gravel"
            && terrain.SurfaceAt(minX + hi, minZ + hi) is "snow" or "rock" or "gravel";
    }

    private static WorldFeature? TryBuildAcceptedLedge(
        TerrainField terrain,
        StageBL3Container page,
        Meter minX,
        Meter minZ,
        IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)> placedLandmarks)
    {
        WorldFeature? ledge = FindExposedLedge(page, terrain.Seed, minX, minZ);
        if (ledge is null || terrain.SurfaceAt(ledge.XMeters, ledge.ZMeters) == "road")
            return null;

        Meter ledgeRadius = RockFootprintRadiusMeters(ledge);
        if (!terrain.IsClearOfFluvialChannel(ledge.XMeters, ledge.ZMeters, ledgeRadius))
            return null;

        for (int k = 0; k < placedLandmarks.Count; k++)
        {
            Fraction dx = (placedLandmarks[k].XMeters - ledge.XMeters).Meters();
            Fraction dz = (placedLandmarks[k].ZMeters - ledge.ZMeters).Meters();
            Fraction minSpacing = Fraction.Of(3.0).Max((ledgeRadius + placedLandmarks[k].RockRadiusMeters).Meters());
            if (dx * dx + dz * dz < minSpacing * minSpacing)
                return null;
        }
        return ledge;
    }

    private static void AppendStreamExhumedLagBoulders(
        TerrainField terrain,
        CellCoord coord,
        Meter minX,
        Meter minZ,
        Meter size,
        List<WorldFeature>? destination,
        List<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)> placedLandmarks)
    {
        Meter maxX = minX + size;
        Meter maxZ = minZ + size;
        var buriedBoulders = new List<GeologyBuriedBoulder>(64);
        terrain.Geology.CollectBuriedBouldersInL3Cell(
            coord.CellX, coord.CellZ, buriedBoulders,
            (bx, bz) => SamplePreHoloceneSurfaceMeters(terrain, bx, bz));

        for (int i = 0; i < buriedBoulders.Count; i++)
        {
            GeologyBuriedBoulder b = buriedBoulders[i];
            if (b.XMeters < minX || b.XMeters >= maxX || b.ZMeters < minZ || b.ZMeters >= maxZ)
                continue;

            Meter carvedElev = terrain.ElevationAt(b.XMeters, b.ZMeters);
            if (!RockiesGeologyField.ShouldExhume(b, carvedElev))
                continue;

            b = b.SettleAtBed(carvedElev);
            Meter candRockRadius = b.RadiusMeters;

            bool crowded = false;
            for (int k = 0; k < placedLandmarks.Count; k++)
            {
                Fraction dx = (placedLandmarks[k].XMeters - b.XMeters).Meters();
                Fraction dz = (placedLandmarks[k].ZMeters - b.ZMeters).Meters();
                Fraction minSpacing = (candRockRadius + placedLandmarks[k].RockRadiusMeters).Meters();
                if (dx * dx + dz * dz < minSpacing * minSpacing)
                {
                    crowded = true;
                    break;
                }
            }
            if (crowded)
                continue;

            if (destination is not null)
            {
                Fraction scaleFrac = (b.RadiusMeters / Meter.Create(0.75)).LimitTo(Fraction.Of(0.10), Fraction.Of(2.85));
                Meter burialMeters = Meter.Max(Meter.Zero, carvedElev - b.BaseElevMeters);
                Meter exposedHeightMeters = Meter.Max(Meter.Zero, b.HeightMeters - burialMeters);
                Fraction shelterFrac = ComputeBoulderWindShelterFrac(exposedHeightMeters);

                destination.Add(new WorldFeature
                {
                    Id = $"{coord.CellX}_{coord.CellZ}_lag_{b.Id:x}",
                    Kind = FeatureKind.Boulder,
                    IsExhumedLagBoulder = true,
                    BurialMeters = burialMeters,
                    XMeters = b.XMeters,
                    ZMeters = b.ZMeters,
                    ScaleFrac = scaleFrac,
                    HeightMeters = b.HeightMeters,
                    RadiusMeters = b.RadiusMeters,
                    YawRadians = AngleRad.TwoPi * HashUnit((ulong)b.Id, 23UL),
                    WindShelterFrac = shelterFrac,
                    Summary = b.RadiusMeters < Meter.Create(0.22)
                        ? "Stream-scoured river cobble exposed along the channel."
                        : b.RadiusMeters < Meter.Create(0.45)
                            ? "Stream-washed stone uncovered by valley erosion."
                            : "Large river-scoured boulder exposed in the streambed.",
                });
            }
            placedLandmarks.Add((b.XMeters, b.ZMeters, candRockRadius));
        }
    }

    private static Fraction ComputeGraniteResistanceFrac(Fraction bedrockErodibilityFactor)
        => Fraction.One - ModelMath.SmoothStep(Fraction.Of(0.55), Fraction.Of(2.20), bedrockErodibilityFactor);

    private static Fraction ComputeLocalSurfaceSlope(Meter[] surfaceArr, int side, int col, int row, Meter dx)
    {
        int colL = Math.Max(0, col - 1);
        int colR = Math.Min(side - 1, col + 1);
        int rowD = Math.Max(0, row - 1);
        int rowU = Math.Min(side - 1, row + 1);
        Fraction gx = (surfaceArr[row * side + colR] - surfaceArr[row * side + colL])
            / (dx * Fraction.Of(colR - colL));
        Fraction gz = (surfaceArr[rowU * side + col] - surfaceArr[rowD * side + col])
            / (dx * Fraction.Of(rowU - rowD));
        return (gx * gx + gz * gz).Sqrt();
    }

    private static Fraction ComputeLocalSurfaceConvexity(Meter[] surfaceArr, int side, int col, int row, Meter dx)
    {
        Meter centerElevMeters = surfaceArr[row * side + col];
        Meter twiceCenterMeters = centerElevMeters * Fraction.Of(2.0);
        Fraction convexX = col > 0 && col < side - 1
            ? (twiceCenterMeters - surfaceArr[row * side + (col - 1)] - surfaceArr[row * side + (col + 1)]) / dx
            : Fraction.Zero;
        Fraction convexZ = row > 0 && row < side - 1
            ? (twiceCenterMeters - surfaceArr[(row - 1) * side + col] - surfaceArr[(row + 1) * side + col]) / dx
            : Fraction.Zero;
        return (convexX + convexZ) * Fraction.Of(0.5);
    }

    private static Fraction SampleWorldValueNoise01(Meter xMeters, Meter zMeters, Meter wavelengthMeters, int seed)
    {
        Fraction sx = xMeters / wavelengthMeters;
        Fraction sz = zMeters / wavelengthMeters;
        long ix = sx.FloorToLong();
        long iz = sz.FloorToLong();
        Fraction fx = sx - Fraction.Of(ix);
        Fraction fz = sz - Fraction.Of(iz);
        Fraction u = fx * fx * (Fraction.Of(3.0) - Fraction.Of(2.0) * fx);
        Fraction v = fz * fz * (Fraction.Of(3.0) - Fraction.Of(2.0) * fz);

        Fraction n00 = ModelMath.Hash01(ix, iz, seed);
        Fraction n10 = ModelMath.Hash01(ix + 1L, iz, seed);
        Fraction n01 = ModelMath.Hash01(ix, iz + 1L, seed);
        Fraction n11 = ModelMath.Hash01(ix + 1L, iz + 1L, seed);

        Fraction a = n00 + (n10 - n00) * u;
        Fraction b = n01 + (n11 - n01) * u;
        return a + (b - a) * v;
    }

    private static bool IsCrowdedAgainstLandmarks(
        IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)> placedLandmarks,
        Meter xMeters,
        Meter zMeters,
        Meter candidateRadiusMeters,
        Meter spacingPadMeters)
    {
        for (int k = 0; k < placedLandmarks.Count; k++)
        {
            Fraction ddx = (placedLandmarks[k].XMeters - xMeters).Meters();
            Fraction ddz = (placedLandmarks[k].ZMeters - zMeters).Meters();
            Fraction minSpacing = (candidateRadiusMeters + placedLandmarks[k].RockRadiusMeters + spacingPadMeters).Meters();
            if (ddx * ddx + ddz * ddz < minSpacing * minSpacing)
                return true;
        }
        return false;
    }

    private static bool IntersectsAnyObstacle(
        IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)> obstacles,
        Meter xMeters,
        Meter zMeters,
        Meter candidateRadiusMeters)
    {
        for (int k = 0; k < obstacles.Count; k++)
        {
            var obstacle = obstacles[k];
            Fraction ddx = (xMeters - obstacle.XMeters).Meters();
            Fraction ddz = (zMeters - obstacle.ZMeters).Meters();
            Fraction separation = (candidateRadiusMeters + obstacle.RadiusMeters).Meters();
            if (ddx * ddx + ddz * ddz < separation * separation)
                return true;
        }
        return false;
    }

    private static bool ContainsStableId(ReadOnlySpan<EcoTree> sortedTrees, ulong stableId)
    {
        int lo = 0;
        int hi = sortedTrees.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            ulong id = sortedTrees[mid].StableId;
            if (id == stableId)
                return true;
            if (id < stableId)
                lo = mid + 1;
            else
                hi = mid - 1;
        }
        return false;
    }

    private static bool CollectPrimaryRocksForCell(
        TerrainField terrain,
        CellCoord coord,
        StageBL3Container page,
        List<WorldFeature>? featuresDestination,
        List<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)> placedLandmarks)
    {
        (Meter minX, Meter minZ) = coord.OriginMeters();
        Meter size = WorldCellStore.CellSizeMeters;
        if (featuresDestination is not null)
        {
            AppendDepositFeatures(page, featuresDestination, placedLandmarks);
        }
        else
        {
            foreach (RockDeposit rock in page.Rocks)
                placedLandmarks.Add((rock.Block.XMeters, rock.Block.ZMeters, rock.Block.RadiusMeters));
        }

        AppendStreamExhumedLagBoulders(terrain, coord, minX, minZ, size, featuresDestination, placedLandmarks);
        AppendExposedGraniteCorestones(terrain, coord, page, minX, minZ, featuresDestination, placedLandmarks);

        WorldFeature? acceptedLedge = TryBuildAcceptedLedge(terrain, page, minX, minZ, placedLandmarks);
        if (acceptedLedge is not null)
        {
            featuresDestination?.Add(acceptedLedge);
            placedLandmarks.Add((acceptedLedge.XMeters, acceptedLedge.ZMeters, RockFootprintRadiusMeters(acceptedLedge)));
            return true;
        }
        return false;
    }

    private static void AppendPrimaryRockObstacles3x3(
        TerrainField terrain,
        CellCoord coord,
        IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)>? centerPrimaryRocks,
        List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)> destination)
    {
        if (centerPrimaryRocks is not null)
        {
            for (int i = 0; i < centerPrimaryRocks.Count; i++)
            {
                var r = centerPrimaryRocks[i];
                destination.Add((r.XMeters, r.ZMeters, r.RockRadiusMeters));
            }
        }

        StageBCoverageManager stage = terrain.StageBCoverage;
        var cellRocks = new List<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)>(24);
        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            if (dx == 0 && dz == 0 && centerPrimaryRocks is not null)
                continue;

            var adjCoord = new CellCoord(coord.CellX + dx, coord.CellZ + dz);
            StageBL3Container page = stage.GetOrSolveL3Container(adjCoord.CellX, adjCoord.CellZ);
            cellRocks.Clear();
            CollectPrimaryRocksForCell(terrain, adjCoord, page, featuresDestination: null, cellRocks);
            for (int r = 0; r < cellRocks.Count; r++)
            {
                var item = cellRocks[r];
                destination.Add((item.XMeters, item.ZMeters, item.RockRadiusMeters));
            }
        }
    }

    private static List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)> BuildBaselineTreeObstacles(
        ReadOnlySpan<EcoTree> baselineTrees,
        IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)> primaryRockObstacles)
    {
        var obstacles = new List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>(baselineTrees.Length);
        for (int i = 0; i < baselineTrees.Length; i++)
        {
            ref readonly EcoTree t = ref baselineTrees[i];
            Meter trunk = EstimateTreeTrunkClearanceRadiusMeters(t.HeightMeters);
            if (IntersectsAnyObstacle(primaryRockObstacles, t.XMeters, t.ZMeters, trunk))
                continue;
            obstacles.Add((t.XMeters, t.ZMeters, trunk));
        }
        return obstacles;
    }

    private static IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)> ComputeSecondaryRockObstaclesForCell(
        TerrainField terrain,
        CellCoord adjCoord,
        IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)> primaryRockObstacles)
    {
        StageBL3Container adjPage = terrain.StageBCoverage.GetOrSolveL3Container(adjCoord.CellX, adjCoord.CellZ);
        (Meter adjMinX, Meter adjMinZ) = adjCoord.OriginMeters();
        var adjPlacedLandmarks = new List<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)>(24);
        CollectPrimaryRocksForCell(terrain, adjCoord, adjPage, featuresDestination: null, adjPlacedLandmarks);

        EcoCellFeaturesView adjEco = terrain.GetCellFeatures(adjCoord.CellX, adjCoord.CellZ);
        List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)> adjBaselineTrees =
            BuildBaselineTreeObstacles(adjEco.BaselineTrees.Span, primaryRockObstacles);

        var adjSecondary = new List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>(32);
        AppendStreamLagGraniteBoulders(
            terrain, adjCoord, adjPage, adjMinX, adjMinZ,
            destination: null, adjPlacedLandmarks, adjBaselineTrees, adjSecondary);
        AppendGlacialTillAndFrostHeaveBoulders(
            terrain, adjCoord, adjPage, adjMinX, adjMinZ,
            destination: null, adjPlacedLandmarks, adjBaselineTrees, adjSecondary);
        return adjSecondary;
    }

    private static bool IsActiveStageBFluvialChannelCell(
        StageBL3Container page,
        int cellIdx,
        DischargeM3PerSec minRefinedDischargeM3PerSec,
        DischargeM3PerSec minIncisedDischargeM3PerSec,
        DischargeM3PerSec minAlluvialDischargeM3PerSec,
        Meter minIncisedBedCarveMeters)
    {
        DischargeM3PerSec bankQ = page.BankfullDischargeM3PerSec[cellIdx];
        if (bankQ >= minAlluvialDischargeM3PerSec)
            return true;
        if (bankQ >= minRefinedDischargeM3PerSec && page.Columns.Patches.ContainsKey(cellIdx))
            return true;
        return bankQ >= minIncisedDischargeM3PerSec && page.BedCarveMeters[cellIdx] >= minIncisedBedCarveMeters;
    }

    private static void AppendStreamLagGraniteBoulders(
        TerrainField terrain,
        CellCoord coord,
        StageBL3Container page,
        Meter minX,
        Meter minZ,
        List<WorldFeature>? destination,
        List<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)> placedLandmarks,
        IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>? baselineTreeObstacles,
        List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>? secondaryObstaclesOut)
    {
        const int side = StageBL3Container.SideL0;
        const int panelsPerAxis = 18; // 18 * 3 m == 54 m (exact L3 partition)
        Meter pitch = Meter.Create(3.0);
        Meter dx = StageBPhysicsConstants.CellSizeMeters;
        Meter maxChannelDistMeters = Meter.Create(6.0);
        Meter nearChannelDistMeters = Meter.Create(1.8);
        Meter minSpacingPadMeters = Meter.Create(0.35);
        Meter reachClusterWavelengthMeters = Meter.Create(16.0);
        DischargeM3PerSec minRefinedDischargeM3PerSec = DischargeM3PerSec.M3PerSec(0.003);
        DischargeM3PerSec minIncisedDischargeM3PerSec = DischargeM3PerSec.M3PerSec(0.006);
        DischargeM3PerSec minAlluvialDischargeM3PerSec = DischargeM3PerSec.M3PerSec(0.020);
        Meter minIncisedBedCarveMeters = Meter.Create(0.10);

        // Identify active fluvial channel cells strictly from deterministic Stage B geology
        // (never live WaterAt) so stream lag boulder placement is 100% observer-independent.
        var activeChannel = new bool[StageBL3Container.CellCount];
        bool anyActiveChannel = false;
        for (int i = 0; i < StageBL3Container.CellCount; i++)
        {
            if (IsActiveStageBFluvialChannelCell(
                    page,
                    i,
                    minRefinedDischargeM3PerSec,
                    minIncisedDischargeM3PerSec,
                    minAlluvialDischargeM3PerSec,
                    minIncisedBedCarveMeters))
            {
                activeChannel[i] = true;
                anyActiveChannel = true;
            }
        }
        if (!anyActiveChannel)
            return;

        int seed = terrain.Seed;
        int reachNoiseSeed = seed ^ 0x3C6EF372;
        DischargeM3PerSec[] bankQArr = page.BankfullDischargeM3PerSec;
        Fraction[] erodArr = page.BedrockErodibilityFactor;
        Fraction[] weaknessArr = page.FractureWeaknessFrac;
        Fraction half = Fraction.Of(0.5);

        // Rocky Mountain snowmelt floods flush away fine grus and sand along active stream corridors
        // and concentrate coarse immobile granite lag boulders across creek beds and flood-scoured banks.
        for (int iz = 0; iz < panelsPerAxis; iz++)
        for (int ix = 0; ix < panelsPerAxis; ix++)
        {
            long px = (long)coord.CellX * panelsPerAxis + ix;
            long pz = (long)coord.CellZ * panelsPerAxis + iz;

            // Deterministic site inside the 3 m stream panel using salts 61..68, disjoint from
            // Stage B, buried corestones (11..14), corestones (41..45), and glacial till (51..58).
            Fraction ux = Fraction.Of(0.10) + JointBlock.Draw(JointBlock.Key(seed, px, pz, 62)) * Fraction.Of(0.80);
            Fraction uz = Fraction.Of(0.10) + JointBlock.Draw(JointBlock.Key(seed, px, pz, 63)) * Fraction.Of(0.80);
            Meter xMeters = minX + pitch * (Fraction.Of(ix) + ux);
            Meter zMeters = minZ + pitch * (Fraction.Of(iz) + uz);

            int col = Math.Clamp(((xMeters - minX) / dx).FloorToInt(), 0, side - 1);
            int row = Math.Clamp(((zMeters - minZ) / dx).FloorToInt(), 0, side - 1);
            int idx = row * side + col;

            Meter minDistMeters = maxChannelDistMeters + Meter.Create(1.0);
            DischargeM3PerSec peakDischargeM3PerSec = DischargeM3PerSec.Zero;
            int rowMin = Math.Max(0, row - 3);
            int rowMax = Math.Min(side - 1, row + 3);
            int colMin = Math.Max(0, col - 3);
            int colMax = Math.Min(side - 1, col + 3);
            for (int r = rowMin; r <= rowMax; r++)
            {
                int rowBase = r * side;
                Meter cellCenterZ = minZ + dx * (Fraction.Of(r) + half);
                Meter dzMeters = zMeters - cellCenterZ;
                for (int c = colMin; c <= colMax; c++)
                {
                    int cellIdx = rowBase + c;
                    if (!activeChannel[cellIdx])
                        continue;
                    Meter cellCenterX = minX + dx * (Fraction.Of(c) + half);
                    Meter distMeters = Meter.Hypot(xMeters - cellCenterX, dzMeters);
                    if (distMeters <= maxChannelDistMeters)
                    {
                        if (distMeters < minDistMeters)
                            minDistMeters = distMeters;
                        DischargeM3PerSec q = bankQArr[cellIdx];
                        if (q > peakDischargeM3PerSec)
                            peakDischargeM3PerSec = q;
                    }
                }
            }

            if (minDistMeters > maxChannelDistMeters)
                continue;

            Fraction graniteResistanceFrac = ComputeGraniteResistanceFrac(erodArr[idx]);
            if (graniteResistanceFrac <= Fraction.Zero)
                continue;

            Fraction proximityWeight = Fraction.One
                - Fraction.Of(0.78) * ModelMath.SmoothStep(nearChannelDistMeters, maxChannelDistMeters, minDistMeters);
            Fraction flowWeight = Fraction.Of(0.58)
                + Fraction.Of(0.42) * ModelMath.SmoothStep(Fraction.Of(0.004), Fraction.Of(0.080), peakDischargeM3PerSec.CubicMetersPerSec());
            Fraction lithologyWeight = Fraction.Of(0.50) + Fraction.Of(0.50) * graniteResistanceFrac;
            Fraction reachNoise = SampleWorldValueNoise01(xMeters, zMeters, reachClusterWavelengthMeters, reachNoiseSeed);
            Fraction clusterWeight = Fraction.Of(0.28)
                + Fraction.Of(0.72) * ModelMath.SmoothStep(Fraction.Of(0.22), Fraction.Of(0.74), reachNoise);

            Fraction emergenceProb = (proximityWeight * flowWeight * lithologyWeight * clusterWeight * Fraction.Of(0.72))
                .LimitTo(Fraction.Zero, Fraction.Of(0.68));
            if (JointBlock.Draw(JointBlock.Key(seed, px, pz, 64)) >= emergenceProb)
                continue;

            if (terrain.IsRoadOrTrailCorridorAt(xMeters, zMeters))
                continue;

            Fraction weakness = weaknessArr[idx];
            JointBlock parent = JointBlock.At(seed, xMeters, zMeters, weakness);
            Fraction sizeDraw = JointBlock.Draw(JointBlock.Key(seed, px, pz, 65));
            Fraction embedDraw = JointBlock.Draw(JointBlock.Key(seed, px, pz, 66));
            Fraction aspectDraw = JointBlock.Draw(JointBlock.Key(seed, px, pz, 67));
            Fraction yawDraw = JointBlock.Draw(JointBlock.Key(seed, px, pz, 68));

            Meter parentSpanMeters = AreaM2.FromRect(parent.LengthMeters, parent.WidthMeters).Sqrt();
            Fraction jointSizeMod = ModelMath.SmoothStep(Meter.Create(0.50), Meter.Create(2.40), parentSpanMeters);
            Fraction sizeCurve = (sizeDraw * sizeDraw * Fraction.Of(0.45)
                + sizeDraw * Fraction.Of(0.45)
                + jointSizeMod * Fraction.Of(0.10)).Limit01();
            Meter widthMeters = (Meter.Create(0.75) + Meter.Create(1.55) * sizeCurve)
                .LimitTo(Meter.Create(0.75), Meter.Create(2.30));
            Meter radiusMeters = widthMeters * half;

            Fraction heightAspect = Fraction.Of(0.66) + Fraction.Of(0.24) * aspectDraw;
            Meter heightMeters = (widthMeters * heightAspect)
                .LimitTo(Meter.Create(0.55), Meter.Create(2.05));

            Fraction embedFrac = (Fraction.Of(0.22) + Fraction.Of(0.14) * embedDraw)
                .LimitTo(Fraction.Of(0.22), Fraction.Of(0.36));
            Meter burialMeters = heightMeters * embedFrac;
            Meter exposedMeters = Meter.Max(Meter.Zero, heightMeters - burialMeters);

            if (IsCrowdedAgainstLandmarks(placedLandmarks, xMeters, zMeters, radiusMeters, minSpacingPadMeters))
                continue;

            if (baselineTreeObstacles is not null
                && IntersectsAnyObstacle(baselineTreeObstacles, xMeters, zMeters, radiusMeters))
                continue;

            if (destination is not null)
            {
                long lagId = JointBlock.Key(seed, px, pz, 61) & long.MaxValue;
                destination.Add(new WorldFeature
                {
                    Id = $"{coord.CellX}_{coord.CellZ}_slag_{lagId:x}",
                    Kind = FeatureKind.Boulder,
                    IsDepositedRock = false,
                    IsExhumedLagBoulder = true,
                    BurialMeters = burialMeters,
                    XMeters = xMeters,
                    ZMeters = zMeters,
                    RadiusMeters = radiusMeters,
                    HeightMeters = heightMeters,
                    ScaleFrac = (radiusMeters / Meter.Create(0.75)).LimitTo(Fraction.Of(0.25), Fraction.Of(2.50)),
                    YawRadians = AngleRad.TwoPi * yawDraw,
                    WindShelterFrac = ComputeBoulderWindShelterFrac(exposedMeters),
                    Summary = widthMeters >= Meter.Create(1.20)
                        ? "Massive water-worn granite lag boulder wedged in the mountain stream corridor."
                        : "Coarse granite lag boulder scoured free of fines along the mountain creek.",
                });
            }
            placedLandmarks.Add((xMeters, zMeters, radiusMeters));
            secondaryObstaclesOut?.Add((xMeters, zMeters, radiusMeters));
        }
    }

    private static void AppendExposedGraniteCorestones(
        TerrainField terrain,
        CellCoord coord,
        StageBL3Container page,
        Meter minX,
        Meter minZ,
        List<WorldFeature>? destination,
        List<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)> placedLandmarks)
    {
        const int side = StageBL3Container.SideL0;
        const int panelsPerAxis = 9; // 9 * 6 m == 54 m (exact L3 partition)
        Meter pitch = JointBlock.PanelMeters;
        Meter dx = StageBPhysicsConstants.CellSizeMeters;
        Meter maxRegolithMeters = Meter.Create(1.10);
        Meter thinRegolithLowMeters = Meter.Create(0.12);
        Meter minSpacingPadMeters = Meter.Create(0.65);
        int seed = terrain.Seed;
        Meter[] regolithArr = page.RegolithDepthMeters;
        Meter[] surfaceArr = page.SurfaceElevLocalMeters;
        Fraction[] erodArr = page.BedrockErodibilityFactor;
        Fraction[] weaknessArr = page.FractureWeaknessFrac;

        for (int iz = 0; iz < panelsPerAxis; iz++)
        for (int ix = 0; ix < panelsPerAxis; ix++)
        {
            long px = (long)coord.CellX * panelsPerAxis + ix;
            long pz = (long)coord.CellZ * panelsPerAxis + iz;

            // Deterministic site inside the 6 m structural panel, disjoint from buried-corestone (11..14) and Stage B IDs.
            Fraction ux = Fraction.Of(0.15) + JointBlock.Draw(JointBlock.Key(seed, px, pz, 42)) * Fraction.Of(0.70);
            Fraction uz = Fraction.Of(0.15) + JointBlock.Draw(JointBlock.Key(seed, px, pz, 43)) * Fraction.Of(0.70);
            Meter x = minX + pitch * (Fraction.Of(ix) + ux);
            Meter z = minZ + pitch * (Fraction.Of(iz) + uz);

            int col = Math.Clamp(((x - minX) / dx).FloorToInt(), 0, side - 1);
            int row = Math.Clamp(((z - minZ) / dx).FloorToInt(), 0, side - 1);
            int idx = row * side + col;

            Meter regolith = regolithArr[idx];
            if (regolith >= maxRegolithMeters)
                continue;

            Fraction graniteResistance = ComputeGraniteResistanceFrac(erodArr[idx]);
            if (graniteResistance <= Fraction.Zero)
                continue;

            Fraction rawThinness = Fraction.One - ModelMath.SmoothStep(thinRegolithLowMeters, maxRegolithMeters, regolith);
            Fraction thinness = rawThinness.Sqrt() * Fraction.Of(0.55) + rawThinness * Fraction.Of(0.45);
            Fraction slope = ComputeLocalSurfaceSlope(surfaceArr, side, col, row, dx);

            Fraction slopeExposure = Fraction.Of(0.45)
                + Fraction.Of(0.55) * ModelMath.SmoothStep(Fraction.Of(0.08), Fraction.Of(0.42), slope);
            Fraction emergenceProb = (graniteResistance * thinness * slopeExposure * Fraction.Of(0.36))
                .LimitTo(Fraction.Zero, Fraction.Of(0.34));
            if (JointBlock.Draw(JointBlock.Key(seed, px, pz, 44)) >= emergenceProb)
                continue;

            if (terrain.SurfaceAt(x, z) == "road" || terrain.IsTrailAt(x, z))
                continue;

            Fraction weakness = weaknessArr[idx];
            JointBlock parent = JointBlock.At(seed, x, z, weakness);
            Fraction sizeDraw = JointBlock.Draw(JointBlock.Key(seed, px, pz, 45));
            Meter rawThickness = Meter.Min(parent.WidthMeters, parent.ThicknessMeters);
            Fraction coreScale = Fraction.Of(0.30) + Fraction.Of(0.24) * thinness + Fraction.Of(0.14) * graniteResistance;
            Meter exposed = (rawThickness * coreScale).LimitTo(Meter.Create(0.28), Meter.Create(1.05));
            Fraction embedFrac = (Fraction.Of(0.25) + Fraction.Of(0.14) * (Fraction.One - thinness) + Fraction.Of(0.06) * sizeDraw)
                .LimitTo(Fraction.Of(0.25), Fraction.Of(0.45));
            Meter height = exposed / (Fraction.One - embedFrac);
            Meter burial = height - exposed;
            Meter parentSpan = AreaM2.FromRect(parent.LengthMeters, parent.WidthMeters).Sqrt();
            Fraction aspect = (parentSpan / Meter.Max(Meter.Create(0.25), rawThickness))
                .LimitTo(Fraction.Of(0.85), Fraction.Of(1.65));
            Meter radius = (height * aspect * Fraction.Of(0.55)).LimitTo(Meter.Create(0.30), Meter.Create(1.55));

            Meter channelClearanceMeters = Meter.Max(MinLandmarkChannelClearanceMeters, radius);
            if (!terrain.IsClearOfFluvialChannel(x, z, channelClearanceMeters))
                continue;

            if (IsCrowdedAgainstLandmarks(placedLandmarks, x, z, radius, minSpacingPadMeters))
                continue;

            if (destination is not null)
            {
                long coreId = JointBlock.Key(seed, px, pz, 41) & long.MaxValue;
                destination.Add(new WorldFeature
                {
                    Id = $"{coord.CellX}_{coord.CellZ}_tor_{coreId:x}",
                    Kind = FeatureKind.Boulder,
                    IsDepositedRock = false,
                    IsExhumedLagBoulder = true,
                    BurialMeters = burial,
                    XMeters = x,
                    ZMeters = z,
                    RadiusMeters = radius,
                    HeightMeters = height,
                    ScaleFrac = (radius / Meter.Create(0.75)).LimitTo(Fraction.Of(0.25), Fraction.Of(2.50)),
                    YawRadians = parent.StrikeRad,
                    WindShelterFrac = ComputeBoulderWindShelterFrac(exposed),
                    Summary = exposed >= Meter.Create(0.65)
                        ? "Weathered granite tor corestone protruding through thin mountain soil."
                        : "Mossy granite corestone anchored in shallow rocky soil.",
                });
            }
            placedLandmarks.Add((x, z, radius));
        }
    }

    private static void AppendGlacialTillAndFrostHeaveBoulders(
        TerrainField terrain,
        CellCoord coord,
        StageBL3Container page,
        Meter minX,
        Meter minZ,
        List<WorldFeature>? destination,
        List<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)> placedLandmarks,
        IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>? baselineTreeObstacles,
        List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>? secondaryObstaclesOut)
    {
        const int side = StageBL3Container.SideL0;
        const int panelsPerAxis = 9; // 9 * 6 m == 54 m (exact L3 partition)
        Meter pitch = JointBlock.PanelMeters;
        Meter dx = StageBPhysicsConstants.CellSizeMeters;
        Meter minRegolithMeters = Meter.Create(0.20);
        Meter maxRegolithMeters = Meter.Create(3.20);
        Meter minAslMeters = Meter.Create(2400.0);
        Meter maxAslMeters = Meter.Create(3650.0);
        Meter minSpacingPadMeters = Meter.Create(0.45);
        Meter broadClusterWavelengthMeters = Meter.Create(42.0);
        Meter localClusterWavelengthMeters = Meter.Create(14.0);
        Meter valleyDatumAslMeters = terrain.ValleyDatumAslMeters;
        int seed = terrain.Seed;
        int broadNoiseSeed = seed ^ 0x2C1B3C6D;
        int localNoiseSeed = seed ^ 0x517CC1B7;
        Meter[] regolithArr = page.RegolithDepthMeters;
        Meter[] surfaceArr = page.SurfaceElevLocalMeters;
        Fraction[] erodArr = page.BedrockErodibilityFactor;
        Fraction[] weaknessArr = page.FractureWeaknessFrac;

        // Pinedale glacial ablation till and subalpine/montane freeze-thaw frost-heave jacking
        // expose weathered Colorado granite erratics and colluvial boulders in organic outcrop clusters.
        for (int iz = 0; iz < panelsPerAxis; iz++)
        for (int ix = 0; ix < panelsPerAxis; ix++)
        {
            long px = (long)coord.CellX * panelsPerAxis + ix;
            long pz = (long)coord.CellZ * panelsPerAxis + iz;

            // Deterministic site inside the 6 m panel using salts 51..58, disjoint from Stage B,
            // buried corestones (11..14), thin-regolith corestones (41..45), and stream lag (61..68).
            Fraction ux = Fraction.Of(0.10) + JointBlock.Draw(JointBlock.Key(seed, px, pz, 52)) * Fraction.Of(0.80);
            Fraction uz = Fraction.Of(0.10) + JointBlock.Draw(JointBlock.Key(seed, px, pz, 53)) * Fraction.Of(0.80);
            Meter xMeters = minX + pitch * (Fraction.Of(ix) + ux);
            Meter zMeters = minZ + pitch * (Fraction.Of(iz) + uz);

            int col = Math.Clamp(((xMeters - minX) / dx).FloorToInt(), 0, side - 1);
            int row = Math.Clamp(((zMeters - minZ) / dx).FloorToInt(), 0, side - 1);
            int idx = row * side + col;

            Meter regolithMeters = regolithArr[idx];
            if (regolithMeters < minRegolithMeters || regolithMeters > maxRegolithMeters)
                continue;

            Meter elevAslMeters = valleyDatumAslMeters + surfaceArr[idx];
            if (elevAslMeters < minAslMeters || elevAslMeters > maxAslMeters)
                continue;

            Fraction graniteResistanceFrac = ComputeGraniteResistanceFrac(erodArr[idx]);
            if (graniteResistanceFrac <= Fraction.Zero)
                continue;

            Fraction broadCluster = SampleWorldValueNoise01(xMeters, zMeters, broadClusterWavelengthMeters, broadNoiseSeed);
            Fraction localCluster = SampleWorldValueNoise01(xMeters, zMeters, localClusterWavelengthMeters, localNoiseSeed);
            Fraction clusterRaw = broadCluster * Fraction.Of(0.58) + localCluster * Fraction.Of(0.42);
            Fraction clusterSmooth = ModelMath.SmoothStep(Fraction.Of(0.20), Fraction.Of(0.70), clusterRaw);
            Fraction clusterWeight = Fraction.Of(0.22)
                + Fraction.Of(0.78) * (clusterSmooth * (Fraction.Of(0.45) + Fraction.Of(0.55) * clusterSmooth));

            Fraction lithologyWeight = Fraction.Of(0.55) + Fraction.Of(0.45) * graniteResistanceFrac;
            Fraction lowElevWeight = Fraction.Of(0.90)
                + Fraction.Of(0.10) * ModelMath.SmoothStep(minAslMeters, Meter.Create(2600.0), elevAslMeters);
            Fraction highElevWeight = Fraction.One
                - ModelMath.SmoothStep(Meter.Create(3400.0), maxAslMeters, elevAslMeters);
            Fraction elevWeight = lowElevWeight * highElevWeight;

            Fraction regolithLowWeight = Fraction.Of(0.84)
                + Fraction.Of(0.16) * ModelMath.SmoothStep(minRegolithMeters, Meter.Create(0.55), regolithMeters);
            Fraction regolithHighWeight = Fraction.One
                - Fraction.Of(0.12) * ModelMath.SmoothStep(Meter.Create(1.80), maxRegolithMeters, regolithMeters);
            Fraction regolithWeight = regolithLowWeight * regolithHighWeight;

            Fraction slope = ComputeLocalSurfaceSlope(surfaceArr, side, col, row, dx);
            Fraction convexity = ComputeLocalSurfaceConvexity(surfaceArr, side, col, row, dx);
            Fraction slopeFactor = (Fraction.Of(0.92)
                + Fraction.Of(0.08) * ModelMath.SmoothStep(Fraction.Of(0.04), Fraction.Of(0.24), slope))
                * (Fraction.One - Fraction.Of(0.12) * ModelMath.SmoothStep(Fraction.Of(0.52), Fraction.Of(0.85), slope));
            Fraction convexityFactor = Fraction.Of(0.94)
                + Fraction.Of(0.16) * ModelMath.SmoothStep(Fraction.Of(-0.04), Fraction.Of(0.08), convexity);
            Fraction geomWeight = Fraction.Max(
                Fraction.Of(0.92),
                slopeFactor * Fraction.Of(0.55) + convexityFactor * Fraction.Of(0.45));

            Fraction emergenceProb = (lithologyWeight * elevWeight * regolithWeight
                * geomWeight * clusterWeight * Fraction.Of(0.86))
                .LimitTo(Fraction.Zero, Fraction.Of(0.82));
            if (JointBlock.Draw(JointBlock.Key(seed, px, pz, 54)) >= emergenceProb)
                continue;

            string surf = terrain.SurfaceAt(xMeters, zMeters);
            if (surf is "road" or "snow" || terrain.IsTrailAt(xMeters, zMeters))
                continue;

            Fraction weakness = weaknessArr[idx];
            JointBlock parent = JointBlock.At(seed, xMeters, zMeters, weakness);
            Fraction sizeDraw = JointBlock.Draw(JointBlock.Key(seed, px, pz, 55));
            Fraction embedDraw = JointBlock.Draw(JointBlock.Key(seed, px, pz, 56));
            Fraction aspectDraw = JointBlock.Draw(JointBlock.Key(seed, px, pz, 57));
            Fraction yawDraw = JointBlock.Draw(JointBlock.Key(seed, px, pz, 58));

            Meter parentSpanMeters = AreaM2.FromRect(parent.LengthMeters, parent.WidthMeters).Sqrt();
            Fraction jointSizeMod = ModelMath.SmoothStep(Meter.Create(0.50), Meter.Create(2.40), parentSpanMeters);
            Fraction sizeCurve = (sizeDraw * sizeDraw * Fraction.Of(0.45)
                + sizeDraw * Fraction.Of(0.45)
                + jointSizeMod * Fraction.Of(0.10)).Limit01();
            Meter widthMeters = (Meter.Create(0.95) + Meter.Create(1.70) * sizeCurve)
                .LimitTo(Meter.Create(0.95), Meter.Create(2.65));
            Meter radiusMeters = widthMeters * Fraction.Of(0.5);

            Fraction heightAspect = Fraction.Of(0.66) + Fraction.Of(0.24) * aspectDraw;
            Meter heightMeters = (widthMeters * heightAspect)
                .LimitTo(Meter.Create(0.70), Meter.Create(1.95));

            Fraction regolithEmbedBias = ModelMath.SmoothStep(Meter.Create(0.35), Meter.Create(2.60), regolithMeters);
            Fraction embedFrac = (Fraction.Of(0.22)
                + Fraction.Of(0.08) * regolithEmbedBias
                + Fraction.Of(0.08) * embedDraw)
                .LimitTo(Fraction.Of(0.22), Fraction.Of(0.38));
            Meter burialMeters = heightMeters * embedFrac;
            Meter exposedMeters = Meter.Max(Meter.Zero, heightMeters - burialMeters);

            Meter channelClearanceMeters = Meter.Max(MinLandmarkChannelClearanceMeters, radiusMeters);
            if (!terrain.IsClearOfFluvialChannel(xMeters, zMeters, channelClearanceMeters))
                continue;

            if (IsCrowdedAgainstLandmarks(placedLandmarks, xMeters, zMeters, radiusMeters, minSpacingPadMeters))
                continue;

            if (baselineTreeObstacles is not null
                && IntersectsAnyObstacle(baselineTreeObstacles, xMeters, zMeters, radiusMeters))
                continue;

            if (destination is not null)
            {
                long tillId = JointBlock.Key(seed, px, pz, 51) & long.MaxValue;
                destination.Add(new WorldFeature
                {
                    Id = $"{coord.CellX}_{coord.CellZ}_till_{tillId:x}",
                    Kind = FeatureKind.Boulder,
                    IsDepositedRock = false,
                    IsExhumedLagBoulder = true,
                    BurialMeters = burialMeters,
                    XMeters = xMeters,
                    ZMeters = zMeters,
                    RadiusMeters = radiusMeters,
                    HeightMeters = heightMeters,
                    ScaleFrac = (radiusMeters / Meter.Create(0.75)).LimitTo(Fraction.Of(0.25), Fraction.Of(2.50)),
                    YawRadians = AngleRad.TwoPi * yawDraw,
                    WindShelterFrac = ComputeBoulderWindShelterFrac(exposedMeters),
                    Summary = widthMeters >= Meter.Create(1.30)
                        ? "Weathered glacial granite erratic boulder anchored in mountain forest soil."
                        : "Mossy frost-heaved granite boulder protruding through rocky forest ground.",
                });
            }
            placedLandmarks.Add((xMeters, zMeters, radiusMeters));
            secondaryObstaclesOut?.Add((xMeters, zMeters, radiusMeters));
        }
    }

    internal static void AppendEcoCellFeatures(
        TerrainField terrain,
        CellCoord coord,
        List<WorldFeature> destination,
        in EcoCellFeaturesView eco,
        IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>? primaryRockObstacles = null,
        IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>? secondaryRockObstacles = null)
    {
        ReadOnlySpan<EcoTree> trees = eco.Trees.Span;
        if (!trees.IsEmpty)
        {
            // All trees yield to 3x3 primary geological rocks (Deposits, ExhumedLag, Corestones, Ledges).
            // Secondary stream-lag and glacial-till boulders yield to immutable spin-up BaselineTrees,
            // while post-baseline recruited trees yield to center and adjacent-border secondary boulders.
            IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)> resolvedPrimary;
            if (primaryRockObstacles is not null)
            {
                resolvedPrimary = primaryRockObstacles;
            }
            else
            {
                var builtPrimary = new List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>(48);
                AppendPrimaryRockObstacles3x3(terrain, coord, centerPrimaryRocks: null, builtPrimary);
                resolvedPrimary = builtPrimary;
            }

            ReadOnlySpan<EcoTree> baselineTrees = eco.BaselineTrees.Span;
            (Meter cellMinX, Meter cellMinZ) = coord.OriginMeters();
            Meter cellMaxX = cellMinX + WorldCellStore.CellSizeMeters;
            Meter cellMaxZ = cellMinZ + WorldCellStore.CellSizeMeters;
            Meter maxSecondaryRadiusMeters = Meter.Create(1.40);
            IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>?[]? adjSecondaryCache = null;

            for (int i = 0; i < trees.Length; i++)
            {
                ref readonly EcoTree t = ref trees[i];
                if (!IsSiteClearOfWaterForWoody(terrain, t.XMeters, t.ZMeters))
                    continue;
                bool isConifer = t.Guild is PlantGuild.SubalpineConifer or PlantGuild.MontanePine;
                if (!isConifer && !IsAspenSiteClearOfRockslide(terrain, t.XMeters, t.ZMeters))
                    continue;

                Meter trunk = EstimateTreeTrunkClearanceRadiusMeters(t.HeightMeters);
                if (IntersectsAnyObstacle(resolvedPrimary, t.XMeters, t.ZMeters, trunk))
                    continue;

                if (!ContainsStableId(baselineTrees, t.StableId))
                {
                    if (secondaryRockObstacles is not null
                        && IntersectsAnyObstacle(secondaryRockObstacles, t.XMeters, t.ZMeters, trunk))
                        continue;

                    Meter borderMargin = trunk + maxSecondaryRadiusMeters;
                    bool nearMinX = t.XMeters - cellMinX < borderMargin;
                    bool nearMaxX = cellMaxX - t.XMeters < borderMargin;
                    bool nearMinZ = t.ZMeters - cellMinZ < borderMargin;
                    bool nearMaxZ = cellMaxZ - t.ZMeters < borderMargin;
                    if (nearMinX || nearMaxX || nearMinZ || nearMaxZ)
                    {
                        int dxMin = nearMinX ? -1 : 0;
                        int dxMax = nearMaxX ? 1 : 0;
                        int dzMin = nearMinZ ? -1 : 0;
                        int dzMax = nearMaxZ ? 1 : 0;
                        bool intersectsAdjSecondary = false;
                        for (int dz = dzMin; dz <= dzMax && !intersectsAdjSecondary; dz++)
                        for (int dx = dxMin; dx <= dxMax; dx++)
                        {
                            if (dx == 0 && dz == 0)
                                continue;

                            int slot = (dz + 1) * 3 + (dx + 1);
                            adjSecondaryCache ??= new IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>?[9];
                            IReadOnlyList<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>? adjSecondary = adjSecondaryCache[slot];
                            if (adjSecondary is null)
                            {
                                adjSecondary = ComputeSecondaryRockObstaclesForCell(
                                    terrain,
                                    new CellCoord(coord.CellX + dx, coord.CellZ + dz),
                                    resolvedPrimary);
                                adjSecondaryCache[slot] = adjSecondary;
                            }

                            if (IntersectsAnyObstacle(adjSecondary, t.XMeters, t.ZMeters, trunk))
                            {
                                intersectsAdjSecondary = true;
                                break;
                            }
                        }

                        if (intersectsAdjSecondary)
                            continue;
                    }
                }

                Meter nominalCrown = t.HeightMeters * Fraction.Of(0.21);
                Fraction scale = nominalCrown > Meter.Create(0.05)
                    ? (t.CrownRadiusMeters / nominalCrown).LimitTo(Fraction.Of(0.45), Fraction.Of(1.95))
                    : Fraction.One;
                Fraction deadness = t.DeadnessFrac;
                Fraction live = (Fraction.One - deadness).Limit01();
                Fraction windShelter = isConifer
                    ? (Fraction.Of(0.18) + live * Fraction.Of(0.28) * Fraction.Min(Fraction.Of(1.2), scale)).LimitTo(Fraction.Of(0.10), Fraction.Of(0.55))
                    : (Fraction.Of(0.10) + live * Fraction.Of(0.16)).LimitTo(Fraction.Of(0.05), Fraction.Of(0.35));
                Fraction rainShelter = isConifer
                    ? (live * Fraction.Of(0.34)).LimitTo(Fraction.Zero, Fraction.Of(0.45))
                    : (live * Fraction.Of(0.18)).LimitTo(Fraction.Zero, Fraction.Of(0.25));
                MassKg dryFuel = MassKg.Kg((t.WoodyBiomassKg.Kg() * (Fraction.Of(0.12) + Fraction.Of(0.55) * deadness)).LimitTo(Fraction.Zero, Fraction.Of(25.0)));
                MassKg dampFuel = MassKg.Kg((t.WoodyBiomassKg.Kg() * (Fraction.Of(0.45) - Fraction.Of(0.25) * deadness)).LimitTo(Fraction.Zero, Fraction.Of(25.0)));

                string summary = t.IsLightningScarred && t.IsDead
                    ? "Lightning-struck dead snag with charred, split bark."
                    : t.IsLightningScarred
                        ? "Lightning-scarred tree with a charred vertical bark seam."
                        : t.IsDead
                            ? (isConifer ? "Standing dead conifer snag with brittle branches." : "Standing dead aspen trunk with pale peeling bark.")
                            : t.Guild switch
                            {
                                PlantGuild.SubalpineConifer => "Engelmann spruce or subalpine fir.",
                                PlantGuild.MontanePine => "Mountain pine rooted in thin rocky soil.",
                                _ => "Quaking aspen with pale bark.",
                            };

                destination.Add(new WorldFeature
                {
                    Id = $"{coord.CellX}_{coord.CellZ}_eco_t_{t.StableId:x}",
                    Kind = isConifer ? FeatureKind.ConiferTree : FeatureKind.DeciduousTree,
                    EcoStableId = t.StableId,
                    EcoGuild = t.Guild,
                    Species = t.Species,
                    AgeYears = t.AgeYears,
                    CrownAtDeath = DeadCrown.From(in t, eco.LastUpdatedWorldTimeSeconds),
                    XMeters = t.XMeters,
                    ZMeters = t.ZMeters,
                    ScaleFrac = scale,
                    HeightMeters = t.HeightMeters,
                    RadiusMeters = t.DbhMeters * Fraction.Of(0.5),
                    CrownRadiusMeters = t.CrownRadiusMeters,
                    YawRadians = t.YawRadians,
                    LeanFrac = t.LeanFrac,
                    DeadnessFrac = deadness,
                    IsSnag = t.IsSnag,
                    IsLightningScarred = t.IsLightningScarred,
                    WindShelterFrac = windShelter,
                    RainShelterFrac = rainShelter,
                    DryFuelKg = dryFuel,
                    DampFuelKg = dampFuel,
                    Summary = summary,
                });
            }
        }

        ReadOnlySpan<EcoShrubPatch> shrubs = eco.Shrubs.Span;
        for (int i = 0; i < shrubs.Length; i++)
        {
            ref readonly EcoShrubPatch s = ref shrubs[i];
            bool isRiparian = s.Guild == PlantGuild.RiparianShrub;
            if (!IsSiteClearOfWaterForWoody(terrain, s.XMeters, s.ZMeters, isRiparianShrub: isRiparian))
                continue;
            Fraction scale = (s.CrownRadiusMeters / Meter.Create(1.1)).LimitTo(Fraction.Of(0.5), Fraction.Of(2.0));
            Fraction sizeFactor = ((s.HeightMeters / Meter.Create(1.0)) * (s.CrownRadiusMeters / Meter.Create(1.1)))
                .LimitTo(Fraction.Of(0.05), Fraction.Of(4.0));
            destination.Add(new WorldFeature
            {
                Id = $"{coord.CellX}_{coord.CellZ}_eco_s_{s.StableId:x}",
                Kind = FeatureKind.BrushPatch,
                EcoStableId = s.StableId,
                EcoGuild = s.Guild,
                XMeters = s.XMeters,
                ZMeters = s.ZMeters,
                ScaleFrac = scale,
                HeightMeters = s.HeightMeters,
                RadiusMeters = s.CrownRadiusMeters,
                YawRadians = AngleRad.TwoPi * HashUnit(s.StableId, 7UL),
                DeadnessFrac = s.DeadnessFrac,
                DryFuelKg = MassKg.Kg((isRiparian ? Fraction.Of(0.4) : Fraction.Of(1.2)) * sizeFactor),
                DampFuelKg = MassKg.Kg((isRiparian ? Fraction.Of(2.2) : Fraction.Of(0.8)) * sizeFactor),
                Summary = isRiparian
                    ? "Streamside willow and alder thicket along the damp bank."
                    : "Dry hillside sagebrush and currant brush.",
            });
        }

        AppendDeadwoodFeatures(coord, destination, in eco);
    }

    internal static void AppendDeadwoodFeatures(CellCoord coord, List<WorldFeature> destination, in EcoCellFeaturesView eco)
    {
        ReadOnlySpan<EcoFallenLog> logs = eco.FallenLogs.Span;
        for (int i = 0; i < logs.Length; i++)
        {
            ref readonly EcoFallenLog lg = ref logs[i];
            Fraction scale = (lg.LengthMeters / Meter.Create(3.6)).LimitTo(Fraction.Of(0.6), Fraction.Of(2.2));
            Meter diam = Meter.Max(Meter.Create(0.20), lg.RadiusMeters * Fraction.Of(2.0));
            string summary = lg.Source switch
            {
                EcoFallenLogSource.PlayerFelled => "Felled timber trunk resting beside its fresh stump.",
                EcoFallenLogSource.LightningStrike => "Shattered lightning-felled timber trunk with charred splinters.",
                EcoFallenLogSource.SnagFall => "Toppled dead snag trunk with weathered, decaying heartwood.",
                _ => "Wind-thrown timber trunk with harvestable deadwood.",
            };
            destination.Add(new WorldFeature
            {
                Id = $"{coord.CellX}_{coord.CellZ}_eco_l_{lg.StableId:x}",
                Kind = FeatureKind.DeadfallLog,
                EcoStableId = lg.StableId,
                SourceTreeStableId = lg.SourceTreeStableId,
                EcoGuild = lg.Guild,
                Species = lg.Species,
                AgeYears = lg.AgeAtDeathYears,
                CrownAtDeath = DeadCrown.From(in lg, eco.LastUpdatedWorldTimeSeconds),
                XMeters = lg.XMeters,
                ZMeters = lg.ZMeters,
                ScaleFrac = scale,
                HeightMeters = diam,
                LengthMeters = lg.LengthMeters,
                RadiusMeters = lg.RadiusMeters,
                YawRadians = lg.FallYawRadians,
                DeadnessFrac = Fraction.One,
                DecayByte = lg.DecayByte,
                WoodMoistureFrac = lg.WoodMoistureFrac,
                FallCause = lg.Source,
                IsLightningScarred = lg.IsLightningScarred,
                WindShelterFrac = Fraction.Of(0.25),
                DryFuelKg = lg.DryFuelKg,
                DampFuelKg = lg.DampFuelKg,
                Summary = summary,
            });
        }

        ReadOnlySpan<EcoStump> stumps = eco.Stumps.Span;
        for (int i = 0; i < stumps.Length; i++)
        {
            ref readonly EcoStump st = ref stumps[i];
            Meter radius = st.DbhMeters * Fraction.Of(0.5);
            Fraction scale = (st.DbhMeters / Meter.Create(0.35)).LimitTo(Fraction.Of(0.5), Fraction.Of(2.2));
            destination.Add(new WorldFeature
            {
                Id = $"{coord.CellX}_{coord.CellZ}_eco_stump_{st.StableId:x}",
                Kind = FeatureKind.TreeStump,
                EcoStableId = st.StableId,
                SourceTreeStableId = st.SourceTreeStableId,
                EcoGuild = st.Guild,
                Species = st.Species,
                AgeYears = st.AgeAtDeathYears,
                XMeters = st.XMeters,
                ZMeters = st.ZMeters,
                ScaleFrac = scale,
                HeightMeters = st.IsLightningSplit ? Meter.Create(1.15) : Meter.Create(0.55),
                RadiusMeters = radius,
                YawRadians = AngleRad.TwoPi * HashUnit(st.StableId, 19UL),
                DeadnessFrac = Fraction.One,
                DecayByte = st.RootDecayByte,
                IsLightningScarred = st.IsLightningSplit,
                IsLightningSplit = st.IsLightningSplit,
                Summary = st.IsLightningSplit
                    ? "Jagged lightning-split tree stump with charred splinters."
                    : "Cut timber stump left from tree felling.",
            });
        }

        ReadOnlySpan<EcoStick> sticks = eco.Sticks.Span;
        for (int i = 0; i < sticks.Length; i++)
        {
            ref readonly EcoStick sk = ref sticks[i];
            Fraction scale = (sk.LengthMeters / Meter.Create(1.0)).LimitTo(Fraction.Of(0.4), Fraction.Of(1.8));
            Meter diam = Meter.Max(Meter.Create(0.03), sk.RadiusMeters * Fraction.Of(2.0));
            destination.Add(new WorldFeature
            {
                Id = $"{coord.CellX}_{coord.CellZ}_eco_stick_{sk.StableId:x}",
                Kind = FeatureKind.FallenStick,
                EcoStableId = sk.StableId,
                EcoGuild = sk.Guild,
                XMeters = sk.XMeters,
                ZMeters = sk.ZMeters,
                ScaleFrac = scale,
                HeightMeters = diam,
                LengthMeters = sk.LengthMeters,
                RadiusMeters = sk.RadiusMeters,
                YawRadians = sk.YawRadians,
                DeadnessFrac = Fraction.One,
                DecayByte = sk.DecayByte,
                WoodMoistureFrac = sk.WoodMoistureFrac,
                DryFuelKg = sk.DryFuelKg,
                DampFuelKg = sk.DampFuelKg,
                Summary = sk.WoodMoistureFrac <= Fraction.Of(0.22)
                    ? "Dry fallen branch stick suitable for kindling."
                    : "Damp fallen branch stick shed from the canopy.",
            });
        }
    }

    private static WorldFeature? FindExposedLedge(StageBL3Container page, int seed, Meter minX, Meter minZ)
    {
        const int side = StageBL3Container.SideL0;
        Meter[] bed = page.SurfaceElevLocalMeters;
        Meter dx = StageBPhysicsConstants.CellSizeMeters;
        Meter best = Meter.Create(2.0); // standing clearance [D]
        WorldFeature? ledge = null;
        for (int row = 1; row < side - 1; row++)
        for (int col = 1; col < side - 1; col++)
        {
            int j = row * side + col;
            Meter toe = Meter.Min(Meter.Min(bed[j - 1], bed[j + 1]), Meter.Min(bed[j - side], bed[j + side]));
            Meter face = bed[j] - page.RegolithDepthMeters[j] - toe;
            if (face <= best) continue;
            Meter x = minX + dx * Fraction.Of(col + 0.5);
            Meter z = minZ + dx * Fraction.Of(row + 0.5);
            JointBlock panel = JointBlock.At(seed, x, z, page.FractureWeaknessFrac[j]);
            if (panel.LengthMeters < dx || panel.WidthMeters < dx * Fraction.Of(0.5)) continue;
            best = face;
            Fraction cover = panel.WidthMeters / (panel.WidthMeters + face);
            ledge = new WorldFeature
            {
                Id = $"{page.L3X}_{page.L3Z}_ledge_{j}",
                Kind = FeatureKind.RockOverhang,
                XMeters = x,
                ZMeters = z,
                HeightMeters = face,
                ScaleFrac = panel.LengthMeters / dx,
                YawRadians = panel.StrikeRad,
                WindShelterFrac = cover,
                RainShelterFrac = cover,
                Summary = "Overhanging rock ledge above a steep cliff face.",
            };
        }
        return ledge;
    }

    private static WorldFeature? PickGeologicalLandmarkForSite(
        CellCoord coord, int index, Meter xMeters, Meter zMeters,
        string surf, ulong h)
    {
        if (surf is "snow" or "rock" or "gravel")
            return null;

        string id = $"{coord.CellX}_{coord.CellZ}_geo_{index}";
        AngleRad yaw = AngleRad.TwoPi * HashUnit(h, 11UL);
        Fraction r = HashUnit(h, 12UL);

        if (surf is "mud" or "sand")
        {
            if (r >= Fraction.Of(0.35) && r < Fraction.Of(0.65))
            {
                return new WorldFeature
                {
                    Id = id,
                    Kind = FeatureKind.AnimalSign,
                    XMeters = xMeters,
                    ZMeters = zMeters,
                    ScaleFrac = Fraction.One,
                    HeightMeters = Meter.Create(0.2),
                    YawRadians = yaw,
                    Summary = "Hoofprints pressed into the soft bank heading along the draw.",
                };
            }
            return null;
        }

        if (r >= Fraction.Of(0.55) && r < Fraction.Of(0.75))
        {
            return new WorldFeature
            {
                Id = id,
                Kind = FeatureKind.AnimalSign,
                XMeters = xMeters,
                ZMeters = zMeters,
                ScaleFrac = Fraction.One,
                HeightMeters = Meter.Create(0.2),
                YawRadians = yaw,
                Summary = "Game trail scuffs and droppings through the forest needles.",
            };
        }
        return null;
    }

    private static ulong HashCoordSeed(ulong worldSeed, int cellX, int cellZ)
    {
        unchecked
        {
            ulong h = worldSeed * 0x9E3779B97F4A7C15UL;
            h ^= (ulong)(uint)cellX * 0xBF58476D1CE4E5B9UL;
            h ^= (ulong)(uint)cellZ * 0x94D049BB133111EBUL;
            return ModelMath.SplitMix64(h);
        }
    }

    private static Fraction HashUnit(ulong h, ulong salt)
        => ModelMath.SplitMix64ToUnitFrac(ModelMath.SplitMix64(h ^ (salt * 0x9E3779B97F4A7C15UL)));
}
