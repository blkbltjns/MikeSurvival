using System;
using System.Collections.Generic;
using MikeSurvival.Model;

namespace MikeSurvival.WalkSim;

/// <summary>
/// The 3D shell's read model: everything the HUD, inspector, audio controller,
/// and session log display, read once per frame from a <see cref="TerrainWorld"/>.
/// </summary>
public sealed class WorldReadout
{
    private static readonly LoadKg CarryEpsilonKg = Body.CarryEpsilonKg;
    private static readonly double AmbientTurbulenceBaselinePct =
        Num(MicroShelterField.AmbientTurbulenceBase) * 100.0;

    private WorldReadout()
    {
    }

    // --- clock and activity

    /// <summary>In-world clock label ("HH:mm", floored consistently with <see cref="DayNumber"/>).</summary>
    public string ClockTime { get; private set; } = "";

    /// <summary>1-based simulation day count matching <see cref="ClockTime"/>.</summary>
    public int DayNumber { get; private set; } = 1;

    /// <summary>Current in-world hour of day in [0, 24) (including pending sub-step time).</summary>
    public double HourOfDayHours { get; private set; }

    /// <summary>Plain-English description of the survivor's current activity.</summary>
    public string CurrentActivityText { get; private set; } = "";

    /// <summary>World seconds committed since the simulation began.</summary>
    public double ElapsedWorldSeconds { get; private set; }

    /// <summary>Whether the survivor is currently sleeping or deliberately resting.</summary>
    public bool IsSleeping { get; private set; }
    public bool IsResting { get; private set; }

    /// <summary>Plain-English reason the requested activity was refused, or empty.</summary>
    public string RefusalReason { get; private set; } = "";

    // --- locomotion, position, and terrain

    /// <summary>Actual horizontal speed credited by the body after all caps, in m/s.</summary>
    public double CreditedSpeedMps { get; private set; }

    /// <summary>Horizontal speed requested by the activity before body caps, in m/s.</summary>
    public double RequestedSpeedMps { get; private set; }

    /// <summary>Grade of the last committed movement step signed in the travel direction (%).</summary>
    public double ActualGradePct { get; private set; }

    /// <summary>Instantaneous terrain grade underfoot at the current projected position (%).</summary>
    public double LiveGradePct { get; private set; }

    /// <summary>Surface classification underfoot right now.</summary>
    public string SurfaceName { get; private set; } = "";

    /// <summary>Compass slope aspect at current position ("north-facing", "level", etc.).</summary>
    public string AspectText { get; private set; } = "";

    /// <summary>East-west horizontal world coordinate, in meters.</summary>
    public double PositionXMeters { get; private set; }

    /// <summary>North-south horizontal world coordinate, in meters.</summary>
    public double PositionZMeters { get; private set; }

    /// <summary>Local terrain height relative to valley datum, in meters.</summary>
    public double ElevationMeters { get; private set; }

    /// <summary>Colorado Front Range effective elevation above sea level, in meters.</summary>
    public double ElevationAslMeters { get; private set; }

    /// <summary>Cumulative distance walked, in meters.</summary>
    public double OdometerMeters { get; private set; }

    // --- environment, wind, and micro-shelter

    public double AmbientTempC { get; private set; }
    public double WindSpeedMps { get; private set; }
    public double RelativeHumidityPct { get; private set; }
    public double SolarRadiationWPerM2 { get; private set; }

    /// <summary>Local station barometric pressure from the active environment, in kPa.</summary>
    public double StationPressureKpa { get; private set; }

    /// <summary>16-point meteorological compass direction FROM which local wind blows (e.g. "WNW").</summary>
    public string LocalWindCompassFrom { get; private set; } = "";

    /// <summary>Plain-English local wind character ("ridge", "lee", "upslope breeze", "downslope breeze", "sheltered", "valley").</summary>
    public string LocalWindCharacterText { get; private set; } = "";

    /// <summary>Local wind turbulence intensity percentage (12% open baseline up to 58% in wakes).</summary>
    public double WindTurbulencePct { get; private set; }

    /// <summary>Plain-English micro-shelter state tag ("wind shelter", "corner gust", "shaded", "open", or combined).</summary>
    public string MicroShelterTag { get; private set; } = "";

