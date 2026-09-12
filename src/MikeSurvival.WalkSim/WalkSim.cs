using System;
using MikeSurvival.Model;

namespace MikeSurvival.WalkSim;

/// <summary>The pace presets behind keys 1-5, in metres per second. Stand
/// and shuffle bracket the walk; brisk is the timeline's 6.5 km/h march pace;
/// fast-march sits beyond the Pandolf envelope, where the run curve starts
/// winning.</summary>
public static class PacePresetsMps
{
    public const double Stand = 0.0;
    public const double Shuffle = 1.0;
    public const double Walk = 1.4;
    public const double Brisk = 1.8;
    public const double FastMarch = 2.4;

    /// <summary>The presets in HUD order, name and speed.</summary>
    public static readonly (string Name, double SpeedMps)[] Ordered =
    {
        ("stand", Stand),
        ("shuffle", Shuffle),
        ("walk", Walk),
        ("brisk", Brisk),
        ("fast-march", FastMarch),
    };
}

/// <summary>The dev walk playground's bridge between a moving character and
/// the body model. It owns the character's <see cref="BodyState"/> and the
/// <see cref="WorldClock"/>, takes the survivor's intent — a target pace, the
/// one-hand carry toggle, the grade of the ground under the character — and
/// steps the model the way the harness's timeline scenario steps it: one
/// world-clock minute per step, awake, with the hour stamped after the clock
/// advances. The act an intent maps to is the timeline's own mapping:
/// walking bills <see cref="ActKind.Walk"/> on the legs (the grade chooses
/// between the level and steep-ground rows), carrying the 20 kg one-hand can
/// adds <see cref="ActKind.OneHandCarry"/> on the arms — also while standing
/// with it, a sustained hold — and standing otherwise bills nothing. The
/// surface is "road", the timeline's own surface, which the model reads as
/// its neutral fallback (factor 1.0, uncapped pace).</summary>
public sealed class WalkSimulator
{
    /// <summary>The one-hand water can, the timeline's carry act.</summary>
    public const double CarryKg = 20.0;

    private const string SurfaceName = "road";

    private readonly BodyState _body = new BodyState();
    private readonly WorldClock _clock = new WorldClock(6.0);
    private double _targetSpeedMps = 0.0;
    private double _gradePct = 0.0;
    private bool _carrying = false;
    private SimSnapshot _latest;

    public WalkSimulator()
    {
        _latest = SnapshotFor(0.0, 0.0, false);
    }

    public BodyState Body => _body;

    public WorldClock Clock => _clock;

    /// <summary>The pace the survivor asked for, in m/s.</summary>
    public double TargetSpeedMps => _targetSpeedMps;

    /// <summary>The grade fed to the model, in percent.</summary>
    public double GradePct => _gradePct;

    /// <summary>Whether the 20 kg one-hand can is being carried.</summary>
    public bool Carrying => _carrying;

    /// <summary>The most recent step's read model; before the first step, the
    /// fresh body at 06:00.</summary>
    public SimSnapshot Latest => _latest;

    /// <summary>Sets the pace the survivor is asking for, in m/s.</summary>
    public void SetTargetSpeedMps(double SpeedMps)
        => _targetSpeedMps = Math.Max(0.0, SpeedMps);

    /// <summary>Sets the grade of the ground under the character, in percent,
    /// positive uphill in the direction of travel.</summary>
    public void SetGradePct(double GradePctValue)
        => _gradePct = GradePctValue;

    /// <summary>Picks the 20 kg one-hand can up or puts it down.</summary>
    public void ToggleCarry() => _carrying = !_carrying;

    /// <summary>Advances one world-clock minute — the harness timeline's step,
    /// and the smallest step that keeps the 45-second fast refill pool honest —
    /// and returns the fresh read model. Awake only: the playground has no
    /// sleep, so a world-clock minute is a real minute on the world clock.</summary>
    public SimSnapshot Step()
    {
        double ElapsedWorldHours = _clock.Advance(60.0);
        Snapshot StepSnapshot = _body.Step(BuildInputs(_clock.DayHours),
            ElapsedWorldHours);
        _latest = SnapshotFor(StepSnapshot.EffortWatts, StepSnapshot.SpeedMps,
            _carrying && _targetSpeedMps > 0.0);
        return _latest;
    }

