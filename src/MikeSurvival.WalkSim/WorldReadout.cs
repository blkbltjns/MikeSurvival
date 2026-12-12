using System.Collections.Generic;
using MikeSurvival.Model;

namespace MikeSurvival.WalkSim;

/// <summary>
/// The dev walk's read model: everything the HUD and the session log show,
/// read off the world and the body at the moment of display and rebuilt
/// every frame.
/// </summary>
public sealed class WorldReadout
{
    private WorldReadout()
    {
    }

    /// <summary>The in-world clock as the timeline prints it, hour and
    /// minute.</summary>
    public string ClockTime { get; private set; } = "";

    /// <summary>1-based simulation day count.</summary>
    public int DayNumber { get; private set; } = 1;

    /// <summary>The clock's phase as a plain hour of the day, which is what
    /// the shell's light reads.</summary>
    public double HourOfDay { get; private set; }

    /// <summary>What the survivor is doing, in the activity's own words.</summary>
    public string CurrentActivityText { get; private set; } = "";

    /// <summary>The pace the body was credited, in km/h.</summary>
    public double CreditedPaceKmh { get; private set; }

    /// <summary>The pace the activity asked for, before the caps.</summary>
    public double AskedPaceMps { get; private set; }

    /// <summary>The grade the body actually moved on, at the step's position
    /// and signed for the direction of travel.</summary>
    public double ActualGradePct { get; private set; }

    /// <summary>The grade underfoot right now, at the read position.</summary>
    public double LiveGradePct { get; private set; }

    /// <summary>The surface underfoot right now.</summary>
    public string SurfaceName { get; private set; } = "";

    /// <summary>Where the survivor is on the route, in metres.</summary>
    public double PositionMeters { get; private set; }

    /// <summary>East-west coordinate in a 3D terrain world, in metres.</summary>
    public double PositionXMeters { get; private set; }

    /// <summary>North-south coordinate in a 3D terrain world, in metres.</summary>
    public double PositionZMeters { get; private set; }

    /// <summary>Facing yaw in radians in a 3D terrain world (0 = north / -Z).</summary>
    public double HeadingRadians { get; private set; }

    /// <summary>True when read from a 3D <see cref="TerrainWorld"/>.</summary>
    public bool IsTerrainWorld { get; private set; }

    /// <summary>Compass slope aspect at current position ("north-facing", "level", etc.).</summary>
    public string AspectText { get; private set; } = "";

    /// <summary>Number of committed cells in the world cell store.</summary>
    public int CommittedCellCount { get; private set; }

    /// <summary>Current cell coordinate label, e.g. "(0, -1)".</summary>
    public string CellLabel { get; private set; } = "";

    /// <summary>How high the grades have taken the ground, in metres.</summary>
    public double ElevationMeters { get; private set; }

    /// <summary>Colorado Front Range effective elevation above sea level, in metres.</summary>
    public double ElevationAslMeters { get; private set; }

    /// <summary>Local station barometric pressure at current elevation, in kPa.</summary>
    public double StationPressureKpa { get; private set; } = 101.325;

    /// <summary>Local topographic wind east component (+X), in m/s.</summary>
    public double LocalWindXMps { get; private set; }

    /// <summary>Local topographic wind south component (+Z), in m/s.</summary>
    public double LocalWindZMps { get; private set; }

    /// <summary>Compass azimuth toward which local wind blows, in radians [0, 2pi).</summary>
    public double LocalWindAzimuthRad { get; private set; }

    /// <summary>16-point meteorological compass direction FROM which local wind blows (e.g. "WNW").</summary>
    public string LocalWindCompassFrom { get; private set; } = "";

    /// <summary>Local wind character label ("ridge", "lee", "anabatic", "katabatic", "sheltered", "valley").</summary>
    public string LocalWindCharacterText { get; private set; } = "";

    /// <summary>Obstacle-perturbed effective convective wind speed, in m/s.</summary>
    public double MicroWindSpeedMps { get; private set; }

    /// <summary>Local wind turbulence intensity percentage (12% open baseline up to 58% in wakes).</summary>
    public double WindTurbulencePct { get; private set; }

    /// <summary>Concise micro-shelter state tag ("lee pocket", "wrap jet", "shaded", "open", or combined).</summary>
    public string MicroShelterTag { get; private set; } = "";

    /// <summary>How much route is left in the direction of travel.</summary>
    public double DistanceToRouteEndMeters { get; private set; }

    /// <summary>The distance walked, either direction.</summary>
    public double OdometerMeters { get; private set; }

    /// <summary>World seconds advanced since the world began.</summary>
    public double ElapsedWorldSeconds { get; private set; }

