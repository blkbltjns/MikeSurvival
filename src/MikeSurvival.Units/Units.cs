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
/// BASE SI UNITS — Kilogram, Meter, Second. The only types whose contract
/// accepts a raw number at a definition site: their Create factory takes the
/// raw literal, and Create calls appear ONLY at definition sites (scenario
/// constants) and the parse boundary (command/JSON parsing).
///
/// QUANTITY TYPES — built from other quantities through their own unit-named
/// factories, never from raw. Signatures, fields, and stored state carry
/// these; a law's arithmetic composes through the types' operators, and the
/// dimensionless figures a fitted published formula or a tau law needs travel
/// as <see cref="Fraction"/> through a type's own door.
///
/// The raw number inside every type is internal to this assembly, and no
/// other assembly is a friend of it: the model composes quantities and cannot
/// read one. Two policies hold across the file:
///
/// - Comparisons round before they decide: lengths to the micrometre, times
///   and percents to nine decimals. Stored values keep full precision; only
///   the yes/no answers absorb arithmetic dust.
/// - Dimensionless escapes are named, one per concept — <c>Fraction()</c> on a
///   percent, a ratio from dividing one quantity by another — so a law that
///   feeds an exponential states which dimensionless number it means.
/// </summary>

// --- dimensionless: the one raw entry every number comes through

/// <summary>A plain number: a share, a ratio, a coefficient, an exponent. It
/// is the one place a bare number becomes a value in the type system — every
/// published coefficient enters through <see cref="Of"/> — and the
/// transcendentals live here, where the raw number already is. Arithmetic on
/// it stays dimensionless: a Fraction cannot claim to be metres, and only a
/// quantity's own factory turns one back into a quantity.</summary>
[Unit]
public readonly struct Fraction : IEquatable<Fraction>, IFormattable
{
    internal double Value { get; }
    private Fraction(double value) => Value = value;

    /// <summary>A stated number: the sanctioned raw entry.</summary>
    public static Fraction Of(double raw) => new(System.Double.IsNaN(raw)
        ? throw new System.ArgumentOutOfRangeException(nameof(raw), "a number is not NaN.")
        : raw);
    public static Fraction One { get; } = new(1.0);
    public static Fraction Zero { get; } = new(0.0);

    /// <summary>The number's round-trip-exact text: stable across
    /// processes and runtimes, which is what a state-keyed seed needs.</summary>
    public string RoundTripText()
        => Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    public Fraction Abs() => new(System.Math.Abs(Value));

    /// <summary>e raised to this number: the curve a tau law draws.</summary>
    public Fraction Exp() => new(System.Math.Exp(Value));

    /// <summary>The natural logarithm: the inversion of a tau law.</summary>
    public Fraction Log() => new(System.Math.Log(Value));

    /// <summary>This number raised to another: the fitted loss exponents.</summary>
    public Fraction Pow(Fraction exponent) => new(System.Math.Pow(Value, exponent.Value));

    /// <summary>The cosine of this number in radians: the day's own wave.</summary>
    public Fraction Cos() => new(System.Math.Cos(Value));
    public Fraction Sin() => new(System.Math.Sin(Value));

    /// <summary>This number held inside a band, and inside zero to one.</summary>
    public Fraction Clamp(Fraction low, Fraction high)
        => new(System.Math.Min(high.Value, System.Math.Max(low.Value, Value)));
    public Fraction Clamp01() => Clamp(Zero, One);

    public Fraction Min(Fraction other) => this <= other ? this : other;
    public Fraction Max(Fraction other) => this >= other ? this : other;

    public static Fraction operator +(Fraction a, Fraction b) => new(a.Value + b.Value);
    public static Fraction operator -(Fraction a, Fraction b) => new(a.Value - b.Value);
    public static Fraction operator -(Fraction a) => new(-a.Value);
    public static Fraction operator *(Fraction a, Fraction b) => new(a.Value * b.Value);
    public static Fraction operator /(Fraction a, Fraction b) => new(a.Value / b.Value);

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(Fraction a, Fraction b) => R(a.Value) == R(b.Value);
    public static bool operator !=(Fraction a, Fraction b) => R(a.Value) != R(b.Value);
    public static bool operator <(Fraction a, Fraction b) => R(a.Value) < R(b.Value);
    public static bool operator >(Fraction a, Fraction b) => R(a.Value) > R(b.Value);
    public static bool operator <=(Fraction a, Fraction b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(Fraction a, Fraction b) => R(a.Value) >= R(b.Value);
    public bool Equals(Fraction other) => this == other;
    public override bool Equals(object? o) => o is Fraction f && this == f;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#####}";
}

// --- base SI units: the raw-entry points of the type system

[Unit]
[BaseUnit]
public readonly struct Kilogram : IEquatable<Kilogram>, IFormattable
{
    internal double Value { get; }
    private Kilogram(double value) => Value = value;
    public static Kilogram Create(double raw) => new(System.Double.IsNaN(raw) || R(raw) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(raw), "a mass is not negative.")
        : raw);
    internal static Kilogram FromRaw(double value) => new(value);
    /// <summary>This mass as a number of kilograms.</summary>
    public Fraction Kg() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static Kilogram Kg(Fraction number) => new(number.Value);

    /// <summary>A mass scaled by a dimensionless factor.</summary>
    public static Kilogram operator *(Kilogram a, Fraction factor) => new(a.Value * factor.Value);
    public static Kilogram Zero => new(0.0);

    public static Kilogram operator +(Kilogram a, Kilogram b) => new(a.Value + b.Value);
    public static Kilogram operator -(Kilogram a, Kilogram b) => new(a.Value - b.Value);

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(Kilogram a, Kilogram b) => R(a.Value) == R(b.Value);
    public static bool operator !=(Kilogram a, Kilogram b) => R(a.Value) != R(b.Value);
    public static bool operator <(Kilogram a, Kilogram b) => R(a.Value) < R(b.Value);
    public static bool operator >(Kilogram a, Kilogram b) => R(a.Value) > R(b.Value);
    public static bool operator <=(Kilogram a, Kilogram b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(Kilogram a, Kilogram b) => R(a.Value) >= R(b.Value);
    public bool Equals(Kilogram other) => this == other;
    public override bool Equals(object? o) => o is Kilogram k && this == k;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} kg";
}

