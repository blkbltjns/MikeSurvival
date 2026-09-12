using System;

namespace MikeSurvival.Model;

/// <summary>Marks a measurement type (base or quantity). Attributes carry
/// tooling metadata about types, so unit identification is an attribute, not
/// an interface: the contract gate and the future analyzer read this marker
/// as the positive identification of unit types.</summary>
[AttributeUsage(AttributeTargets.Struct)]
public sealed class UnitAttribute : Attribute { }

/// <summary>Marks the base SI unit types — the only types whose Create
/// factory may take a raw number, at definition and parse sites only.</summary>
[AttributeUsage(AttributeTargets.Struct)]
public sealed class BaseUnitAttribute : Attribute { }

/// <summary>
/// The typed-value architecture, two layers:
///
/// BASE SI UNITS â€” Kilogram, Meter, Second. The only types whose contract
/// accepts a raw number: their Create factory takes the raw literal, and
/// Create calls appear ONLY at definition sites (scenario constants) and the
/// parse boundary (command/JSON parsing).
///
/// QUANTITY TYPES â€” constructed from base units or other quantities, never
/// from raw. Signatures, fields, and stored state carry these; raw doubles
/// inside the engine exist only as scoped arithmetic locals, dead-ending at
/// typed assignments, and inside the constants surface's derivation formulas
/// (the published coefficients, cited there).
///
/// Floating-point note: the engine's formula bodies keep their exact
/// arithmetic sequences on raw locals; the typed layer wraps results at the
/// same points the untyped code assigned them, so behavior is bit-identical.
/// </summary>

// --- base SI units: the raw-entry points of the type system

[Unit]
[BaseUnit]
public readonly record struct Kilogram
{
    public double Value { get; }
    private Kilogram(double value) => Value = value;
    public static Kilogram Create(double raw) => new(raw);
}

[Unit]
[BaseUnit]
public readonly record struct Meter
{
    public double Value { get; }
    private Meter(double value) => Value = value;
    public static Meter Create(double raw) => new(raw);
}

[Unit]
[BaseUnit]
public readonly record struct Second
{
    public double Value { get; }
    private Second(double value) => Value = value;
    public static Second Create(double raw) => new(raw);
}

// --- quantities: time

/// <summary>A duration on the world clock.</summary>
[Unit]
public readonly struct WorldHours : IEquatable<WorldHours>
{
    public double Value { get; }
    private WorldHours(double value) => Value = value;
    internal static WorldHours FromRaw(double value) => new(value);
    public static WorldHours From(Second realSeconds) =>
        new(realSeconds.Value / 3600.0);
    public static WorldHours Zero { get; } = new(0.0);
    public WorldHours Plus(WorldHours other) => new(Value + other.Value);
    public bool Equals(WorldHours other) => Value == other.Value;
    public override bool Equals(object? o) => o is WorldHours h && Equals(h);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(WorldHours a, WorldHours b) => a.Equals(b);
    public static bool operator !=(WorldHours a, WorldHours b) => !a.Equals(b);
    public static bool operator <(WorldHours a, WorldHours b) => a.Value < b.Value;
    public static bool operator >(WorldHours a, WorldHours b) => a.Value > b.Value;
    public static bool operator <=(WorldHours a, WorldHours b) => a.Value <= b.Value;
    public static bool operator >=(WorldHours a, WorldHours b) => a.Value >= b.Value;
    public static WorldHours operator +(WorldHours a, WorldHours b) => new(a.Value + b.Value);
    public static WorldHours operator -(WorldHours a, WorldHours b) => new(a.Value - b.Value);
    public override string ToString() => $"{Value:0.###} h";
}

