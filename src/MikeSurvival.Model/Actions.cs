namespace MikeSurvival.Model;

// What the survivor does: one immutable record per act, each
// carrying the parameters that set its own cost. The body's
// Perform overloads dispatch on these records at compile
// time; each act drains its demands inside the body's internal tick
// core.

/// <summary>Standing at rest. Drains nothing.</summary>
public sealed record Stand;

/// <summary>Walking at an asked pace over a ground grade, with a pack whose
/// mass raises the locomotion cost. Above a 10% grade the steep-ground
/// demand row applies instead of the level one.</summary>
public sealed record Walk(SpeedMps AskedPaceMps, GradePct GradePct, LoadKg PackKg);

/// <summary>The loaded march: walking at an asked pace over a grade with a
/// pack, draining the legs and the back together.</summary>
public sealed record March(SpeedMps AskedPaceMps, GradePct GradePct,
    LoadKg PackKg);

/// <summary>The one-hand carry: a mass carried in one hand at an asked pace
/// (optionally while wearing a backpack). At or under zero pace it is a
/// standing hold.</summary>
public sealed record HandCarry(SpeedMps AskedPaceMps, GradePct GradePct,
    LoadKg CarriedKg, LoadKg PackKg = default);

/// <summary>Drains the ladder's metabolic rate at a vertical rate, carrying mass on the hands
/// and back.</summary>
public sealed record Ladder(SpeedMps VerticalMps, LoadKg LoadKg);

/// <summary>Sustained fighting. Drains the combat metabolic rate.</summary>
public sealed record Fight;

/// <summary>The jump: an instantaneous impulse on the legs' tank. It advances
/// no world time and pays the legs' tank drain when performed.</summary>
public sealed record Jump;

/// <summary>Eating a balanced mixed meal (50% carbohydrate, 30% fat, 20%
/// protein) that lands in the stomach and digests over the following hours.
/// Advances no world time.</summary>
public sealed record Eat(EnergyKcal FoodKcal);

/// <summary>Eating a macro-specified meal with optional moisture and sodium.
/// Lands in the stomach and digests according to macro gastric-emptying rates.
/// Advances no world time.</summary>
public sealed record EatMeal(
    EnergyKcal CarbKcal,
    EnergyKcal FatKcal,
    EnergyKcal ProteinKcal,
    VolumeL WaterL,
    MassKg SodiumMassKg);

/// <summary>Drinking water (optionally carrying dissolved sodium/electrolytes).
/// Fluid enters the stomach and absorbs at up to 1.0 L/h; refused if the
/// stomach fluid capacity would overflow. Advances no world time.</summary>
public sealed record Drink(VolumeL WaterL, MassKg SodiumMassKg)
{
    public Drink(VolumeL WaterL) : this(WaterL, MassKg.Zero) { }
}

/// <summary>The world facts that are not the survivor's choice: the ground's
/// surface name (an unknown name reads the model's neutral fallback), the
/// food availability scaling the refuel, whether hydration is supplied
/// ambiently or strictly by drinking, whether the body is asleep, the hour of
/// day (null for circadian-neutral), and the ambient thermal environment.</summary>
public sealed record SimContext
{
    public string SurfaceName { get; init; } = "grass";
    public FoodFraction FoodFraction { get; init; } = FoodFraction.Full;
    public bool AmbientHydration { get; init; } = true;
    public bool Sleeping { get; init; } = false;
    public HourOfDay? HourOfDay { get; init; } = null;
    public EnvironmentState Environment { get; init; } = EnvironmentState.TemperateDefault;
    public TerrainMultiplier? OverrideTerrainMultiplier { get; init; } = null;
    public SpeedMps? OverrideMaxSpeedMps { get; init; } = null;
}