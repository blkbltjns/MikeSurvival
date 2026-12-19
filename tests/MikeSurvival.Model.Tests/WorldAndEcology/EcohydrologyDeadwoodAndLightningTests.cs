using System;
using System.Collections.Generic;
using System.Linq;

namespace MikeSurvival.Model.Tests;

public partial class EcohydrologyFieldTests
{
    [Fact]
    public void BackwardDayJumpReversibilityAndPlayerFellingFeatureView()
    {
        EcoSiteCondition site = EcoReferenceSitePresets.NorthSubalpine;
        using var field = new EcohydrologyField(WorldSeed, (_, _) => site);

        EcohydrologySubCellState initial = field.GetOrSpinUpCell(0, 0);
        int initialRev = initial.CellFeatureRevision;
        int baselineStumps = initial.Stumps!.Length;
        LeafAreaIndex initialConiferLai = initial.ConiferLai;

        // Pick 5 mature live trees to fell on Day 5 at 10:00 (positive game time relative to Day 0 = May 1)
        WorldTimeSeconds day5FellingTime = WorldTimeSeconds.FromDays(5.0) + WorldHours.Hours(10.0);
        var chosenTreeIds = new List<ulong>();
        foreach (EcoTree t in initial.Trees!)
        {
            if (!t.IsDead && t.DbhMeters >= Meter.Create(0.20))
            {
                chosenTreeIds.Add(t.StableId);
                if (chosenTreeIds.Count == 5) break;
            }
        }
        Assert.Equal(5, chosenTreeIds.Count);

        // Apply felling stamps via EcohydrologyField and verify immediate GetCellFeatures update
        foreach (ulong treeId in chosenTreeIds)
        {
            bool felled = field.ApplyPlayerFelling(0, 0, new PlayerFellingStamp(day5FellingTime, treeId, AngleRad.Radians(1.15)));
            Assert.True(felled);
        }
        EcoCellFeaturesView postFellView = field.GetCellFeatures(0, 0);
        Assert.Equal(initialRev + 5, postFellView.CellFeatureRevision);
        Assert.True(postFellView.ConiferLai < initialConiferLai);
        Assert.Equal(baselineStumps + 5, postFellView.Stumps.Length);
        var features = new List<WorldFeature>();
        WorldCellStore.AppendDeadwoodFeatures(new CellCoord(0, 0), features, in postFellView);
        WorldFeature[] restored = features.Select(feature => WorldFeature.FromDictionary(feature.ToDictionary())).ToArray();
        foreach (ulong treeId in chosenTreeIds)
        {
            WorldFeature log = Assert.Single(restored, f => f.Kind == FeatureKind.DeadfallLog && f.SourceTreeStableId == treeId);
            WorldFeature stump = Assert.Single(restored, f => f.Kind == FeatureKind.TreeStump && f.SourceTreeStableId == treeId);
            Assert.NotEqual(treeId, log.EcoStableId);
            Assert.NotEqual(treeId, stump.EcoStableId);
            Assert.NotEqual(log.EcoStableId, stump.EcoStableId);
        }

        // 1. Replay forward to Day 10 and take bit-exact snapshot
        WorldTimeSeconds day10 = WorldTimeSeconds.FromDays(10.0);
        WorldTimeSeconds day30 = WorldTimeSeconds.FromDays(30.0);
        WorldTimeSeconds day2 = WorldTimeSeconds.FromDays(2.0);

        field.JumpCellToWorldTime(0, 0, day10);
        EcohydrologySubCellState snapDay10 = field.GetOrSpinUpCell(0, 0).DeepClone();
        Assert.Equal(baselineStumps + 5, snapDay10.Stumps!.Length);

        // 2. Advance further to Day 30 -> state diverges from Day 10
        field.JumpCellToWorldTime(0, 0, day30);
        EcohydrologySubCellState atDay30 = field.GetOrSpinUpCell(0, 0);
        Assert.False(atDay30.BitExactEquals(snapDay10));

        // 3. Jump backward Day 30 -> Day 10 -> bit-exact match across every organism, stump, LAI, SWE, S_sat, GDD
        field.JumpCellToWorldTime(0, 0, day10);
        EcohydrologySubCellState jumpedBackDay10 = field.GetOrSpinUpCell(0, 0);
        Assert.True(jumpedBackDay10.BitExactEquals(snapDay10),
            "Backward jump from Day 30 to Day 10 must reproduce Day 10 bit-identically.");
        Assert.Equal(baselineStumps + 5, jumpedBackDay10.Stumps!.Length);

        // 4. Jump backward before Day 5 felling (to Day 2) -> zero player-felled stumps, all 5 trees restored intact
        field.JumpCellToWorldTime(0, 0, day2);
        EcohydrologySubCellState beforeFelling = field.GetOrSpinUpCell(0, 0);
        Assert.Equal(baselineStumps, beforeFelling.Stumps!.Length);
        Assert.All(beforeFelling.Stumps!, st => Assert.True(st.IsLightningSplit));
        foreach (ulong treeId in chosenTreeIds)
            Assert.Contains(beforeFelling.Trees!, t => t.StableId == treeId && !t.IsDead);

        // 5. Exact-midnight felling stamp at targetWorldTime == Day 10 00:00 (and at waterYearStart) must NOT be skipped
        using var midnightField = new EcohydrologyField(WorldSeed, (_, _) => site);
        int midnightBaseStumps = midnightField.GetOrSpinUpCell(0, 0).Stumps!.Length;
        EcoTree targetTree = midnightField.GetOrSpinUpCell(0, 0).Trees!.First(t => !t.IsDead);
        Assert.True(midnightField.ApplyPlayerFelling(0, 0, new PlayerFellingStamp(day10, targetTree.StableId, AngleRad.Radians(0.5))));
        midnightField.JumpCellToWorldTime(0, 0, day10);
        Assert.Equal(midnightBaseStumps + 1, midnightField.GetOrSpinUpCell(0, 0).Stumps!.Length);

        // Exact wyStart felling stamp replayed to targetWorldTime == wyStart
        WorldTimeSeconds wyStart = midnightField.WaterYearStartWorldTime;
        using var wyStartField = new EcohydrologyField(WorldSeed, (_, _) => site);
        int wyBaseStumps = wyStartField.GetOrSpinUpCell(0, 0).Stumps!.Length;
        EcoTree wyTree = wyStartField.GetOrSpinUpCell(0, 0).Trees!.First(t => !t.IsDead);
        Assert.True(wyStartField.ApplyPlayerFelling(0, 0, new PlayerFellingStamp(wyStart, wyTree.StableId, AngleRad.Radians(0.5))));
        wyStartField.JumpCellToWorldTime(0, 0, wyStart);
        Assert.Equal(wyBaseStumps + 1, wyStartField.GetOrSpinUpCell(0, 0).Stumps!.Length);
    }

    [Fact]
    public void LiveLogDecayParityAndSnagWindstormToppling()
    {
        EcoSiteCondition site = EcoReferenceSitePresets.NorthSubalpine;
        var ws = new EcoSpinupWorkspace();
        EcohydrologySubCellState cell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, (_, _) => site, ws);
        EcohydrologyField.RestoreToBaseline(cell);

        // 1. Verify exact 1:1 Harmon (1986) semigroup parity: 5 years of daily ticks == one 5-yr spin-up step
        Assert.NotEmpty(cell.FallenLogs!);
        EcoFallenLog dailyLog = cell.FallenLogs![0];
        EcoFallenLog spinupLog = dailyLog;
        EcohydrologyField.TryAdvanceLogDecay(ref spinupLog, WorldYears.Years(5.0), out _);

        WorldYears oneDayYr = WorldYears.Years(Fraction.One / Fraction.Of(365.0));
        for (int d = 0; d < 365 * 5; d++)
            Assert.True(EcohydrologyField.TryAdvanceLogDecay(ref dailyLog, oneDayYr, out _));

