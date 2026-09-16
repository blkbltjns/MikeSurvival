namespace MikeSurvival.Model;

/// <summary>What the survivor does: one immutable record per act, each
/// carrying the parameters that set its own cost. The body's
/// <see cref="Body.Perform"/> overloads dispatch on these records at compile
/// time; each act bills its demands inside the body's internal tick
/// core.</summary>

/// <summary>Standing at rest. Bills nothing.</summary>
public sealed record Stand;

/// <summary>Walking at an asked pace over a ground grade, with a pack whose
/// mass raises the locomotion cost. Above a 10% grade the steep-ground
/// demand row applies instead of the level one.</summary>
public sealed record Walk(SpeedMps AskedPaceMps, GradePct GradePct, LoadKg PackKg);

/// <summary>The loaded march: walking at an asked pace over a grade with a
/// pack, billed on the legs and the back together.</summary>
public sealed record March(SpeedMps AskedPaceMps, GradePct GradePct,
    LoadKg PackKg);

/// <summary>The one-hand carry: a mass carried in one hand at an asked pace.
/// At or under zero pace it is a standing hold.</summary>
public sealed record HandCarry(SpeedMps AskedPaceMps, GradePct GradePct,
    LoadKg CarriedKg);

/// <summary>The ladder climb at a vertical rate, carrying mass on the hands
/// and back. Bills the ladder's metabolic rate; its force demand has no
/// mapping.</summary>
public sealed record Ladder(SpeedMps VerticalMps, LoadKg LoadKg);

/// <summary>Sustained fighting. Bills the combat metabolic rate; its force
/// demand has no mapping.</summary>
public sealed record Fight;

/// <summary>The jump: an instantaneous impulse on the legs' tank. It advances
/// no world time and pays the legs' tank drain when performed.</summary>
public sealed record Jump;

/// <summary>The world facts that are not the survivor's choice: the ground's
/// surface name (an unknown name reads the model's neutral fallback), the
/// food availability scaling the refuel, whether the body is asleep, and the
/// hour of day, null for the circadian-neutral hour.</summary>
public sealed record SimContext
{
    public string SurfaceName { get; init; } = "grass";
    public FoodFraction FoodFraction { get; init; } = FoodFraction.Full;
    public bool Sleeping { get; init; } = false;
    public HourOfDay? HourOfDay { get; init; } = null;
}