    /// <summary>The route's whole length, for drawing the strip.</summary>
    public double TotalRouteMeters { get; private set; }

    /// <summary>Whether the fuel is at or below the out-of-fuel floor.</summary>
    public bool OutOfFuel { get; private set; }

    /// <summary>The reason the current activity's act was refused, in plain
    /// words — empty when nothing was refused.</summary>
    public string RefusalReason { get; private set; } = "";

    public double GlycogenPct { get; private set; }
    public double CeilingPct { get; private set; }
    public double EimdPct { get; private set; }

    public double FoodOnBoardKcal { get; private set; }
    public bool AmbientFed { get; private set; }
    public bool AmbientHydration { get; private set; }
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
    public double WalkedHoursSinceSleep { get; private set; }

    public double HeartRateBpm { get; private set; }
    public double BreathingRateBpm { get; private set; }
    public double TunnelVisionFrac { get; private set; }
    public double EffectiveVo2maxWatts { get; private set; }
    public double PlasmaVolumePct { get; private set; }
    public string VitalStatusName { get; private set; } = "Normal";

    public double CoreTempC { get; private set; }
    public double SkinTempC { get; private set; }
    public double AmbientTempC { get; private set; }
    public double WindSpeedMps { get; private set; }
    public double RelativeHumidityPct { get; private set; }
    public double SolarRadiationWPerM2 { get; private set; }
    public double PrecipitationPct { get; private set; }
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

    public double TotalBodyWaterL { get; private set; }
    public double DehydrationPct { get; private set; }
    public double PlasmaSodiumMmolL { get; private set; }
    public double GutWaterL { get; private set; }

    public string ThermalFelt { get; private set; } = "";
    public string HydrationFelt { get; private set; } = "";
    public string CardioFelt { get; private set; } = "";
    public string VitalWarning { get; private set; } = "";

    public double LegsPct { get; private set; }
    public double LegsWatts { get; private set; }
    public double LegsLimitWatts { get; private set; }

    public double ArmsPct { get; private set; }
    public double ArmsWatts { get; private set; }
    public double ArmsLimitWatts { get; private set; }

    public double BackPct { get; private set; }
    public double BackWatts { get; private set; }
    public double BackLimitWatts { get; private set; }

    public double LegsStrengthPct { get; private set; }
    public double ArmsStrengthPct { get; private set; }
    public double BackStrengthPct { get; private set; }

    public string LegsFelt { get; private set; } = "";
    public string ArmsFelt { get; private set; } = "";
    public string BackFelt { get; private set; } = "";
    public double HeaviestOneHandCarryKg { get; private set; }

    /// <summary>Muscle groups at or below the exhaustion threshold.</summary>
    public int CappedCount { get; private set; }

    /// <summary>Whether the hands are full.</summary>
    public bool Carrying { get; private set; }

    /// <summary>Backpack load in kg.</summary>
    public double PackKg { get; private set; }

    /// <summary>Whether the current activity is sleep or deliberate rest.</summary>
    public bool IsSleeping { get; private set; }
    public bool IsResting { get; private set; }

    /// <summary>Most recent world events, newest last.</summary>
    public IReadOnlyList<string> RecentEvents { get; private set; } = System.Array.Empty<string>();

    /// <summary>Reads the world and the body once, for this frame.</summary>
    public static WorldReadout Read(World world, LoadKg HandCarryKg)
        => Read(world, HandCarryKg,
            world.CurrentActivity is Locomotion locomoting
                ? locomoting.PackKg : LoadKg.Zero);

    /// <summary>Reads the world and the body once, for this frame, with an
    /// explicit pack load (for standing/resting while wearing a pack).</summary>
    public static WorldReadout Read(World world, LoadKg HandCarryKg, LoadKg PackKg)
    {
        bool Moving = world.CurrentActivity.Moves
            && world.CreditedSpeedMps.Mps() > Fraction.Of(1e-6);
        Meter Position = world.PositionMeters;
        int Direction = world.State.Direction;

        var readout = new WorldReadout
        {
            CurrentActivityText = world.CurrentActivity.Describe(),
            AskedPaceMps = Num(world.CurrentActivity.AskedPaceMps.Mps()),
            ActualGradePct = Num(world.Route.GradeFacing(
                world.State.PositionMeters, Direction).Percent()),
            LiveGradePct = Num(world.Route.GradeFacing(
                Position, Direction).Percent()),
            SurfaceName = world.Route.SurfaceAt(Position),
            PositionMeters = Num(Position.Meters()),
            ElevationMeters = Num(world.Route.ElevationAt(Position).Meters()),
            ElevationAslMeters = Num(world.Route.ElevationAt(Position).Meters()),
            StationPressureKpa = Num(world.Environment.StationPressureKpa.Kpa()),
            DistanceToRouteEndMeters = Num(
                world.DistanceToRouteEndMeters.Meters()),
            OdometerMeters = Num(world.State.OdometerMeters.Meters()),
            TotalRouteMeters = Num(world.Route.TotalMeters.Meters()),
            MicroWindSpeedMps = Num(world.Environment.WindSpeedMps.Mps()),
            WindTurbulencePct = 12.0,
        };
        readout.PopulateBodyAndEvents(
            world.Body, HandCarryKg, PackKg, Moving, world.LastTick,
            world.HourOfDay, world.State.ElapsedSeconds,
            world.FoodFraction, world.AmbientHydration, world.Environment,
            world.CreditedSpeedMps, world.RefusalReason, world.Events,
            world.CurrentActivity is SleepingUntil,
            world.CurrentActivity is RestingUntil);
        return readout;
    }