    // --- fuel, nutrition, and body composition

    /// <summary>Whether the body is out of usable glycogen fuel.</summary>
    public bool IsOutOfFuel { get; private set; }

    public double MuscleGlycogenPct { get; private set; }
    public double LegsReserveCapPct { get; private set; }
    public double MuscleDamagePct { get; private set; }
    public double StomachFoodKcal { get; private set; }
    public string HungerText { get; private set; } = "";
    public double BodyMassKg { get; private set; }
    public double BodyFatKg { get; private set; }
    public double LeanMassKg { get; private set; }
    public double LiverGlycogenPct { get; private set; }
    public double StomachCarbKcal { get; private set; }
    public double StomachFatKcal { get; private set; }
    public double StomachProteinKcal { get; private set; }
    public double CumulativeIntakeKcal { get; private set; }
    public double CumulativeBurnKcal { get; private set; }
    public double WalkedSinceSleepHours { get; private set; }

    // --- cardiovascular and vital status

    public double HeartRateBpm { get; private set; }
    public double BreathingRateBreathsPerMin { get; private set; }

    /// <summary>Tunnel vision severity as a percentage in [0, 100].</summary>
    public double TunnelVisionPct { get; private set; }

    /// <summary>Altitude- and vital-adjusted maximum aerobic power (VO2max), in watts.</summary>
    public double MaxAerobicPowerWatts { get; private set; }

    public double BloodVolumePct { get; private set; }
    public string VitalStatusName { get; private set; } = "Normal";
    public string VitalWarning { get; private set; } = "";

    // --- thermoregulation and clothing

    public double CoreTempC { get; private set; }
    public double SkinTempC { get; private set; }
    public double ClothingDryClo { get; private set; }
    public double ClothingEffectiveClo { get; private set; }
    public double ClothingWindproofPct { get; private set; }
    public double ClothingWaterproofPct { get; private set; }
    public double ClothingWetnessPct { get; private set; }
    public double ShiveringWatts { get; private set; }
    public double SweatRateLPerHour { get; private set; }
    public double MetabolicHeatWatts { get; private set; }
    public double DryHeatLossWatts { get; private set; }
    public double EvapHeatLossWatts { get; private set; }
    public double RespHeatLossWatts { get; private set; }
    public string ThermalFelt { get; private set; } = "";

    // --- hydration and blood sodium

    public double TotalBodyWaterLiters { get; private set; }

    /// <summary>Total body water deficit as a percent of current body weight.</summary>
    public double DehydrationPct { get; private set; }

    public double BloodSodiumMmolPerLiter { get; private set; }
    public double StomachWaterLiters { get; private set; }
    public string HydrationFelt { get; private set; } = "";
    public string CardioFelt { get; private set; } = "";

    // --- muscle groups

    public double LegsReservePct { get; private set; }
    public double LegsEffortWatts { get; private set; }
    public double LegsLimitWatts { get; private set; }
    public double LegsStrengthPct { get; private set; }
    public string LegsFelt { get; private set; } = "";

    public double ArmsReservePct { get; private set; }
    public double ArmsEffortWatts { get; private set; }
    public double ArmsLimitWatts { get; private set; }
    public double ArmsStrengthPct { get; private set; }
    public string ArmsFelt { get; private set; } = "";

    public double BackReservePct { get; private set; }
    public double BackEffortWatts { get; private set; }
    public double BackLimitWatts { get; private set; }
    public double BackStrengthPct { get; private set; }
    public string BackFelt { get; private set; } = "";

    public double HeaviestOneHandCarryKg { get; private set; }

    /// <summary>Number of muscle groups currently at or below the exhaustion floor.</summary>
    public int ExhaustedMuscleGroupCount { get; private set; }

    /// <summary>Whether the survivor is currently carrying a load in one hand.</summary>
    public bool IsCarryingInHands { get; private set; }

    /// <summary>Backpack load, in kilograms.</summary>
    public double PackKg { get; private set; }

    /// <summary>Most recent world events (up to 5), newest last.</summary>
    public IReadOnlyList<string> RecentEvents { get; private set; } = Array.Empty<string>();

