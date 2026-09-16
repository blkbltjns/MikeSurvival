using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>The survivor's intent: what the bench holds between commands, and
/// the one place that turns it into the model's act and world context. One
/// mapping, one convention:
///
/// - marching (a pack on, a pace asked) is the loaded march: the model
///   composes the march's billing on the legs and the pack's carriage on the
///   trunk, the demand pair the golden days bill;
/// - walking is the walk, the grade choosing between the level and
///   steep-ground rows inside the model;
/// - carrying the 20 kg one-hand can is the one-hand carry, billed while the
///   can is in hand whether moving or standing — a sustained hold. Marching
///   and carrying are mutually exclusive: one load at a time, the pack on the
///   back or the can in hand;
/// - standing under a load bills nothing;
/// - climbing the ladder and fighting bill their metabolic effort only;
///   their force demands have no v1 mapping (the model's gap list);
/// - fed or starving is the fuel gate: <see cref="BodyState.FuelFactor"/> turns
///   the flag into glycogen refuel on or off.
///
/// The act the intent names, not the pace the caps leave: a capped march is
/// still a march, however slow the legs make it.</summary>
public sealed class BenchIntent
{
    /// <summary>The one-hand water can, the timeline's carry act.</summary>
    public const double CanKg = 20.0;

    /// <summary>The bench ladder's climb rate, in metres a second of vertical
    /// travel — the model reads anything over 0.05 as a ladder.</summary>
    public const double LadderVerticalMps = 0.5;

    /// <summary>The asked pace, in m/s, before the caps.</summary>
    public double TargetSpeedMps { get; set; } = 0.0;

    /// <summary>The grade of the ground, in percent, positive uphill in the
    /// direction of travel.</summary>
    public double GradePct { get; set; } = 0.0;

    /// <summary>The pack, in kg; 0 means no pack.</summary>
    public double PackKg { get; set; } = 0.0;

    /// <summary>Whether the 20 kg one-hand can is in hand.</summary>
    public bool CarryOn { get; set; } = false;

    /// <summary>The ground's surface name. The model reads an unknown name —
    /// "road" among them — as its neutral fallback: factor 1.0, uncapped pace.</summary>
    public string Surface { get; set; } = "road";

    /// <summary>Whether the body is on the ladder.</summary>
    public bool LadderOn { get; set; } = false;

    /// <summary>Whether the body is fighting.</summary>
    public bool FightOn { get; set; } = false;

    /// <summary>Whether the body is asleep.</summary>
    public bool Asleep { get; set; } = false;

    /// <summary>The fuel gate: fed refuels glycogen, starving does not.</summary>
    public bool FedOn { get; set; } = true;

    /// <summary>Continuous fuel availability while fed: 1.0 is the full fed
    /// band, lower values scale the refuel and the pool recovery down. [D]
    /// The starve verb zeroes the gate; the fed verb's fraction sets this.</summary>
    public double FedFrac { get; set; } = 1.0;

    /// <summary>The moving act a pace maps to: the loaded march when a pack
    /// is on, the plain walk otherwise. Set by the march/walk commands.</summary>
    public bool MarchingAct { get; set; } = false;

    /// <summary>The total mass the body carries: the pack on the back, or the
    /// can in the hand — one load at a time.</summary>
    public LoadKg LoadKg => CarryOn ? CanLoadKg : MikeSurvival.Model.LoadKg.From(Kilogram.Create(PackKg));

    /// <summary>The can's own load, the carry act's 20 kg.</summary>
    private static readonly LoadKg CanLoadKg = MikeSurvival.Model.LoadKg.From(Kilogram.Create(CanKg));

    /// <summary>The act the intent maps to, as the read models name it:
    /// asleep, fighting, climbing, and on foot the pace and the can.</summary>
    public string DoingLabel => Asleep ? "asleep"
        : FightOn ? "fighting"
        : LadderOn ? "climbing"
        : TargetSpeedMps > 0.0
            ? CarryOn ? "carrying"
            : MarchingAct ? "marching"
            : "walking"
        : CarryOn ? "carrying"
        : "standing";

    /// <summary>The world facts the commands have set that are not the
    /// survivor's choice: the surface, the fuel gate, sleep, and the hour the
    /// clock has stamped.</summary>
    public SimContext BuildContext(HourOfDay HourOfDay) => new SimContext
    {
        SurfaceName = Surface,
        EnergyFrac = FedOn ? EnergyFrac.Frac(FedFrac) : EnergyFrac.Frac(0.0),
        Sleeping = Asleep,
        HourOfDay = HourOfDay,
    };

    /// <summary>Standing, awake.</summary>
    public Stand StandAct() => new();

    /// <summary>Walking: the asked pace and grade, the pack's mass in the
    /// locomotion cost.</summary>
    public Walk WalkAct() => new(
        SpeedMps.Create(Meter.Create(TargetSpeedMps), Second.Create(1.0)),
        MikeSurvival.Model.GradePct.Pct(GradePct),
        MikeSurvival.Model.LoadKg.From(Kilogram.Create(PackKg)));

    /// <summary>The loaded march: the asked pace and grade, the pack.</summary>
    public March MarchAct() => new(
        SpeedMps.Create(Meter.Create(TargetSpeedMps), Second.Create(1.0)),
        MikeSurvival.Model.GradePct.Pct(GradePct),
        MikeSurvival.Model.LoadKg.From(Kilogram.Create(PackKg)));

    /// <summary>The one-hand carry: the asked pace and grade, the can — at or
    /// under a zero pace, the standing hold.</summary>
    public HandCarry CarryAct() => new(
        SpeedMps.Create(Meter.Create(Asleep ? 0.0 : TargetSpeedMps),
            Second.Create(1.0)),
        MikeSurvival.Model.GradePct.Pct(GradePct),
        CanLoadKg);

    /// <summary>The ladder climb at the bench's 0.5 m/s vertical, under the
    /// load in hand or on the back.</summary>
    public Ladder LadderAct() => new(
        SpeedMps.Create(Meter.Create(LadderVerticalMps), Second.Create(1.0)),
        LoadKg);

    /// <summary>Sustained fighting.</summary>
    public Fight FightAct() => new();
}