    /// <summary>The model's inputs for this tick from the survivor's intent:
    /// the pace, the can as load, and the act's force demands — walking on
    /// the legs (the grade choosing the demand row), the can on the arms
    /// while carried or held, nothing further.</summary>
    private SimInputs BuildInputs(double TodHours)
    {
        bool Moving = _targetSpeedMps > 0.0;
        double LegDemandPct = Moving
            ? Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs, _gradePct)
            : 0.0;
        double ArmDemandPct = _carrying
            ? Energy.BilledDemandPct(ActKind.OneHandCarry, MuscleGroup.Arms)
            : 0.0;
        return new SimInputs
        {
            SpeedMps = _targetSpeedMps,
            GradePct = _gradePct,
            Surface = SurfaceName,
            LoadKg = _carrying ? CarryKg : 0.0,
            HandCarryKg = _carrying ? CarryKg : 0.0,
            EnergyFrac = 1.0,
            TodHours = TodHours,
            DemandPerGroupPct = (LegDemandPct, ArmDemandPct, 0.0),
        };
    }

    /// <summary>The read model for one moment: the meters off the body state,
    /// the watts off the step's effort split by the act's own shares — the
    /// model's own split, and the timeline's load columns — against each
    /// group's sustainable line. A moving carry splits by the hand-carry
    /// allocation, not the locomotion one.</summary>
    private SimSnapshot SnapshotFor(double EffortWatts, double CreditedSpeedMps,
        bool OnCarry)
    {
        double[] GroupWatts = Energy.WattsPerGroup(EffortWatts,
            OnCarry ? ActClass.HandCarry : ActClass.Locomotion);
        int CappedCount = 0;
        foreach (MuscleGroup Group in BodyState.AllGroups)
            if (_body.ExhaustedOf(Group) || _body.PaceCapHeldOf(Group))
                CappedCount++;
        return new SimSnapshot(
            ClockTime: LabelHours(_clock.DayHours),
            Doing: DoingFor(),
            SpeedKph: CreditedSpeedMps * 3.6,
            GlycogenPct: _body.GlycogenStorePct,
            CeilingPct: Energy.CeilingPctFor(_body, MuscleGroup.Legs),
            EimdPct: _body.EimdPct,
            LegsPct: _body.ReserveLegsPct,
            LegsWatts: GroupWatts[0],
            LegsLineWatts: Energy.GroupLineWatts[MuscleGroup.Legs],
            ArmsPct: _body.ReserveArmsPct,
            ArmsWatts: GroupWatts[1],
            ArmsLineWatts: Energy.GroupLineWatts[MuscleGroup.Arms],
            TrunkPct: _body.ReserveTrunkPct,
            TrunkWatts: GroupWatts[2],
            TrunkLineWatts: Energy.GroupLineWatts[MuscleGroup.Trunk],
            StrengthPct: _body.StrengthLegsPct,
            CappedCount: CappedCount,
            GradePct: _gradePct,
            TargetSpeedMps: _targetSpeedMps);
    }

    /// <summary>The act the intent maps to, not the pace the caps left: a
    /// capped walk is still a walk, however slow the legs make it.</summary>
    private string DoingFor()
        => _targetSpeedMps > 0.0 ? (_carrying ? "carrying" : "walking")
            : "standing";

    /// <summary>The timeline's clock label, hour and minute.</summary>
    private static string LabelHours(double DayHours)
    {
        int hour = (int)Math.Floor(DayHours) % 24;
        int minute = (int)Math.Round((DayHours - Math.Floor(DayHours)) * 60.0);
        if (minute == 60)
        {
            minute = 0;
            hour = (hour + 1) % 24;
        }
        return $"{hour:00}:{minute:00}";
    }
}