    /// <summary>Reads the 3D terrain world and body once for the current frame.</summary>
    public static WorldReadout Read(TerrainWorld world)
    {
        (Meter posX, Meter posZ) = world.ProjectedPositionMeters;
        world.Terrain.SampleSite(posX, posZ, out Meter elevLocal, out _, out _, out string surfaceName);
        Meter elevAsl = world.Terrain.Geology.SampleEffectiveAslMeters(elevLocal);

        var readout = new WorldReadout
        {
            AspectText = world.Terrain.AspectAt(posX, posZ),
            CurrentActivityText = world.DescribeActivity(),
            RequestedSpeedMps = Num(world.AskedPaceMps.Mps()),
            CreditedSpeedMps = Num(world.CreditedSpeedMps.Mps()),
            ActualGradePct = Num(world.ActualGradePct.Percent()),
            LiveGradePct = Num(world.LiveGradePct.Percent()),
            SurfaceName = surfaceName,
            PositionXMeters = Num(posX.Meters()),
            PositionZMeters = Num(posZ.Meters()),
            ElevationMeters = Num(elevLocal.Meters()),
            ElevationAslMeters = Num(elevAsl.Meters()),
            OdometerMeters = Num(world.ProjectedOdometerMeters.Meters()),
            StationPressureKpa = Num(world.Environment.StationPressureKpa.Kpa()),
            IsSleeping = world.IsSleeping,
            IsResting = world.IsResting,
            RefusalReason = world.RefusalReason,
        };

        readout.PopulateEnvironment(world);
        readout.PopulateClockAndEvents(world);
        readout.PopulateBody(world, elevAsl);
        return readout;
    }

    private void PopulateEnvironment(TerrainWorld world)
    {
        EnvironmentState environment = world.Environment;
        LocalWindSample localWind = world.CurrentLocalWind;
        MicroShelterSample microShelter = world.CurrentMicroShelter;
        bool hasDynamicWeather = world.UseDynamicWeather
            && microShelter.TurbulenceIntensityFrac > Fraction.Zero;

        AmbientTempC = Num(environment.AmbientTempC.Celsius());
        WindSpeedMps = Num(environment.WindSpeedMps.Mps());
        RelativeHumidityPct = Num(environment.RelativeHumidityFrac) * 100.0;
        SolarRadiationWPerM2 = Num(environment.SolarRadiationWPerM2.WPerM2());
        LocalWindCompassFrom = hasDynamicWeather
            ? RockiesWindField.FormatCompassFrom(localWind.WindXMps, localWind.WindZMps)
            : "";
        LocalWindCharacterText = hasDynamicWeather
            ? FormatLocalWindCharacter(localWind.Character)
            : "";
        WindTurbulencePct = hasDynamicWeather
            ? Num(microShelter.TurbulenceIntensityFrac) * 100.0
            : AmbientTurbulenceBaselinePct;
        MicroShelterTag = hasDynamicWeather
            ? FormatMicroShelterTag(microShelter, localWind)
            : "";
    }

    private void PopulateClockAndEvents(TerrainWorld world)
    {
        HourOfDay phase = world.HourOfDay;
        double elapsedSec = Num(world.State.ElapsedSeconds.Seconds());
        double totalWorldSec = elapsedSec + Num(world.State.PendingSeconds.Seconds());
        double startHour = Num(world.Clock.StartHourOfDay.Hours()) % 24.0;
        if (startHour < 0.0) startHour += 24.0;

        ClockTime = phase.ToClockText();
        DayNumber = totalWorldSec <= 0.0
            ? 1
            : 1 + (int)Math.Floor((startHour * 3600.0 + totalWorldSec) / 86400.0);
        HourOfDayHours = Num(phase.Hours());
        ElapsedWorldSeconds = elapsedSec;
        RecentEvents = BuildRecentEvents(world.Events);
    }