    /// <summary>Reads a 3D terrain world and its body once, for this frame.</summary>
    public static WorldReadout Read(TerrainWorld world, LoadKg HandCarryKg, LoadKg PackKg)
    {
        bool Moving = world.Moves
            && world.CreditedSpeedMps.Mps() > Fraction.Of(1e-6);
        (Meter PosX, Meter PosZ) = world.ProjectedPositionMeters;
        double projectedOdom = Num(world.ProjectedOdometerMeters.Meters());
        CellCoord cellCoord = CellCoord.FromWorld(PosX, PosZ);
        Meter elevLocal = world.Terrain.ElevationAt(PosX, PosZ);
        Meter elevAsl = world.Terrain.Geology.SampleEffectiveAslMeters(elevLocal);
        LocalWindSample localWind = world.CurrentLocalWind;
        MicroShelterSample microShelter = world.CurrentMicroShelter;

        var readout = new WorldReadout
        {
            IsTerrainWorld = true,
            AspectText = world.Terrain.AspectAt(PosX, PosZ),
            CommittedCellCount = world.Cells.CommittedCount,
            CellLabel = $"({cellCoord.CellX},{cellCoord.CellZ})",
            CurrentActivityText = world.DescribeActivity(),
            AskedPaceMps = Num(world.AskedPaceMps.Mps()),
            ActualGradePct = Num(world.ActualGradePct.Percent()),
            LiveGradePct = Num(world.LiveGradePct.Percent()),
            SurfaceName = world.Terrain.SurfaceAt(PosX, PosZ),
            PositionMeters = projectedOdom,
            PositionXMeters = Num(PosX.Meters()),
            PositionZMeters = Num(PosZ.Meters()),
            HeadingRadians = Num(world.State.HeadingRadians),
            ElevationMeters = Num(elevLocal.Meters()),
            ElevationAslMeters = Num(elevAsl.Meters()),
            StationPressureKpa = world.UseDynamicWeather
                ? Num(world.Environment.StationPressureKpa.Kpa())
                : Num(EnvironmentState.StandardBarometricPressureAtAsl(elevAsl).Kpa()),
            LocalWindXMps = Num(localWind.WindXMps.Mps()),
            LocalWindZMps = Num(localWind.WindZMps.Mps()),
            LocalWindAzimuthRad = Num(localWind.WindAzimuthRad.Radians()),
            LocalWindCompassFrom = world.UseDynamicWeather
                ? RockiesWindField.FormatCompassFrom(localWind.WindXMps, localWind.WindZMps)
                : "",
            LocalWindCharacterText = world.UseDynamicWeather
                ? localWind.Character.ToString().ToLowerInvariant()
                : "",
            MicroWindSpeedMps = world.UseDynamicWeather
                ? Num(microShelter.EffectiveConvectiveWindMps.Mps())
                : Num(world.Environment.WindSpeedMps.Mps()),
            WindTurbulencePct = world.UseDynamicWeather
                ? Num(microShelter.TurbulenceIntensityFrac) * 100.0
                : 12.0,
            MicroShelterTag = world.UseDynamicWeather
                ? FormatMicroShelterTag(microShelter)
                : "",
            DistanceToRouteEndMeters = 0.0,
            OdometerMeters = projectedOdom,
            TotalRouteMeters = 0.0,
        };
        readout.PopulateBodyAndEvents(
            world.Body, HandCarryKg, PackKg, Moving, world.LastTick,
            world.HourOfDay, world.State.ElapsedSeconds,
            world.FoodFraction, world.AmbientHydration, world.Environment,
            world.CreditedSpeedMps, world.RefusalReason, world.Events,
            world.IsSleeping, world.IsResting);
        return readout;
    }