        Assert.Equal(spinupLog.DecayFrac.ToDisplayDouble(), dailyLog.DecayFrac.ToDisplayDouble(), 8);
        Assert.Equal(spinupLog.DecayByte, dailyLog.DecayByte);
        Assert.Equal((spinupLog.DryFuelKg + spinupLog.DampFuelKg).Kg().ToDisplayDouble(),
            (dailyLog.DryFuelKg + dailyLog.DampFuelKg).Kg().ToDisplayDouble(), 8);
        Assert.True(dailyLog.DecayByte > cell.FallenLogs![0].DecayByte, "Multi-year daily decay must visibly advance DecayByte.");

        // 2. Heavily decayed log prunes cleanly at Class V collapse (DecayFrac >= 0.80) during live StepDailySlowEcology
        EcohydrologySubCellState rotCell = cell.DeepClone();
        EcoFallenLog nearPrune = rotCell.FallenLogs![0];
        ulong nearPruneId = nearPrune.StableId;
        nearPrune.DecayFrac = Fraction.Of(0.796);
        nearPrune.RadiusMeters = Meter.Create(0.14); // D = 0.28 m (tau ~ 12.8-33.6 yr by guild)
        rotCell.FallenLogs = new EcoFallenLog[] { nearPrune };
        int revBeforeRot = rotCell.CellFeatureRevision;

        EcoWaterEnergyAudit rotAudit = default;
        WorldSeconds oneDay = WorldSeconds.Seconds(86400.0);
        for (int d = 0; d < 365 * 3 && rotCell.FallenLogs!.Any(lg => lg.StableId == nearPruneId); d++)
        {
            WorldTimeSeconds wt = rotCell.LastUpdatedWorldTimeSeconds + oneDay * Fraction.Of(d);
            EcoMetTick met = EcoClimatePhysics.SampleDeterministicTick(WorldSeed, wt, oneDay, in site);
            EcohydrologyField.StepDailySlowEcology(rotCell, WorldSeed, wt.Days().FloorToLong(), in site, in met, ref rotAudit);
        }
        Assert.DoesNotContain(rotCell.FallenLogs!, lg => lg.StableId == nearPruneId);
        Assert.True(rotCell.CellFeatureRevision > revBeforeRot, "Pruning a rotted log must increment CellFeatureRevision.");

        // 3. Live Gardiner (2000) windstorm topples decayed standing snags into SnagFall logs + new impact slash sticks
        EcohydrologySubCellState stormCell = cell.DeepClone();
        int snagCountBefore = 0;
        for (int i = 0; i < stormCell.Trees!.Length; i++)
        {
            if (stormCell.Trees[i].IsSnag)
            {
                EcoTree sn = stormCell.Trees[i];
                sn.YearsSinceDeath = WorldYears.Years(12.0);
                stormCell.Trees[i] = sn;
                snagCountBefore++;
            }
        }
        Assert.True(snagCountBefore >= 1, "Mature N-subalpine spin-up must contain at least one standing snag.");

        int logsBeforeStorm = stormCell.FallenLogs!.Length;
        HashSet<ulong> stickIdsBeforeStorm = stormCell.Sticks!.Select(s => s.StableId).ToHashSet();
        int revBeforeStorm = stormCell.CellFeatureRevision;
        EcoMetTick galeMet = CreateDailyMet(
            dayOfYear: 210,
            airTempC: 12.0,
            dailyMinTempC: 6.0,
            solarOpenWPerM2: 200.0,
            relativeHumidityFrac: 0.55,
            vpdKpa: 0.6,
            siteElevationMeters: site.ElevationMeters,
            openWindSpeedMps: 28.0); // severe gale (~40.6 m/s peak gust)

        EcoWaterEnergyAudit stormAudit = default;
        EcohydrologyField.StepDailySlowEcology(stormCell, WorldSeed, 500L, in site, in galeMet, ref stormAudit);

