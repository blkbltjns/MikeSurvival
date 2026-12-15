using System;
using System.Collections.Generic;
using System.Linq;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Coupled system invariants (real <see cref="TerrainField"/> geology/regolith + real <see cref="EcohydrologyField"/>
/// spin-up) guarding against a lifeless world: vegetated Front Range slopes, treeline-to-tundra turf, riparian
/// willow on creek banks, and a believable standing-dead fraction.
/// </summary>
public class LivingWorldEcologyTests
{
    private const int ScanRadiusCells = 160;

    private static (double Asl, double SlopeDeg, double NorthCos, double RegolithM) Describe(TerrainField field, int subX, int subZ)
    {
        EcoSiteCondition s = field.SampleEcoSiteCondition(
            WorldGrid.CoordCenterMeters(WorldGridLevel.L3, subX),
            WorldGrid.CoordCenterMeters(WorldGridLevel.L3, subZ));
        return (
            s.ElevationMeters.Meters().ToDisplayDouble(),
            s.SlopeRad.Radians().ToDisplayDouble() * 180.0 / Math.PI,
            s.AspectNorthCos.ToDisplayDouble(),
            s.RegolithDepthMeters.Meters().ToDisplayDouble());
    }

    private static List<(int SubX, int SubZ)> FindCells(
        TerrainField field, Func<(double Asl, double SlopeDeg, double NorthCos, double RegolithM), bool> predicate, int maxCount)
    {
        var found = new List<(int, int)>();
        for (int ring = 0; ring <= ScanRadiusCells && found.Count < maxCount; ring++)
        {
            for (int dz = -ring; dz <= ring && found.Count < maxCount; dz++)
            {
                for (int dx = -ring; dx <= ring && found.Count < maxCount; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != ring)
                        continue;
                    if (predicate(Describe(field, dx, dz)))
                        found.Add((dx, dz));
                }
            }
        }
        return found;
    }

    private static int LiveStems(EcoCellFeaturesView view, PlantGuild guild)
    {
        int n = 0;
        foreach (EcoTree t in view.Trees.Span)
            if (!t.IsDead && t.Guild == guild) n++;
        return n;
    }

    [Fact]
    public void SubalpineWallAt3000m_20DegNorthFacing_GrowsSpruceFirOnRegolith()
    {
        TerrainField field = TestTerrainCache.CreateWithCachedStageB(20260412);
        List<(int SubX, int SubZ)> cells = FindCells(
            field,
            d => d.Asl is >= 2900.0 and <= 3150.0 && d.SlopeDeg is >= 17.0 and <= 23.0 && d.NorthCos >= 0.5,
            maxCount: 6);
        Assert.True(cells.Count >= 3, $"Expected >= 3 north-facing ~20 deg subalpine wall cells near origin, found {cells.Count}.");

        double stems = 0.0;
        foreach ((int sx, int sz) in cells)
        {
            (double _, double _, double _, double regolith) = Describe(field, sx, sz);
            Assert.True(regolith >= EcoGuildCatalog.Specs[(int)PlantGuild.SubalpineConifer].MinSoilDepthMeters.Meters().ToDisplayDouble(),
                $"Soil mantle on a 20 deg wall must exceed spruce-fir minimum rooting depth, got {regolith:0.00} m.");
            EcoCellFeaturesView view = field.GetCellFeatures(sx, sz);
            stems += LiveStems(view, PlantGuild.SubalpineConifer) + LiveStems(view, PlantGuild.MontanePine);
            Assert.True(view.TotalLiveLai > LeafAreaIndex.Of(0.3), $"Cell ({sx},{sz}) has no living canopy/understory.");
        }

        Assert.True(stems / cells.Count >= 12.0, $"Expected >= 12 live conifers per 54 m cell on average, got {stems / cells.Count:0.0}.");
    }

    [Fact]
    public void AlpineTurfSurvivesAboveTimberlineOnGentleGround_AndSurfaceIsNotAllRockOrGravel()
    {
        TerrainField field = TestTerrainCache.CreateWithCachedStageB(20260412);
        List<(int SubX, int SubZ)> cells = FindCells(
            field,
            d => d.Asl is >= 3500.0 and <= 3800.0 && d.SlopeDeg <= 15.0,
            maxCount: 40);
        Assert.True(cells.Count >= 12, $"Expected >= 12 gentle alpine cells (3,500-3,800 m), found {cells.Count}.");

        int grassSurface = 0, rockOrGravel = 0, turfCells = 0;
        foreach ((int sx, int sz) in cells)
        {
            (double asl, double _, double _, double regolith) = Describe(field, sx, sz);
            Assert.True(regolith >= EcoGuildCatalog.Specs[(int)PlantGuild.MeadowGrass].MinSoilDepthMeters.Meters().ToDisplayDouble(),
                $"Gentle alpine ground at {asl:0} m must keep rooting-depth regolith, got {regolith:0.00} m.");
            Meter x = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, sx);
            Meter z = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, sz);
            string surface = field.SurfaceAt(x, z);
            if (surface == "grass") grassSurface++;
            if (surface is "rock" or "gravel") rockOrGravel++;

            EcoCellFeaturesView view = field.GetCellFeatures(sx, sz);
            if (view.GrassLiveBiomass + view.GrassCuredBiomass > BiomassKgPerM2.Zero)
                turfCells++;
        }

        Assert.True(turfCells >= cells.Count * 3 / 4, $"Alpine turf (MeadowGrass biomass) expected in most gentle cells, got {turfCells}/{cells.Count}.");
        Assert.True(grassSurface >= cells.Count / 4, $"Gentle alpine surface should be largely turf, got {grassSurface}/{cells.Count} grass.");
        Assert.True(rockOrGravel <= cells.Count / 5, $"Gentle alpine ground must not be classified rock/gravel ({rockOrGravel}/{cells.Count}).");
    }

    [Fact]
    public void ModelTimberlineMatchesSurfaceClassificationTimberline()
    {
        // Flat open site; find where tree-viable krummholz height factor collapses (GDD5 ~ 240 C-d + wind dwarfing).
        double treelineAsl = double.NaN;
        for (double asl = 3000.0; asl <= 4000.0; asl += 10.0)
        {
            Fraction wind01 = ModelMath.SmoothStep(Meter.Create(2900.0), Meter.Create(3600.0), Meter.Create(asl));
            EcoSiteCondition site = EcoSiteCondition.FromSlopeDegrees(
                Meter.Create(asl), Fraction.Zero, Fraction.Zero, Fraction.One,
                Meter.Create(0.6), Fraction.Of(0.5),
                SpeedMps.Mps(ModelMath.Lerp(Fraction.Of(3.0), Fraction.Of(10.8), wind01)),
                SpeedMps.Mps(ModelMath.Lerp(Fraction.Of(15.5), Fraction.Of(34.0), wind01)));
            if (EcoClimatePhysics.ComputeAnnualSummary(in site).KrummholzHeightFactor <= Fraction.Of(0.02))
            {
                treelineAsl = asl;
                break;
            }
        }

        Assert.False(double.IsNaN(treelineAsl), "Tree viability must end below 4,000 m.");
        Assert.InRange(treelineAsl, 3450.0 - 150.0, 3450.0 + 150.0);
    }

    [Fact]
    public void CreekCrossSectionExcludesShrubsFromObservedWater()
    {
        using var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        var wet = new List<(Meter X, Meter Z)>();
        using var flood = new LiveFlood(field);
        foreach (var (cx, cz, _) in flood.Stations.Take(80))
        for (int i = -20; i <= 20; i++)
        {
            Meter x = cx + Meter.Create(i * 0.25);
            if (field.WaterAt(x, cz).IsSubmerged) wet.Add((x, cz));
        }
        Assert.NotEmpty(wet);
        foreach (var (x, z) in wet)
            Assert.False(field.IsClearForRiparianPlant(x,z,Meter.Zero));
    }

    [Fact]
    public void CreekCrossSectionHasExposedIncisedRootsAndExcludesOverhangingRootBalls()
    {
        using var field = TestTerrainCache.CreateWithCachedStageB(20260412);
        Meter radius = Meter.Create(0.25);
        bool foundBank = false, foundEdge = false;
        using var flood = new LiveFlood(field);
        foreach (var (cx, cz, _) in flood.Stations)
        {
            if (!field.WaterAt(cx, cz).IsSubmerged) continue;
            Assert.False(field.IsClearForRiparianPlant(cx, cz, radius));
            foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                bool previousWet = true;
                for (int i = 1; i <= 32; ++i)
                {
                    Meter x = cx + Meter.Create(dx * i * 0.25);
                    Meter z = cz + Meter.Create(dz * i * 0.25);
                    var sample = field.WaterAt(x, z);
                    if (!sample.IsSubmerged && previousWet)
                    {
                        Assert.False(field.IsClearForRiparianPlant(x, z, radius));
                        foundEdge = true;
                    }
                    if (!sample.IsSubmerged && sample.BedCarveMeters > Meter.Create(0.05)
                        && field.IsClearForRiparianPlant(x, z, radius))
                        foundBank = true;
                    if (foundEdge && foundBank) return;
                    previousWet = sample.IsSubmerged;
                }
            }
        }
        Assert.True(foundEdge, "No exposed root center bordering surface water along creek transects.");
        Assert.True(foundBank, "No exposed, incised bank supports a 0.5 m diameter root ball.");
    }

    [Fact]
    public void StandingDeadFractionOfStemsStaysWithinPublishedFrontRangeRange()
    {
        // Front Range spruce-fir / lodgepole / aspen stands: standing dead typically ~5-20 % of stems outside outbreaks
        // (Veblen et al. 1991; Aplet et al. 1988; Kulakowski & Veblen 2007).
        const ulong worldSeed = 0x4D696B6553757276UL;
        var ws = new EcoSpinupWorkspace();
        (string Name, EcoSiteCondition Site)[] sites =
        {
            ("north subalpine", EcoClimatePhysics.NorthSubalpine),
            ("south montane", EcoClimatePhysics.SouthMontane),
            ("aspen bench", EcoClimatePhysics.MixedAspenBench),
        };

        foreach ((string name, EcoSiteCondition site) in sites)
        {
            int live = 0, dead = 0;
            for (int i = 0; i < 4; i++)
            {
                EcohydrologySubCellState cell = EcohydrologySpinupEngine.SpinUpCell(worldSeed, i * 3, 0, (_, _) => site, ws);
                foreach (EcoTree t in cell.Trees!)
                {
                    if (t.IsDead) dead++; else live++;
                }
            }

            double frac = (double)dead / Math.Max(1, dead + live);
            Assert.InRange(frac, 0.05, 0.20);
            Assert.True(live >= 100, $"{name}: expected a populated forest, got {live} live stems.");
        }
    }
}