    private void PopulateBody(TerrainWorld world, Meter elevAsl)
    {
        Body bodyModel = world.Body;
        BodyState body = bodyModel.State;
        BodyStatus status = bodyModel.GetStatus();
        HourOfDay phase = world.HourOfDay;
        EnvironmentState environment = world.Environment;
        LoadKg handCarryKg = world.HandCarryKg;
        LoadKg packKg = world.PackKg;

        bool isCarrying = handCarryKg > CarryEpsilonKg;
        bool isExerting = !world.IsSleeping
            && !world.IsResting
            && string.IsNullOrEmpty(world.RefusalReason)
            && (world.ActivityKind == TerrainActivityKind.Moving || isCarrying);
        PowerW effortWatts = isExerting
            ? (world.LastTick?.EffortWatts ?? PowerW.Zero)
            : PowerW.Zero;
        ActClass actClass = isCarrying ? ActClass.HandCarry : ActClass.Locomotion;
        GroupTriple<PowerW> watts = BodyState.SplitWattsTriple(effortWatts, actClass, handCarryKg);

        int exhaustedCount = 0;
        foreach (MuscleGroup group in body.Groups)
            if (group.Exhausted)
                exhaustedCount++;

        IsOutOfFuel = status.OutOfFuel;
        MuscleGlycogenPct = Num(body.GlycogenStorePct.Percent());
        LegsReserveCapPct = Num(body.CeilingPct(GroupKind.Legs).Percent());
        MuscleDamagePct = Num(body.MuscleDamagePct.Percent());
        StomachFoodKcal = Num(body.FoodOnBoardKcal.Kcal());
        HungerText = status.Hunger ?? "";
        BodyMassKg = Num(body.BodyMassKg.Kg());
        BodyFatKg = Num(body.Nutrition.FatMassKg.Kg());
        LeanMassKg = Num(body.Nutrition.LeanMassKg.Kg());
        LiverGlycogenPct = Num(body.Nutrition.LiverGlycogenPct.Percent());
        StomachCarbKcal = Num(body.Nutrition.StomachCarbKcal.Kcal());
        StomachFatKcal = Num(body.Nutrition.StomachFatKcal.Kcal());
        StomachProteinKcal = Num(body.Nutrition.StomachProteinKcal.Kcal());
        CumulativeIntakeKcal = Num(body.Nutrition.CumulativeIntakeKcal.Kcal());
        CumulativeBurnKcal = Num(body.Nutrition.CumulativeBurnKcal.Kcal());
        WalkedSinceSleepHours = Num(body.WalkedSinceSleepHours.Hours());

        HeartRateBpm = Num(body.Cardio.HeartRateBpm.PerMin());
        BreathingRateBreathsPerMin = Num(body.Cardio.BreathingRateBreathsPerMin.BreathsPerMin());
        TunnelVisionPct = Num(body.Cardio.TunnelVisionFrac) * 100.0;
        MaxAerobicPowerWatts = Num(body.EffectiveVo2maxWattsAt(elevAsl).W());
        BloodVolumePct = Num(body.Hydration.PlasmaVolumeFrac) * 100.0;
        VitalStatusName = status.VitalStatus.ToString();
        VitalWarning = status.VitalWarning;

        CoreTempC = Num(body.Thermal.CoreTempC.Celsius());
        SkinTempC = Num(body.Thermal.SkinTempC.Celsius());
        ClothingDryClo = Num(body.Clothing.DryInsulationClo.InsulationClo());
        ClothingEffectiveClo = Num(ThermalState.EffectiveInsulationNow(
            body.Clothing, environment, world.CreditedSpeedMps, world.IsSleeping).InsulationClo());
        ClothingWindproofPct = Num(body.Clothing.WindproofFrac) * 100.0;
        ClothingWaterproofPct = Num(body.Clothing.WaterproofFrac) * 100.0;
        ClothingWetnessPct = Num(body.Clothing.WetnessFrac) * 100.0;
        ShiveringWatts = Num(body.Thermal.LastShiveringWatts.W());
        SweatRateLPerHour = Num(body.Thermal.LastSweatRateLPerHour.LitersPerHour());
        MetabolicHeatWatts = Num(body.Thermal.LastMetabolicHeatWatts.W());
        DryHeatLossWatts = Num(body.Thermal.LastDryHeatLossWatts.W());
        EvapHeatLossWatts = Num(body.Thermal.LastEvapHeatLossWatts.W());
        RespHeatLossWatts = Num(body.Thermal.LastRespHeatLossWatts.W());
        ThermalFelt = status.ThermalFelt ?? "";

        TotalBodyWaterLiters = Num(body.Hydration.TotalBodyWaterL.Liters());
        DehydrationPct = Num(body.Hydration.DehydrationPct.Points());
        BloodSodiumMmolPerLiter = Num(body.Hydration.PlasmaSodiumMmolL.MmolPerL());
        StomachWaterLiters = Num(body.Hydration.GutWaterL.Liters());
        HydrationFelt = status.HydrationFelt ?? "";
        CardioFelt = status.CardioFelt ?? "";

        LegsReservePct = Num(body.ReserveLegsPct.Percent());
        LegsStrengthPct = Num(body.StrengthLevelLegsPct.Percent());
        LegsEffortWatts = Num(watts.Legs.W());
        LegsLimitWatts = Num(body.GroupLimitWattsNow(GroupKind.Legs, phase, elevAsl).W());
        LegsFelt = bodyModel.LegsFeltLine(includeBreath: false);

        ArmsReservePct = Num(body.ReserveArmsPct.Percent());
        ArmsStrengthPct = Num(body.StrengthLevelArmsPct.Percent());
        ArmsEffortWatts = Num(watts.Arms.W());
        ArmsLimitWatts = Num(body.GroupLimitWattsNow(GroupKind.Arms, phase, elevAsl).W());
        ArmsFelt = status.ArmsFelt;

        BackReservePct = Num(body.ReserveBackPct.Percent());
        BackStrengthPct = Num(body.StrengthLevelBackPct.Percent());
        BackEffortWatts = Num(watts.Back.W());
        BackLimitWatts = Num(body.GroupLimitWattsNow(GroupKind.Back, phase, elevAsl).W());
        BackFelt = status.BackFelt;

        HeaviestOneHandCarryKg = Num(status.HeaviestOneHandCarryKg.Kg());
        ExhaustedMuscleGroupCount = exhaustedCount;
        IsCarryingInHands = isCarrying;
        PackKg = Num(packKg.Kg());
    }