[Unit]
[BaseUnit]
public readonly struct Meter : IEquatable<Meter>, IFormattable
{
    internal double Value { get; }
    private Meter(double value) => Value = value;
    public static Meter Create(double raw) => System.Double.IsNaN(raw)
        ? throw new System.ArgumentOutOfRangeException(nameof(raw), "a length is a number.")
        : new Meter(raw);

    /// <summary>The engine's own construction of a length it computed: the
    /// routes, positions and distances the world's arithmetic produces. Raw
    /// entry stays <see cref="Create"/> at definition and parse sites.</summary>
    internal static Meter FromRaw(double value) => new(value);
    /// <summary>This length as a number of metres.</summary>
    public Fraction Meters() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static Meter Meters(Fraction number) => new(number.Value);

    /// <summary>A length scaled by a dimensionless factor.</summary>
    public static Meter operator *(Meter a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second length fit in the first.</summary>
    public static Fraction operator /(Meter a, Meter b) => Fraction.Of(a.Value / b.Value);

    /// <summary>The shorter and the longer of two lengths.</summary>
    public static Meter Min(Meter a, Meter b) => a <= b ? a : b;
    public static Meter Max(Meter a, Meter b) => a >= b ? a : b;

    /// <summary>The origin of a route, and a standing position.</summary>
    public static Meter Zero => new(0.0);

    /// <summary>Lengths add and subtract as lengths.</summary>
    public static Meter operator +(Meter a, Meter b) => new(a.Value + b.Value);
    public static Meter operator -(Meter a, Meter b) => new(a.Value - b.Value);

    /// <summary>The distance the other way — back along the route.</summary>
    public static Meter operator -(Meter a) => new(-a.Value);

    /// <summary>A run of ground at a grade rises this much: run x grade.</summary>
    public static Meter operator *(Meter run, GradeFrac grade)
        => new(run.Value * grade.Value);

    /// <summary>How long a distance takes at a pace — world seconds, because
    /// the body's paces are per world second.</summary>
    public static WorldSeconds operator /(Meter distance, SpeedMps pace)
        => WorldSeconds.FromRaw(distance.Value / pace.Value);

    /// <summary>The distance with its sign dropped: how far, not which way.</summary>
    public Meter Abs() => new(System.Math.Abs(Value));

    /// <summary>A display door: where this length falls on a strip drawn at the
    /// given scale. The renderer draws pixels; the model's own arithmetic
    /// never sees this.</summary>
    public float Pixels(PixelsPerMetre scale) => (float)(Value * scale.Value);

    private static double R(double v) => System.Math.Round(v, 6);   // micrometres
    public static bool operator ==(Meter a, Meter b) => R(a.Value) == R(b.Value);
    public static bool operator !=(Meter a, Meter b) => R(a.Value) != R(b.Value);
    public static bool operator <(Meter a, Meter b) => R(a.Value) < R(b.Value);
    public static bool operator >(Meter a, Meter b) => R(a.Value) > R(b.Value);
    public static bool operator <=(Meter a, Meter b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(Meter a, Meter b) => R(a.Value) >= R(b.Value);
    public bool Equals(Meter other) => this == other;
    public override bool Equals(object? o) => o is Meter m && this == m;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} m";
}

[Unit]
[BaseUnit]
public readonly struct Second : IEquatable<Second>, IFormattable
{
    internal double Value { get; }
    private Second(double value) => Value = value;
    public static Second Create(double raw) => new(System.Double.IsNaN(raw) || R(raw) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(raw), "a duration is not negative.")
        : raw);
    internal static Second FromRaw(double value) => new(value);
    /// <summary>This duration as a number of seconds.</summary>
    public Fraction Seconds() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static Second Seconds(Fraction number) => Create(number.Value);

    /// <summary>How many of the second duration fit in the first.</summary>
    public static Fraction operator /(Second a, Second b) => Fraction.Of(a.Value / b.Value);
    public static Second Zero => new(0.0);

    public static Second operator +(Second a, Second b) => new(a.Value + b.Value);
    public static Second operator -(Second a, Second b) => new(a.Value - b.Value);

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(Second a, Second b) => R(a.Value) == R(b.Value);
    public static bool operator !=(Second a, Second b) => R(a.Value) != R(b.Value);
    public static bool operator <(Second a, Second b) => R(a.Value) < R(b.Value);
    public static bool operator >(Second a, Second b) => R(a.Value) > R(b.Value);
    public static bool operator <=(Second a, Second b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(Second a, Second b) => R(a.Value) >= R(b.Value);
    public bool Equals(Second other) => this == other;
    public override bool Equals(object? o) => o is Second s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} s";
}

// --- quantities: time

/// <summary>A duration on the world clock.</summary>
[Unit]
public readonly struct WorldHours : IEquatable<WorldHours>, IFormattable
{
    internal double Value { get; }
    private WorldHours(double value) => Value = value;
    internal static WorldHours FromRaw(double value) => new(value);
    /// <summary>This stretch of world time as a number of hours.</summary>
    public Fraction Hours() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static WorldHours Hours(Fraction number) => Hours(number.Value);

    /// <summary>A stretch of world time scaled by a dimensionless factor.</summary>
    public static WorldHours operator *(WorldHours a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second stretch fit in the first.</summary>
    public static Fraction operator /(WorldHours a, WorldHours b) => Fraction.Of(a.Value / b.Value);
    public static WorldHours Hours(double hours) => new(System.Double.IsNaN(hours) || R(hours) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(hours), "world time runs forward.")
        : hours);
    public static WorldHours Zero => new(0.0);

    /// <summary>The same stretch of world time in seconds.</summary>
    /// <summary>The same stretch of world time in seconds.</summary>
    public WorldSeconds ToWorldSeconds() => WorldSeconds.FromRaw(Value * 3600.0);

    /// <summary>A stretch of world time the other way.</summary>
    public static WorldHours operator -(WorldHours a) => new(-a.Value);

    /// <summary>The same stretch of world time as hours.</summary>
    public static WorldHours From(WorldSeconds seconds) => WorldHours.FromRaw(seconds.Value / 3600.0);

    public static WorldHours operator +(WorldHours a, WorldHours b) => new(a.Value + b.Value);
    public static WorldHours operator -(WorldHours a, WorldHours b) => new(a.Value - b.Value);

    private static double R(double v) => System.Math.Round(v, 9);   // ~4 microseconds
    public static bool operator ==(WorldHours a, WorldHours b) => R(a.Value) == R(b.Value);
    public static bool operator !=(WorldHours a, WorldHours b) => R(a.Value) != R(b.Value);
    public static bool operator <(WorldHours a, WorldHours b) => R(a.Value) < R(b.Value);
    public static bool operator >(WorldHours a, WorldHours b) => R(a.Value) > R(b.Value);
    public static bool operator <=(WorldHours a, WorldHours b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(WorldHours a, WorldHours b) => R(a.Value) >= R(b.Value);
    public bool Equals(WorldHours other) => this == other;
    public override bool Equals(object? o) => o is WorldHours h && this == h;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} h";
}

/// <summary>A duration in world-clock seconds.</summary>
[Unit]
public readonly struct WorldSeconds : IEquatable<WorldSeconds>, IFormattable
{
    internal double Value { get; }
    private WorldSeconds(double value) => Value = value;
    internal static WorldSeconds FromRaw(double value) => new(value);
    /// <summary>This stretch of world time as a number of seconds.</summary>
    public Fraction Seconds() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static WorldSeconds Seconds(Fraction number) => Seconds(number.Value);

    /// <summary>A stretch of world time scaled by a dimensionless factor.</summary>
    public static WorldSeconds operator *(WorldSeconds a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second stretch fit in the first.</summary>
    public static Fraction operator /(WorldSeconds a, WorldSeconds b) => Fraction.Of(a.Value / b.Value);

    /// <summary>What is left of this stretch once whole spans of the other
    /// are taken out - where the step grid's phase comes from.</summary>
    public WorldSeconds Remainder(WorldSeconds span) => new(Value % span.Value);

    /// <summary>The shorter and the longer of two stretches of world time.</summary>
    public static WorldSeconds Min(WorldSeconds a, WorldSeconds b) => a <= b ? a : b;
    public static WorldSeconds Max(WorldSeconds a, WorldSeconds b) => a >= b ? a : b;
    public static WorldSeconds Seconds(double worldSeconds) => new(System.Double.IsNaN(worldSeconds) || R(worldSeconds) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(worldSeconds), "world time runs forward.")
        : worldSeconds);
    public static WorldSeconds Zero => new(0.0);

    /// <summary>The same stretch of world time in hours.</summary>
    /// <summary>The same stretch of world time in hours.</summary>
    public WorldHours ToHours() => WorldHours.FromRaw(Value / 3600.0);

    public static WorldSeconds operator +(WorldSeconds a, WorldSeconds b) => new(a.Value + b.Value);
    public static WorldSeconds operator -(WorldSeconds a, WorldSeconds b) => new(a.Value - b.Value);

    private static double R(double v) => System.Math.Round(v, 6);   // microseconds
    public static bool operator ==(WorldSeconds a, WorldSeconds b) => R(a.Value) == R(b.Value);
    public static bool operator !=(WorldSeconds a, WorldSeconds b) => R(a.Value) != R(b.Value);
    public static bool operator <(WorldSeconds a, WorldSeconds b) => R(a.Value) < R(b.Value);
    public static bool operator >(WorldSeconds a, WorldSeconds b) => R(a.Value) > R(b.Value);
    public static bool operator <=(WorldSeconds a, WorldSeconds b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(WorldSeconds a, WorldSeconds b) => R(a.Value) >= R(b.Value);
    public bool Equals(WorldSeconds other) => this == other;
    public override bool Equals(object? o) => o is WorldSeconds s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} s";
}

