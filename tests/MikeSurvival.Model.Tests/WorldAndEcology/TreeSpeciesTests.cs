namespace MikeSurvival.Model.Tests;

public sealed class TreeSpeciesTests
{
    private const ulong Seed = 0x4D696B6553757276UL;

    // Elevations and slopes bracketing Colorado Front Range Forest Inventory and Analysis (FIA) pine zones:
    // ~2,588 m gentle bench (ponderosa-dominated), ~2,847 m gentle bench (lodgepole-dominated),
    // and ~2,847 m steep 30-degree slope (higher limber pine share).
    private const int LowerMontaneElevationMeters = 2588;
    private const int UpperMontaneElevationMeters = 2847;
    private static readonly Fraction GentleSlopeDegrees = Fraction.Of(4.6);
    private static readonly Fraction SteepSlopeDegrees = Fraction.Of(30.0);

    private static EcoSiteCondition Site(int elevationMeters, Fraction slopeDegrees) =>
        EcoSiteCondition.FromSlopeDegrees(
            elevationMeters: Meter.Create(elevationMeters),
            slopeDegrees: slopeDegrees,
            aspectNorthCos: Fraction.Zero,
            horizonSkyOpenFrac: Fraction.Of(0.98),
            regolithDepthMeters: Meter.Create(0.75),
            equilSoilSaturationFrac: Fraction.Of(0.42),
            meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(4.2)),
            gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(19)));

    private static IEnumerable<EcoTree[]> SampleStands(EcoSiteCondition site)
    {
        // Cells spaced well beyond the scale of local species association.
        var workspace = new EcoSpinupWorkspace();
        for (int z = 0; z < 4; z++)
        for (int x = 0; x < 8; x++)
            yield return EcohydrologySpinupEngine.SpinUpCell(Seed, x * 21 - 70, z * 18 - 26, (_, _) => site, workspace).Trees!;
    }

    [Fact]
    public void PineCompositionRespondsToElevationAndSlopeWithinTheGuild()
    {
        // Give each occupied stand equal weight regardless of how many pines it supports.
        // The Forest Inventory and Analysis (FIA) fit predicts more ponderosa on low gentle sites,
        // more lodgepole at higher elevation, and a larger limber share on steep slopes at the same elevation.
        (Fraction Ponderosa, Fraction Lodgepole, Fraction Limber) Means(EcoSiteCondition site)
        {
            int stands = 0;
            Fraction ponderosa = Fraction.Zero, lodgepole = Fraction.Zero, limber = Fraction.Zero;
            foreach (EcoTree[] trees in SampleStands(site))
            {
                EcoTree[] pines = trees.Where(t => !t.IsDead && t.Guild == PlantGuild.MontanePine).ToArray();
                if (pines.Length == 0) continue;
                stands++;
                Fraction Share(TreeSpecies species) =>
                    Fraction.Of(pines.Count(t => t.Species == species)) / Fraction.Of(pines.Length);
                ponderosa += Share(TreeSpecies.PonderosaPine);
                lodgepole += Share(TreeSpecies.LodgepolePine);
                limber += Share(TreeSpecies.LimberPine);
            }
            Assert.True(stands > 0);
            Fraction n = Fraction.Of(stands);
            return (ponderosa / n, lodgepole / n, limber / n);
        }

        var low = Means(Site(LowerMontaneElevationMeters, GentleSlopeDegrees));
        var high = Means(Site(UpperMontaneElevationMeters, GentleSlopeDegrees));
        var steep = Means(Site(UpperMontaneElevationMeters, SteepSlopeDegrees));
        Assert.True(low.Ponderosa > low.Lodgepole);
        Assert.True(high.Lodgepole > high.Ponderosa);
        Assert.True(steep.Limber > high.Limber);
    }

    [Fact]
    public void SpruceAndFirClusterEvenOnUniformTerrain()
    {
        // With identical climate and terrain, close pairs should still be less likely
        // to mix species than pairs drawn from the whole stand sample.
        int firs = 0, spruces = 0, mixed = 0, pairs = 0;
        foreach (EcoTree[] trees in SampleStands(EcoReferenceSitePresets.NorthSubalpine))
        {
            int f = trees.Count(t => !t.IsDead && t.Species == TreeSpecies.SubalpineFir);
            int s = trees.Count(t => !t.IsDead && t.Species == TreeSpecies.EngelmannSpruce);
            firs += f;
            spruces += s;
            mixed += f * s;
            pairs += (f + s) * (f + s - 1) / 2;
        }
        int total = firs + spruces;
        Assert.True(pairs > 0 && mixed > 0);
        Assert.True(Fraction.Of(mixed) / Fraction.Of(pairs)
            < Fraction.Of(firs * spruces) / Fraction.Of(total * (total - 1) / 2));
    }

    [Fact]
    public void SpeciesPersistAcrossRecruitmentReverseDiscoveryAndCompaction()
    {
        static EcoSiteCondition SlopingSite(Meter x, Meter z) =>
            Site(2690, Fraction.Of(15) + (x / Meter.Create(30)).Sin() * Fraction.Of(6));

        using var first = new EcohydrologyField(Seed, SlopingSite);
        using var reverse = new EcohydrologyField(Seed, SlopingSite);
        var states = new EcohydrologySubCellState[4];
        int recruits = 0;
        for (int i = 0; i < states.Length; i++)
        {
            EcohydrologySubCellState cell = first.GetOrSpinUpCell(i % 2, i / 2);
            var initial = cell.Trees!.ToDictionary(t => t.StableId, t => t.Species);
            first.JumpCellToWorldTime(i % 2, i / 2, cell.LastUpdatedWorldTimeSeconds + WorldSeconds.Seconds(365 * 86400));
            states[i] = cell.DeepClone();
            foreach (EcoTree t in cell.Trees!)
            {
                AssertGuild(t.Species, t.Guild);
                if (initial.TryGetValue(t.StableId, out TreeSpecies old)) Assert.Equal(old, t.Species);
                else if (t.Guild == PlantGuild.MontanePine) recruits++;
            }
            foreach (EcoFallenLog log in cell.FallenLogs!)
            {
                AssertGuild(log.Species, log.Guild);
                Assert.True(log.AgeAtDeathYears > WorldYears.Zero);
                if (initial.TryGetValue(log.SourceTreeStableId, out TreeSpecies old)) Assert.Equal(old, log.Species);
            }
            Assert.True(first.CompactCell(i % 2, i / 2));
        }

        Assert.True(recruits > 0);
        for (int i = states.Length - 1; i >= 0; i--)
        {
            reverse.JumpCellToWorldTime(i % 2, i / 2, states[i].LastUpdatedWorldTimeSeconds);
            Assert.True(states[i].BitExactEquals(reverse.GetOrSpinUpCell(i % 2, i / 2)));
            Assert.True(states[i].BitExactEquals(first.EnsureMaterialized(i % 2, i / 2)));
        }
    }

    [Fact]
    public void ImmediateCutsKeepSpeciesAndAgeOnBothLogAndStumpAcrossSaveAndReplay()
    {
        var seen = new HashSet<TreeSpecies>();
        var sites = new[]
        {
            EcoReferenceSitePresets.MixedAspenBench,
            EcoReferenceSitePresets.NorthSubalpine,
            Site(LowerMontaneElevationMeters, GentleSlopeDegrees),
            Site(UpperMontaneElevationMeters, SteepSlopeDegrees),
        };
        foreach (EcoSiteCondition site in sites)
        {
            using var field = new EcohydrologyField(Seed, (_, _) => site);
            for (int x = 0; x < 96; x += 16)
            {
                EcohydrologySubCellState cell = field.GetOrSpinUpCell(x, 0);
                EcoTree[] trees = cell.Trees!
                    .Where(t => !t.IsDead && !seen.Contains(t.Species))
                    .DistinctBy(t => t.Species)
                    .ToArray();
                if (trees.Length == 0) continue;

                WorldTimeSeconds cut = cell.LastUpdatedWorldTimeSeconds + WorldSeconds.Seconds(60);
                foreach (EcoTree tree in trees)
                {
                    AssertGuild(tree.Species, tree.Guild);
                    seen.Add(tree.Species);
                    Assert.True(field.ApplyPlayerFelling(x, 0, new PlayerFellingStamp(cut, tree.StableId, tree.YawRadians)));
                }

                void CheckProjectedWood()
                {
                    var features = new List<WorldFeature>();
                    WorldCellStore.AppendDeadwoodFeatures(new CellCoord(x, 0), features, field.GetCellFeatures(x, 0));
                    foreach (EcoTree tree in trees)
                    foreach (FeatureKind kind in new[] { FeatureKind.DeadfallLog, FeatureKind.TreeStump })
                    {
                        WorldFeature wood = Assert.Single(features, f => f.SourceTreeStableId == tree.StableId && f.Kind == kind);
                        Dictionary<string, object> record = wood.ToDictionary();
                        WorldFeature restored = WorldFeature.FromDictionary(record);
                        Assert.Equal(tree.Species, restored.Species);
                        Assert.Equal(tree.AgeYears, restored.AgeYears);

                        record.Remove("Species");
                        record.Remove("AgeYears");
                        WorldFeature legacy = WorldFeature.FromDictionary(record);
                        Assert.Equal(TreeSpecies.Unspecified, legacy.Species);
                        Assert.Equal(WorldYears.Zero, legacy.AgeYears);
                        Assert.Equal(tree.Guild, legacy.EcoGuild);

                        record["Species"] = "Unrecognized";
                        Assert.Equal(TreeSpecies.Unspecified, WorldFeature.FromDictionary(record).Species);
                    }
                }

                CheckProjectedWood();
                field.JumpCellToWorldTime(x, 0, cut + WorldSeconds.Seconds(86400));
                Assert.True(field.CompactCell(x, 0));
                field.EnsureMaterialized(x, 0);
                CheckProjectedWood();
            }
        }
        Assert.Equal(Enum.GetValues<TreeSpecies>().Where(s => s != TreeSpecies.Unspecified).Order(), seen.Order());
    }

    private static void AssertGuild(TreeSpecies species, PlantGuild guild)
    {
        PlantGuild expected = species switch
        {
            TreeSpecies.LodgepolePine or TreeSpecies.PonderosaPine or TreeSpecies.LimberPine => PlantGuild.MontanePine,
            TreeSpecies.EngelmannSpruce or TreeSpecies.SubalpineFir => PlantGuild.SubalpineConifer,
            TreeSpecies.QuakingAspen => PlantGuild.QuakingAspen,
            _ => throw new InvalidOperationException($"Unclassified species in {guild}"),
        };
        Assert.Equal(expected, guild);
    }
}
