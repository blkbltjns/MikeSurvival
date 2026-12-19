using System.Collections.Generic;

namespace MikeSurvival.Model;

internal sealed partial class BodyState
{
    // --- persistence and cloning

    public BodyState Clone()
    {
        var copy = new BodyState();
        copy.Legs.CopyFrom(Legs);
        copy.Arms.CopyFrom(Arms);
        copy.Back.CopyFrom(Back);
        copy.BodyMassKg = BodyMassKg;
        copy.LastElevationAslMeters = LastElevationAslMeters;
        copy.LastStationPressureKpa = LastStationPressureKpa;
        copy.GlycogenStorePct = GlycogenStorePct;
        copy.MuscleDamagePct = MuscleDamagePct;
        copy.WalkedSinceSleepHours = WalkedSinceSleepHours;
        copy.Nutrition.CopyFrom(Nutrition);
        copy.Clothing.CopyFrom(Clothing);
        copy.Thermal.CopyFrom(Thermal);
        copy.Hydration.CopyFrom(Hydration);
        copy.Cardio.CopyFrom(Cardio);
        return copy;
    }

    /// <summary>Current save schema version for backward-compatible restores.</summary>
    public const int CurrentSaveVersion = 2;

    /// <summary>World-frozen persistence: exact physical state values serialized
    /// through <see cref="SaveCodec.Box"/>.</summary>
    public Dictionary<string, object> ToDictionary()
    {
        var saved = new Dictionary<string, object>
        {
            ["SaveVersion"] = CurrentSaveVersion,
            ["BodyMassKg"] = SaveCodec.Box(BodyMassKg.Kg()),
            ["GlycogenStorePct"] = SaveCodec.Box(GlycogenStorePct.Percent()),
            ["MuscleDamagePct"] = SaveCodec.Box(MuscleDamagePct.Percent()),
            ["WalkedSinceSleepHours"] = SaveCodec.Box(WalkedSinceSleepHours.Hours()),
            ["FoodOnBoardKcal"] = SaveCodec.Box(FoodOnBoardKcal.Kcal()),
            ["StomachCarbKcal"] = SaveCodec.Box(Nutrition.StomachCarbKcal.Kcal()),
            ["StomachFatKcal"] = SaveCodec.Box(Nutrition.StomachFatKcal.Kcal()),
            ["StomachProteinKcal"] = SaveCodec.Box(Nutrition.StomachProteinKcal.Kcal()),
            ["LiverGlycogenG"] = SaveCodec.Box(Nutrition.LiverGlycogenMassG.Grams()),
            ["FatMassKg"] = SaveCodec.Box(Nutrition.FatMassKg.Kg()),
            ["LeanMassKg"] = SaveCodec.Box(Nutrition.LeanMassKg.Kg()),
            ["CumulativeIntakeKcal"] = SaveCodec.Box(Nutrition.CumulativeIntakeKcal.Kcal()),
            ["CumulativeBurnKcal"] = SaveCodec.Box(Nutrition.CumulativeBurnKcal.Kcal()),
            ["HoursSinceMeal"] = SaveCodec.Box(Nutrition.HoursSinceMeal.Hours()),
            ["ClothingDryClo"] = SaveCodec.Box(Clothing.DryInsulationClo.InsulationClo()),
            ["ClothingWindproofFrac"] = SaveCodec.Box(Clothing.WindproofFrac),
            ["ClothingWaterproofFrac"] = SaveCodec.Box(Clothing.WaterproofFrac),
            ["ClothingWetnessFrac"] = SaveCodec.Box(Clothing.WetnessFrac),
            ["CoreTempC"] = SaveCodec.Box(Thermal.CoreTempC.Celsius()),
            ["SkinTempC"] = SaveCodec.Box(Thermal.SkinTempC.Celsius()),
            ["MuscleHeatBufferJ"] = SaveCodec.Box(Thermal.MuscleHeatBufferJ.J()),
            ["TotalBodyWaterL"] = SaveCodec.Box(Hydration.TotalBodyWaterL.Liters()),
            ["TotalSodiumMmol"] = SaveCodec.Box(Hydration.TotalSodiumMmol.Millimoles()),
            ["GutWaterL"] = SaveCodec.Box(Hydration.GutWaterL.Liters()),
            ["GutSodiumMmol"] = SaveCodec.Box(Hydration.GutSodiumMmol.Millimoles()),
            ["ThirstReliefFrac"] = SaveCodec.Box(Hydration.ThirstReliefFrac),
            ["HeartRateBpm"] = SaveCodec.Box(Cardio.HeartRateBpm.PerMin()),
            ["PostExerciseHrTailBpm"] = SaveCodec.Box(Cardio.PostExerciseHrTailBpm.PerMin()),
            ["BreathingRateBreathsPerMin"] = SaveCodec.Box(Cardio.BreathingRateBreathsPerMin.BreathsPerMin()),
            ["TunnelVisionPct"] = SaveCodec.Box(Cardio.TunnelVisionFrac * Fraction.Of(100.0)),
            ["LastElevationAslMeters"] = SaveCodec.Box(LastElevationAslMeters.Meters()),
            ["LastStationPressureKpa"] = SaveCodec.Box(LastStationPressureKpa.Kpa()),
        };
        foreach (MuscleGroup group in Groups)
        {
            saved["Reserve" + group.Kind + "Pct"] = SaveCodec.Box(group.ReservePct.Percent());
            saved["ReserveRefillFast" + group.Kind + "Pct"] =
                SaveCodec.Box(group.RefillFastPct.Percent());
            saved["ReserveRefillSlow" + group.Kind + "Pct"] =
                SaveCodec.Box(group.RefillSlowPct.Percent());
            saved["CouplingArmed" + group.Kind] = group.CouplingArmed;
            saved["CouplingTimer" + group.Kind + "Min"] =
                SaveCodec.Box(group.CouplingTimerMin.Minutes());
            foreach (StrengthPool pool in MuscleGroup.AllPools)
                saved["StrengthDeficit" + group.Kind + pool + "Pct"] =
                    SaveCodec.Box(group.StrengthPoolPct(pool).Points());
        }
        return saved;
    }

