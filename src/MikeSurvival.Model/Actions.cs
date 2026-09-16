namespace MikeSurvival.Model;

/// <summary>What the survivor does: one immutable record per act, each
/// carrying the parameters that change its own cost. These are the acts the
/// body's <see cref="Body.Perform"/> overloads take — no shared base, no
/// interface, the dispatch is compile-time overloads — and each lowers inside
/// the body to the internal tick core, where the act's own billing is
/// composed: the march bills the loaded march on the legs and the loaded
/// carriage on the trunk; the moving one-hand carry bills the walk on the
/// legs plus the carry on the arms; the standing carry is the sustained grip
/// hold on the arms alone.</summary>

/// <summary>Standing — idle at rest. Bills nothing.</summary>
public sealed record Stand;

/// <summary>Walking: the pace asked for, the grade of the ground — above a
/// 10% grade the walk bills the steep-ground demand row instead of the level
/// one — and the pack on the back, whose mass prices the locomotion cost.</summary>
public sealed record Walk(SpeedMps AskedPaceMps, GradePct GradePct, LoadKg PackKg);

/// <summary>The loaded march: a pace asked for, the pack's mass, the grade of
/// the ground under it. A composite act — the loaded-march demand on the legs
/// and the loaded-carriage demand on the trunk, composed inside the act.</summary>
public sealed record March(SpeedMps AskedPaceMps, GradePct GradePct,
    LoadKg PackKg);

/// <summary>The one-hand carry: the mass carried in one hand, and the pace
/// asked for — at or under zero the act is the standing hold.</summary>
public sealed record HandCarry(SpeedMps AskedPaceMps, GradePct GradePct,
    LoadKg CarriedKg);

/// <summary>The ladder climb: the vertical rate, and whatever mass the hands
/// and back carry up it. Bills the ladder's metabolic rate; its force demand
/// has no mapping.</summary>
public sealed record Ladder(SpeedMps VerticalMps, LoadKg LoadKg);

/// <summary>Sustained fighting. Bills the combat metabolic rate; its force
/// demand has no mapping.</summary>
public sealed record Fight;

/// <summary>The jump: an instantaneous impulse on the legs' tank. It advances
/// no world time and pays the legs' tank drain when performed.</summary>
public sealed record Jump;

/// <summary>The world facts that are not the survivor's choice: the ground's
/// surface name (an unknown name reads the model's neutral fallback), the
/// fuel availability gating the refuel, whether the body is asleep, and the
/// hour of day — null for the circadian-neutral hour. The clock's sleep
/// dilation stays the clock's; sleep is only a flag here.</summary>
public sealed record SimContext
{
    public string SurfaceName { get; init; } = "grass";
    public FoodFraction FoodFraction { get; init; } = FoodFraction.Full;
    public bool Sleeping { get; init; } = false;
    public HourOfDay? HourOfDay { get; init; } = null;
}