    private static IReadOnlyList<string> BuildRecentEvents(IReadOnlyList<WorldEvent> events)
    {
        int eventCount = events.Count;
        if (eventCount == 0)
            return Array.Empty<string>();

        int startIndex = eventCount > 5 ? eventCount - 5 : 0;
        var recent = new List<string>(eventCount - startIndex);
        for (int i = startIndex; i < eventCount; i++)
        {
            var (evAtSeconds, evWhat) = events[i];
            double evSec = Num(evAtSeconds.Seconds());
            int mins = (int)Math.Floor(evSec / 60.0);
            int hrs = mins / 60;
            int remMins = mins % 60;
            recent.Add(FormattableString.Invariant($"+{hrs:00}:{remMins:00}  {evWhat}"));
        }
        return recent;
    }

    private static string FormatLocalWindCharacter(LocalWindCharacter character) => character switch
    {
        LocalWindCharacter.Valley => "valley",
        LocalWindCharacter.Ridge => "ridge",
        LocalWindCharacter.Lee => "lee",
        LocalWindCharacter.Upslope => "upslope breeze",
        LocalWindCharacter.Downslope => "downslope breeze",
        LocalWindCharacter.Sheltered => "sheltered",
        _ => "",
    };

    private static string FormatMicroShelterTag(
        MicroShelterSample micro, LocalWindSample localWind)
    {
        string windState;
        if (micro.IsInLeePocket && micro.IsInWrapAroundJet)
        {
            windState = micro.EffectiveConvectiveWindMps > localWind.SpeedMps
                ? "corner gust"
                : "wind shelter";
        }
        else if (micro.IsInLeePocket)
        {
            windState = "wind shelter";
        }
        else if (micro.IsInWrapAroundJet)
        {
            windState = "corner gust";
        }
        else
        {
            windState = "";
        }

        if (micro.IsShadedByObstacle)
            return windState.Length > 0 ? $"{windState} · shaded" : "shaded";

        return windState.Length > 0 ? windState : "open";
    }

    /// <summary>Extracts a fraction's display double at the WalkSim shell boundary.</summary>
    private static double Num(Fraction quantity) => quantity.ToDisplayDouble();
}
