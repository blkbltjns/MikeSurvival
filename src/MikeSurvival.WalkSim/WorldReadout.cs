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

    /// <summary>How high the grades have taken the ground, in metres.</summary>
    public double ElevationMeters { get; private set; }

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

    /// <summary>Groups exhausted, or holding the pace cap the exhaustion
    /// latch armed.</summary>
    public int CappedCount { get; private set; }

    /// <summary>Whether the hands are full.</summary>
    public bool Carrying { get; private set; }

    /// <summary>Reads the world and the body once, for this frame.</summary>
    public static WorldReadout Read(World world, LoadKg HandCarryKg)
    {
        BodyState Body = world.Body.State;
        Snapshot? LastSnapshot = world.LastTick;
        PowerW EffortWatts = LastSnapshot?.EffortWatts ?? PowerW.Zero;
        bool Moving = world.CurrentActivity.Moves
            && world.CreditedSpeedMps.Value > 1e-6;
        ActClass Class = HandCarryKg.Value > 1e-6 && Moving
            ? ActClass.HandCarry : ActClass.Locomotion;
        PowerW[] Watts = BodyState.SplitWatts(EffortWatts, Class);

        int Capped = 0;
        foreach (MuscleGroup Group in Body.Groups)
            if (Group.Exhausted || Group.PaceCapHeld)
                Capped++;

        Meter Position = world.PositionMeters;
        int Direction = world.State.Direction;

        return new WorldReadout
        {
            ClockTime = FormatHours(world.HourOfDay),
            CurrentActivityText = world.CurrentActivity.Describe(),
            CreditedPaceKmh = world.CreditedSpeedMps.Value * 3.6,
            AskedPaceMps = world.CurrentActivity.AskedPaceMps.Value,
            ActualGradePct = world.Route.GradeFacing(
                world.State.PositionMeters, Direction).Value,
            LiveGradePct = world.Route.GradeFacing(Position, Direction).Value,
            SurfaceName = world.Route.SurfaceAt(Position),
            PositionMeters = Position.Value,
            ElevationMeters = world.Route.ElevationAt(Position).Value,
            DistanceToRouteEndMeters = world.DistanceToRouteEndMeters.Value,
            OdometerMeters = world.State.OdometerMeters.Value,
            ElapsedWorldSeconds = world.State.ElapsedSeconds.Value,
            TotalRouteMeters = world.Route.TotalMeters.Value,
            OutOfFuel = Body.GlycogenStorePct.Value <= Energy.OutOfFuelFloorPct.Value,
            RefusalReason = world.RefusalReason,
            GlycogenPct = Body.GlycogenStorePct.Value,
            CeilingPct = Body.CeilingPct(GroupKind.Legs).Value,
            EimdPct = Body.EimdPct.Value,
            LegsPct = Body.ReserveLegsPct.Value,
            LegsWatts = Watts[0].Value,
            LegsLimitWatts = Energy.GroupLimitWatts[GroupKind.Legs].Value,
            ArmsPct = Body.ReserveArmsPct.Value,
            ArmsWatts = Watts[1].Value,
            ArmsLimitWatts = Energy.GroupLimitWatts[GroupKind.Arms].Value,
            BackPct = Body.ReserveBackPct.Value,
            BackWatts = Watts[2].Value,
            BackLimitWatts = Energy.GroupLimitWatts[GroupKind.Back].Value,
            LegsStrengthPct = Body.StrengthLevelLegsPct.Value,
            CappedCount = Capped,
            Carrying = HandCarryKg.Value > 1e-6,
        };
    }

    /// <summary>The timeline's clock label, hour and minute.</summary>
    private static string FormatHours(HourOfDay hourOfDay)
    {
        int Hour = (int)System.Math.Floor(hourOfDay.Value) % 24;
        int Minute = (int)System.Math.Round(
            (hourOfDay.Value - System.Math.Floor(hourOfDay.Value)) * 60.0);
        if (Minute == 60)
        {
            Minute = 0;
            Hour = (Hour + 1) % 24;
        }
        return $"{Hour:00}:{Minute:00}";
    }
}