/// <summary>World-clock minutes (the coupling countdown's unit).</summary>
[Unit]
public readonly struct WorldMinutes : IEquatable<WorldMinutes>, IFormattable
{
    internal double Value { get; }
    private WorldMinutes(double value) => Value = value;
    internal static WorldMinutes FromRaw(double value) => new(value);
    /// <summary>This stretch of world time as a number of minutes.</summary>
    public Fraction Minutes() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static WorldMinutes Minutes(Fraction number) => new(number.Value);

    /// <summary>A stretch of world time scaled by a dimensionless factor.</summary>
    public static WorldMinutes operator *(WorldMinutes a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second stretch fit in the first.</summary>
    public static Fraction operator /(WorldMinutes a, WorldMinutes b) => Fraction.Of(a.Value / b.Value);
    public static WorldMinutes Zero => new(0.0);

    /// <summary>The same stretch of world time in minutes.</summary>
    public static WorldMinutes From(WorldHours hours) => new(hours.Value * 60.0);

    /// <summary>The same stretch of world time in hours.</summary>
    public static WorldHours ToHours(WorldMinutes minutes) => WorldHours.FromRaw(minutes.Value / 60.0);

    public static WorldMinutes operator +(WorldMinutes a, WorldMinutes b) => new(a.Value + b.Value);
    public static WorldMinutes operator -(WorldMinutes a, WorldMinutes b) => new(a.Value - b.Value);

    private static double R(double v) => System.Math.Round(v, 6);
    public static bool operator ==(WorldMinutes a, WorldMinutes b) => R(a.Value) == R(b.Value);
    public static bool operator !=(WorldMinutes a, WorldMinutes b) => R(a.Value) != R(b.Value);
    public static bool operator <(WorldMinutes a, WorldMinutes b) => R(a.Value) < R(b.Value);
    public static bool operator >(WorldMinutes a, WorldMinutes b) => R(a.Value) > R(b.Value);
    public static bool operator <=(WorldMinutes a, WorldMinutes b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(WorldMinutes a, WorldMinutes b) => R(a.Value) >= R(b.Value);
    public bool Equals(WorldMinutes other) => this == other;
    public override bool Equals(object? o) => o is WorldMinutes m && this == m;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} min";
}

/// <summary>The in-world hour of day [0, 24) — a clock phase, not a duration.</summary>
[Unit]
public readonly struct HourOfDay : IEquatable<HourOfDay>, IFormattable
{
    internal double Value { get; }
    private HourOfDay(double value) => Value = value;
    internal static HourOfDay FromRaw(double value) => new(value);
    /// <summary>This hour of day as a number of hours past midnight.</summary>
    public Fraction Hours() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static HourOfDay Hours(Fraction number) => Hours(number.Value);

    /// <summary>How far one hour of day is from another, along the day -
    /// the clock's own difference, a stretch of world time.</summary>
    public static WorldHours operator -(HourOfDay a, HourOfDay b) => WorldHours.FromRaw(a.Value - b.Value);
    public static HourOfDay Hours(double hours) => new(System.Double.IsNaN(hours) || R(hours) < 0.0 || R(hours) > 24.0
        ? throw new System.ArgumentOutOfRangeException(nameof(hours), "an hour of day is within [0, 24].")
        : hours);

    /// <summary>This hour moved on by a stretch of world time, wrapping at
    /// midnight: the clock's own arithmetic, the phase never leaving [0, 24).</summary>
    public HourOfDay HoursLater(WorldHours later)
    {
        double Moved = (Value + later.Value) % 24.0;
        return new(Moved < 0.0 ? Moved + 24.0 : Moved);
    }

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(HourOfDay a, HourOfDay b) => R(a.Value) == R(b.Value);
    public static bool operator !=(HourOfDay a, HourOfDay b) => R(a.Value) != R(b.Value);
    public static bool operator <(HourOfDay a, HourOfDay b) => R(a.Value) < R(b.Value);
    public static bool operator >(HourOfDay a, HourOfDay b) => R(a.Value) > R(b.Value);
    public static bool operator <=(HourOfDay a, HourOfDay b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(HourOfDay a, HourOfDay b) => R(a.Value) >= R(b.Value);
    public bool Equals(HourOfDay other) => this == other;
    public override bool Equals(object? o) => o is HourOfDay t && this == t;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.##} h";
}

// --- quantities: mass, load, speed, grade

/// <summary>The survivor's body mass.</summary>
[Unit]
public readonly struct MassKg : IEquatable<MassKg>, IFormattable
{
    internal double Value { get; }
    private MassKg(double value) => Value = value;
    internal static MassKg FromRaw(double value) => new(value);
    /// <summary>This mass as a number of kilograms.</summary>
    public Fraction Kg() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static MassKg Kg(Fraction number) => new(number.Value);

    /// <summary>Body plus load: what the ground carries.</summary>
    public static MassKg operator +(MassKg mass, LoadKg load) => new(mass.Value + load.Value);

    /// <summary>A mass scaled by a dimensionless factor.</summary>
    public static MassKg operator *(MassKg mass, Fraction factor) => new(mass.Value * factor.Value);

    /// <summary>How many times the second mass fits in the first.</summary>
    public static Fraction operator /(MassKg a, MassKg b) => Fraction.Of(a.Value / b.Value);
    public static MassKg From(Kilogram mass) => new(mass.Value);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(MassKg a, MassKg b) => R(a.Value) == R(b.Value);
    public static bool operator !=(MassKg a, MassKg b) => R(a.Value) != R(b.Value);
    public static bool operator <(MassKg a, MassKg b) => R(a.Value) < R(b.Value);
    public static bool operator >(MassKg a, MassKg b) => R(a.Value) > R(b.Value);
    public static bool operator <=(MassKg a, MassKg b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(MassKg a, MassKg b) => R(a.Value) >= R(b.Value);
    public bool Equals(MassKg other) => this == other;
    public override bool Equals(object? o) => o is MassKg m && this == m;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} kg";
}

/// <summary>A carried load, in kilograms.</summary>
[Unit]
public readonly struct LoadKg : IEquatable<LoadKg>, IFormattable
{
    internal double Value { get; }
    private LoadKg(double value) => Value = value;
    internal static LoadKg FromRaw(double value) => new(value);
    /// <summary>This load as a number of kilograms.</summary>
    public Fraction Kg() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static LoadKg Kg(Fraction number) => new(number.Value);

    /// <summary>The load with its sign dropped: how much, not which way.</summary>
    public LoadKg Abs() => new(System.Math.Abs(Value));

    /// <summary>A load scaled by a dimensionless factor.</summary>
    public static LoadKg operator *(LoadKg load, Fraction factor) => new(load.Value * factor.Value);

    /// <summary>What share of the body's mass the load is.</summary>
    public static Fraction operator /(LoadKg load, MassKg mass) => Fraction.Of(load.Value / mass.Value);
    public static LoadKg From(Kilogram mass) => new(mass.Value);
    public static LoadKg Zero { get; } = new(0.0);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(LoadKg a, LoadKg b) => R(a.Value) == R(b.Value);
    public static bool operator !=(LoadKg a, LoadKg b) => R(a.Value) != R(b.Value);
    public static bool operator <(LoadKg a, LoadKg b) => R(a.Value) < R(b.Value);
    public static bool operator >(LoadKg a, LoadKg b) => R(a.Value) > R(b.Value);
    public static bool operator <=(LoadKg a, LoadKg b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(LoadKg a, LoadKg b) => R(a.Value) >= R(b.Value);
    public bool Equals(LoadKg other) => this == other;
    public override bool Equals(object? o) => o is LoadKg l && this == l;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} kg";
}

[Unit]
public readonly struct SpeedMps : IEquatable<SpeedMps>, IFormattable
{
    internal double Value { get; }
    private SpeedMps(double value) => Value = value;
    internal static SpeedMps FromRaw(double value) => new(value);
    /// <summary>This pace as a number of metres per second.</summary>
    public Fraction Mps() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static SpeedMps Mps(Fraction number) => new(number.Value);

    /// <summary>This pace in kilometres per hour - the shell's own way of
    /// saying a speed, and what a published formula may be fitted in.</summary>
    public Fraction Kmh() => Fraction.Of(Value * 3.6);

    /// <summary>A pace scaled by a dimensionless factor.</summary>
    public static SpeedMps operator *(SpeedMps pace, Fraction factor) => new(pace.Value * factor.Value);

    /// <summary>How many times the second pace fits in the first.</summary>
    public static Fraction operator /(SpeedMps a, SpeedMps b) => Fraction.Of(a.Value / b.Value);

    /// <summary>The faster and the slower of two paces.</summary>
    public static SpeedMps Min(SpeedMps a, SpeedMps b) => a <= b ? a : b;
    public static SpeedMps Max(SpeedMps a, SpeedMps b) => a >= b ? a : b;
    public static SpeedMps Create(Meter distance, Second time)
    {
        if (distance < Meter.Zero || time <= Second.Zero)
            throw new System.ArgumentOutOfRangeException(nameof(time),
                "a pace is a distance over a positive time.");
        return new(distance.Value / time.Value);
    }
    public static SpeedMps Zero { get; } = new(0.0);

    /// <summary>The ground covered at this pace over a stretch of world time.</summary>
    public static Meter operator *(SpeedMps pace, WorldSeconds time)
        => Meter.FromRaw(pace.Value * time.Value);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(SpeedMps a, SpeedMps b) => R(a.Value) == R(b.Value);
    public static bool operator !=(SpeedMps a, SpeedMps b) => R(a.Value) != R(b.Value);
    public static bool operator <(SpeedMps a, SpeedMps b) => R(a.Value) < R(b.Value);
    public static bool operator >(SpeedMps a, SpeedMps b) => R(a.Value) > R(b.Value);
    public static bool operator <=(SpeedMps a, SpeedMps b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(SpeedMps a, SpeedMps b) => R(a.Value) >= R(b.Value);
    public bool Equals(SpeedMps other) => this == other;
    public override bool Equals(object? o) => o is SpeedMps s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} m/s";
}

[Unit]
public readonly struct GradePct : IEquatable<GradePct>, IFormattable
{
    internal double Value { get; }
    private GradePct(double value) => Value = value;
    internal static GradePct FromRaw(double value) => new(value);
    /// <summary>This grade as the number of percent it is.</summary>
    public Fraction Percent() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static GradePct Percent(Fraction number) => Pct(number.Value);


    /// <summary>The grade with its sign dropped: how steep, not which way.</summary>
    public GradePct Abs() => new(System.Math.Abs(Value));

    /// <summary>A grade scaled by a dimensionless factor.</summary>
    public static GradePct operator *(GradePct grade, Fraction factor) => new(grade.Value * factor.Value);

    /// <summary>How many times the second grade fits in the first.</summary>
    public static Fraction operator /(GradePct a, GradePct b) => Fraction.Of(a.Value / b.Value);
    public static GradePct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < -100.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "a grade runs -100% to +100%: steeper is a cliff, not a hill.")
        : pct);

    /// <summary>The grade as a fraction of run: 12% is 0.12.</summary>
    /// <summary>The grade as a fraction of run: 12% is 0.12.</summary>
    public GradeFrac Frac() => GradeFrac.FromRaw(Value / 100.0);

    /// <summary>The grade the other way — crossing the same ground in the
    /// opposite direction of travel.</summary>
    public static GradePct operator -(GradePct grade) => new(-grade.Value);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(GradePct a, GradePct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(GradePct a, GradePct b) => R(a.Value) != R(b.Value);
    public static bool operator <(GradePct a, GradePct b) => R(a.Value) < R(b.Value);
    public static bool operator >(GradePct a, GradePct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(GradePct a, GradePct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(GradePct a, GradePct b) => R(a.Value) >= R(b.Value);
    public bool Equals(GradePct other) => this == other;
    public override bool Equals(object? o) => o is GradePct g && this == g;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#}%";
}

[Unit]
public readonly struct GradeFrac : IEquatable<GradeFrac>, IFormattable
{
    internal double Value { get; }
    private GradeFrac(double value) => Value = value;
    internal static GradeFrac FromRaw(double value) => new(value);
    /// <summary>This slope as a plain fraction of run.</summary>
    public Fraction Frac() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static GradeFrac Frac(Fraction number) => new(number.Value);

    /// <summary>How many times the second slope fits in the first.</summary>
    public static Fraction operator /(GradeFrac a, GradeFrac b) => Fraction.Of(a.Value / b.Value);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(GradeFrac a, GradeFrac b) => R(a.Value) == R(b.Value);
    public static bool operator !=(GradeFrac a, GradeFrac b) => R(a.Value) != R(b.Value);
    public static bool operator <(GradeFrac a, GradeFrac b) => R(a.Value) < R(b.Value);
    public static bool operator >(GradeFrac a, GradeFrac b) => R(a.Value) > R(b.Value);
    public static bool operator <=(GradeFrac a, GradeFrac b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(GradeFrac a, GradeFrac b) => R(a.Value) >= R(b.Value);
    public bool Equals(GradeFrac other) => this == other;
    public override bool Equals(object? o) => o is GradeFrac g && this == g;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###}";
}

// --- quantities: power, energy

[Unit]
public readonly struct PowerW : IEquatable<PowerW>, IFormattable
{
    internal double Value { get; }
    private PowerW(double value) => Value = value;
    internal static PowerW FromRaw(double value) => new(value);
    /// <summary>This power as a number of watts.</summary>
    public Fraction W() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static PowerW W(Fraction number) => new(number.Value);

    /// <summary>Powers add and subtract as powers, and the two ends of a
    /// surplus are read off each other.</summary>
    public static PowerW operator +(PowerW a, PowerW b) => new(a.Value + b.Value);
    public static PowerW operator -(PowerW a, PowerW b) => new(a.Value - b.Value);

    /// <summary>A power read against another: the share of a line, a
    /// fraction of the ceiling.</summary>
    public static Fraction operator /(PowerW a, PowerW b) => Fraction.Of(a.Value / b.Value);

    /// <summary>A power scaled by a dimensionless factor.</summary>
    public static PowerW operator *(PowerW a, Fraction factor) => new(a.Value * factor.Value);
    public static PowerW operator /(PowerW a, Fraction factor) => new(a.Value / factor.Value);

    /// <summary>Work held at this power for a stretch of world time.</summary>
    public static EnergyJ operator *(PowerW power, WorldSeconds time)
        => EnergyJ.FromRaw(power.Value * time.Value);

    /// <summary>The weaker and the stronger of two powers.</summary>
    public static PowerW Min(PowerW a, PowerW b) => a <= b ? a : b;
    public static PowerW Max(PowerW a, PowerW b) => a >= b ? a : b;
    public static PowerW Zero { get; } = new(0.0);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(PowerW a, PowerW b) => R(a.Value) == R(b.Value);
    public static bool operator !=(PowerW a, PowerW b) => R(a.Value) != R(b.Value);
    public static bool operator <(PowerW a, PowerW b) => R(a.Value) < R(b.Value);
    public static bool operator >(PowerW a, PowerW b) => R(a.Value) > R(b.Value);
    public static bool operator <=(PowerW a, PowerW b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(PowerW a, PowerW b) => R(a.Value) >= R(b.Value);
    public bool Equals(PowerW other) => this == other;
    public override bool Equals(object? o) => o is PowerW p && this == p;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} W";
}

/// <summary>Energy, in joules: the tanks' size and the work spent from them.</summary>
[Unit]
public readonly struct EnergyJ : IEquatable<EnergyJ>, IFormattable
{
    internal double Value { get; }
    private EnergyJ(double value) => Value = value;
    internal static EnergyJ FromRaw(double value) => new(value);
    /// <summary>This energy as a number of joules.</summary>
    public Fraction J() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static EnergyJ J(Fraction number) => new(number.Value);

    /// <summary>Energies add and subtract as energies.</summary>
    public static EnergyJ operator +(EnergyJ a, EnergyJ b) => new(a.Value + b.Value);
    public static EnergyJ operator -(EnergyJ a, EnergyJ b) => new(a.Value - b.Value);

    /// <summary>How many times the second energy fits in the first.</summary>
    public static Fraction operator /(EnergyJ a, EnergyJ b) => Fraction.Of(a.Value / b.Value);

    /// <summary>Energy scaled by a dimensionless factor.</summary>
    public static EnergyJ operator *(EnergyJ a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>The power that spends this energy over a stretch of world
    /// time.</summary>
    public static PowerW operator /(EnergyJ energy, WorldSeconds time)
        => PowerW.FromRaw(energy.Value / time.Value);
    public static PowerW operator /(EnergyJ energy, WorldHours time)
        => PowerW.FromRaw(energy.Value / time.Value / 3600.0);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(EnergyJ a, EnergyJ b) => R(a.Value) == R(b.Value);
    public static bool operator !=(EnergyJ a, EnergyJ b) => R(a.Value) != R(b.Value);
    public static bool operator <(EnergyJ a, EnergyJ b) => R(a.Value) < R(b.Value);
    public static bool operator >(EnergyJ a, EnergyJ b) => R(a.Value) > R(b.Value);
    public static bool operator <=(EnergyJ a, EnergyJ b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(EnergyJ a, EnergyJ b) => R(a.Value) >= R(b.Value);
    public bool Equals(EnergyJ other) => this == other;
    public override bool Equals(object? o) => o is EnergyJ e && this == e;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} J";
}

// --- quantities: the body's percents

/// <summary>A percent of a tank or a store per world hour: the rate an event
/// inverts to find when a threshold is reached. Rates are what a piece holds
/// still — the reference the design's inversion table divides by.</summary>
[Unit]
public readonly struct PctPerHour : IEquatable<PctPerHour>, IFormattable
{
    internal double Value { get; }
    private PctPerHour(double value) => Value = value;
    public static PctPerHour PerHour(double raw) => new(System.Double.IsNaN(raw) || R(raw) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(raw), "a rate runs forward.")
        : raw);
    public static PctPerHour Zero { get; } = new(0.0);
    /// <summary>This rate as the number of points per hour it is.</summary>
    public Fraction PerHour() => Fraction.Of(Value);

    /// <summary>This type built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static PctPerHour PerHour(Fraction number) => PerHour(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static PctPerHour Computed(Fraction figure) => new(figure.Value);

    /// <summary>A rate scaled by a dimensionless factor.</summary>
    public static PctPerHour operator *(PctPerHour rate, Fraction factor) => new(rate.Value * factor.Value);

    /// <summary>How many times the second rate fits in the first.</summary>
    public static Fraction operator /(PctPerHour a, PctPerHour b) => Fraction.Of(a.Value / b.Value);

    /// <summary>The points a rate puts on a scale over a stretch of world
    /// time - what a tank or a store is drawn down by.</summary>
    public static PctPoints operator *(PctPerHour rate, WorldHours time)
        => PctPoints.FromRaw(rate.Value * time.Value);

    public static PctPerHour operator +(PctPerHour a, PctPerHour b) => new(a.Value + b.Value);
    public static PctPerHour operator -(PctPerHour a, PctPerHour b) => new(a.Value - b.Value);

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(PctPerHour a, PctPerHour b) => R(a.Value) == R(b.Value);
    public static bool operator !=(PctPerHour a, PctPerHour b) => R(a.Value) != R(b.Value);
    public static bool operator <(PctPerHour a, PctPerHour b) => R(a.Value) < R(b.Value);
    public static bool operator >(PctPerHour a, PctPerHour b) => R(a.Value) > R(b.Value);
    public static bool operator <=(PctPerHour a, PctPerHour b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(PctPerHour a, PctPerHour b) => R(a.Value) >= R(b.Value);
    public bool Equals(PctPerHour other) => this == other;
    public override bool Equals(object? o) => o is PctPerHour p && this == p;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} %/h";
}

/// <summary>Strength as a percent of the group's fresh max.</summary>
[Unit]
public readonly struct StrengthPct : IEquatable<StrengthPct>, IFormattable
{
    internal double Value { get; }
    private StrengthPct(double value) => Value = value;
    internal static StrengthPct FromRaw(double value) => new(value);
    /// <summary>This strength as the number of percent of the fresh max it is.</summary>
    public Fraction Percent() => Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Frac() => Fraction.Of(Value / 100.0);

    /// <summary>This percent built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static StrengthPct Pct(Fraction number) => Pct(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static StrengthPct Computed(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static StrengthPct operator +(StrengthPct a, StrengthPct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading: a rate gate, a damage discount.</summary>
    public static StrengthPct operator *(StrengthPct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(StrengthPct a, StrengthPct b) => Fraction.Of(a.Value / b.Value);
    public static StrengthPct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "strength is a percent of the fresh max: 0 to 100.")
        : pct);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(StrengthPct a, StrengthPct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(StrengthPct a, StrengthPct b) => R(a.Value) != R(b.Value);
    public static bool operator <(StrengthPct a, StrengthPct b) => R(a.Value) < R(b.Value);
    public static bool operator >(StrengthPct a, StrengthPct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(StrengthPct a, StrengthPct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(StrengthPct a, StrengthPct b) => R(a.Value) >= R(b.Value);
    public bool Equals(StrengthPct other) => this == other;
    public override bool Equals(object? o) => o is StrengthPct s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>A strength deficit dose, in points (percent of fresh max).</summary>
[Unit]
public readonly struct DosePct : IEquatable<DosePct>, IFormattable
{
    internal double Value { get; }
    private DosePct(double value) => Value = value;
    internal static DosePct FromRaw(double value) => new(value);
    /// <summary>This dose as the number of points it is.</summary>
    public Fraction Percent() => Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Frac() => Fraction.Of(Value / 100.0);

    /// <summary>This percent built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static DosePct Pct(Fraction number) => Pct(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static DosePct Computed(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static DosePct operator +(DosePct a, DosePct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading: a rate gate, a damage discount.</summary>
    public static DosePct operator *(DosePct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(DosePct a, DosePct b) => Fraction.Of(a.Value / b.Value);
    public static DosePct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0
        // A dose may overshoot the fresh max in one hit: the deficit is paid
        // down across the pools and whatever is left over is lost, not
        // carried, so the upper end is deliberately unbounded.
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "a dose is not negative.")
        : pct);
    public static DosePct Zero { get; } = new(0.0);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(DosePct a, DosePct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(DosePct a, DosePct b) => R(a.Value) != R(b.Value);
    public static bool operator <(DosePct a, DosePct b) => R(a.Value) < R(b.Value);
    public static bool operator >(DosePct a, DosePct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(DosePct a, DosePct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(DosePct a, DosePct b) => R(a.Value) >= R(b.Value);
    public bool Equals(DosePct other) => this == other;
    public override bool Equals(object? o) => o is DosePct d && this == d;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} pts";
}

/// <summary>A muscle group's reserve tank, as a percent of its own full.</summary>
[Unit]
public readonly struct ReservePct : IEquatable<ReservePct>, IFormattable
{
    internal double Value { get; }
    private ReservePct(double value) => Value = value;
    internal static ReservePct FromRaw(double value) => new(value);
    /// <summary>This tank as the number of percent of its own full it is.</summary>
    public Fraction Percent() => Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Frac() => Fraction.Of(Value / 100.0);

    /// <summary>This percent built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static ReservePct Pct(Fraction number) => Pct(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static ReservePct Computed(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static ReservePct operator +(ReservePct a, ReservePct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading: a rate gate, a damage discount.</summary>
    public static ReservePct operator *(ReservePct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(ReservePct a, ReservePct b) => Fraction.Of(a.Value / b.Value);

    /// <summary>The tank drawn down by a rate's points.</summary>
    public static ReservePct operator -(ReservePct tank, PctPoints points) => new(tank.Value - points.Value);
    public static ReservePct operator +(ReservePct tank, PctPoints points) => new(tank.Value + points.Value);
    public static ReservePct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "a tank is a percent of its own full: 0 to 100.")
        : pct);
    public static ReservePct Zero { get; } = new(0.0);

    /// <summary>How far one tank sits above another reading — a difference on
    /// the same scale, which is what an event measures to its threshold.</summary>
    public static ReservePct operator -(ReservePct a, ReservePct b) => new(a.Value - b.Value);

    /// <summary>The world hours a tank takes to reach a threshold at a rate:
    /// the design's first inversion, a division.</summary>
    public static WorldHours operator /(ReservePct gap, PctPerHour rate)
        => WorldHours.FromRaw(gap.Value / rate.Value);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(ReservePct a, ReservePct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(ReservePct a, ReservePct b) => R(a.Value) != R(b.Value);
    public static bool operator <(ReservePct a, ReservePct b) => R(a.Value) < R(b.Value);
    public static bool operator >(ReservePct a, ReservePct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(ReservePct a, ReservePct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(ReservePct a, ReservePct b) => R(a.Value) >= R(b.Value);
    public bool Equals(ReservePct other) => this == other;
    public override bool Equals(object? o) => o is ReservePct r && this == r;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>The glycogen store, as a percent of its full 200 g.</summary>
[Unit]
public readonly struct GlycogenPct : IEquatable<GlycogenPct>, IFormattable
{
    internal double Value { get; }
    private GlycogenPct(double value) => Value = value;
    internal static GlycogenPct FromRaw(double value) => new(value);
    /// <summary>This store as the number of percent of its full it is.</summary>
    public Fraction Percent() => Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Frac() => Fraction.Of(Value / 100.0);

    /// <summary>This percent built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static GlycogenPct Pct(Fraction number) => Pct(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static GlycogenPct Computed(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static GlycogenPct operator +(GlycogenPct a, GlycogenPct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading: a rate gate, a damage discount.</summary>
    public static GlycogenPct operator *(GlycogenPct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(GlycogenPct a, GlycogenPct b) => Fraction.Of(a.Value / b.Value);

    /// <summary>The store drawn down by a rate's points.</summary>
    public static GlycogenPct operator -(GlycogenPct store, PctPoints points) => new(store.Value - points.Value);
    public static GlycogenPct operator +(GlycogenPct store, PctPoints points) => new(store.Value + points.Value);
    public static GlycogenPct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "the store is a percent of its full: 0 to 100.")
        : pct);

    /// <summary>An empty store.</summary>
    public static GlycogenPct Zero { get; } = new(0.0);

    /// <summary>How far the store sits above another reading — what an event
    /// measures to the bonk floor.</summary>
    public static GlycogenPct operator -(GlycogenPct a, GlycogenPct b) => new(a.Value - b.Value);

    /// <summary>The world hours the store takes to reach a threshold at a
    /// rate: the design's first inversion, a division.</summary>
    public static WorldHours operator /(GlycogenPct gap, PctPerHour rate)
        => WorldHours.FromRaw(gap.Value / rate.Value);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(GlycogenPct a, GlycogenPct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(GlycogenPct a, GlycogenPct b) => R(a.Value) != R(b.Value);
    public static bool operator <(GlycogenPct a, GlycogenPct b) => R(a.Value) < R(b.Value);
    public static bool operator >(GlycogenPct a, GlycogenPct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(GlycogenPct a, GlycogenPct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(GlycogenPct a, GlycogenPct b) => R(a.Value) >= R(b.Value);
    public bool Equals(GlycogenPct other) => this == other;
    public override bool Equals(object? o) => o is GlycogenPct g && this == g;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>Accumulated eccentric muscle damage, as a percent.</summary>
[Unit]
public readonly struct EimdPct : IEquatable<EimdPct>, IFormattable
{
    internal double Value { get; }
    private EimdPct(double value) => Value = value;
    internal static EimdPct FromRaw(double value) => new(value);
    /// <summary>This damage as the number of percent it is.</summary>
    public Fraction Percent() => Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Frac() => Fraction.Of(Value / 100.0);

    /// <summary>This percent built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static EimdPct Pct(Fraction number) => Pct(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static EimdPct Computed(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static EimdPct operator +(EimdPct a, EimdPct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading: a rate gate, a damage discount.</summary>
    public static EimdPct operator *(EimdPct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(EimdPct a, EimdPct b) => Fraction.Of(a.Value / b.Value);

    /// <summary>Damage accrued, and damage paid down with time.</summary>
    public static EimdPct operator +(EimdPct damage, PctPoints points) => new(damage.Value + points.Value);
    public static EimdPct operator -(EimdPct damage, PctPoints points) => new(damage.Value - points.Value);
    public static EimdPct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "damage is a percent: 0 to 100.")
        : pct);
    public static EimdPct Zero { get; } = new(0.0);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(EimdPct a, EimdPct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(EimdPct a, EimdPct b) => R(a.Value) != R(b.Value);
    public static bool operator <(EimdPct a, EimdPct b) => R(a.Value) < R(b.Value);
    public static bool operator >(EimdPct a, EimdPct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(EimdPct a, EimdPct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(EimdPct a, EimdPct b) => R(a.Value) >= R(b.Value);
    public bool Equals(EimdPct other) => this == other;
    public override bool Equals(object? o) => o is EimdPct e && this == e;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>A force demand, as a percent of the group's fresh max.</summary>
[Unit]
public readonly struct DemandPct : IEquatable<DemandPct>, IFormattable
{
    internal double Value { get; }
    private DemandPct(double value) => Value = value;
    internal static DemandPct FromRaw(double value) => new(value);
    /// <summary>This demand as the number of percent of the fresh max it is.</summary>
    public Fraction Percent() => Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Frac() => Fraction.Of(Value / 100.0);

    /// <summary>This percent built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static DemandPct Pct(Fraction number) => Pct(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static DemandPct Computed(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static DemandPct operator +(DemandPct a, DemandPct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading: a rate gate, a damage discount.</summary>
    public static DemandPct operator *(DemandPct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(DemandPct a, DemandPct b) => Fraction.Of(a.Value / b.Value);

    /// <summary>The same demand read against what the group can do now,
    /// rather than against its fresh max - a different scale, and the
    /// reason the two types do not mix.</summary>
    public RelativeDemandPct RelativeTo(StrengthPct current)
        => RelativeDemandPct.FromRaw(100.0 * Value / current.Value);
    public static DemandPct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "a demand is a percent of the fresh max: 0 to 100.")
        : pct);
    public static DemandPct Zero { get; } = new(0.0);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(DemandPct a, DemandPct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(DemandPct a, DemandPct b) => R(a.Value) != R(b.Value);
    public static bool operator <(DemandPct a, DemandPct b) => R(a.Value) < R(b.Value);
    public static bool operator >(DemandPct a, DemandPct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(DemandPct a, DemandPct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(DemandPct a, DemandPct b) => R(a.Value) >= R(b.Value);
    public bool Equals(DemandPct other) => this == other;
    public override bool Equals(object? o) => o is DemandPct d && this == d;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>A demand read against the group's CURRENT capacity, not its fresh
/// max — a different scale from <see cref="DemandPct"/>; mixing them is the
/// classic error this type prevents.</summary>
[Unit]
public readonly struct RelativeDemandPct : IEquatable<RelativeDemandPct>, IFormattable
{
    internal double Value { get; }
    private RelativeDemandPct(double value) => Value = value;
    internal static RelativeDemandPct FromRaw(double value) => new(value);
    /// <summary>This demand as the number of percent of current capacity it is.</summary>
    public Fraction Percent() => Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Frac() => Fraction.Of(Value / 100.0);

    /// <summary>This percent built from a figure in its own unit: what a
    /// law builds its answer with.</summary>
    public static RelativeDemandPct Pct(Fraction number) => Pct(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static RelativeDemandPct Computed(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static RelativeDemandPct operator +(RelativeDemandPct a, RelativeDemandPct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading: a rate gate, a damage discount.</summary>
    public static RelativeDemandPct operator *(RelativeDemandPct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(RelativeDemandPct a, RelativeDemandPct b) => Fraction.Of(a.Value / b.Value);
    public static RelativeDemandPct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "a demand read against current capacity cannot be negative.")
        : pct);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) != R(b.Value);
    public static bool operator <(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) < R(b.Value);
    public static bool operator >(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) >= R(b.Value);
    public bool Equals(RelativeDemandPct other) => this == other;
    public override bool Equals(object? o) => o is RelativeDemandPct r && this == r;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#}% of current";
}

// --- dimensionless fractions with names

/// <summary>Fuel availability: the fraction of full feeding the body has.</summary>
[Unit]
public readonly struct EnergyFrac : IEquatable<EnergyFrac>, IFormattable
{
    internal double Value { get; }
    private EnergyFrac(double value) => Value = value;
    internal static EnergyFrac FromRaw(double value) => new(value);
    /// <summary>This availability as a plain fraction of full feeding.</summary>
    public Fraction Frac() => Fraction.Of(Value);

    /// <summary>This fraction built from a dimensionless figure.</summary>
    public static EnergyFrac Frac(Fraction number) => Frac(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static EnergyFrac Computed(Fraction figure) => new(figure.Value);

    /// <summary>Scaled by another dimensionless figure.</summary>
    public static EnergyFrac operator *(EnergyFrac a, Fraction factor) => new(a.Value * factor.Value);
    public static EnergyFrac Frac(double frac) => new(System.Double.IsNaN(frac) || R(frac) < 0.0 || R(frac) > 1.0
        ? throw new System.ArgumentOutOfRangeException(nameof(frac), "fuel availability is a fraction of full feeding: 0 to 1.")
        : frac);
    public static EnergyFrac Full { get; } = new(1.0);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(EnergyFrac a, EnergyFrac b) => R(a.Value) == R(b.Value);
    public static bool operator !=(EnergyFrac a, EnergyFrac b) => R(a.Value) != R(b.Value);
    public static bool operator <(EnergyFrac a, EnergyFrac b) => R(a.Value) < R(b.Value);
    public static bool operator >(EnergyFrac a, EnergyFrac b) => R(a.Value) > R(b.Value);
    public static bool operator <=(EnergyFrac a, EnergyFrac b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(EnergyFrac a, EnergyFrac b) => R(a.Value) >= R(b.Value);
    public bool Equals(EnergyFrac other) => this == other;
    public override bool Equals(object? o) => o is EnergyFrac e && this == e;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.##}";
}

/// <summary>The share of a strength dose apportioned to the slow pool,
/// interpolated between the published anchors.</summary>
[Unit]
public readonly struct SlowShareFrac : IEquatable<SlowShareFrac>, IFormattable
{
    internal double Value { get; }
    private SlowShareFrac(double value) => Value = value;
    internal static SlowShareFrac FromRaw(double value) => new(value);
    /// <summary>This share as a plain fraction.</summary>
    public Fraction Frac() => Fraction.Of(Value);

    /// <summary>This fraction built from a dimensionless figure.</summary>
    public static SlowShareFrac Frac(Fraction number) => Frac(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static SlowShareFrac Computed(Fraction figure) => new(figure.Value);

    /// <summary>Scaled by another dimensionless figure.</summary>
    public static SlowShareFrac operator *(SlowShareFrac a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>Shares add: the fast, mid and slow pool take the whole of a
    /// dose between them.</summary>
    public static SlowShareFrac operator +(SlowShareFrac a, SlowShareFrac b) => new(a.Value + b.Value);
    public static SlowShareFrac operator -(SlowShareFrac a, SlowShareFrac b) => new(a.Value - b.Value);
    public static SlowShareFrac Frac(double frac) => new(System.Double.IsNaN(frac) || R(frac) < 0.0 || R(frac) > 1.0
        ? throw new System.ArgumentOutOfRangeException(nameof(frac), "the slow pool takes a share: 0 to 1.")
        : frac);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(SlowShareFrac a, SlowShareFrac b) => R(a.Value) == R(b.Value);
    public static bool operator !=(SlowShareFrac a, SlowShareFrac b) => R(a.Value) != R(b.Value);
    public static bool operator <(SlowShareFrac a, SlowShareFrac b) => R(a.Value) < R(b.Value);
    public static bool operator >(SlowShareFrac a, SlowShareFrac b) => R(a.Value) > R(b.Value);
    public static bool operator <=(SlowShareFrac a, SlowShareFrac b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(SlowShareFrac a, SlowShareFrac b) => R(a.Value) >= R(b.Value);
    public bool Equals(SlowShareFrac other) => this == other;
    public override bool Equals(object? o) => o is SlowShareFrac s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###}";
}

/// <summary>The scale the fuel gate applies to refuel and recovery rates.</summary>
[Unit]
public readonly struct RefuelScaleFrac : IEquatable<RefuelScaleFrac>, IFormattable
{
    internal double Value { get; }
    private RefuelScaleFrac(double value) => Value = value;
    internal static RefuelScaleFrac FromRaw(double value) => new(value);
    /// <summary>This gate as a plain fraction of the full rate.</summary>
    public Fraction Frac() => Fraction.Of(Value);

    /// <summary>This fraction built from a dimensionless figure.</summary>
    public static RefuelScaleFrac Frac(Fraction number) => Frac(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static RefuelScaleFrac Computed(Fraction figure) => new(figure.Value);

    /// <summary>Scaled by another dimensionless figure.</summary>
    public static RefuelScaleFrac operator *(RefuelScaleFrac a, Fraction factor) => new(a.Value * factor.Value);
    public static RefuelScaleFrac Frac(double frac) => new(System.Double.IsNaN(frac) || R(frac) < 0.0 || R(frac) > 1.0
        ? throw new System.ArgumentOutOfRangeException(nameof(frac), "the gate scales a rate down: 0 to 1.")
        : frac);
    public static RefuelScaleFrac Zero { get; } = new(0.0);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(RefuelScaleFrac a, RefuelScaleFrac b) => R(a.Value) == R(b.Value);
    public static bool operator !=(RefuelScaleFrac a, RefuelScaleFrac b) => R(a.Value) != R(b.Value);
    public static bool operator <(RefuelScaleFrac a, RefuelScaleFrac b) => R(a.Value) < R(b.Value);
    public static bool operator >(RefuelScaleFrac a, RefuelScaleFrac b) => R(a.Value) > R(b.Value);
    public static bool operator <=(RefuelScaleFrac a, RefuelScaleFrac b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(RefuelScaleFrac a, RefuelScaleFrac b) => R(a.Value) >= R(b.Value);
    public bool Equals(RefuelScaleFrac other) => this == other;
    public override bool Equals(object? o) => o is RefuelScaleFrac r && this == r;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###}";
}

/// <summary>A fraction of capacity — usable capacity after coupling, the
/// coupling penalty itself, the endurance floor.</summary>
[Unit]
public readonly struct CapacityFrac : IEquatable<CapacityFrac>, IFormattable
{
    internal double Value { get; }
    private CapacityFrac(double value) => Value = value;
    internal static CapacityFrac FromRaw(double value) => new(value);
    /// <summary>This share of capacity as a plain fraction.</summary>
    public Fraction Frac() => Fraction.Of(Value);

    /// <summary>This fraction built from a dimensionless figure.</summary>
    public static CapacityFrac Frac(Fraction number) => Frac(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static CapacityFrac Computed(Fraction figure) => new(figure.Value);

    /// <summary>Scaled by another dimensionless figure.</summary>
    public static CapacityFrac operator *(CapacityFrac a, Fraction factor) => new(a.Value * factor.Value);
    public static CapacityFrac Frac(double frac) => new(System.Double.IsNaN(frac) || R(frac) < 0.0 || R(frac) > 1.0
        ? throw new System.ArgumentOutOfRangeException(nameof(frac), "a fraction of capacity: 0 to 1.")
        : frac);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(CapacityFrac a, CapacityFrac b) => R(a.Value) == R(b.Value);
    public static bool operator !=(CapacityFrac a, CapacityFrac b) => R(a.Value) != R(b.Value);
    public static bool operator <(CapacityFrac a, CapacityFrac b) => R(a.Value) < R(b.Value);
    public static bool operator >(CapacityFrac a, CapacityFrac b) => R(a.Value) > R(b.Value);
    public static bool operator <=(CapacityFrac a, CapacityFrac b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(CapacityFrac a, CapacityFrac b) => R(a.Value) >= R(b.Value);
    public bool Equals(CapacityFrac other) => this == other;
    public override bool Equals(object? o) => o is CapacityFrac c && this == c;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###}";
}

/// <summary>A display scale: how many pixels one metre is drawn at. The
/// renderer's own unit, not a physical quantity — it is the only way a length
/// becomes a screen coordinate, and no model arithmetic sees it.</summary>
[Unit]
public readonly struct PixelsPerMetre : IEquatable<PixelsPerMetre>, IFormattable
{
    internal double Value { get; }
    private PixelsPerMetre(double value) => Value = value;
    public static PixelsPerMetre Create(double raw) => new(System.Double.IsNaN(raw) || R(raw) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(raw), "a draw scale is pixels per metre: not negative.")
        : raw);

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(PixelsPerMetre a, PixelsPerMetre b) => R(a.Value) == R(b.Value);
    public static bool operator !=(PixelsPerMetre a, PixelsPerMetre b) => R(a.Value) != R(b.Value);
    public static bool operator <(PixelsPerMetre a, PixelsPerMetre b) => R(a.Value) < R(b.Value);
    public static bool operator >(PixelsPerMetre a, PixelsPerMetre b) => R(a.Value) > R(b.Value);
    public static bool operator <=(PixelsPerMetre a, PixelsPerMetre b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(PixelsPerMetre a, PixelsPerMetre b) => R(a.Value) >= R(b.Value);
    public bool Equals(PixelsPerMetre other) => this == other;
    public override bool Equals(object? o) => o is PixelsPerMetre p && this == p;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} px/m";
}

/// <summary>A surface's terrain multiplier on the movement terms of the
/// locomotion cost: neutral ground is 1.00, costlier ground above.</summary>
[Unit]
public readonly struct TerrainFrac : IEquatable<TerrainFrac>, IFormattable
{
    internal double Value { get; }
    private TerrainFrac(double value) => Value = value;
    internal static TerrainFrac FromRaw(double value) => new(value);
    /// <summary>This ground as a plain multiple of neutral ground.</summary>
    public Fraction Frac() => Fraction.Of(Value);

    /// <summary>This fraction built from a dimensionless figure.</summary>
    public static TerrainFrac Frac(Fraction number) => Frac(number.Value);

    /// <summary>A reading the model's own arithmetic produced, carried
    /// before the step's clamp: the arithmetic transits outside the scale for
    /// an instant - a tank drawn past empty, a store past full - and the law
    /// that owns it clamps it in the next line. A stated figure from outside
    /// the model still goes through the checked factory.</summary>
    public static TerrainFrac Computed(Fraction figure) => new(figure.Value);

    /// <summary>Scaled by another dimensionless figure.</summary>
    public static TerrainFrac operator *(TerrainFrac a, Fraction factor) => new(a.Value * factor.Value);
    public static TerrainFrac Frac(double frac) => new(System.Double.IsNaN(frac) || R(frac) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(frac), "terrain costs at least the neutral 0.")
        : frac);
    /// <summary>Comparisons round before they decide: two figures a hair
    /// apart are the same figure, so arithmetic dust never decides a
    /// threshold.</summary>
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(TerrainFrac a, TerrainFrac b) => R(a.Value) == R(b.Value);
    public static bool operator !=(TerrainFrac a, TerrainFrac b) => R(a.Value) != R(b.Value);
    public static bool operator <(TerrainFrac a, TerrainFrac b) => R(a.Value) < R(b.Value);
    public static bool operator >(TerrainFrac a, TerrainFrac b) => R(a.Value) > R(b.Value);
    public static bool operator <=(TerrainFrac a, TerrainFrac b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(TerrainFrac a, TerrainFrac b) => R(a.Value) >= R(b.Value);
    public bool Equals(TerrainFrac other) => this == other;
    public override bool Equals(object? o) => o is TerrainFrac t && this == t;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.00}";
}

/// <summary>Points on a percent scale: what a rate puts on a tank or a store
/// over a stretch of world time, and the gap a threshold is measured across.
/// The reading the points belong to is named by the quantity they are taken
/// off, so the arithmetic that applies them decides the scale.</summary>
[Unit]
public readonly struct PctPoints : IEquatable<PctPoints>, IFormattable
{
    internal double Value { get; }
    private PctPoints(double value) => Value = value;
    internal static PctPoints FromRaw(double value) => new(value);

    /// <summary>The points as a plain number.</summary>
    public Fraction Points() => Fraction.Of(Value);

    /// <summary>Points built from a plain number.</summary>
    public static PctPoints Points(Fraction number) => new(number.Value);

    public static PctPoints Zero { get; } = new(0.0);

    public static PctPoints operator +(PctPoints a, PctPoints b) => new(a.Value + b.Value);
    public static PctPoints operator -(PctPoints a, PctPoints b) => new(a.Value - b.Value);
    public static PctPoints operator -(PctPoints a) => new(-a.Value);

    /// <summary>Points scaled by a dimensionless factor.</summary>
    public static PctPoints operator *(PctPoints a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many times the second run of points fits in the first.</summary>
    public static Fraction operator /(PctPoints a, PctPoints b) => Fraction.Of(a.Value / b.Value);

    /// <summary>The rate these points went on at over a stretch of world time:
    /// the inversion a threshold crossing solves.</summary>
    public static PctPerHour operator /(PctPoints points, WorldHours time)
        => PctPerHour.PerHour(points.Value / time.Value);

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(PctPoints a, PctPoints b) => R(a.Value) == R(b.Value);
    public static bool operator !=(PctPoints a, PctPoints b) => R(a.Value) != R(b.Value);
    public static bool operator <(PctPoints a, PctPoints b) => R(a.Value) < R(b.Value);
    public static bool operator >(PctPoints a, PctPoints b) => R(a.Value) > R(b.Value);
    public static bool operator <=(PctPoints a, PctPoints b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(PctPoints a, PctPoints b) => R(a.Value) >= R(b.Value);
    public bool Equals(PctPoints other) => this == other;
    public override bool Equals(object? o) => o is PctPoints p && this == p;
    public override int GetHashCode() => R(Value).GetHashCode();
    /// <summary>The figure in the caller's own format, so a message can
    /// print a quantity without reaching inside it.</summary>
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} pts";
}