    private void PopulateBodyAndEvents(
        Body bodyModel,
        LoadKg handCarryKg,
        LoadKg packKg,
        bool moving,
        Snapshot? lastSnapshot,
        HourOfDay phase,
        WorldSeconds elapsedSeconds,
        FoodFraction foodFraction,
        bool ambientHydration,
        EnvironmentState environment,
        SpeedMps creditedSpeedMps,
        string refusalReason,
        IReadOnlyList<WorldEvent> events,
        bool isSleeping,
        bool isResting)
    {
        BodyState Body = bodyModel.State;
        BodyStatus Status = bodyModel.GetStatus();
        PowerW EffortWatts = lastSnapshot?.EffortWatts ?? PowerW.Zero;
        ActClass Class = Num(handCarryKg.Kg()) > 1e-6 && moving
            ? ActClass.HandCarry : ActClass.Locomotion;
        PowerW[] Watts = BodyState.SplitWatts(EffortWatts, Class);

        int Capped = 0;
        foreach (MuscleGroup Group in Body.Groups)
            if (Group.Exhausted)
                Capped++;

        double ElapsedSec = Num(elapsedSeconds.Seconds());
        var Recent = new List<string>();
        int EventCount = events.Count;
        int StartIndex = EventCount > 5 ? EventCount - 5 : 0;
        for (int i = StartIndex; i < EventCount; i++)
        {
            WorldEvent Ev = events[i];
            double EvSec = Num(Ev.At.Seconds());
            int Mins = (int)System.Math.Floor(EvSec / 60.0);
            int Hrs = Mins / 60;
            int RemMins = Mins % 60;
            Recent.Add($"+{Hrs:00}:{RemMins:00}  {Ev.What}");
        }

        ClockTime = FormatHours(phase);
        DayNumber = 1 + (int)System.Math.Floor(ElapsedSec / 86400.0);
        HourOfDay = Num(phase.Hours());
        CreditedPaceKmh = Num(creditedSpeedMps.Kmh());
        ElapsedWorldSeconds = ElapsedSec;
        OutOfFuel = Status.OutOfFuel;
        RefusalReason = refusalReason;
        GlycogenPct = Num(Body.GlycogenStorePct.Percent());
        CeilingPct = Num(Body.CeilingPct(GroupKind.Legs).Percent());
        EimdPct = Num(Body.EimdPct.Percent());
        FoodOnBoardKcal = Num(Body.FoodOnBoardKcal.Kcal());
        AmbientFed = BodyState.FuelFactor(foodFraction) > RateScaleFraction.Zero;
        AmbientHydration = ambientHydration;
        HungerText = Status.Hunger ?? "";
        BodyMassKg = Num(Body.BodyMassKg.Kg());
        BodyFatKg = Num(Body.Nutrition.FatMassKg.Kg());
        LeanMassKg = Num(Body.Nutrition.LeanMassKg.Kg());
        LiverGlycogenPct = Num(Body.Nutrition.LiverGlycogenPct);
        StomachCarbKcal = Num(Body.Nutrition.StomachCarbKcal.Kcal());
        StomachFatKcal = Num(Body.Nutrition.StomachFatKcal.Kcal());
        StomachProteinKcal = Num(Body.Nutrition.StomachProteinKcal.Kcal());
        CumulativeIntakeKcal = Num(Body.Nutrition.CumulativeIntakeKcal.Kcal());
        CumulativeBurnKcal = Num(Body.Nutrition.CumulativeBurnKcal.Kcal());
        WalkedHoursSinceSleep = Num(Body.WalkedHoursSinceSleep.Hours());
        HeartRateBpm = Num(Body.Cardio.HeartRateBpm.PerMin());
        BreathingRateBpm = Num(Body.Cardio.BreathingRateBpm.PerMin());
        TunnelVisionFrac = Num(Body.Cardio.TunnelVisionFrac);
        EffectiveVo2maxWatts = Num(Body.EffectiveVo2maxWatts.W());
        PlasmaVolumePct = Num(Body.Hydration.PlasmaVolumeFrac) * 100.0;
        VitalStatusName = Status.VitalStatus.ToString();
        CoreTempC = Num(Body.Thermal.CoreTempC.Celsius());
        SkinTempC = Num(Body.Thermal.SkinTempC.Celsius());
        AmbientTempC = Num(environment.AmbientTempC.Celsius());
        WindSpeedMps = Num(environment.WindSpeedMps.Mps());
        RelativeHumidityPct = Num(environment.RelativeHumidityFrac) * 100.0;
        SolarRadiationWPerM2 = Num(environment.SolarRadiationWPerM2);
        PrecipitationPct = Num(environment.PrecipitationFrac) * 100.0;
        ClothingDryClo = Num(Body.Clothing.DryInsulationClo);
        ClothingEffectiveClo = Num(Body.Clothing.EffectiveClo(
            SpeedMps.Mps(environment.WindSpeedMps.Mps()
                + Fraction.Of(0.75) * creditedSpeedMps.Mps())));
        ClothingWindproofPct = Num(Body.Clothing.WindproofFrac) * 100.0;
        ClothingWaterproofPct = Num(Body.Clothing.WaterproofFrac) * 100.0;
        ClothingWetnessPct = Num(Body.Clothing.WetnessFrac) * 100.0;
        ShiveringWatts = Num(Body.Thermal.LastShiveringWatts.W());
        SweatRateLPerHour = Num(Body.Thermal.LastSweatRateLPerHour);
        MetabolicHeatWatts = Num(Body.Thermal.LastMetabolicHeatWatts.W());
        DryHeatLossWatts = Num(Body.Thermal.LastDryHeatLossWatts.W());
        EvapHeatLossWatts = Num(Body.Thermal.LastEvapHeatLossWatts.W());
        RespHeatLossWatts = Num(Body.Thermal.LastRespHeatLossWatts.W());
        TotalBodyWaterL = Num(Body.Hydration.TotalBodyWaterL.Litres());
        DehydrationPct = Num(Body.Hydration.DehydrationPct);
        PlasmaSodiumMmolL = Num(Body.Hydration.PlasmaSodiumMmolL.MmolPerL());
        GutWaterL = Num(Body.Hydration.GutWaterL.Litres());
        ThermalFelt = Status.ThermalFelt ?? "";
        HydrationFelt = Status.HydrationFelt ?? "";
        CardioFelt = Status.CardioFelt ?? "";
        VitalWarning = Status.VitalWarning;
        LegsPct = Num(Body.ReserveLegsPct.Percent());
        LegsWatts = Num(Watts[0].W());
        LegsLimitWatts = Num(Body.GroupLimitWattsNow(GroupKind.Legs, phase).W());
        ArmsPct = Num(Body.ReserveArmsPct.Percent());
        ArmsWatts = Num(Watts[1].W());
        ArmsLimitWatts = Num(Body.GroupLimitWattsNow(GroupKind.Arms, phase).W());
        BackPct = Num(Body.ReserveBackPct.Percent());
        BackWatts = Num(Watts[2].W());
        BackLimitWatts = Num(Body.GroupLimitWattsNow(GroupKind.Back, phase).W());
        LegsStrengthPct = Num(Body.StrengthLevelLegsPct.Percent());
        ArmsStrengthPct = Num(Body.StrengthLevelArmsPct.Percent());
        BackStrengthPct = Num(Body.StrengthLevelBackPct.Percent());
        LegsFelt = Status.LegsFelt;
        ArmsFelt = Status.ArmsFelt;
        BackFelt = Status.BackFelt;
        HeaviestOneHandCarryKg = Num(Status.HeaviestOneHandCarryKg.Kg());
        CappedCount = Capped;
        Carrying = Num(handCarryKg.Kg()) > 1e-6;
        PackKg = Num(packKg.Kg());
        IsSleeping = isSleeping;
        IsResting = isResting;
        RecentEvents = Recent;
    }

    private static string FormatMicroShelterTag(MicroShelterSample micro)
    {
        string windState = micro.IsInLeePocket
            ? "lee pocket"
            : micro.IsInWrapAroundJet ? "wrap jet" : "";

        if (micro.IsShadedByObstacle)
            return windState.Length > 0 ? $"{windState} · shaded" : "shaded";

        return windState.Length > 0 ? windState : "open";
    }

    /// <summary>Extracts a fraction's number through its display readout door,
    /// for the plain-double fields the shell renders.</summary>
    private static double Num(Fraction quantity) => quantity.ToDisplayDouble();

    /// <summary>The timeline's clock label, hour and minute.</summary>
    private static string FormatHours(HourOfDay hourOfDay)
    {
        double Hours = Num(hourOfDay.Hours());
        int Hour = (int)System.Math.Floor(Hours) % 24;
        int Minute = (int)System.Math.Round(
            (Hours - System.Math.Floor(Hours)) * 60.0);
        if (Minute == 60)
        {
            Minute = 0;
            Hour = (Hour + 1) % 24;
        }
        return $"{Hour:00}:{Minute:00}";
    }
}