    /// <summary>Restores saved state without advancing time. Supports legacy key names
    /// ("EimdPct", "WalkedHoursSinceSleep", "SympatheticHrBpm", "BreathingRateBpm",
    /// "TunnelVisionFrac", "StrengthLevel*Pct") and safely ignores retired keys such as
    /// "ThermalShellAlphaFrac".</summary>
    public static BodyState FromDictionary(Dictionary<string, object> saved)
    {
        var restored = new BodyState();
        restored.BodyMassKg = MassKg.Kg(
            SaveCodec.ReadFractionOrDefault(saved, "BodyMassKg", restored.BodyMassKg.Kg()));
        restored.GlycogenStorePct = GlycogenPct.Pct(
            SaveCodec.ReadFractionOrDefault(saved, "GlycogenStorePct", restored.GlycogenStorePct.Percent()));
        restored.MuscleDamagePct = MuscleDamagePct.Pct(
            ReadFractionWithFallback(saved, "MuscleDamagePct", "EimdPct", restored.MuscleDamagePct.Percent()));
        restored.WalkedSinceSleepHours = WorldHours.Hours(
            ReadFractionWithFallback(saved, "WalkedSinceSleepHours", "WalkedHoursSinceSleep",
                restored.WalkedSinceSleepHours.Hours()));

        int saveVersion = SaveCodec.ReadInt32OrDefault(saved, "SaveVersion", 0);

        if (saveVersion >= 2
            && HasNonNullKey(saved, "StomachCarbKcal")
            && HasNonNullKey(saved, "StomachFatKcal")
            && HasNonNullKey(saved, "StomachProteinKcal"))
        {
            restored.Nutrition.StomachCarbKcal = EnergyKcal.Kcal(
                SaveCodec.ReadFractionOrDefault(saved, "StomachCarbKcal", restored.Nutrition.StomachCarbKcal.Kcal()));
            restored.Nutrition.StomachFatKcal = EnergyKcal.Kcal(
                SaveCodec.ReadFractionOrDefault(saved, "StomachFatKcal", restored.Nutrition.StomachFatKcal.Kcal()));
            restored.Nutrition.StomachProteinKcal = EnergyKcal.Kcal(
                SaveCodec.ReadFractionOrDefault(saved, "StomachProteinKcal", restored.Nutrition.StomachProteinKcal.Kcal()));
        }
        else if (HasNonNullKey(saved, "FoodOnBoardKcal"))
        {
            restored.FoodOnBoardKcal = EnergyKcal.Kcal(
                SaveCodec.ReadFractionOrDefault(saved, "FoodOnBoardKcal", EnergyKcal.Zero.Kcal()));
        }

        restored.Nutrition.LiverGlycogenMassG = MassG.FromClamped(
            SaveCodec.ReadFractionOrDefault(saved, "LiverGlycogenG", restored.Nutrition.LiverGlycogenMassG.Grams()));
        restored.Nutrition.FatMassKg = MassKg.Kg(
            SaveCodec.ReadFractionOrDefault(saved, "FatMassKg", restored.Nutrition.FatMassKg.Kg()));
        restored.Nutrition.LeanMassKg = MassKg.Kg(
            SaveCodec.ReadFractionOrDefault(saved, "LeanMassKg", restored.Nutrition.LeanMassKg.Kg()));
        restored.Nutrition.CumulativeIntakeKcal = EnergyKcal.Kcal(
            SaveCodec.ReadFractionOrDefault(saved, "CumulativeIntakeKcal", restored.Nutrition.CumulativeIntakeKcal.Kcal()));
        restored.Nutrition.CumulativeBurnKcal = EnergyKcal.Kcal(
            SaveCodec.ReadFractionOrDefault(saved, "CumulativeBurnKcal", restored.Nutrition.CumulativeBurnKcal.Kcal()));
        restored.Nutrition.HoursSinceMeal = WorldHours.Hours(
            SaveCodec.ReadFractionOrDefault(saved, "HoursSinceMeal", restored.Nutrition.HoursSinceMeal.Hours()));

        restored.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(
            SaveCodec.ReadFractionOrDefault(saved, "ClothingDryClo", restored.Clothing.DryInsulationClo.InsulationClo()));
        restored.Clothing.WindproofFrac =
            SaveCodec.ReadFractionOrDefault(saved, "ClothingWindproofFrac", restored.Clothing.WindproofFrac);
        restored.Clothing.WaterproofFrac =
            SaveCodec.ReadFractionOrDefault(saved, "ClothingWaterproofFrac", restored.Clothing.WaterproofFrac);
        restored.Clothing.WetnessFrac = restored.Clothing.DryInsulationClo > ThermalState.MinClothedInsulationClo
            ? SaveCodec.ReadFractionOrDefault(saved, "ClothingWetnessFrac", restored.Clothing.WetnessFrac)
            : Fraction.Zero;

        restored.Thermal.CoreTempC = TempC.C(
            SaveCodec.ReadFractionOrDefault(saved, "CoreTempC", restored.Thermal.CoreTempC.Celsius()));
        restored.Thermal.SkinTempC = TempC.C(
            SaveCodec.ReadFractionOrDefault(saved, "SkinTempC", restored.Thermal.SkinTempC.Celsius()));
        restored.Thermal.MuscleHeatBufferJ = EnergyJ.J(
            SaveCodec.ReadFractionOrDefault(saved, "MuscleHeatBufferJ", restored.Thermal.MuscleHeatBufferJ.J()));

        restored.Hydration.TotalBodyWaterL = VolumeL.L(
            SaveCodec.ReadFractionOrDefault(saved, "TotalBodyWaterL", restored.Hydration.TotalBodyWaterL.Liters()));
        restored.Hydration.TotalSodiumMmol = SoluteMmol.FromClamped(
            SaveCodec.ReadFractionOrDefault(saved, "TotalSodiumMmol", restored.Hydration.TotalSodiumMmol.Millimoles()));
        restored.Hydration.GutWaterL = VolumeL.L(
            SaveCodec.ReadFractionOrDefault(saved, "GutWaterL", restored.Hydration.GutWaterL.Liters()));
        restored.Hydration.GutSodiumMmol = SoluteMmol.FromClamped(
            SaveCodec.ReadFractionOrDefault(saved, "GutSodiumMmol", restored.Hydration.GutSodiumMmol.Millimoles()));
        restored.Hydration.ThirstReliefFrac =
            SaveCodec.ReadFractionOrDefault(saved, "ThirstReliefFrac", restored.Hydration.ThirstReliefFrac);
        restored.Hydration.SyncReferenceMass(restored.Nutrition.LeanMassKg, restored.Nutrition.FatMassKg);

        restored.Thermal.RestoreThermalTelemetry(
            restored.IsOutOfFuel,
            null,
            restored.Hydration.SweatSuppressionMultiplier(),
            restored.BodyMassKg);

        restored.Cardio.HeartRateBpm = RateBpm.Bpm(
            SaveCodec.ReadFractionOrDefault(saved, "HeartRateBpm", restored.Cardio.HeartRateBpm.PerMin()));
        restored.Cardio.PostExerciseHrTailBpm = RateBpm.Bpm(
            ReadFractionWithFallback(saved, "PostExerciseHrTailBpm", "SympatheticHrBpm",
                restored.Cardio.PostExerciseHrTailBpm.PerMin()));
        restored.Cardio.BreathingRateBreathsPerMin = BreathingRatePerMin.BreathsPerMin(
            ReadFractionWithFallback(saved, "BreathingRateBreathsPerMin", "BreathingRateBpm",
                restored.Cardio.BreathingRateBreathsPerMin.BreathsPerMin()));
        if (HasNonNullKey(saved, "TunnelVisionPct"))
        {
            restored.Cardio.TunnelVisionFrac =
                (SaveCodec.ReadFractionOrDefault(saved, "TunnelVisionPct", Fraction.Zero) / Fraction.Of(100.0))
                    .Limit01();
        }
        else
        {
            restored.Cardio.TunnelVisionFrac =
                SaveCodec.ReadFractionOrDefault(saved, "TunnelVisionFrac", restored.Cardio.TunnelVisionFrac)
                    .Limit01();
        }

        restored.LastElevationAslMeters = Meter.Meters(
            SaveCodec.ReadFractionOrDefault(saved, "LastElevationAslMeters", restored.LastElevationAslMeters.Meters()));
        restored.LastStationPressureKpa = PressureKpa.Kpa(
            SaveCodec.ReadFractionOrDefault(saved, "LastStationPressureKpa", restored.LastStationPressureKpa.Kpa()));

        foreach (MuscleGroup group in restored.Groups)
        {
            group.ReservePct = ReserveTankPct.Pct(
                SaveCodec.ReadFractionOrDefault(saved, "Reserve" + group.Kind + "Pct", group.ReservePct.Percent()));
            group.RefillFastPct = ReserveTankPct.Pct(
                SaveCodec.ReadFractionOrDefault(saved, "ReserveRefillFast" + group.Kind + "Pct", group.RefillFastPct.Percent()));
            group.RefillSlowPct = ReserveTankPct.Pct(
                SaveCodec.ReadFractionOrDefault(saved, "ReserveRefillSlow" + group.Kind + "Pct", group.RefillSlowPct.Percent()));

            bool hasAnyDeficitPool = false;
            foreach (StrengthPool pool in MuscleGroup.AllPools)
            {
                if (HasNonNullKey(saved, "StrengthDeficit" + group.Kind + pool + "Pct"))
                {
                    hasAnyDeficitPool = true;
                    break;
                }
            }

            if (hasAnyDeficitPool)
            {
                foreach (StrengthPool pool in MuscleGroup.AllPools)
                    group.WriteStrengthPoolPct(pool, PctPoints.Points(
                        SaveCodec.ReadFractionOrDefault(
                            saved, "StrengthDeficit" + group.Kind + pool + "Pct",
                            group.StrengthPoolPct(pool).Points())));
            }
            else if (HasNonNullKey(saved, "StrengthLevel" + group.Kind + "Pct"))
            {
                group.SetStrengthPct(StrengthPct.Pct(
                    SaveCodec.ReadFractionOrDefault(
                        saved, "StrengthLevel" + group.Kind + "Pct", group.StrengthPct.Percent())));
            }

            group.SetCoupling(
                SaveCodec.ReadBooleanOrDefault(saved, "CouplingArmed" + group.Kind, group.CouplingArmed),
                WorldMinutes.Minutes(SaveCodec.ReadFractionOrDefault(
                    saved, "CouplingTimer" + group.Kind + "Min", group.CouplingTimerMin.Minutes())));
        }
        return restored;
    }

    private static bool HasNonNullKey(Dictionary<string, object> saved, string key)
        => saved.TryGetValue(key, out object? raw) && raw is not null;

    private static Fraction ReadFractionWithFallback(
        Dictionary<string, object> saved, string primaryKey, string legacyKey, Fraction fallback)
        => HasNonNullKey(saved, primaryKey)
            ? SaveCodec.ReadFractionOrDefault(saved, primaryKey, fallback)
            : SaveCodec.ReadFractionOrDefault(saved, legacyKey, fallback);
}