/// <summary>A duration in world-clock seconds.</summary>
[Unit]
public readonly struct WorldSeconds : IEquatable<WorldSeconds>
{
    public double Value { get; }
    private WorldSeconds(double value) => Value = value;
    internal static WorldSeconds FromRaw(double value) => new(value);
    public static WorldSeconds From(WorldHours h) => new(h.Value * 3600.0);
    public static WorldSeconds Seconds(double worldSeconds) => new(worldSeconds);
    public bool Equals(WorldSeconds other) => Value == other.Value;
    public override bool Equals(object? o) => o is WorldSeconds s && Equals(s);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(WorldSeconds a, WorldSeconds b) => a.Equals(b);
    public static bool operator !=(WorldSeconds a, WorldSeconds b) => !a.Equals(b);
    public static bool operator <(WorldSeconds a, WorldSeconds b) => a.Value < b.Value;
    public static bool operator >(WorldSeconds a, WorldSeconds b) => a.Value > b.Value;
    public static bool operator <=(WorldSeconds a, WorldSeconds b) => a.Value <= b.Value;
    public static bool operator >=(WorldSeconds a, WorldSeconds b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.###} s";
}

/// <summary>World-clock minutes (the coupling countdown's unit).</summary>
[Unit]
public readonly struct WorldMinutes : IEquatable<WorldMinutes>
{
    public double Value { get; }
    private WorldMinutes(double value) => Value = value;
    internal static WorldMinutes FromRaw(double value) => new(value);
    public static WorldMinutes From(WorldHours h) => new(h.Value * 60.0);
    public bool Equals(WorldMinutes other) => Value == other.Value;
    public override bool Equals(object? o) => o is WorldMinutes m && Equals(m);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(WorldMinutes a, WorldMinutes b) => a.Equals(b);
    public static bool operator !=(WorldMinutes a, WorldMinutes b) => !a.Equals(b);
    public static bool operator <(WorldMinutes a, WorldMinutes b) => a.Value < b.Value;
    public static bool operator >(WorldMinutes a, WorldMinutes b) => a.Value > b.Value;
    public static bool operator <=(WorldMinutes a, WorldMinutes b) => a.Value <= b.Value;
    public static bool operator >=(WorldMinutes a, WorldMinutes b) => a.Value >= b.Value;
    public static WorldMinutes operator -(WorldMinutes a, WorldMinutes b) => new(a.Value - b.Value);
    public override string ToString() => $"{Value:0.###} min";
}

/// <summary>The in-world hour of day [0, 24) â€” a clock phase, not a duration.</summary>
[Unit]
public readonly struct TodHours : IEquatable<TodHours>
{
    public double Value { get; }
    private TodHours(double value) => Value = value;
    internal static TodHours FromRaw(double value) => new(value);
    public static TodHours From(Second worldSecond) => new(worldSecond.Value / 3600.0);
    public static TodHours Hours(double hours) => new(hours);
    public bool Equals(TodHours other) => Value == other.Value;
    public override bool Equals(object? o) => o is TodHours t && Equals(t);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(TodHours a, TodHours b) => a.Equals(b);
    public static bool operator !=(TodHours a, TodHours b) => !a.Equals(b);
    public static bool operator <(TodHours a, TodHours b) => a.Value < b.Value;
    public static bool operator >(TodHours a, TodHours b) => a.Value > b.Value;
    public static bool operator <=(TodHours a, TodHours b) => a.Value <= b.Value;
    public static bool operator >=(TodHours a, TodHours b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.##} h";
}

// --- quantities: mass, load, speed, grade

/// <summary>The survivor's body mass.</summary>
[Unit]
public readonly struct MassKg : IEquatable<MassKg>
{
    public double Value { get; }
    private MassKg(double value) => Value = value;
    internal static MassKg FromRaw(double value) => new(value);
    public static MassKg From(Kilogram mass) => new(mass.Value);
    public bool Equals(MassKg other) => Value == other.Value;
    public override bool Equals(object? o) => o is MassKg m && Equals(m);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(MassKg a, MassKg b) => a.Equals(b);
    public static bool operator !=(MassKg a, MassKg b) => !a.Equals(b);
    public override string ToString() => $"{Value:0.#} kg";
}

/// <summary>A carried load, in kilograms.</summary>
[Unit]
public readonly struct LoadKg : IEquatable<LoadKg>
{
    public double Value { get; }
    private LoadKg(double value) => Value = value;
    internal static LoadKg FromRaw(double value) => new(value);
    public static LoadKg From(Kilogram mass) => new(mass.Value);
    public static LoadKg Zero { get; } = new(0.0);
    public bool Equals(LoadKg other) => Value == other.Value;
    public override bool Equals(object? o) => o is LoadKg l && Equals(l);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(LoadKg a, LoadKg b) => a.Equals(b);
    public static bool operator !=(LoadKg a, LoadKg b) => !a.Equals(b);
    public override string ToString() => $"{Value:0.#} kg";
}

[Unit]
public readonly struct SpeedMps : IEquatable<SpeedMps>
{
    public double Value { get; }
    private SpeedMps(double value) => Value = value;
    internal static SpeedMps FromRaw(double value) => new(value);
    public static SpeedMps Create(Meter distance, Second time) =>
        new(distance.Value / time.Value);
    public static SpeedMps Zero { get; } = new(0.0);
    public SpeedMps Min(SpeedMps other) => Value <= other.Value ? this : other;
    public bool Equals(SpeedMps other) => Value == other.Value;
    public override bool Equals(object? o) => o is SpeedMps s && Equals(s);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(SpeedMps a, SpeedMps b) => a.Equals(b);
    public static bool operator !=(SpeedMps a, SpeedMps b) => !a.Equals(b);
    public static bool operator <(SpeedMps a, SpeedMps b) => a.Value < b.Value;
    public static bool operator >(SpeedMps a, SpeedMps b) => a.Value > b.Value;
    public static bool operator <=(SpeedMps a, SpeedMps b) => a.Value <= b.Value;
    public static bool operator >=(SpeedMps a, SpeedMps b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.###} m/s";
}

[Unit]
public readonly struct GradePct : IEquatable<GradePct>
{
    public double Value { get; }
    private GradePct(double value) => Value = value;
    internal static GradePct FromRaw(double value) => new(value);
    public static GradePct Pct(double pct) => new(pct);
    public GradeFrac ToFrac() => GradeFrac.FromRaw(Value / 100.0);
    public bool Equals(GradePct other) => Value == other.Value;
    public override bool Equals(object? o) => o is GradePct g && Equals(g);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(GradePct a, GradePct b) => a.Equals(b);
    public static bool operator !=(GradePct a, GradePct b) => !a.Equals(b);
    public static bool operator <(GradePct a, GradePct b) => a.Value < b.Value;
    public static bool operator >(GradePct a, GradePct b) => a.Value > b.Value;
    public static bool operator <=(GradePct a, GradePct b) => a.Value <= b.Value;
    public static bool operator >=(GradePct a, GradePct b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.#}%";
}

[Unit]
public readonly struct GradeFrac : IEquatable<GradeFrac>
{
    public double Value { get; }
    private GradeFrac(double value) => Value = value;
    internal static GradeFrac FromRaw(double value) => new(value);
    public bool Equals(GradeFrac other) => Value == other.Value;
    public override bool Equals(object? o) => o is GradeFrac g && Equals(g);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(GradeFrac a, GradeFrac b) => a.Equals(b);
    public static bool operator !=(GradeFrac a, GradeFrac b) => !a.Equals(b);
    public override string ToString() => $"{Value:0.###}";
}

// --- quantities: power, energy

[Unit]
public readonly struct PowerW : IEquatable<PowerW>
{
    public double Value { get; }
    private PowerW(double value) => Value = value;
    internal static PowerW FromRaw(double value) => new(value);
    public static PowerW Zero { get; } = new(0.0);
    public PowerW Min(PowerW other) => Value <= other.Value ? this : other;
    public PowerW Max(PowerW other) => Value >= other.Value ? this : other;
    public bool Equals(PowerW other) => Value == other.Value;
    public override bool Equals(object? o) => o is PowerW p && Equals(p);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(PowerW a, PowerW b) => a.Equals(b);
    public static bool operator !=(PowerW a, PowerW b) => !a.Equals(b);
    public static bool operator <(PowerW a, PowerW b) => a.Value < b.Value;
    public static bool operator >(PowerW a, PowerW b) => a.Value > b.Value;
    public static bool operator <=(PowerW a, PowerW b) => a.Value <= b.Value;
    public static bool operator >=(PowerW a, PowerW b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.#} W";
}

/// <summary>Energy, in joules: the tanks' size and the work spent from them.</summary>
[Unit]
public readonly struct EnergyJ : IEquatable<EnergyJ>
{
    public double Value { get; }
    private EnergyJ(double value) => Value = value;
    internal static EnergyJ FromRaw(double value) => new(value);
    public bool Equals(EnergyJ other) => Value == other.Value;
    public override bool Equals(object? o) => o is EnergyJ e && Equals(e);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(EnergyJ a, EnergyJ b) => a.Equals(b);
    public static bool operator !=(EnergyJ a, EnergyJ b) => !a.Equals(b);
    public override string ToString() => $"{Value:0.#} J";
}

// --- quantities: the body's percents

/// <summary>Strength as a percent of the group's fresh max.</summary>
[Unit]
public readonly struct StrengthPct : IEquatable<StrengthPct>
{
    public double Value { get; }
    private StrengthPct(double value) => Value = value;
    internal static StrengthPct FromRaw(double value) => new(value);
    public static StrengthPct Pct(double pct) => new(pct);
    public bool Equals(StrengthPct other) => Value == other.Value;
    public override bool Equals(object? o) => o is StrengthPct s && Equals(s);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(StrengthPct a, StrengthPct b) => a.Equals(b);
    public static bool operator !=(StrengthPct a, StrengthPct b) => !a.Equals(b);
    public static bool operator <(StrengthPct a, StrengthPct b) => a.Value < b.Value;
    public static bool operator >(StrengthPct a, StrengthPct b) => a.Value > b.Value;
    public static bool operator <=(StrengthPct a, StrengthPct b) => a.Value <= b.Value;
    public static bool operator >=(StrengthPct a, StrengthPct b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>A strength deficit dose, in points (percent of fresh max).</summary>
[Unit]
public readonly struct DosePct : IEquatable<DosePct>
{
    public double Value { get; }
    private DosePct(double value) => Value = value;
    internal static DosePct FromRaw(double value) => new(value);
    public static DosePct Pct(double pct) => new(pct);
    public static DosePct Zero { get; } = new(0.0);
    public bool Equals(DosePct other) => Value == other.Value;
    public override bool Equals(object? o) => o is DosePct d && Equals(d);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(DosePct a, DosePct b) => a.Equals(b);
    public static bool operator !=(DosePct a, DosePct b) => !a.Equals(b);
    public static bool operator <(DosePct a, DosePct b) => a.Value < b.Value;
    public static bool operator >(DosePct a, DosePct b) => a.Value > b.Value;
    public static bool operator <=(DosePct a, DosePct b) => a.Value <= b.Value;
    public static bool operator >=(DosePct a, DosePct b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.###} pts";
}

/// <summary>A muscle group's reserve tank, as a percent of its own full.</summary>
[Unit]
public readonly struct ReservePct : IEquatable<ReservePct>
{
    public double Value { get; }
    private ReservePct(double value) => Value = value;
    internal static ReservePct FromRaw(double value) => new(value);
    public static ReservePct Pct(double pct) => new(pct);
    public static ReservePct Zero { get; } = new(0.0);
    public bool Equals(ReservePct other) => Value == other.Value;
    public override bool Equals(object? o) => o is ReservePct r && Equals(r);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(ReservePct a, ReservePct b) => a.Equals(b);
    public static bool operator !=(ReservePct a, ReservePct b) => !a.Equals(b);
    public static bool operator <(ReservePct a, ReservePct b) => a.Value < b.Value;
    public static bool operator >(ReservePct a, ReservePct b) => a.Value > b.Value;
    public static bool operator <=(ReservePct a, ReservePct b) => a.Value <= b.Value;
    public static bool operator >=(ReservePct a, ReservePct b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>The glycogen store, as a percent of its full 200 g.</summary>
[Unit]
public readonly struct GlycogenPct : IEquatable<GlycogenPct>
{
    public double Value { get; }
    private GlycogenPct(double value) => Value = value;
    internal static GlycogenPct FromRaw(double value) => new(value);
    public static GlycogenPct Pct(double pct) => new(pct);
    public bool Equals(GlycogenPct other) => Value == other.Value;
    public override bool Equals(object? o) => o is GlycogenPct g && Equals(g);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(GlycogenPct a, GlycogenPct b) => a.Equals(b);
    public static bool operator !=(GlycogenPct a, GlycogenPct b) => !a.Equals(b);
    public static bool operator <(GlycogenPct a, GlycogenPct b) => a.Value < b.Value;
    public static bool operator >(GlycogenPct a, GlycogenPct b) => a.Value > b.Value;
    public static bool operator <=(GlycogenPct a, GlycogenPct b) => a.Value <= b.Value;
    public static bool operator >=(GlycogenPct a, GlycogenPct b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>Accumulated eccentric muscle damage, as a percent.</summary>
[Unit]
public readonly struct EimdPct : IEquatable<EimdPct>
{
    public double Value { get; }
    private EimdPct(double value) => Value = value;
    internal static EimdPct FromRaw(double value) => new(value);
    public static EimdPct Pct(double pct) => new(pct);
    public static EimdPct Zero { get; } = new(0.0);
    public bool Equals(EimdPct other) => Value == other.Value;
    public override bool Equals(object? o) => o is EimdPct e && Equals(e);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(EimdPct a, EimdPct b) => a.Equals(b);
    public static bool operator !=(EimdPct a, EimdPct b) => !a.Equals(b);
    public static bool operator <(EimdPct a, EimdPct b) => a.Value < b.Value;
    public static bool operator >(EimdPct a, EimdPct b) => a.Value > b.Value;
    public static bool operator <=(EimdPct a, EimdPct b) => a.Value <= b.Value;
    public static bool operator >=(EimdPct a, EimdPct b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>A force demand, as a percent of the group's fresh max.</summary>
[Unit]
public readonly struct DemandPct : IEquatable<DemandPct>
{
    public double Value { get; }
    private DemandPct(double value) => Value = value;
    internal static DemandPct FromRaw(double value) => new(value);
    public static DemandPct Pct(double pct) => new(pct);
    public static DemandPct Zero { get; } = new(0.0);
    public bool Equals(DemandPct other) => Value == other.Value;
    public override bool Equals(object? o) => o is DemandPct d && Equals(d);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(DemandPct a, DemandPct b) => a.Equals(b);
    public static bool operator !=(DemandPct a, DemandPct b) => !a.Equals(b);
    public static bool operator <(DemandPct a, DemandPct b) => a.Value < b.Value;
    public static bool operator >(DemandPct a, DemandPct b) => a.Value > b.Value;
    public static bool operator <=(DemandPct a, DemandPct b) => a.Value <= b.Value;
    public static bool operator >=(DemandPct a, DemandPct b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>A demand read against the group's CURRENT capacity, not its fresh
/// max â€” a different scale from <see cref="DemandPct"/>; mixing them is the
/// classic error this type prevents.</summary>
[Unit]
public readonly struct RelativeDemandPct : IEquatable<RelativeDemandPct>
{
    public double Value { get; }
    private RelativeDemandPct(double value) => Value = value;
    internal static RelativeDemandPct FromRaw(double value) => new(value);
    public static RelativeDemandPct Pct(double pct) => new(pct);
    public bool Equals(RelativeDemandPct other) => Value == other.Value;
    public override bool Equals(object? o) => o is RelativeDemandPct r && Equals(r);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(RelativeDemandPct a, RelativeDemandPct b) => a.Equals(b);
    public static bool operator !=(RelativeDemandPct a, RelativeDemandPct b) => !a.Equals(b);
    public override string ToString() => $"{Value:0.#}% of current";
}

// --- dimensionless fractions with names

/// <summary>Fuel availability: the fraction of full feeding the body has.</summary>
[Unit]
public readonly struct EnergyFrac : IEquatable<EnergyFrac>
{
    public double Value { get; }
    private EnergyFrac(double value) => Value = value;
    internal static EnergyFrac FromRaw(double value) => new(value);
    public static EnergyFrac Frac(double frac) => new(frac);
    public static EnergyFrac Full { get; } = new(1.0);
    public bool Equals(EnergyFrac other) => Value == other.Value;
    public override bool Equals(object? o) => o is EnergyFrac e && Equals(e);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(EnergyFrac a, EnergyFrac b) => a.Equals(b);
    public static bool operator !=(EnergyFrac a, EnergyFrac b) => !a.Equals(b);
    public static bool operator <(EnergyFrac a, EnergyFrac b) => a.Value < b.Value;
    public static bool operator >(EnergyFrac a, EnergyFrac b) => a.Value > b.Value;
    public static bool operator <=(EnergyFrac a, EnergyFrac b) => a.Value <= b.Value;
    public static bool operator >=(EnergyFrac a, EnergyFrac b) => a.Value >= b.Value;
    public override string ToString() => $"{Value:0.##}";
}

[Unit]
public readonly struct HydrationFrac : IEquatable<HydrationFrac>
{
    public double Value { get; }
    private HydrationFrac(double value) => Value = value;
    internal static HydrationFrac FromRaw(double value) => new(value);
    public static HydrationFrac Frac(double frac) => new(frac);
    public static HydrationFrac Full { get; } = new(1.0);
    public bool Equals(HydrationFrac other) => Value == other.Value;
    public override bool Equals(object? o) => o is HydrationFrac h && Equals(h);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(HydrationFrac a, HydrationFrac b) => a.Equals(b);
    public static bool operator !=(HydrationFrac a, HydrationFrac b) => !a.Equals(b);
    public override string ToString() => $"{Value:0.##}";
}

/// <summary>The share of a strength dose apportioned to the slow pool,
/// interpolated between the published anchors.</summary>
[Unit]
public readonly struct SlowShareFrac : IEquatable<SlowShareFrac>
{
    public double Value { get; }
    private SlowShareFrac(double value) => Value = value;
    internal static SlowShareFrac FromRaw(double value) => new(value);
    public static SlowShareFrac Frac(double frac) => new(frac);
    public bool Equals(SlowShareFrac other) => Value == other.Value;
    public override bool Equals(object? o) => o is SlowShareFrac s && Equals(s);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(SlowShareFrac a, SlowShareFrac b) => a.Equals(b);
    public static bool operator !=(SlowShareFrac a, SlowShareFrac b) => !a.Equals(b);
    public override string ToString() => $"{Value:0.###}";
}

/// <summary>The scale the fuel gate applies to refuel and recovery rates.</summary>
[Unit]
public readonly struct RefuelScaleFrac : IEquatable<RefuelScaleFrac>
{
    public double Value { get; }
    private RefuelScaleFrac(double value) => Value = value;
    internal static RefuelScaleFrac FromRaw(double value) => new(value);
    public static RefuelScaleFrac Frac(double frac) => new(frac);
    public static RefuelScaleFrac Zero { get; } = new(0.0);
    public bool Equals(RefuelScaleFrac other) => Value == other.Value;
    public override bool Equals(object? o) => o is RefuelScaleFrac r && Equals(r);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(RefuelScaleFrac a, RefuelScaleFrac b) => a.Equals(b);
    public static bool operator !=(RefuelScaleFrac a, RefuelScaleFrac b) => !a.Equals(b);
    public override string ToString() => $"{Value:0.###}";
}

/// <summary>A fraction of capacity â€” usable capacity after coupling, the
/// coupling penalty itself, the endurance floor.</summary>
[Unit]
public readonly struct CapacityFrac : IEquatable<CapacityFrac>
{
    public double Value { get; }
    private CapacityFrac(double value) => Value = value;
    internal static CapacityFrac FromRaw(double value) => new(value);
    public static CapacityFrac Frac(double frac) => new(frac);
    public CapacityFrac Complement() => new(1.0 - Value);
    public bool Equals(CapacityFrac other) => Value == other.Value;
    public override bool Equals(object? o) => o is CapacityFrac c && Equals(c);
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(CapacityFrac a, CapacityFrac b) => a.Equals(b);
    public static bool operator !=(CapacityFrac a, CapacityFrac b) => !a.Equals(b);
    public override string ToString() => $"{Value:0.###}";
}
