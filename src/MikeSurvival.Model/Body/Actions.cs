namespace MikeSurvival.Model;

// What the survivor does: one immutable record per act, each carrying the
// parameters that set its own cost. Body.Perform overloads dispatch on these
// records at compile time; timed acts lower to Body.TakeStep.

/// <summary>Standing at rest. Drains nothing.</summary>
public sealed record Stand;

/// <summary>Walking at an asked pace over a ground grade, with a pack whose
/// mass raises locomotion cost and back load. Shares the unified continuous
/// load-and-grade locomotion law with <see cref="March"/>.</summary>
public sealed record Walk(SpeedMps AskedPaceMps, GradePct GradePct, LoadKg PackKg);

/// <summary>Loaded march alias (typically &gt;= 10 kg pack): shares identical
/// continuous locomotion and pack-carriage physics with <see cref="Walk"/>.</summary>
public sealed record March(SpeedMps AskedPaceMps, GradePct GradePct, LoadKg PackKg);

/// <summary>One-hand carry: a mass carried in one hand at an asked pace
/// (optionally while wearing a backpack). At zero or near-zero pace it blends
/// smoothly into a standing grip hold.</summary>
public sealed record HandCarry(SpeedMps AskedPaceMps, GradePct GradePct,
    LoadKg CarriedKg, LoadKg PackKg = default);

/// <summary>Instantaneous supra-critical-power impulse on the legs' anaerobic
/// reserve. Advances no world time and is refused while asleep, exhausted,
/// out of fuel, or when the impulse would cross the exhaustion floor.</summary>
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
    public Drink(VolumeL waterL) : this(waterL, MassKg.Zero) { }
}

/// <summary>External environmental and context inputs for a timed act:
/// surface name (unknown keys fall back to neutral <c>"road"</c>), ambient
/// food availability, ambient hydration toggle, sleep state, clock phase
/// (<c>null</c> for circadian-neutral), ambient thermal environment, and
/// optional dynamic terrain/speed overrides.</summary>
public sealed record SimContext
{
    public string SurfaceName { get; init; } = "grass";
    public FoodFraction FoodFraction { get; init; } = FoodFraction.Full;
    public bool AmbientHydration { get; init; } = true;
    public bool Sleeping { get; init; } = false;
    public HourOfDay? HourOfDay { get; init; } = null;
    public EnvironmentState Environment { get; init; } = EnvironmentState.TemperateDefault;

    /// <summary>Optional dynamic locomotion terrain multiplier overriding the
    /// static surface table (for example, dynamic snow sinkage in 3D terrain).</summary>
    public TerrainMultiplier? OverrideTerrainMultiplier { get; init; } = null;

    /// <summary>Optional dynamic speed cap overriding the static surface table
    /// (for example, deep-snow leg-extraction speed limit).</summary>
    public SpeedMps? OverrideMaxSpeedMps { get; init; } = null;

    /// <summary>True when <see cref="OverrideTerrainMultiplier"/> already
    /// accounts for carried-load sinkage so <see cref="Gait"/> does not apply
    /// the generic soft-terrain load-sinkage penalty a second time.</summary>
    public bool OverrideTerrainIncludesLoadSinkage { get; init; } = false;
}
