using System.Text.Json;

namespace MikeSurvival.Model.Tests;

/// <summary>Real <see cref="JsonSerializer"/> round-trip and backward-compatibility
/// tests for every persisted <c>ToDictionary</c>/<c>FromDictionary</c> save contract.</summary>
public class SaveCodecRoundTripTests
{
    private static void AssertNoEmptyJsonObjects(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            bool any = false;
            foreach (JsonProperty prop in el.EnumerateObject())
            {
                any = true;
                AssertNoEmptyJsonObjects(prop.Value);
            }
            Assert.True(any, "Serialized JSON must not contain empty '{}' objects.");
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in el.EnumerateArray())
                AssertNoEmptyJsonObjects(item);
        }
    }

    private static Dictionary<string, object> JsonRoundTrip(
        Dictionary<string, object> source,
        params string[] numericKeys)
    {
        string json = JsonSerializer.Serialize(source);
        using (JsonDocument doc = JsonDocument.Parse(json))
        {
            AssertNoEmptyJsonObjects(doc.RootElement);
            foreach (string key in numericKeys)
            {
                Assert.True(doc.RootElement.TryGetProperty(key, out JsonElement val),
                    $"Missing expected JSON key '{key}'.");
                Assert.Equal(JsonValueKind.Number, val.ValueKind);
            }
        }
        Dictionary<string, object>? decoded = JsonSerializer.Deserialize<Dictionary<string, object>>(json);
        Assert.NotNull(decoded);
        return decoded!;
    }

    [Fact]
    public void RealJsonSerializerRoundTripRestoresAllSaveDictionariesWithRealJsonNumbers()
    {
        // 1. Body.ToDictionary / Body.FromDictionary
        var body = new Body();
        body.State.BodyMassKg = MassKg.Kg(78.5);
        body.State.GlycogenStorePct = GlycogenPct.Pct(81.25);
        body.State.MuscleDamagePct = MuscleDamagePct.Pct(6.5);
        body.State.WalkedSinceSleepHours = WorldHours.Hours(3.25);
        body.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(1.45);
        body.State.Clothing.WetnessFrac = Fraction.Of(0.25);
        body.State.Thermal.CoreTempC = TempC.C(37.4);
        body.State.Thermal.SkinTempC = TempC.C(32.1);
        body.State.Hydration.TotalBodyWaterL = VolumeL.L(46.8);
        body.State.Cardio.HeartRateBpm = RateBpm.Bpm(92.5);
        body.State.Cardio.PostExerciseHrTailBpm = RateBpm.Bpm(14.5);
        body.State.Cardio.BreathingRateBreathsPerMin = BreathingRatePerMin.BreathsPerMin(22.5);
        body.State.Cardio.TunnelVisionFrac = Fraction.Of(0.18);
        body.State.LastElevationAslMeters = Meter.Create(3022.0);
        body.State.LastStationPressureKpa = PressureKpa.Kpa(70.5);
        body.State.SetReservePct(GroupKind.Legs, ReserveTankPct.Pct(64.5));

        Dictionary<string, object> bodyDict = body.ToDictionary();
        Assert.False(bodyDict.ContainsKey("ThermalShellAlphaFrac"));
        Dictionary<string, object> bodyDecoded = JsonRoundTrip(
            bodyDict,
            "BodyMassKg",
            "GlycogenStorePct",
            "MuscleDamagePct",
            "WalkedSinceSleepHours",
            "CoreTempC",
            "TotalBodyWaterL",
            "HeartRateBpm",
            "PostExerciseHrTailBpm",
            "BreathingRateBreathsPerMin",
            "TunnelVisionPct",
            "ReserveLegsPct");
        Body restoredBody = Body.FromDictionary(bodyDecoded);
        Assert.Equal(body.State.BodyMassKg, restoredBody.State.BodyMassKg);
        Assert.Equal(body.State.GlycogenStorePct, restoredBody.State.GlycogenStorePct);
        Assert.Equal(body.State.MuscleDamagePct, restoredBody.State.MuscleDamagePct);
        Assert.Equal(body.State.WalkedSinceSleepHours, restoredBody.State.WalkedSinceSleepHours);
        Assert.Equal(body.State.Clothing.DryInsulationClo, restoredBody.State.Clothing.DryInsulationClo);
        Assert.Equal(body.State.Clothing.WetnessFrac, restoredBody.State.Clothing.WetnessFrac);
        Assert.Equal(body.State.Thermal.CoreTempC, restoredBody.State.Thermal.CoreTempC);
        Assert.Equal(body.State.Thermal.SkinTempC, restoredBody.State.Thermal.SkinTempC);
        Assert.Equal(body.State.Hydration.TotalBodyWaterL, restoredBody.State.Hydration.TotalBodyWaterL);
        Assert.Equal(body.State.Cardio.HeartRateBpm, restoredBody.State.Cardio.HeartRateBpm);
        Assert.Equal(body.State.Cardio.PostExerciseHrTailBpm, restoredBody.State.Cardio.PostExerciseHrTailBpm);
        Assert.Equal(body.State.Cardio.BreathingRateBreathsPerMin, restoredBody.State.Cardio.BreathingRateBreathsPerMin);
        Assert.Equal(body.State.Cardio.TunnelVisionFrac, restoredBody.State.Cardio.TunnelVisionFrac);
        Assert.Equal(body.State.LastElevationAslMeters, restoredBody.State.LastElevationAslMeters);
        Assert.Equal(body.State.LastStationPressureKpa, restoredBody.State.LastStationPressureKpa);
        Assert.Equal(body.State.ReservePctOf(GroupKind.Legs), restoredBody.State.ReservePctOf(GroupKind.Legs));

        // 2. WorldState
        var worldState = new WorldState
        {
            HourOfDay = HourOfDay.Hours(14.25),
            ElapsedSeconds = WorldSeconds.Seconds(3612.5),
            PositionMeters = Meter.Create(412.75),
            OdometerMeters = Meter.Create(980.5),
            Direction = -1,
            PendingSeconds = WorldSeconds.Seconds(1.25),
        };
        Dictionary<string, object> worldDecoded = JsonRoundTrip(
            worldState.ToDictionary(),
            "HourOfDay", "ElapsedSeconds", "PositionMeters", "OdometerMeters", "Direction", "PendingSeconds");
        WorldState restoredWorld = WorldState.FromDictionary(worldDecoded);
        Assert.Equal(worldState.HourOfDay, restoredWorld.HourOfDay);
        Assert.Equal(worldState.ElapsedSeconds, restoredWorld.ElapsedSeconds);
        Assert.Equal(worldState.PositionMeters, restoredWorld.PositionMeters);
        Assert.Equal(worldState.OdometerMeters, restoredWorld.OdometerMeters);
        Assert.Equal(worldState.Direction, restoredWorld.Direction);
        Assert.Equal(worldState.PendingSeconds, restoredWorld.PendingSeconds);

        // 3. TerrainWorldState
        var terrainState = new TerrainWorldState
        {
            HourOfDay = HourOfDay.Hours(9.5),
            ElapsedSeconds = WorldSeconds.Seconds(7200.0),
            PositionXMeters = Meter.Create(-123.5),
            PositionZMeters = Meter.Create(456.25),
            HeadingRadians = AngleRad.Radians(1.25),
            OdometerMeters = Meter.Create(888.0),
            PendingSeconds = WorldSeconds.Seconds(0.5),
        };
        Dictionary<string, object> terrainDecoded = JsonRoundTrip(
            terrainState.ToDictionary(),
            "HourOfDay", "ElapsedSeconds", "PositionXMeters", "PositionZMeters", "HeadingRadians", "OdometerMeters", "PendingSeconds");
        TerrainWorldState restoredTerrain = TerrainWorldState.FromDictionary(terrainDecoded);
        Assert.Equal(terrainState.HourOfDay, restoredTerrain.HourOfDay);
        Assert.Equal(terrainState.ElapsedSeconds, restoredTerrain.ElapsedSeconds);
        Assert.Equal(terrainState.PositionXMeters, restoredTerrain.PositionXMeters);
        Assert.Equal(terrainState.PositionZMeters, restoredTerrain.PositionZMeters);
        Assert.Equal(terrainState.HeadingRadians, restoredTerrain.HeadingRadians);
        Assert.Equal(terrainState.OdometerMeters, restoredTerrain.OdometerMeters);
        Assert.Equal(terrainState.PendingSeconds, restoredTerrain.PendingSeconds);

        // 4. WorldFeature (every persisted field verified)
        var feature = new WorldFeature
        {
            Id = "tree-42",
            Kind = FeatureKind.ConiferTree,
            EcoStableId = 999123UL,
            SourceTreeStableId = 777UL,
            EcoGuild = PlantGuild.SubalpineConifer,
            Species = TreeSpecies.EngelmannSpruce,
            AgeYears = WorldYears.Years(85.5),
            CrownAtDeath = new DeadCrown(
                new EcoStemAtDeath(WorldTimeSeconds.Seconds(12345.0), Meter.Create(15.25)),
                12,
                WorldTimeSeconds.Seconds(23456.0),
                WorldTimeSeconds.Seconds(34567.0)),
            XMeters = Meter.Create(12.5),
            ZMeters = Meter.Create(-34.25),
            ScaleFrac = Fraction.Of(1.15),
            HeightMeters = Meter.Create(14.0),
            LengthMeters = Meter.Create(6.0),
            RadiusMeters = Meter.Create(0.35),
            YawRadians = AngleRad.Radians(0.75),
            LeanFrac = Fraction.Of(0.1),
            DeadnessFrac = Fraction.Of(0.2),
            DecayByte = 3,
            WoodMoistureFrac = Fraction.Of(0.45),
            FallCause = EcoFallenLogSource.Windthrow,
            IsSnag = true,
            IsLightningScarred = true,
            IsLightningSplit = true,
            IsExhumedLagBoulder = true,
            IsDepositedRock = true,
            BurialMeters = Meter.Create(0.15),
            WindShelterFrac = Fraction.Of(0.4),
            RainShelterFrac = Fraction.Of(0.3),
            DryFuelKg = MassKg.Kg(120.5),
            DampFuelKg = MassKg.Kg(40.25),
            WaterYieldL = VolumeL.L(2.5),
            Summary = "Tall spruce",
            IsInspected = true,
            InspectionDetail = "Sound wood",
            CrownRadiusMeters = Meter.Create(2.4),
        };
        Dictionary<string, object> featureDecoded = JsonRoundTrip(
            feature.ToDictionary(),
            "XMeters", "ZMeters", "ScaleFrac", "HeightMeters", "LengthMeters", "RadiusMeters", "YawRadians",
            "LeanFrac", "DeadnessFrac", "WoodMoistureFrac", "BurialMeters", "WindShelterFrac", "RainShelterFrac",
            "DryFuelKg", "DampFuelKg", "WaterYieldL", "CrownRadiusMeters",
            "AgeYears", "DeathWorldTime", "CrownSampleWorldTime", "PreDeathHeightMeters", "FallWorldTime", "DeadnessAtDeathByte");
        WorldFeature restoredFeature = WorldFeature.FromDictionary(featureDecoded);
        Assert.Equal(feature.Id, restoredFeature.Id);
        Assert.Equal(feature.Kind, restoredFeature.Kind);
        Assert.Equal(feature.EcoStableId, restoredFeature.EcoStableId);
        Assert.Equal(feature.SourceTreeStableId, restoredFeature.SourceTreeStableId);
        Assert.Equal(feature.EcoGuild, restoredFeature.EcoGuild);
        Assert.Equal(feature.Species, restoredFeature.Species);
        Assert.Equal(feature.AgeYears, restoredFeature.AgeYears);
        Assert.Equal(feature.CrownAtDeath, restoredFeature.CrownAtDeath);
        Assert.Equal(feature.XMeters, restoredFeature.XMeters);
        Assert.Equal(feature.ZMeters, restoredFeature.ZMeters);
        Assert.Equal(feature.ScaleFrac, restoredFeature.ScaleFrac);
        Assert.Equal(feature.HeightMeters, restoredFeature.HeightMeters);
        Assert.Equal(feature.LengthMeters, restoredFeature.LengthMeters);
        Assert.Equal(feature.RadiusMeters, restoredFeature.RadiusMeters);
        Assert.Equal(feature.YawRadians, restoredFeature.YawRadians);
        Assert.Equal(feature.LeanFrac, restoredFeature.LeanFrac);
        Assert.Equal(feature.DeadnessFrac, restoredFeature.DeadnessFrac);
        Assert.Equal(feature.DecayByte, restoredFeature.DecayByte);
        Assert.Equal(feature.WoodMoistureFrac, restoredFeature.WoodMoistureFrac);
        Assert.Equal(feature.FallCause, restoredFeature.FallCause);
        Assert.Equal(feature.IsSnag, restoredFeature.IsSnag);
        Assert.Equal(feature.IsLightningScarred, restoredFeature.IsLightningScarred);
        Assert.Equal(feature.IsLightningSplit, restoredFeature.IsLightningSplit);
        Assert.Equal(feature.IsExhumedLagBoulder, restoredFeature.IsExhumedLagBoulder);
        Assert.Equal(feature.IsDepositedRock, restoredFeature.IsDepositedRock);
        Assert.Equal(feature.BurialMeters, restoredFeature.BurialMeters);
        Assert.Equal(feature.WindShelterFrac, restoredFeature.WindShelterFrac);
        Assert.Equal(feature.RainShelterFrac, restoredFeature.RainShelterFrac);
        Assert.Equal(feature.DryFuelKg, restoredFeature.DryFuelKg);
        Assert.Equal(feature.DampFuelKg, restoredFeature.DampFuelKg);
        Assert.Equal(feature.WaterYieldL, restoredFeature.WaterYieldL);
        Assert.Equal(feature.Summary, restoredFeature.Summary);
        Assert.Equal(feature.IsInspected, restoredFeature.IsInspected);
        Assert.Equal(feature.InspectionDetail, restoredFeature.InspectionDetail);
        Assert.Equal(feature.CrownRadiusMeters, restoredFeature.CrownRadiusMeters);

        // 5. CellState
        var cell = new CellState(new CellCoord(3, -7))
        {
            IsEcoBacked = true,
            EcoFeatureRevision = 19,
        };
        cell.AddFeature(feature);
        Dictionary<string, object> cellDecoded = JsonRoundTrip(cell.ToDictionary(), "CellX", "CellZ", "EcoFeatureRevision");
        CellState restoredCell = CellState.FromDictionary(cellDecoded);
        Assert.Equal(cell.Coord, restoredCell.Coord);
        Assert.Equal(cell.IsEcoBacked, restoredCell.IsEcoBacked);
        Assert.Equal(cell.EcoFeatureRevision, restoredCell.EcoFeatureRevision);
        Assert.Single(restoredCell.Features);
        Assert.Equal(feature.Id, restoredCell.Features[0].Id);
        Assert.Equal(feature.XMeters, restoredCell.Features[0].XMeters);

        // 6. WorldCellStore
        var store = new WorldCellStore();
        store.Commit(cell);
        Dictionary<string, object> storeDecoded = JsonRoundTrip(store.ToDictionary());
        WorldCellStore restoredStore = WorldCellStore.FromDictionary(storeDecoded);
        Assert.Equal(1, restoredStore.CommittedCount);
        Assert.True(restoredStore.TryGet(cell.Coord, out CellState? storeCell));
        Assert.NotNull(storeCell);
        Assert.Single(storeCell!.Features);
        Assert.Equal(feature.Id, storeCell.Features[0].Id);
        Assert.Equal(feature.DryFuelKg, storeCell.Features[0].DryFuelKg);

        // 7. Partial / incomplete dictionaries safely restore without KeyNotFoundException
        BodyState emptyRestored = BodyState.FromDictionary(new Dictionary<string, object>());
        Assert.Equal(Energy.ReferenceBodyMassKg, emptyRestored.BodyMassKg);

        Dictionary<string, object> partialDecoded = JsonSerializer.Deserialize<Dictionary<string, object>>(
            "{\"BodyMassKg\":82.5,\"GlycogenStorePct\":64.0}")!;
        BodyState partialRestored = BodyState.FromDictionary(partialDecoded);
        Assert.Equal(MassKg.Kg(82.5), partialRestored.BodyMassKg);
        Assert.Equal(GlycogenPct.Pct(64.0), partialRestored.GlycogenStorePct);
    }

    [Fact]
    public void LegacySaveKeysLoadCleanlyAcrossBodyCellAndFeatureRestores()
    {
        string legacyBodyJson = """
            {
              "SaveVersion": 2,
              "EimdPct": 11.25,
              "WalkedHoursSinceSleep": 4.5,
              "SympatheticHrBpm": 16.5,
              "BreathingRateBpm": 26.0,
              "TunnelVisionFrac": 0.35,
              "ThermalShellAlphaFrac": 0.12
            }
            """;
        Dictionary<string, object> legacyBodyDict = JsonSerializer.Deserialize<Dictionary<string, object>>(legacyBodyJson)!;
        BodyState restoredBody = BodyState.FromDictionary(legacyBodyDict);

        Assert.Equal(MuscleDamagePct.Pct(11.25), restoredBody.MuscleDamagePct);
        Assert.Equal(WorldHours.Hours(4.5), restoredBody.WalkedSinceSleepHours);
        Assert.Equal(RateBpm.Bpm(16.5), restoredBody.Cardio.PostExerciseHrTailBpm);
        Assert.Equal(BreathingRatePerMin.BreathsPerMin(26.0), restoredBody.Cardio.BreathingRateBreathsPerMin);
        Assert.Equal(Fraction.Of(0.35), restoredBody.Cardio.TunnelVisionFrac);

        string legacyCellJson = """
            {
              "CellX": 2,
              "CellZ": -5,
              "DetailLevel": "Rich",
              "ZoneSummary": "legacy summary",
              "IsEcoBacked": true,
              "EcoFeatureRevision": 7,
              "Features": [
                {
                  "Id": "snag-1",
                  "Kind": "ConiferTree",
                  "IsSnag": true,
                  "DeathWorldTime": 1000.0,
                  "FallWorldTime": 2000.0,
                  "CrownSampleWorldTime": 3000.0,
                  "PreDeathHeightMeters": 14.5,
                  "DeadnessAtDeathByte": 18
                }
              ]
            }
            """;
        Dictionary<string, object> legacyCellDict = JsonSerializer.Deserialize<Dictionary<string, object>>(legacyCellJson)!;
        CellState restoredCell = CellState.FromDictionary(legacyCellDict);

        Assert.Equal(new CellCoord(2, -5), restoredCell.Coord);
        Assert.True(restoredCell.IsEcoBacked);
        Assert.Equal(7, restoredCell.EcoFeatureRevision);
        WorldFeature snag = Assert.Single(restoredCell.Features);
        Assert.NotNull(snag.CrownAtDeath);
        Assert.Equal(WorldTimeSeconds.Seconds(1000.0), snag.CrownAtDeath!.DeathWorldTimeSeconds);
        Assert.Equal(WorldTimeSeconds.Seconds(2000.0), snag.CrownAtDeath.FallWorldTimeSeconds);
        Assert.Equal(WorldTimeSeconds.Seconds(3000.0), snag.CrownAtDeath.SampleWorldTimeSeconds);
        Assert.Equal(Meter.Create(14.5), snag.CrownAtDeath.PreDeathHeightMeters);
        Assert.Equal((byte)18, snag.CrownAtDeath.DeadnessAtDeathByte);
    }

    [Fact]
    public void SaveVersion2RoundTripsAllNutritionThermalHydrationAndCardioFields()
    {
        var state = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(57.5),
            MuscleDamagePct = MuscleDamagePct.Pct(14.25),
            WalkedSinceSleepHours = WorldHours.Hours(3.75),
        };
        state.Nutrition.AddMacros(EnergyKcal.Kcal(210.0),
            EnergyKcal.Kcal(140.0), EnergyKcal.Kcal(90.0));
        state.Nutrition.LiverGlycogenMassG = MassG.G(42.5);
        state.Nutrition.FatMassKg = MassKg.Kg(10.8);
        state.Nutrition.LeanMassKg = MassKg.Kg(67.2);
        state.Nutrition.HoursSinceMeal = WorldHours.Hours(9.5);
        state.Nutrition.CumulativeIntakeKcal = EnergyKcal.Kcal(1840.5);
        state.Nutrition.CumulativeBurnKcal = EnergyKcal.Kcal(2315.25);
        state.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(2.4);
        state.Clothing.WindproofFrac = Fraction.Of(0.82);
        state.Clothing.WaterproofFrac = Fraction.Of(0.76);
        state.Clothing.WetnessFrac = Fraction.Of(0.35);
        state.Thermal.CoreTempC = TempC.C(36.2);
        state.Thermal.SkinTempC = TempC.C(29.8);
        state.Thermal.MuscleHeatBufferJ = EnergyJ.J(14250.0);
        state.Hydration.SyncReferenceMass(state.Nutrition.LeanMassKg, state.Nutrition.FatMassKg);
        state.Hydration.TotalBodyWaterL = VolumeL.L(46.1);
        state.Hydration.TotalSodiumMmol = SoluteMmol.Mmol(6510.0);
        state.Hydration.GutWaterL = VolumeL.L(0.45);
        state.Hydration.GutSodiumMmol = SoluteMmol.Mmol(18.5);
        state.Hydration.ThirstReliefFrac = Fraction.Of(0.65);
        state.Cardio.HeartRateBpm = RateBpm.Bpm(134.5);
        state.Cardio.PostExerciseHrTailBpm = RateBpm.Bpm(18.5);
        state.Cardio.BreathingRateBreathsPerMin = BreathingRatePerMin.BreathsPerMin(28.0);
        state.Cardio.TunnelVisionFrac = Fraction.Of(0.25);

        state.ReserveLegsPct = ReserveTankPct.Pct(61.5);
        state.ReserveArmsPct = ReserveTankPct.Pct(42.25);
        state.ReserveBackPct = ReserveTankPct.Pct(13.75);
        state.Legs.RefillFastPct = ReserveTankPct.Pct(1.5);
        state.Legs.RefillSlowPct = ReserveTankPct.Pct(4.5);
        state.Arms.RefillFastPct = ReserveTankPct.Pct(2.5);
        state.Arms.RefillSlowPct = ReserveTankPct.Pct(5.5);
        state.Back.RefillFastPct = ReserveTankPct.Pct(3.5);
        state.Back.RefillSlowPct = ReserveTankPct.Pct(6.5);
        state.Legs.ApplyStrengthLoss(PctPoints.Points(10.0), demandPct: DemandPct.Pct(100.0));
        state.Back.ApplyStrengthLoss(PctPoints.Points(5.0), demandPct: DemandPct.Pct(20.0));
        state.SetCoupling(GroupKind.Legs, true, WorldMinutes.Minutes(11.5));
        state.SetCoupling(GroupKind.Back, false, WorldMinutes.Minutes(0.0));

        Dictionary<string, object> saved = state.ToDictionary();
        Assert.Equal(BodyState.CurrentSaveVersion, saved["SaveVersion"]);
        Assert.False(saved.ContainsKey("ThermalShellAlphaFrac"));
        Dictionary<string, object> decoded = JsonRoundTrip(
            saved,
            "SaveVersion",
            "GlycogenStorePct",
            "MuscleDamagePct",
            "WalkedSinceSleepHours",
            "CoreTempC",
            "TotalBodyWaterL",
            "HeartRateBpm",
            "BreathingRateBreathsPerMin");
        var restored = BodyState.FromDictionary(decoded);

        Assert.Equal(state.GlycogenStorePct, restored.GlycogenStorePct);
        Assert.Equal(state.MuscleDamagePct, restored.MuscleDamagePct);
        Assert.Equal(state.WalkedSinceSleepHours, restored.WalkedSinceSleepHours);
        Assert.Equal(state.Nutrition.StomachCarbKcal, restored.Nutrition.StomachCarbKcal);
        Assert.Equal(state.Nutrition.StomachFatKcal, restored.Nutrition.StomachFatKcal);
        Assert.Equal(state.Nutrition.StomachProteinKcal, restored.Nutrition.StomachProteinKcal);
        Assert.Equal(state.Nutrition.LiverGlycogenMassG, restored.Nutrition.LiverGlycogenMassG);
        Assert.Equal(state.Nutrition.FatMassKg, restored.Nutrition.FatMassKg);
        Assert.Equal(state.Nutrition.LeanMassKg, restored.Nutrition.LeanMassKg);
        Assert.Equal(state.Nutrition.HoursSinceMeal, restored.Nutrition.HoursSinceMeal);
        Assert.Equal(state.Nutrition.CumulativeIntakeKcal, restored.Nutrition.CumulativeIntakeKcal);
        Assert.Equal(state.Nutrition.CumulativeBurnKcal, restored.Nutrition.CumulativeBurnKcal);
        Assert.Equal(state.Clothing.DryInsulationClo, restored.Clothing.DryInsulationClo);
        Assert.Equal(state.Clothing.WindproofFrac, restored.Clothing.WindproofFrac);
        Assert.Equal(state.Clothing.WaterproofFrac, restored.Clothing.WaterproofFrac);
        Assert.Equal(state.Clothing.WetnessFrac, restored.Clothing.WetnessFrac);
        Assert.Equal(state.Thermal.CoreTempC, restored.Thermal.CoreTempC);
        Assert.Equal(state.Thermal.SkinTempC, restored.Thermal.SkinTempC);
        Assert.Equal(state.Thermal.MuscleHeatBufferJ, restored.Thermal.MuscleHeatBufferJ);
        Assert.Equal(state.Hydration.ReferenceLeanMassKg, restored.Hydration.ReferenceLeanMassKg);
        Assert.Equal(state.Hydration.ReferenceFatMassKg, restored.Hydration.ReferenceFatMassKg);
        Assert.Equal(state.Hydration.TotalBodyWaterL, restored.Hydration.TotalBodyWaterL);
        Assert.Equal(state.Hydration.TotalSodiumMmol, restored.Hydration.TotalSodiumMmol);
        Assert.Equal(state.Hydration.GutWaterL, restored.Hydration.GutWaterL);
        Assert.Equal(state.Hydration.GutSodiumMmol, restored.Hydration.GutSodiumMmol);
        Assert.Equal(state.Hydration.ThirstReliefFrac, restored.Hydration.ThirstReliefFrac);
        Assert.Equal(state.Cardio.HeartRateBpm, restored.Cardio.HeartRateBpm);
        Assert.Equal(state.Cardio.PostExerciseHrTailBpm, restored.Cardio.PostExerciseHrTailBpm);
        Assert.Equal(state.Cardio.BreathingRateBreathsPerMin, restored.Cardio.BreathingRateBreathsPerMin);
        Assert.Equal(state.Cardio.TunnelVisionFrac, restored.Cardio.TunnelVisionFrac);

        foreach (GroupKind group in BodyState.AllGroups)
        {
            Assert.Equal(state.ReservePctOf(group).Percent().ToDisplayDouble(), restored.ReservePctOf(group).Percent().ToDisplayDouble(), 6);
            Assert.Equal(state.ReserveRefillFastPctOf(group).Percent().ToDisplayDouble(), restored.ReserveRefillFastPctOf(group).Percent().ToDisplayDouble(), 6);
            Assert.Equal(state.ReserveRefillSlowPctOf(group).Percent().ToDisplayDouble(), restored.ReserveRefillSlowPctOf(group).Percent().ToDisplayDouble(), 6);
            Assert.Equal(state.StrengthPctOf(group).Percent().ToDisplayDouble(), restored.StrengthPctOf(group).Percent().ToDisplayDouble(), 6);
            Assert.Equal(state.CouplingArmedOf(group), restored.CouplingArmedOf(group));
            Assert.Equal(state.CouplingTimerMinOf(group).Minutes().ToDisplayDouble(), restored.CouplingTimerMinOf(group).Minutes().ToDisplayDouble(), 6);
            foreach (StrengthPool pool in new[] { StrengthPool.Fast, StrengthPool.Middle, StrengthPool.Slow })
            {
                Assert.Equal(
                    state.StrengthPoolPctOf(group, pool).Points().ToDisplayDouble(),
                    restored.StrengthPoolPctOf(group, pool).Points().ToDisplayDouble(),
                    6);
            }
        }
    }
}
