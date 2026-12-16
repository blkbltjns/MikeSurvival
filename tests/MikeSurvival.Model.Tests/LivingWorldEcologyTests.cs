using System;
using System.Collections.Generic;
using System.Linq;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Coupled system invariants (real <see cref="TerrainField"/> geology/regolith + real <see cref="EcohydrologyField"/>
/// spin-up) guarding against a lifeless world: vegetated Front Range slopes, treeline-to-tundra turf, riparian
/// willow on creek banks, and a believable standing-dead fraction.
/// </summary>
public class LivingWorldEcologyTests
{
    private const int ScanRadiusCells = 160;
    private readonly ITestOutputHelper? _output;

    public LivingWorldEcologyTests(ITestOutputHelper? output = null)
    {
        _output = output;
    }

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
            int canopyLive = 0, canopyDead = 0;
            int fallenLogs = 0;
            double sumCos = 0.0, sumSin = 0.0;
            Meter canopyMinDbh = Meter.Create(0.22);
            const int sampleCells = 4;
            for (int i = 0; i < sampleCells; i++)
            {
                EcohydrologySubCellState cell = EcohydrologySpinupEngine.SpinUpCell(worldSeed, i * 3, 0, (_, _) => site, ws);
                foreach (EcoTree t in cell.Trees!)
                {
                    bool isCanopy = t.DbhMeters >= canopyMinDbh;
                    if (t.IsDead)
                    {
                        dead++;
                        if (isCanopy) canopyDead++;
                    }
                    else
                    {
                        live++;
                        if (isCanopy) canopyLive++;
                    }
                }
                foreach (EcoFallenLog lg in cell.FallenLogs!)
                {
                    double yaw = lg.FallYawRad.Radians().ToDisplayDouble();
                    sumCos += Math.Cos(yaw);
                    sumSin += Math.Sin(yaw);
                }
                fallenLogs += cell.FallenLogs!.Length;
            }

            double frac = (double)dead / Math.Max(1, dead + live);
            double canopySnagShare = (double)canopyDead / Math.Max(1, canopyDead + canopyLive);
            double meanLogsPerCell = (double)fallenLogs / sampleCells;
            Assert.InRange(frac, 0.05, 0.20);
            Assert.True(canopyLive >= 20, $"{name}: expected populated canopy trees (>= 0.22 m DBH), got {canopyLive}.");
            Assert.InRange(canopySnagShare, 0.05, 0.22);
            Assert.True(meanLogsPerCell <= 35.0,
                $"{name}: expected realistic Front Range fallen log density (<= 35/cell), got {meanLogsPerCell:F1}/cell.");
            Assert.True(live >= 100, $"{name}: expected a populated forest, got {live} live stems.");
            if (fallenLogs >= 8)
            {
                double meanResultantR = Math.Sqrt(sumCos * sumCos + sumSin * sumSin) / fallenLogs;
                Assert.True(meanResultantR < 0.50,
                    $"{name}: expected non-collinear fallen log azimuths (circular R < 0.50), got R={meanResultantR:F3} across {fallenLogs} logs.");
            }
        }
    }

    [Fact]
    public void SnagFallsVaryWithinSpinupIntervalsAndReplayInAnyCellOrder()
    {
        // A shared exposure isolates variation between snags. One direction per
        // five-year interval could still look well dispersed over 300 years.
        const ulong worldSeed = 0x4D696B6553757276UL;
        var site = EcoClimatePhysics.NorthSubalpine;
        var forest = new EcohydrologyField(worldSeed, (_, _) => site);
        var cells = Enumerable.Range(0, 8)
            .Select(x => forest.GetOrSpinUpCell(x, 0))
            .ToArray();
        int directions = cells.SelectMany(c => c.FallenLogs!)
            .Where(log => log.Source == EcoFallenLogSource.SnagFall)
            .Select(log => log.FallYawRad)
            .Distinct().Count();
        Assert.True(directions > EcohydrologySpinupEngine.DefaultSpinupSteps,
            $"Only {directions} snag fall directions across the stand. Snags must vary within a time step.");

        var replay = new EcohydrologyField(worldSeed, (_, _) => site);
        for (int x = cells.Length - 1; x >= 0; x--)
            Assert.True(cells[x].BitExactEquals(replay.GetOrSpinUpCell(x, 0)), $"Cell {x} changed on replay.");
    }

    [Fact]
    public void JumpToMidSummerWithEquilSoilSatProvider_DoesNotCauseMassStandDieOff()
    {
        const ulong worldSeed = 0x4D696B6553757276UL;
        Meter canopyMinDbh = Meter.Create(0.22);
        (string Name, EcoSiteCondition Site)[] sites =
        {
            ("north subalpine", EcoClimatePhysics.NorthSubalpine),
            ("south montane", EcoClimatePhysics.SouthMontane),
            ("aspen bench", EcoClimatePhysics.MixedAspenBench),
        };

        var weather = new RockiesWeatherModel((int)(worldSeed & 0x7FFFFFFFUL));
        EcoMetTickSampler rockiesSampler = EcohydrologyField.CreateRockiesWeatherSampler(
            weather, WorldGrid.CoordCenterMeters(WorldGridLevel.L3, 0), WorldGrid.CoordCenterMeters(WorldGridLevel.L3, 0));

        foreach ((string name, EcoSiteCondition site) in sites)
        {
            var field = new EcohydrologyField(worldSeed, (_, _) => site, metSampler: rockiesSampler);
            // Simulate a static/pre-watershed-respin local 2m equilibrium soil saturation snapshot (~0.42)
            field.SetLocal2mSoilSaturationProvider((_, _) => Fraction.Of(0.42));

            int initialLive = 0;
            int afterLive = 0;
            int afterCanopyLive = 0;
            int afterCanopyDead = 0;
            int initScarredSnags = 0;
            int afterScarredSnags = 0;
            int newLightningLogs = 0;
            double sumLiveDeadness = 0.0;

            WorldTimeSeconds targetMidSummer = field.WaterYearStartWorldTime + WorldSeconds.Seconds(291.0 * 86400.0);

            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    EcohydrologySubCellState cell = field.EnsureMaterialized(dx, dz);
                    var initLogIds = new HashSet<ulong>();
                    foreach (EcoFallenLog lg in cell.FallenLogs!)
                        initLogIds.Add(lg.StableId);
                    foreach (EcoTree t in cell.Trees!)
                    {
                        bool isCanopy = t.DbhMeters >= canopyMinDbh;
                        if (t.IsDead)
                        {
                            if (isCanopy && t.IsLightningScarred)
                                initScarredSnags++;
                        }
                        else
                        {
                            initialLive++;
                        }
                    }

                    field.JumpCellToWorldTime(dx, dz, targetMidSummer);
                    EcoCellFeaturesView afterView = field.GetCellFeatures(dx, dz);
                    foreach (EcoFallenLog lg in afterView.FallenLogs.Span)
                    {
                        if (!initLogIds.Contains(lg.StableId) && lg.Source == EcoFallenLogSource.LightningStrike)
                            newLightningLogs++;
                    }
                    foreach (EcoTree t in afterView.Trees.Span)
                    {
                        bool isCanopy = t.DbhMeters >= canopyMinDbh;
                        if (t.IsDead)
                        {
                            if (isCanopy)
                            {
                                afterCanopyDead++;
                                if (t.IsLightningScarred) afterScarredSnags++;
                            }
                        }
                        else
                        {
                            afterLive++;
                            sumLiveDeadness += t.DeadnessByte / 255.0;
                            if (isCanopy) afterCanopyLive++;
                        }
                    }
                }
            }

            double survivalFrac = (double)afterLive / Math.Max(1, initialLive);
            double canopySnagShare = (double)afterCanopyDead / Math.Max(1, afterCanopyDead + afterCanopyLive);
            int totalSummerLightningEvents = newLightningLogs + Math.Max(0, afterScarredSnags - initScarredSnags);
            double meanDeadness = sumLiveDeadness / Math.Max(1, afterLive);

            Assert.True(initialLive >= 50, $"{name}: expected populated initial stand, got {initialLive} live stems.");
            _output?.WriteLine(
                $"{name}: live={afterLive}/{initialLive} ({survivalFrac:P1}), canopySnags={canopySnagShare:P1} ({afterCanopyDead}/{afterCanopyDead + afterCanopyLive}), summerLightning={totalSummerLightningEvents}, meanDeadness={meanDeadness:F3}");
            Assert.True(survivalFrac >= 0.85,
                $"{name}: mass stand die-off on 291-day summer replay! Survived {afterLive}/{initialLive} ({survivalFrac:P1}).");
            Assert.True(meanDeadness <= 0.02,
                $"{name}: unexpected live crown drought dieback on 291-day summer replay (meanDeadness={meanDeadness:F3}).");
            Assert.True(totalSummerLightningEvents <= 3,
                $"{name}: unphysical summer CG lightning strike rate across 3x3 patch (events={totalSummerLightningEvents}).");
            Assert.True(canopySnagShare <= 0.22,
                $"{name}: standing canopy snag share exceeded 22% ({canopySnagShare:P1}, {afterCanopyDead}/{afterCanopyDead + afterCanopyLive}).");
        }
    }
}