        int snagCountAfter = stormCell.Trees!.Count(t => t.IsSnag);
        int newSlashSticks = stormCell.Sticks!.Count(s => !stickIdsBeforeStorm.Contains(s.StableId));
        Assert.True(snagCountAfter < snagCountBefore, "Severe windstorm must topple decayed standing snags.");
        Assert.True(stormCell.FallenLogs!.Length > logsBeforeStorm, "Toppled snags must spawn SnagFall fallen logs.");
        Assert.Contains(stormCell.FallenLogs!, lg => lg.Source == EcoFallenLogSource.SnagFall && lg.LengthMeters >= Meter.Create(6.0));
        Assert.True(newSlashSticks > 0, "Toppled snags must produce at least one new impact slash stick.");
        Assert.True(stormCell.CellFeatureRevision > revBeforeStorm);
    }

    [Fact]
    public void FallenSticksDistributionMoistureSnowBurialAndReversiblePickup()
    {
        var ws = new EcoSpinupWorkspace();
        EcoSiteCondition forestSite = EcoReferenceSitePresets.NorthSubalpine;
        EcoSiteCondition alpineSite = EcoReferenceSitePresets.AlpineRidge;

        EcohydrologySubCellState forestCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, (_, _) => forestSite, ws);
        EcohydrologySubCellState alpineCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 4, 0, (_, _) => alpineSite, ws);

        // 1. Forested cell accumulates realistic EcoSticks; treeless alpine ridge produces strictly zero sticks
        Assert.True(forestCell.Sticks!.Length >= 10, $"Expected >= 10 sticks in forested cell, got {forestCell.Sticks!.Length}");
        Assert.True(forestCell.Sticks!.Length <= EcohydrologyField.MaxSticksPerCell);
        Assert.Empty(alpineCell.Sticks!);

        foreach (EcoStick st in forestCell.Sticks!)
        {
            Assert.InRange(st.LengthMeters.Meters().ToDisplayDouble(), 0.39, 1.81);
            Assert.InRange(st.RadiusMeters.Meters().ToDisplayDouble(), 0.014, 0.056);
            Assert.True(st.DryFuelKg + st.DampFuelKg > MassKg.Zero);
        }

        // Snow burial helper contract (> 0.08 m hides sticks; <= 0.08 m exposes them)
        Assert.True(EcohydrologyField.IsStickBuriedBySnow(Meter.Create(0.12)));
        Assert.False(EcohydrologyField.IsStickBuriedBySnow(Meter.Create(0.05)));

        // 2. Nelson (2000) / Fosberg (1970) moisture dynamics: rain wets sticks, sunny windy days dry them
        EcohydrologySubCellState moistCell = forestCell.DeepClone();
        EcohydrologyField.RestoreToBaseline(moistCell);
        EcoWaterEnergyAudit mAudit = default;

        EcoMetTick rainyMet = CreateDailyMet(
            dayOfYear: 195,
            airTempC: 11.0,
            dailyMinTempC: 6.0,
            solarOpenWPerM2: 90.0,
            relativeHumidityFrac: 0.92,
            vpdKpa: 0.10,
            siteElevationMeters: forestSite.ElevationMeters,
            openWindSpeedMps: 2.0,
            rainDepthMeters: 0.018);

        for (int d = 0; d < 3; d++)
            EcohydrologyField.StepDailySlowEcology(moistCell, WorldSeed, 100L + d, in forestSite, in rainyMet, ref mAudit);
        double wetMeanMoisture = moistCell.Sticks!.Average(s => s.WoodMoistureFrac.ToDisplayDouble());
        double wetMeanDryFuel = moistCell.Sticks!.Average(s => s.DryFuelKg.Kg().ToDisplayDouble());

        EcoMetTick sunnyDryMet = CreateDailyMet(
            dayOfYear: 205,
            airTempC: 21.0,
            dailyMinTempC: 10.0,
            solarOpenWPerM2: 420.0,
            relativeHumidityFrac: 0.24,
            vpdKpa: 1.90,
            siteElevationMeters: forestSite.ElevationMeters,
            openWindSpeedMps: 6.5);

        moistCell.SubsurfaceWaterMeters = moistCell.RegolithDepthMeters * (EcohydrologySubCellState.SoilPorosityFrac * Fraction.Of(0.35));
        for (int d = 0; d < 5; d++)
            EcohydrologyField.StepDailySlowEcology(moistCell, WorldSeed, 110L + d, in forestSite, in sunnyDryMet, ref mAudit);
        double dryMeanMoisture = moistCell.Sticks!.Average(s => s.WoodMoistureFrac.ToDisplayDouble());
        double dryMeanDryFuel = moistCell.Sticks!.Average(s => s.DryFuelKg.Kg().ToDisplayDouble());

        Assert.True(wetMeanMoisture > 0.45, $"Rainy weather should wet sticks (> 0.45), got {wetMeanMoisture:F3}");
        Assert.True(dryMeanMoisture < wetMeanMoisture - 0.25,
            $"Sunny windy days should dry sticks substantially (wet={wetMeanMoisture:F3}, dry={dryMeanMoisture:F3}).");
        Assert.True(dryMeanDryFuel > wetMeanDryFuel, "Drying sticks must increase usable DryFuelKg.");

        // 3. ApplyPlayerStickPickup + CellFeatureRevision + bit-exact backward time-jump reversibility
        using var field = new EcohydrologyField(WorldSeed, (_, _) => forestSite);
        WorldTimeSeconds day5 = WorldTimeSeconds.FromDays(5.0);
        WorldTimeSeconds day10 = WorldTimeSeconds.FromDays(10.0);
        WorldTimeSeconds day20 = WorldTimeSeconds.FromDays(20.0);
        WorldTimeSeconds day2 = WorldTimeSeconds.FromDays(2.0);

        field.JumpCellToWorldTime(0, 0, day5);
        EcoCellFeaturesView prePickupView = field.GetCellFeatures(0, 0);
        Assert.True(prePickupView.Sticks.Length > 0);
        ulong pickedStickId = prePickupView.Sticks.Span[0].StableId;
        int preRev = prePickupView.CellFeatureRevision;

        Assert.True(field.ApplyPlayerStickPickup(0, 0, new PlayerStickPickupStamp(day5 + WorldHours.Hours(6.0), pickedStickId)));
        EcoCellFeaturesView postPickupView = field.GetCellFeatures(0, 0);
        Assert.Equal(preRev + 1, postPickupView.CellFeatureRevision);
        Assert.DoesNotContain(postPickupView.Sticks.ToArray(), s => s.StableId == pickedStickId);

        field.JumpCellToWorldTime(0, 0, day10);
        EcohydrologySubCellState snapDay10 = field.GetOrSpinUpCell(0, 0).DeepClone();
        Assert.DoesNotContain(snapDay10.Sticks!, s => s.StableId == pickedStickId);

        field.JumpCellToWorldTime(0, 0, day20);
        field.JumpCellToWorldTime(0, 0, day10);
        Assert.True(snapDay10.BitExactEquals(field.GetOrSpinUpCell(0, 0)),
            "Backward jump Day 20 -> Day 10 with stick pickup must be bit-exact.");

        field.JumpCellToWorldTime(0, 0, day2);
        Assert.Contains(field.GetOrSpinUpCell(0, 0).Sticks!, s => s.StableId == pickedStickId);
    }

    [Fact]
    public void ConvectiveLightningElectrogeometricTargetingGreenwoodSeasoningAndThunderAcoustics()
    {
        EcoSiteCondition subalpineSite = EcoReferenceSitePresets.NorthSubalpine;
        EcoSiteCondition ridgeSite = EcoReferenceSitePresets.AlpineRidge;
        var ws = new EcoSpinupWorkspace();

        // 1. López & Holle (1986) ridge/elevation exposure increases cloud-to-ground flash density
        FlashDensityPerKm2PerYear subalpineFlashesPerKm2Year = EcohydrologyField.ComputeAnnualCloudToGroundFlashesPerKm2PerYear(in subalpineSite);
        FlashDensityPerKm2PerYear ridgeFlashesPerKm2Year = EcohydrologyField.ComputeAnnualCloudToGroundFlashesPerKm2PerYear(in ridgeSite);
        Assert.InRange(subalpineFlashesPerKm2Year.PerKm2PerYear().ToDisplayDouble(), 2.0, 6.5);
        Assert.True(ridgeFlashesPerKm2Year > subalpineFlashesPerKm2Year,
            "Higher exposed ridge must have greater cloud-to-ground lightning flash density.");

        // 2. Eriksson (1987) / IEC 62305 h^2 electrogeometric targeting favors tall emergent trees over short saplings
        EcohydrologySubCellState baseCell = EcohydrologySpinupEngine.SpinUpCell(WorldSeed, 0, 0, (_, _) => subalpineSite, ws);
        var syntheticTrees = new EcoTree[20];
        for (int i = 0; i < 10; i++)
        {
            syntheticTrees[i] = new EcoTree
            {
                StableId = (ulong)(1000 + i),
                XMeters = Meter.Create(-18.0 + i * 4.0),
                ZMeters = Meter.Create(-8.0),
                DbhMeters = Meter.Create(0.42),
                HeightMeters = Meter.Create(22.0),
                CrownRadiusMeters = Meter.Create(2.4),
                LeafAreaM2 = AreaM2.SquareMeters(180.0),
                WoodyBiomassKg = MassKg.Kg(Fraction.Of(650.0)),
                AgeYears = WorldYears.Years(160.0),
                Guild = PlantGuild.SubalpineConifer,
            };
            syntheticTrees[10 + i] = new EcoTree
            {
                StableId = (ulong)(2000 + i),
                XMeters = Meter.Create(-18.0 + i * 4.0),
                ZMeters = Meter.Create(10.0),
                DbhMeters = Meter.Create(0.08),
                HeightMeters = Meter.Create(5.0),
                CrownRadiusMeters = Meter.Create(0.9),
                LeafAreaM2 = AreaM2.SquareMeters(12.0),
                WoodyBiomassKg = MassKg.Kg(Fraction.Of(18.0)),
                AgeYears = WorldYears.Years(18.0),
                Guild = PlantGuild.SubalpineConifer,
            };
        }

        int tallHits = 0;
        int shortHits = 0;
        for (int trial = 0; trial < 200; trial++)
        {
            EcohydrologySubCellState trialCell = baseCell.DeepClone();
            trialCell.Trees = (EcoTree[])syntheticTrees.Clone();
            trialCell.FallenLogs = Array.Empty<EcoFallenLog>();
            trialCell.Stumps = Array.Empty<EcoStump>();
            trialCell.Sticks = Array.Empty<EcoStick>();

            ulong h = EcoDeterministicHash.Hash5(WorldSeed ^ 0xABCDEF01UL, trial, 0, 0, 0);
            EcoLightningStrikeEvent ev = EcohydrologyField.ApplyLightningStrikeToCell(
                trialCell, WorldSeed, WorldTimeSeconds.FromDays(60.0), h,
                peakCurrentOverrideKiloAmps: CurrentKiloAmps.KiloAmps(45.0));
            if (ev.HitTreeStableId >= 1000 && ev.HitTreeStableId < 1010) tallHits++;
            else if (ev.HitTreeStableId >= 2000 && ev.HitTreeStableId < 2010) shortHits++;
        }
        Assert.True(tallHits > shortHits * 10,
            $"Eriksson h^2 attraction must heavily favor 22 m emergent trees over 5 m saplings (tall={tallHits}, short={shortHits}).");

        // 3. Explosive lightning strike (> 32 kA) produces green-wood charred LightningStrike log + split stump + slash sticks;
        //    green-wood log starts much wetter than SnagFall and seasons downward over 90 dry summer days
        EcohydrologySubCellState strikeCell = baseCell.DeepClone();
        strikeCell.Trees = (EcoTree[])syntheticTrees.Clone();
        strikeCell.FallenLogs = Array.Empty<EcoFallenLog>();
        strikeCell.Stumps = Array.Empty<EcoStump>();
        strikeCell.Sticks = Array.Empty<EcoStick>();
        EcohydrologyField.RecomputeAggregates(strikeCell);

        EcoLightningStrikeEvent explosiveEv = EcohydrologyField.ApplyLightningStrikeToCell(
            strikeCell, WorldSeed, WorldTimeSeconds.FromDays(40.0), 0x123456789ABCDEF0UL,
            peakCurrentOverrideKiloAmps: CurrentKiloAmps.KiloAmps(55.0));

        Assert.True(explosiveEv.FelledTree);
        Assert.False(explosiveEv.ScarredSnag);
        Assert.Single(strikeCell.FallenLogs!);
        EcoFallenLog lightningLog = strikeCell.FallenLogs![0];
        Assert.Equal(EcoFallenLogSource.LightningStrike, lightningLog.Source);
        Assert.True(lightningLog.IsLightningScarred);
        Assert.True(lightningLog.WoodMoistureFrac >= Fraction.Of(0.50),
            $"Fresh lightning-felled live tree must have green-wood moisture >= 0.50, got {lightningLog.WoodMoistureFrac}");
        Assert.True(lightningLog.WoodMoistureFrac > EcohydrologyField.SeasonedSnagMoistureFrac + Fraction.Of(0.25));
        Assert.Single(strikeCell.Stumps!);
        Assert.True(strikeCell.Stumps![0].IsLightningSplit);
        Assert.Equal(explosiveEv.HitTreeStableId, lightningLog.SourceTreeStableId);
        Assert.Equal(explosiveEv.HitTreeStableId, strikeCell.Stumps[0].SourceTreeStableId);
        Assert.NotEqual(lightningLog.StableId, strikeCell.Stumps[0].StableId);
        Assert.True(strikeCell.Sticks!.Length >= 6, "Explosive lightning strike must burst shattered slash sticks.");

        // Season the green lightning log over 90 warm dry sunny days
        Fraction initialGreenMoist = lightningLog.WoodMoistureFrac;
        MassKg initialDryFuel = lightningLog.DryFuelKg;
        EcoMetTick drySeasonMet = CreateDailyMet(
            dayOfYear: 200,
            airTempC: 22.0,
            dailyMinTempC: 11.0,
            solarOpenWPerM2: 440.0,
            relativeHumidityFrac: 0.22,
            vpdKpa: 2.0,
            siteElevationMeters: subalpineSite.ElevationMeters,
            openWindSpeedMps: 5.5);
        strikeCell.SubsurfaceWaterMeters = strikeCell.RegolithDepthMeters * (EcohydrologySubCellState.SoilPorosityFrac * Fraction.Of(0.32));
        EcoWaterEnergyAudit seasonAudit = default;
        for (int d = 0; d < 90; d++)
            EcohydrologyField.StepDailySlowEcology(strikeCell, WorldSeed, 200L + d, in subalpineSite, in drySeasonMet, ref seasonAudit);

        EcoFallenLog seasonedLog = strikeCell.FallenLogs!.First(lg => lg.StableId == lightningLog.StableId);
        Assert.True(seasonedLog.WoodMoistureFrac < initialGreenMoist - Fraction.Of(0.20),
            $"90 dry days must season green lightning log (init={initialGreenMoist}, after={seasonedLog.WoodMoistureFrac}).");
        Assert.True(seasonedLog.DryFuelKg > initialDryFuel,
            "Seasoning greenwood must shift damp wood mass into dry burnable fuel.");

        // Fickian quadratic radial diffusion (tau ~ D^2): thicker log seasons strictly slower than thin log
        EcoFallenLog thinLog = lightningLog;
        EcoFallenLog thickLog = lightningLog;
        thinLog.RadiusMeters = Meter.Create(0.10);
        thickLog.RadiusMeters = Meter.Create(0.24);
        for (int d = 0; d < 30; d++)
        {
            EcohydrologyField.UpdateLogMoisture(ref thinLog, in drySeasonMet, Fraction.Of(0.5), Fraction.Of(0.5), Fraction.Of(0.32), Meter.Zero);
            EcohydrologyField.UpdateLogMoisture(ref thickLog, in drySeasonMet, Fraction.Of(0.5), Fraction.Of(0.5), Fraction.Of(0.32), Meter.Zero);
        }
        Assert.True(thickLog.WoodMoistureFrac > thinLog.WoodMoistureFrac + Fraction.Of(0.08),
            $"Quadratic D^2 diffusion must season thick logs slower than thin logs (thin={thinLog.WoodMoistureFrac}, thick={thickLog.WoodMoistureFrac}).");

        // Moderate strike (< 32 kA) creates a lightning-scarred standing snag with spin-up parity geometry
        EcohydrologySubCellState scarCell = baseCell.DeepClone();
        scarCell.Trees = (EcoTree[])syntheticTrees.Clone();
        scarCell.FallenLogs = Array.Empty<EcoFallenLog>();
        scarCell.Sticks = Array.Empty<EcoStick>();
        EcoLightningStrikeEvent scarEv = EcohydrologyField.ApplyLightningStrikeToCell(
            scarCell, WorldSeed, WorldTimeSeconds.FromDays(40.0), 0x9876543210FEDCBAUL,
            peakCurrentOverrideKiloAmps: CurrentKiloAmps.KiloAmps(18.0));
        Assert.False(scarEv.FelledTree);
        Assert.True(scarEv.ScarredSnag);
        EcoTree origTree = syntheticTrees.First(t => t.StableId == scarEv.HitTreeStableId);
        EcoTree scarredSnag = scarCell.Trees!.First(t => t.StableId == scarEv.HitTreeStableId);
        Assert.True(scarredSnag.IsSnag && scarredSnag.IsLightningScarred);
        Assert.True(scarredSnag.HeightMeters < origTree.HeightMeters && scarredSnag.CrownRadiusMeters < origTree.CrownRadiusMeters);

        // 4. Live thunderstorm polling is cadence-invariant & emits zero strikes in ClearHigh
        using var fieldA = new EcohydrologyField(WorldSeed, (_, _) => subalpineSite);
        using var fieldB = new EcohydrologyField(WorldSeed, (_, _) => subalpineSite);
        for (int dz = -4; dz <= 4; dz++)
        {
            for (int dx = -4; dx <= 4; dx++)
            {
                fieldA.GetOrSpinUpCell(dx, dz);
                fieldB.GetOrSpinUpCell(dx, dz);
            }
        }

        var clearEvents = new List<EcoLightningStrikeEvent>();
        WorldTimeSeconds t0 = WorldTimeSeconds.FromDays(75.0) + WorldHours.Hours(15.0);
        WorldTimeSeconds tEnd = t0 + WorldSeconds.Seconds(7200.0); // 2-hour storm window across 9x9 cells (0.236 km^2)
        fieldA.PollLiveThunderstormStrikes(0, 0, 4, t0, tEnd, RockiesWeatherRegime.ClearHigh, TempC.C(18.0), PrecipRateMmPerHour.Zero, clearEvents);
        Assert.Empty(clearEvents);

        var eventsBulk = new List<EcoLightningStrikeEvent>();
        fieldA.PollLiveThunderstormStrikes(0, 0, 4, t0, tEnd, RockiesWeatherRegime.SummerMonsoonStorm, TempC.C(16.0), PrecipRateMmPerHour.MmPerHour(12.0), eventsBulk);

        var eventsSliced = new List<EcoLightningStrikeEvent>();
        WorldSeconds step60 = WorldSeconds.Seconds(60.0);
        for (int m = 0; m < 120; m++)
        {
            WorldTimeSeconds sliceStart = t0 + step60 * Fraction.Of(m);
            fieldB.PollLiveThunderstormStrikes(0, 0, 4, sliceStart, sliceStart + step60, RockiesWeatherRegime.SummerMonsoonStorm, TempC.C(16.0), PrecipRateMmPerHour.MmPerHour(12.0), eventsSliced);
        }

        Assert.True(eventsBulk.Count > 0, "2-hour SummerMonsoonStorm across 9x9 cells must emit deterministic cloud-to-ground lightning strikes.");
        Assert.Equal(eventsBulk.Count, eventsSliced.Count);
        for (int i = 0; i < eventsBulk.Count; i++)
            Assert.Equal(eventsBulk[i], eventsSliced[i]);

        // 4b. Live lightning strike stamp survives compaction/re-materialization & is backward-jump reversible
        EcoLightningStrikeEvent treeStrike = eventsBulk.First(e => e.HitTreeStableId != 0);
        int hitSx = treeStrike.SubX;
        int hitSz = treeStrike.SubZ;
        fieldA.JumpCellToWorldTime(hitSx, hitSz, tEnd);
        EcohydrologySubCellState postStrikeSnap = fieldA.GetOrSpinUpCell(hitSx, hitSz).DeepClone();
        Assert.True(fieldA.CompactCell(hitSx, hitSz));
        EcohydrologySubCellState rematAfterStrike = fieldA.EnsureMaterialized(hitSx, hitSz);
        Assert.True(rematAfterStrike.BitExactEquals(postStrikeSnap),
            "Live lightning strike must survive distant-cell compaction and re-materialization bit-identically.");

        // Jump backward BEFORE the strike -> lightning tree damage is undone cleanly
        WorldTimeSeconds beforeStrike = treeStrike.WorldTime - WorldHours.Hours(1.0);
        fieldA.JumpCellToWorldTime(hitSx, hitSz, beforeStrike);
        EcohydrologySubCellState preStrikeCell = fieldA.GetOrSpinUpCell(hitSx, hitSz);
        int postLightningMarks = postStrikeSnap.FallenLogs!.Count(lg => lg.Source == EcoFallenLogSource.LightningStrike)
            + postStrikeSnap.Trees!.Count(t => t.IsLightningScarred);
        int preLightningMarks = preStrikeCell.FallenLogs!.Count(lg => lg.Source == EcoFallenLogSource.LightningStrike)
            + preStrikeCell.Trees!.Count(t => t.IsLightningScarred);
        Assert.True(postLightningMarks > preLightningMarks,
            "Jumping backward before a persisted live lightning strike must undo the lightning tree damage.");
        fieldA.JumpCellToWorldTime(hitSx, hitSz, tEnd);
        Assert.True(fieldA.GetOrSpinUpCell(hitSx, hitSz).BitExactEquals(postStrikeSnap),
            "Jumping forward past a persisted live lightning strike must reproduce post-strike state bit-identically.");

        // 4c. Open-ground strikes on treeless alpine ridge must NOT bump GlobalCellFeatureRevision
        using var alpineField = new EcohydrologyField(WorldSeed, (_, _) => ridgeSite);
        for (int dz = -4; dz <= 4; dz++)
        {
            for (int dx = -4; dx <= 4; dx++)
                alpineField.GetOrSpinUpCell(dx, dz);
        }
        int alpineRevBefore = alpineField.GlobalCellFeatureRevision;
        var alpineBolts = new List<EcoLightningStrikeEvent>();
        alpineField.PollLiveThunderstormStrikes(0, 0, 4, t0, tEnd, RockiesWeatherRegime.SummerMonsoonStorm, TempC.C(12.0), PrecipRateMmPerHour.MmPerHour(12.0), alpineBolts);
        Assert.True(alpineBolts.Count > 0 && alpineBolts.All(e => e.HitTreeStableId == 0));
        Assert.Equal(alpineRevBefore, alpineField.GlobalCellFeatureRevision);

        // 5. Exact ideal-gas speed of sound & acoustic thunder propagation
        SpeedMps cs0 = RockiesWeatherModel.ComputeSpeedOfSoundMps(TempC.C(0.0));
        SpeedMps cs20 = RockiesWeatherModel.ComputeSpeedOfSoundMps(TempC.C(20.0));
        Assert.InRange(cs0.Mps().ToDisplayDouble(), 331.0, 331.6);
        Assert.InRange(cs20.Mps().ToDisplayDouble(), 342.9, 343.6);
        WorldSeconds delay1km = RockiesWeatherModel.ComputeThunderDelaySeconds(Meter.Create(1000.0), TempC.C(20.0));
        Assert.InRange(delay1km.Seconds().ToDisplayDouble(), 2.90, 2.93);
        Assert.True(EcoLightningStrikeEvent.ComputeThunderAttenuationFrac(Meter.Create(100.0))
            > EcoLightningStrikeEvent.ComputeThunderAttenuationFrac(Meter.Create(1500.0)));
    }

    [Fact]
    public void LivePlayVsFastForwardCatchUp_LightningAndEcology_AreBitIdentical()
    {
        // Observer independence: live 10-second storm polling + daily ticks across July must produce
        // the exact same strikes and bit-identical cell state as fast-forward catch-up on return.
        EcoSiteCondition site = EcoReferenceSitePresets.NorthSubalpine;
        using var worldA = new EcohydrologyField(WorldSeed, (_, _) => site);
        using var worldB = new EcohydrologyField(WorldSeed, (_, _) => site);

        const int StartDay = 60; // June 30 (peak Front Range summer monsoon window)
        const int EndDay = 90;   // July 30 (30 stormy summer days)
        WorldTimeSeconds startTime = WorldTimeSeconds.FromDays(StartDay);
        WorldTimeSeconds endTime = WorldTimeSeconds.FromDays(EndDay);
        WorldSeconds oneDay = WorldSeconds.Seconds(86400.0);
        WorldSeconds tenSec = WorldSeconds.Seconds(10.0);

        (int centerSx, int centerSz, _, _) = FindDeterministicStormCellDay(in site, StartDay, EndDay);

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                worldA.JumpCellToWorldTime(centerSx + dx, centerSz + dz, startTime);
                worldB.GetOrSpinUpCell(centerSx + dx, centerSz + dz);
            }
        }

        // World A: live play — 10-second afternoon storm polling + midnight daily hydrology & slow ecology
        var liveEvents = new List<EcoLightningStrikeEvent>();
        for (int day = StartDay; day < EndDay; day++)
        {
            WorldTimeSeconds dayStart = WorldTimeSeconds.FromDays(day);
            WorldTimeSeconds dayEnd = dayStart + oneDay;

            // Step 10-second live slots across the full afternoon convective storm window (blocks 26..33,
            // 13:00-17:00) so every cell in the 3x3 neighborhood has its cell-hashed storm window polled.
            WorldTimeSeconds stormStart = dayStart + EcohydrologyField.LightningBlockDuration * Fraction.Of(26);
            WorldTimeSeconds stormEnd = dayStart + EcohydrologyField.LightningBlockDuration * Fraction.Of(34);
            for (WorldTimeSeconds t = stormStart; t < stormEnd; t = t + tenSec)
                worldA.PollLiveThunderstormStrikes(centerSx, centerSz, 1, t, t + tenSec, liveEvents);

            EcoWaterEnergyAudit dayAudit = default;
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    EcohydrologySubCellState cellA = worldA.GetOrSpinUpCell(centerSx + dx, centerSz + dz);
                    EcoSiteCondition cellSite = cellA.CoreSiteCondition;
                    EcoMetTick dayMet = EcohydrologyField.SampleCanonicalDailyMet(
                        EcoClimatePhysics.SampleDeterministicTick, WorldSeed, dayStart, in cellSite);
                    EcohydrologyField.StepFastHydrology(cellA, in cellSite, in dayMet, ref dayAudit);
                    EcohydrologyField.StepDailySlowEcology(cellA, WorldSeed, day, in cellSite, in dayMet, ref dayAudit);
                    cellA.LastUpdatedWorldTimeSeconds = dayEnd;
                }
            }
        }

        // World B: observer away the entire month -> fast-forward catch-up on return at Day 90
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
                worldB.JumpCellToWorldTime(centerSx + dx, centerSz + dz, endTime);
        }

        Assert.True(liveEvents.Count > 0 && liveEvents.Any(e => e.HitTreeStableId != 0),
            $"Expected real convective lightning tree strikes during 30-day July storm window across 3x3 forest, got {liveEvents.Count}.");

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                EcohydrologySubCellState cellA = worldA.GetOrSpinUpCell(centerSx + dx, centerSz + dz);
                EcohydrologySubCellState cellB = worldB.GetOrSpinUpCell(centerSx + dx, centerSz + dz);
                AssertCellsBitExact(cellA, cellB, $"Cell ({dx},{dz}) diverged between live 10s play and fast-forward catch-up!");
            }
        }

        // Verify canonical 4-quarter daily EcoMetTick parity between CreateRockiesWeatherSampler and WatershedWeatherForcing
        var weather = new RockiesWeatherModel(unchecked((int)WorldSeed));
        Meter wx = Meter.Create(256.0);
        Meter wz = Meter.Create(-192.0);
        EcoMetTickSampler rockiesSampler = EcohydrologyField.CreateRockiesWeatherSampler(weather, wx, wz);
        WorldTimeSeconds probeDayStart = WorldTimeSeconds.FromDays(75);
        EcoMetTick fromSampler = EcohydrologyField.SampleCanonicalDailyMet(rockiesSampler, WorldSeed, probeDayStart, in site);

        WorldSeconds qDt = WorldSeconds.Seconds(21600.0);
        WatershedWeatherForcing f0 = WatershedWeatherForcing.FromRockiesSample(weather.SampleAt(wx, wz, site.ElevationMeters, probeDayStart + qDt * Fraction.Of(0.5)));
        WatershedWeatherForcing f1 = WatershedWeatherForcing.FromRockiesSample(weather.SampleAt(wx, wz, site.ElevationMeters, probeDayStart + qDt * Fraction.Of(1.5)));
        WatershedWeatherForcing f2 = WatershedWeatherForcing.FromRockiesSample(weather.SampleAt(wx, wz, site.ElevationMeters, probeDayStart + qDt * Fraction.Of(2.5)));
        WatershedWeatherForcing f3 = WatershedWeatherForcing.FromRockiesSample(weather.SampleAt(wx, wz, site.ElevationMeters, probeDayStart + qDt * Fraction.Of(3.5)));
        Fraction q = Fraction.Of(0.25);
        var avgForcing = new WatershedWeatherForcing(
            TempC.C(q * (f0.AirTempC.Celsius() + f1.AirTempC.Celsius() + f2.AirTempC.Celsius() + f3.AirTempC.Celsius())),
            q * (f0.RelativeHumidityFrac + f1.RelativeHumidityFrac + f2.RelativeHumidityFrac + f3.RelativeHumidityFrac),
            IrradianceWPerM2.WPerM2(q * (f0.SolarIrradianceWPerM2.WPerM2() + f1.SolarIrradianceWPerM2.WPerM2() + f2.SolarIrradianceWPerM2.WPerM2() + f3.SolarIrradianceWPerM2.WPerM2())),
            SpeedMps.Mps(q * (f0.RainRateMps.Mps() + f1.RainRateMps.Mps() + f2.RainRateMps.Mps() + f3.RainRateMps.Mps())),
            SpeedMps.Mps(q * (f0.SnowSweRateMps.Mps() + f1.SnowSweRateMps.Mps() + f2.SnowSweRateMps.Mps() + f3.SnowSweRateMps.Mps())),
            SpeedMps.Mps(q * (f0.WindSpeedMps.Mps() + f1.WindSpeedMps.Mps() + f2.WindSpeedMps.Mps() + f3.WindSpeedMps.Mps())),
            q * (f0.CloudCoverFrac + f1.CloudCoverFrac + f2.CloudCoverFrac + f3.CloudCoverFrac));
        EcoMetTick fromWatershed = EcohydrologyField.BuildDailyEcoMetTickFromForcing(in site, in avgForcing, fromSampler.DayOfYear);

        Assert.Equal(fromWatershed.AirTempC.Celsius(), fromSampler.AirTempC.Celsius());
        Assert.Equal(fromWatershed.DailyMinTempC.Celsius(), fromSampler.DailyMinTempC.Celsius());
        Assert.Equal(fromWatershed.SolarOpenWPerM2.WPerM2(), fromSampler.SolarOpenWPerM2.WPerM2());
        Assert.Equal(fromWatershed.RelativeHumidityFrac, fromSampler.RelativeHumidityFrac);
        Assert.Equal(fromWatershed.OpenWindSpeedMps.Mps(), fromSampler.OpenWindSpeedMps.Mps());
        Assert.Equal(fromWatershed.RainDepthMeters.Meters(), fromSampler.RainDepthMeters.Meters());
        Assert.Equal(fromWatershed.SnowSweDepthMeters.Meters(), fromSampler.SnowSweDepthMeters.Meters());

        // Verify compaction EnsureMaterialized with registered 2 m soil-saturation & climate-summary providers
        // reproduces a stay-present cell stepped across the same time span bit-identically.
        WorldTimeSeconds compactStart = WorldTimeSeconds.FromDays(60);
        WorldTimeSeconds compactEnd = WorldTimeSeconds.FromDays(75);
        using var stayField = new EcohydrologyField(WorldSeed, (_, _) => site, waterYearStartWorldTime: compactStart, metSampler: rockiesSampler);
        using var compactField = new EcohydrologyField(WorldSeed, (_, _) => site, waterYearStartWorldTime: compactStart, metSampler: rockiesSampler);
        Func<Meter, Meter, Fraction> satProvider = (_, _) => Fraction.Of(0.52);
        Func<Meter, Meter, UnifiedCell2mClimateSummary> climateProvider = (_, _) => new UnifiedCell2mClimateSummary(
            meanGrowingSeasonSoilSatFrac: Fraction.Of(0.58),
            minSummerSoilSatFrac: Fraction.Of(0.32),
            snowFreeDaysFrac: Fraction.Of(0.45),
            standingWaterFrac: Fraction.Zero);
        stayField.SetLocal2mSoilSaturationProvider(satProvider);
        stayField.SetClimateSummary2mProvider(climateProvider);
        compactField.SetLocal2mSoilSaturationProvider(satProvider);
        compactField.SetClimateSummary2mProvider(climateProvider);

        stayField.JumpCellToWorldTime(0, 0, compactEnd);
        compactField.JumpCellToWorldTime(0, 0, compactEnd);

        Assert.True(compactField.CompactCell(0, 0));
        EcohydrologySubCellState rematAuth = compactField.EnsureMaterialized(0, 0);
        Assert.True(stayField.GetOrSpinUpCell(0, 0).BitExactEquals(rematAuth),
            "Compacted cell re-materialized with 2 m hydrology/climate providers must match stay-present cell bit-identically.");
    }

    [Fact]
    public void TriggerLightningStrikeNear_TargetsRequestedTreeBumpsRevisionAndReplaysAcrossTimeJump()
    {
        using var terrain = new TerrainField(42);
        EcohydrologyField eco = terrain.Ecohydrology;

        EcohydrologySubCellState? sourceCell = null;
        EcoTree? targetTree = null;
        for (int sz = -2; sz <= 2 && targetTree is null; sz++)
        {
            for (int sx = -2; sx <= 2 && targetTree is null; sx++)
            {
                EcohydrologySubCellState cand = eco.EnsureMaterialized(sx, sz);
                EcoTree[]? trees = cand.Trees;
                if (trees is null || trees.Length < 2)
                    continue;
                for (int i = 0; i < trees.Length; i++)
                {
                    if (!trees[i].IsDead && trees[i].HeightMeters >= Meter.Create(5.0))
                    {
                        sourceCell = cand;
                        targetTree = trees[i];
                        break;
                    }
                }
            }
        }

        Assert.NotNull(sourceCell);
        Assert.NotNull(targetTree);
        EcoTree tree = targetTree!.Value;

        WorldTimeSeconds strikeTime = WorldTimeSeconds.FromDays(45.0);
        eco.JumpCellToWorldTime(sourceCell!.SubX, sourceCell.SubZ, strikeTime);
        int revBefore = eco.GlobalCellFeatureRevision;

        EcoLightningStrikeEvent ev = terrain.TriggerLightningStrikeNear(
            tree.XMeters, tree.ZMeters,
            strikeTime,
            Meter.Create(22.0),
            Meter.Create(5.0),
            CurrentKiloAmps.KiloAmps(55.0));

        Assert.Equal(tree.StableId, ev.HitTreeStableId);
        Assert.True(ev.FelledTree);
        Assert.True(eco.GlobalCellFeatureRevision > revBefore,
            $"Expected GlobalCellFeatureRevision to bump ({revBefore} -> {eco.GlobalCellFeatureRevision}).");

        EcoLightningStrikeStamp[] stamps = eco.GetLightningStrikeStampsForCell(ev.SubX, ev.SubZ);
        Assert.Contains(stamps, s => s.TargetTreeStableId == tree.StableId && s.WorldTime == strikeTime);

        EcohydrologySubCellState postStrikeSnap = eco.GetOrSpinUpCell(ev.SubX, ev.SubZ).DeepClone();

        // Jump backward before the targeted strike -> tree damage is undone cleanly.
        eco.JumpCellToWorldTime(ev.SubX, ev.SubZ, strikeTime - WorldHours.Hours(2.0));
        EcohydrologySubCellState preStrikeCell = eco.GetOrSpinUpCell(ev.SubX, ev.SubZ);
        Assert.Contains(preStrikeCell.Trees!, t => t.StableId == tree.StableId && !t.IsDead && !t.IsLightningScarred);

        // Jump forward to the strike timestamp -> TargetTreeStableId stamp replays bit-identically.
        eco.JumpCellToWorldTime(ev.SubX, ev.SubZ, strikeTime);
        Assert.True(eco.GetOrSpinUpCell(ev.SubX, ev.SubZ).BitExactEquals(postStrikeSnap),
            "Jumping forward to a targeted TriggerLightningStrikeNear stamp must replay bit-identically.");
    }

    [Fact]
    public void WindthrowLogs_DoNotDoubleAgeOnCreationStepInSpinUpOrLiveDailyStep()
    {
        // 1. Spin-up: freshly felled windthrow logs from the final cohort step must keep DecayFrac == 0.01 (not pre-aged).
        EcoSiteCondition windySubalpine = EcoSiteCondition.FromSlopeDegrees(
            elevationMeters: Meter.Create(3050.0),
            slopeDegrees: Fraction.Of(8.0),
            aspectNorthCos: Fraction.One,
            horizonSkyOpenFrac: Fraction.Of(0.95),
            regolithDepthMeters: Meter.Create(0.55),
            equilSoilSaturationFrac: Fraction.Of(0.55),
            meanWindSpeedMps: SpeedMps.Mps(Fraction.Of(5.0)),
            gustWindSpeedMps: SpeedMps.Mps(Fraction.Of(36.0)));
        var ws = new EcoSpinupWorkspace();
        int freshSpinupWindthrowCount = 0;
        int agedSpinupWindthrowCount = 0;

        for (int sx = 0; sx < 24; sx++)
        {
            EcohydrologySubCellState spun = EcohydrologySpinupEngine.SpinUpCell(
                WorldSeed, sx, 0, (_, _) => windySubalpine, ws);
            if (spun.FallenLogs is null) continue;
            foreach (EcoFallenLog lg in spun.FallenLogs)
            {
                if (lg.Source != EcoFallenLogSource.Windthrow) continue;
                if (lg.DecayFrac == Fraction.Of(0.01))
                    freshSpinupWindthrowCount++;
                else if (lg.DecayFrac > Fraction.Of(0.01))
                    agedSpinupWindthrowCount++;
            }
        }

        Assert.True(freshSpinupWindthrowCount >= 1,
            $"Expected at least 1 final-step windthrow log in spin-up with exact initial DecayFrac == 0.01, found {freshSpinupWindthrowCount} (aged={agedSpinupWindthrowCount}).");

        // 2. Live daily step: windthrow logs created on a gale day retain DecayFrac == 0.01 on creation day, then age on the next day.
        EcoSiteCondition calmForest = EcoReferenceSitePresets.NorthSubalpine;
        EcohydrologySubCellState cell = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 0, 0, (_, _) => calmForest, ws);

        var existingIds = new HashSet<ulong>();
        if (cell.FallenLogs is not null)
        {
            foreach (EcoFallenLog lg in cell.FallenLogs)
                existingIds.Add(lg.StableId);
        }

        EcoMetTick galeMet = CreateDailyMet(
            dayOfYear: 15,
            airTempC: -4.0,
            dailyMinTempC: -10.0,
            solarOpenWPerM2: 150.0,
            relativeHumidityFrac: 0.55,
            vpdKpa: 0.20,
            siteElevationMeters: calmForest.ElevationMeters,
            openWindSpeedMps: 38.0,
            windYawRadians: AngleRad.Zero);

        var audit = default(EcoWaterEnergyAudit);
        EcoFallenLog? newlyFelled = null;
        long dayIdx = 0;
        for (; dayIdx < 10 && newlyFelled is null; dayIdx++)
        {
            EcohydrologyField.StepDailySlowEcology(
                cell, WorldSeed, dayIdx, in calmForest, in galeMet, ref audit, skipDailyLightningRoll: true);
            if (cell.FallenLogs is null) continue;
            foreach (EcoFallenLog lg in cell.FallenLogs)
            {
                if (lg.Source == EcoFallenLogSource.Windthrow && !existingIds.Contains(lg.StableId))
                {
                    newlyFelled = lg;
                    break;
                }
            }
        }

        Assert.NotNull(newlyFelled);
        Assert.Equal(0.01, newlyFelled!.Value.DecayFrac.ToDisplayDouble(), 9);

        EcoMetTick calmMet = CreateDailyMet(
            dayOfYear: 16,
            airTempC: -4.0,
            dailyMinTempC: -10.0,
            solarOpenWPerM2: 150.0,
            relativeHumidityFrac: 0.55,
            vpdKpa: 0.20,
            siteElevationMeters: calmForest.ElevationMeters,
            openWindSpeedMps: 2.0,
            windYawRadians: AngleRad.Zero);
        EcohydrologyField.StepDailySlowEcology(
            cell, WorldSeed, dayIdx, in calmForest, in calmMet, ref audit, skipDailyLightningRoll: true);

        EcoFallenLog aged = cell.FallenLogs!.First(lg => lg.StableId == newlyFelled.Value.StableId);
        Assert.True(aged.DecayFrac > Fraction.Of(0.01),
            $"Expected fresh windthrow log to begin Harmon decay on the subsequent day (> 0.01), got {aged.DecayFrac}");
    }

    [Fact]
    public void ReplayToWorldTime_InterleavesSameDayLightningAndPlayerFellingChronologically()
    {
        EcoSiteCondition site = EcoReferenceSitePresets.NorthSubalpine;
        WorldSeconds oneDay = WorldSeconds.Seconds(86400.0);
        WorldSeconds tenSec = WorldSeconds.Seconds(10.0);

        // 1. Whole-day path: scheduled convective lightning strike earlier in a summer day
        //    followed by player tree felling later in the same day.
        (int stormSx, int stormSz, int stormDay, List<EcoLightningStrikeStamp> probeSchedule) =
            FindDeterministicStormCellDay(in site, startDay: 60, endDay: 90);

        WorldTimeSeconds dayStart = WorldTimeSeconds.FromDays(stormDay);
        WorldTimeSeconds dayEnd = dayStart + oneDay;
        WorldTimeSeconds lastStrikeTime = probeSchedule.Max(s => s.WorldTime);
        WorldTimeSeconds stormPollEnd = lastStrikeTime + tenSec;
        WorldTimeSeconds sameDayFellTime = stormPollEnd + WorldHours.Hours(1.0);
        Assert.True(sameDayFellTime < dayEnd, "Expected player felling timestamp to remain on the same canonical day.");

        using var liveField = new EcohydrologyField(WorldSeed, (_, _) => site);
        liveField.JumpCellToWorldTime(stormSx, stormSz, dayStart);
        var liveEvents = new List<EcoLightningStrikeEvent>();
        liveField.PollLiveThunderstormStrikes(stormSx, stormSz, 0, dayStart, stormPollEnd, liveEvents);
        Assert.True(liveEvents.Any(e => e.HitTreeStableId != 0UL),
            "Expected live thunderstorm poll to strike a real tree before player felling.");

        EcohydrologySubCellState liveStormCell = liveField.GetOrSpinUpCell(stormSx, stormSz);
        EcoSiteCondition stormCoreSite = liveStormCell.CoreSiteCondition;
        EcoTree liveFellTarget = liveStormCell.Trees!
            .Where(t => !t.IsDead && t.DbhMeters >= Meter.Create(0.20))
            .OrderByDescending(t => t.HeightMeters.Meters().ToDisplayDouble())
            .First();
        var sameDayFellStamp = new PlayerFellingStamp(sameDayFellTime, liveFellTarget.StableId, AngleRad.Radians(0.85));
        Assert.True(liveField.ApplyPlayerFelling(stormSx, stormSz, sameDayFellStamp));

        EcoMetTick stormDayMet = EcohydrologyField.SampleCanonicalDailyMet(
            EcoClimatePhysics.SampleDeterministicTick, WorldSeed, dayStart, in stormCoreSite);
        EcoWaterEnergyAudit liveAudit = default;
        EcohydrologyField.StepFastHydrology(liveStormCell, in stormCoreSite, in stormDayMet, ref liveAudit);
        EcohydrologyField.StepDailySlowEcology(liveStormCell, WorldSeed, stormDay, in stormCoreSite, in stormDayMet, ref liveAudit);
        liveStormCell.LastUpdatedWorldTimeSeconds = dayEnd;

        var ws = new EcoSpinupWorkspace();
        WorldTimeSeconds wyStart = liveField.WaterYearStartWorldTime;
        EcohydrologySubCellState replayStormCell = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, stormSx, stormSz, (_, _) => site, ws, waterYearStartWorldTime: wyStart);
        EcoSiteCondition replayCoreSite = replayStormCell.CoreSiteCondition;
        EcohydrologyField.ReplayToWorldTime(
            replayStormCell, WorldSeed, in replayCoreSite, wyStart, dayEnd, new[] { sameDayFellStamp });

        AssertCellsBitExact(liveStormCell, replayStormCell,
            "Whole-day ReplayToWorldTime must interleave earlier scheduled lightning and later same-day player felling bit-identically.");

        // 2. Sub-day remainder path: explicit EcoLightningStrikeStamp (electrogeometric h^2 targeting)
        //    at 10:00 followed by PlayerFellingStamp at 16:00 on a storm-free spring day.
        const int CalmDay = 10;
        WorldTimeSeconds calmDayStart = WorldTimeSeconds.FromDays(CalmDay);
        WorldTimeSeconds tStrike = calmDayStart + WorldHours.Hours(10.0);
        WorldTimeSeconds tFell = calmDayStart + WorldHours.Hours(16.0);
        WorldTimeSeconds tTarget = calmDayStart + WorldHours.Hours(18.0);
        const ulong StrikeHash = 0xCAFEBABE12345678UL;
        CurrentKiloAmps peakKa = CurrentKiloAmps.KiloAmps(55.0);

        EcoMetTick calmDayMet = EcohydrologyField.SampleCanonicalDailyMet(
            EcoClimatePhysics.SampleDeterministicTick, WorldSeed, calmDayStart, in site);
        probeSchedule.Clear();
        Assert.Equal(0, EcohydrologyField.EvaluateDeterministicCellDayStrikes(
            WorldSeed, 0, 0, CalmDay, in site, in calmDayMet, probeSchedule));

        using var subDayLiveField = new EcohydrologyField(WorldSeed, (_, _) => site);
        subDayLiveField.JumpCellToWorldTime(0, 0, calmDayStart);
        EcohydrologySubCellState subDayLiveCell = subDayLiveField.GetOrSpinUpCell(0, 0);
        EcoSiteCondition subDayCoreSite = subDayLiveCell.CoreSiteCondition;

        EcoLightningStrikeEvent strikeEv = EcohydrologyField.ApplyLightningStrikeToCell(
            subDayLiveCell, WorldSeed, tStrike, StrikeHash, peakCurrentOverrideKiloAmps: peakKa);
        Assert.NotEqual(0UL, strikeEv.HitTreeStableId);

        EcoTree subDayFellTarget = subDayLiveCell.Trees!
            .Where(t => !t.IsDead && t.DbhMeters >= Meter.Create(0.20))
            .OrderByDescending(t => t.HeightMeters.Meters().ToDisplayDouble())
            .First();
        var subDayFellStamp = new PlayerFellingStamp(tFell, subDayFellTarget.StableId, AngleRad.Radians(0.60));
        Assert.True(EcohydrologyField.ApplyPlayerFelling(subDayLiveCell, subDayFellStamp, WorldSeed));

        EcoMetTick remMet = EcoClimatePhysics.SampleDeterministicTick(
            WorldSeed, calmDayStart, tTarget - calmDayStart, in subDayCoreSite);
        EcoWaterEnergyAudit subDayAudit = default;
        EcohydrologyField.StepFastHydrology(subDayLiveCell, in subDayCoreSite, in remMet, ref subDayAudit);
        subDayLiveCell.LastUpdatedWorldTimeSeconds = tTarget;

        EcohydrologySubCellState subDayReplayCell = EcohydrologySpinupEngine.SpinUpCell(
            WorldSeed, 0, 0, (_, _) => site, ws, waterYearStartWorldTime: wyStart);
        EcoSiteCondition subDayReplayCoreSite = subDayReplayCell.CoreSiteCondition;
        var strikeStamp = new EcoLightningStrikeStamp(tStrike, StrikeHash, peakKa);
        EcohydrologyField.ReplayToWorldTime(
            subDayReplayCell, WorldSeed, in subDayReplayCoreSite, wyStart, tTarget,
            new[] { subDayFellStamp },
            lightningStrikeStamps: new[] { strikeStamp });

        AssertCellsBitExact(subDayLiveCell, subDayReplayCell,
            "Sub-day ReplayToWorldTime must interleave earlier lightning stamp and later same-day player felling bit-identically.");
    }
}
