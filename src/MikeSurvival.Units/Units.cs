using System;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>Marks a measurement type (base or quantity). Attributes carry
/// tooling metadata about types, so unit identification is an attribute, not
/// an interface: the contract gate reads this marker as the positive
/// identification of unit types.</summary>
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
/// accepts a raw number: their Create factory takes the raw literal, and
/// Create calls appear only at definition sites (scenario constants) and
/// the parse boundary (command/JSON parsing).
///
/// QUANTITY TYPES — built from other quantities through their own unit-named
/// factories, never from raw. Signatures, fields, and stored state carry
/// these; a law's arithmetic composes through the types' operators, and
/// dimensionless figures a formula needs travel as <see cref="Fraction"/>
/// through a type's own door.
///
/// The raw number inside every type is internal to this assembly: the
/// model composes quantities and cannot read one. Two policies hold across
/// the file:
///
/// - Comparisons round before they decide: lengths to the micrometre, times
///   and percents to nine decimals. Stored values keep full precision; only
///   the yes/no answers absorb arithmetic dust.
/// - Dimensionless escapes are named, one per concept, so a law that feeds
///   an exponential states which dimensionless number it means.
/// </summary>

// --- dimensionless: the one raw entry every number comes through

/// <summary>A plain number: a share, a ratio, a coefficient, an exponent.
/// The one place a bare number becomes a value in the type system — every
/// published coefficient enters through <see cref="Of"/> — and the
/// transcendentals live here.</summary>
[Unit]
public readonly struct Fraction : IEquatable<Fraction>, IFormattable
{
    internal double Value { get; }
    private Fraction(double value) => Value = value;

    /// <summary>A stated number: the raw entry point.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Of(double raw) => new(System.Double.IsNaN(raw)
        ? throw new System.ArgumentOutOfRangeException(nameof(raw), "a number is not NaN.")
        : raw);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Of(int raw) => new(raw);
    public static Fraction One { get; } = new(1.0);
    public static Fraction Zero { get; } = new(0.0);

    /// <summary>The number's round-trip-exact text: stable across
    /// processes and runtimes, which is what a state-keyed seed needs.</summary>
    public string RoundTripText()
        => Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Display and boundary readout: exposes the raw number for UI,
    /// export, and test assertions without round-tripping through text.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double ToDisplayDouble() => Value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Abs() => new(System.Math.Abs(Value));

    /// <summary>e raised to this number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Exp() => new(System.Math.Exp(Value));

    /// <summary>The natural logarithm.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Log() => new(System.Math.Log(Value));

    /// <summary>This number raised to another.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Pow(Fraction exponent) => new(System.Math.Pow(Value, exponent.Value));

    /// <summary>The non-negative square root of this number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Sqrt() => new(System.Double.IsNaN(Value) || Value < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(Value), "square root requires a non-negative number.")
        : System.Math.Sqrt(System.Math.Max(0.0, Value)));

    /// <summary>The cosine and sine of this number in radians, plus two-argument arctangent.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Cos() => new(System.Math.Cos(Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Sin() => new(System.Math.Sin(Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Atan2(Fraction y, Fraction x) => new(System.Math.Atan2(y.Value, x.Value));

    /// <summary>Integer rounding doors for grid/chunk indexing inside the unit system.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int FloorToInt() => (int)System.Math.Floor(Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CeilingToInt() => (int)System.Math.Ceiling(Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long RoundToLong() => (long)System.Math.Round(Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Floor() => new(System.Math.Floor(Value));

    /// <summary>This number held inside a band, and inside zero to one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction LimitTo(Fraction low, Fraction high)
        => new(System.Math.Min(high.Value, System.Math.Max(low.Value, Value)));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Limit01() => new(System.Math.Min(1.0, System.Math.Max(0.0, Value)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Min(Fraction other) => this <= other ? this : other;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Max(Fraction other) => this >= other ? this : other;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator +(Fraction a, Fraction b) => new(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator -(Fraction a, Fraction b) => new(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator -(Fraction a) => new(-a.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(Fraction a, Fraction b) => new(a.Value * b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(Fraction a, Fraction b) => new(a.Value / b.Value);

    private static double R(double v) => System.Math.Round(v, 9);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Eq(double a, double b)
    {
        if (a == b) return true;
        double d = a - b;
        return d <= 2e-9 && d >= -2e-9 && R(a) == R(b);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Lt(double a, double b)
    {
        double d = a - b;
        return d < -2e-9 ? true : d > 2e-9 ? false : R(a) < R(b);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Le(double a, double b)
    {
        double d = a - b;
        return d < -2e-9 ? true : d > 2e-9 ? false : R(a) <= R(b);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Fraction a, Fraction b) => Eq(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Fraction a, Fraction b) => !Eq(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <(Fraction a, Fraction b) => Lt(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >(Fraction a, Fraction b) => Lt(b.Value, a.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <=(Fraction a, Fraction b) => Le(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >=(Fraction a, Fraction b) => Le(b.Value, a.Value);
    public bool Equals(Fraction other) => this == other;
    public override bool Equals(object? obj) => obj is Fraction f && this == f;
    public override int GetHashCode() => R(Value).GetHashCode();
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
    /// <summary>This kilograms as a number of kilograms.</summary>
    public Fraction Kg() => Fraction.Of(Value);

    public static Kilogram Kg(Fraction number) => Create(number.Value);

    /// <summary>A kilograms scaled by a dimensionless factor.</summary>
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
    public override bool Equals(object? obj) => obj is Kilogram k && this == k;
    public override int GetHashCode() => R(Value).GetHashCode();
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
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter Create(double raw) => System.Double.IsNaN(raw)
        ? throw new System.ArgumentOutOfRangeException(nameof(raw), "a length is not NaN.")
        : new Meter(raw);

    /// <summary>The engine's own construction of a length it computed.
    /// Raw entry stays <see cref="Create"/> at definition and parse
    /// sites.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Meter FromRaw(double value) => new(value);
    /// <summary>This length as a number of metres.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Meters() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter Meters(Fraction number) => new(number.Value);

    /// <summary>A length scaled by a dimensionless factor.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator *(Meter a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second length fit in the first.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(Meter a, Meter b) => Fraction.Of(a.Value / b.Value);

    /// <summary>The shorter and the longer of two lengths.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter Min(Meter a, Meter b) => a <= b ? a : b;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter Max(Meter a, Meter b) => a >= b ? a : b;

    /// <summary>The origin of a route, and a standing position.</summary>
    public static Meter Zero => new(0.0);

    /// <summary>Lengths add and subtract as lengths.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator +(Meter a, Meter b) => new(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator -(Meter a, Meter b) => new(a.Value - b.Value);

    /// <summary>The length the other way — back along the route.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator -(Meter a) => new(-a.Value);

    /// <summary>A run of ground at a grade rises this much: run times
    /// grade.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator *(Meter run, GradePct grade)
        => new(run.Value * grade.Value / 100.0);

    /// <summary>How long a distance takes at a pace, in world
    /// seconds.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldSeconds operator /(Meter distance, SpeedMps pace)
        => WorldSeconds.FromRaw(distance.Value / pace.Value);

    /// <summary>The distance with its sign dropped.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter Abs() => new(System.Math.Abs(Value));

    /// <summary>A display door: this length on a strip drawn at the given
    /// scale. The renderer draws pixels; the model's arithmetic never sees
    /// this.</summary>
    public float Pixels(PixelsPerMetre scale) => (float)(Value * scale.Value);

    private static double R(double v) => System.Math.Round(v, 6);   // micrometres
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Eq(double a, double b)
    {
        if (a == b) return true;
        double d = a - b;
        return d <= 2e-6 && d >= -2e-6 && R(a) == R(b);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Lt(double a, double b)
    {
        double d = a - b;
        return d < -2e-6 ? true : d > 2e-6 ? false : R(a) < R(b);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Le(double a, double b)
    {
        double d = a - b;
        return d < -2e-6 ? true : d > 2e-6 ? false : R(a) <= R(b);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Meter a, Meter b) => Eq(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Meter a, Meter b) => !Eq(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <(Meter a, Meter b) => Lt(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >(Meter a, Meter b) => Lt(b.Value, a.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <=(Meter a, Meter b) => Le(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >=(Meter a, Meter b) => Le(b.Value, a.Value);
    public bool Equals(Meter other) => this == other;
    public override bool Equals(object? obj) => obj is Meter m && this == m;
    public override int GetHashCode() => R(Value).GetHashCode();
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
    public override bool Equals(object? obj) => obj is Second s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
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
    public override bool Equals(object? obj) => obj is WorldHours h && this == h;
    public override int GetHashCode() => R(Value).GetHashCode();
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

    public static WorldSeconds Seconds(Fraction number) => Seconds(number.Value);

    /// <summary>A stretch of world time scaled by a dimensionless factor.</summary>
    public static WorldSeconds operator *(WorldSeconds a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second stretch fit in the first.</summary>
    public static Fraction operator /(WorldSeconds a, WorldSeconds b) => Fraction.Of(a.Value / b.Value);

    /// <summary>What is left of this stretch once whole spans of the other
    /// are taken out — where the step grid's phase comes from.</summary>
    public WorldSeconds Remainder(WorldSeconds span) => new(Value % span.Value);

    /// <summary>The shorter and the longer of two stretches of world time.</summary>
    public static WorldSeconds Min(WorldSeconds a, WorldSeconds b) => a <= b ? a : b;
    public static WorldSeconds Max(WorldSeconds a, WorldSeconds b) => a >= b ? a : b;
    public static WorldSeconds Seconds(double worldSeconds) => new(System.Double.IsNaN(worldSeconds) || R(worldSeconds) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(worldSeconds), "world time runs forward.")
        : worldSeconds);
    public static WorldSeconds Zero => new(0.0);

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
    public override bool Equals(object? obj) => obj is WorldSeconds s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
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
    public override bool Equals(object? obj) => obj is WorldMinutes m && this == m;
    public override int GetHashCode() => R(Value).GetHashCode();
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

    public static HourOfDay Hours(Fraction number) => Hours(number.Value);

    /// <summary>How far one hour of day is from another, along the day —
    /// a stretch of world time.</summary>
    public static WorldHours operator -(HourOfDay a, HourOfDay b) => WorldHours.FromRaw(a.Value - b.Value);
    public static HourOfDay Hours(double hours) => new(System.Double.IsNaN(hours) || R(hours) < 0.0 || R(hours) > 24.0
        ? throw new System.ArgumentOutOfRangeException(nameof(hours), "an hour of day is within [0, 24].")
        : hours);

    /// <summary>This hour moved on by a stretch of world time, wrapping at
    /// midnight.</summary>
    public HourOfDay HoursLater(WorldHours later)
    {
        double moved = (Value + later.Value) % 24.0;
        return new(moved < 0.0 ? moved + 24.0 : moved);
    }

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(HourOfDay a, HourOfDay b) => R(a.Value) == R(b.Value);
    public static bool operator !=(HourOfDay a, HourOfDay b) => R(a.Value) != R(b.Value);
    public static bool operator <(HourOfDay a, HourOfDay b) => R(a.Value) < R(b.Value);
    public static bool operator >(HourOfDay a, HourOfDay b) => R(a.Value) > R(b.Value);
    public static bool operator <=(HourOfDay a, HourOfDay b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(HourOfDay a, HourOfDay b) => R(a.Value) >= R(b.Value);
    public bool Equals(HourOfDay other) => this == other;
    public override bool Equals(object? obj) => obj is HourOfDay t && this == t;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.##} h";
}

// --- quantities: kilograms, load, speed, grade

/// <summary>The survivor's body mass.</summary>
[Unit]
public readonly struct MassKg : IEquatable<MassKg>, IFormattable
{
    internal double Value { get; }
    private MassKg(double value) => Value = value;
    internal static MassKg FromRaw(double value) => new(value);
    /// <summary>This kilograms as a number of kilograms.</summary>
    public Fraction Kg() => Fraction.Of(Value);

    public static MassKg Kg(Fraction number) => new(number.Value);

    /// <summary>Body plus load.</summary>
    public static MassKg operator +(MassKg mass, LoadKg load) => new(mass.Value + load.Value);

    /// <summary>Masses add and subtract as masses.</summary>
    public static MassKg operator +(MassKg a, MassKg b) => new(a.Value + b.Value);
    public static MassKg operator -(MassKg a, MassKg b) => new(a.Value - b.Value);
    public static MassKg Zero { get; } = new(0.0);

    /// <summary>A kilograms scaled by a dimensionless factor.</summary>
    public static MassKg operator *(MassKg mass, Fraction factor) => new(mass.Value * factor.Value);

    /// <summary>How many times the second kilograms fits in the first.</summary>
    public static Fraction operator /(MassKg a, MassKg b) => Fraction.Of(a.Value / b.Value);
    public static MassKg From(Kilogram mass) => new(mass.Value);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(MassKg a, MassKg b) => R(a.Value) == R(b.Value);
    public static bool operator !=(MassKg a, MassKg b) => R(a.Value) != R(b.Value);
    public static bool operator <(MassKg a, MassKg b) => R(a.Value) < R(b.Value);
    public static bool operator >(MassKg a, MassKg b) => R(a.Value) > R(b.Value);
    public static bool operator <=(MassKg a, MassKg b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(MassKg a, MassKg b) => R(a.Value) >= R(b.Value);
    public bool Equals(MassKg other) => this == other;
    public override bool Equals(object? obj) => obj is MassKg m && this == m;
    public override int GetHashCode() => R(Value).GetHashCode();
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

    public static LoadKg Kg(Fraction number) => new(number.Value);

    /// <summary>The load with its sign dropped.</summary>
    public LoadKg Abs() => new(System.Math.Abs(Value));

    /// <summary>A load scaled by a dimensionless factor.</summary>
    public static LoadKg operator *(LoadKg load, Fraction factor) => new(load.Value * factor.Value);

    /// <summary>What share of the body's kilograms the load is.</summary>
    public static Fraction operator /(LoadKg load, MassKg mass) => Fraction.Of(load.Value / mass.Value);
    public static LoadKg From(Kilogram kilograms) => new(kilograms.Value);
    public static LoadKg Zero { get; } = new(0.0);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(LoadKg a, LoadKg b) => R(a.Value) == R(b.Value);
    public static bool operator !=(LoadKg a, LoadKg b) => R(a.Value) != R(b.Value);
    public static bool operator <(LoadKg a, LoadKg b) => R(a.Value) < R(b.Value);
    public static bool operator >(LoadKg a, LoadKg b) => R(a.Value) > R(b.Value);
    public static bool operator <=(LoadKg a, LoadKg b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(LoadKg a, LoadKg b) => R(a.Value) >= R(b.Value);
    public bool Equals(LoadKg other) => this == other;
    public override bool Equals(object? obj) => obj is LoadKg l && this == l;
    public override int GetHashCode() => R(Value).GetHashCode();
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

    public static SpeedMps Mps(Fraction number) => new(number.Value);

    /// <summary>This pace in kilometres per hour.</summary>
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

    /// <summary>The ground covered at this pace over a stretch of world
    /// time.</summary>
    public static Meter operator *(SpeedMps pace, WorldSeconds time)
        => Meter.FromRaw(pace.Value * time.Value);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(SpeedMps a, SpeedMps b) => R(a.Value) == R(b.Value);
    public static bool operator !=(SpeedMps a, SpeedMps b) => R(a.Value) != R(b.Value);
    public static bool operator <(SpeedMps a, SpeedMps b) => R(a.Value) < R(b.Value);
    public static bool operator >(SpeedMps a, SpeedMps b) => R(a.Value) > R(b.Value);
    public static bool operator <=(SpeedMps a, SpeedMps b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(SpeedMps a, SpeedMps b) => R(a.Value) >= R(b.Value);
    public bool Equals(SpeedMps other) => this == other;
    public override bool Equals(object? obj) => obj is SpeedMps s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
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
    public Fraction Percent() => Model.Fraction.Of(Value);

    public static GradePct Percent(Fraction number) => Pct(number.Value);

    /// <summary>The grade as a fraction of run: 12% is 0.12.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    /// <summary>The grade with its sign dropped.</summary>
    public GradePct Abs() => new(System.Math.Abs(Value));

    /// <summary>A grade scaled by a dimensionless factor.</summary>
    public static GradePct operator *(GradePct grade, Fraction factor) => new(grade.Value * factor.Value);

    /// <summary>How many times the second grade fits in the first.</summary>
    public static Fraction operator /(GradePct a, GradePct b) => Model.Fraction.Of(a.Value / b.Value);
    public static GradePct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < -100.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "a grade runs -100% to +100%: steeper is a cliff, not a hill.")
        : pct);

    /// <summary>The grade the other way — crossing the same ground in the
    /// opposite direction of travel.</summary>
    public static GradePct operator -(GradePct grade) => new(-grade.Value);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(GradePct a, GradePct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(GradePct a, GradePct b) => R(a.Value) != R(b.Value);
    public static bool operator <(GradePct a, GradePct b) => R(a.Value) < R(b.Value);
    public static bool operator >(GradePct a, GradePct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(GradePct a, GradePct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(GradePct a, GradePct b) => R(a.Value) >= R(b.Value);
    public bool Equals(GradePct other) => this == other;
    public override bool Equals(object? obj) => obj is GradePct g && this == g;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#}%";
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

    public static PowerW W(Fraction number) => new(number.Value);

    /// <summary>Powers add and subtract as powers.</summary>
    public static PowerW operator +(PowerW a, PowerW b) => new(a.Value + b.Value);
    public static PowerW operator -(PowerW a, PowerW b) => new(a.Value - b.Value);

    /// <summary>One power as a share of another.</summary>
    public static Fraction operator /(PowerW a, PowerW b) => Fraction.Of(a.Value / b.Value);

    /// <summary>A power scaled by a dimensionless factor.</summary>
    public static PowerW operator *(PowerW a, Fraction factor) => new(a.Value * factor.Value);
    public static PowerW operator /(PowerW a, Fraction factor) => new(a.Value / factor.Value);

    /// <summary>Work done at this power for a stretch of world time.</summary>
    public static EnergyJ operator *(PowerW power, WorldSeconds time)
        => EnergyJ.FromRaw(power.Value * time.Value);

    /// <summary>The weaker and the stronger of two powers.</summary>
    public static PowerW Min(PowerW a, PowerW b) => a <= b ? a : b;
    public static PowerW Max(PowerW a, PowerW b) => a >= b ? a : b;
    public static PowerW Zero { get; } = new(0.0);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(PowerW a, PowerW b) => R(a.Value) == R(b.Value);
    public static bool operator !=(PowerW a, PowerW b) => R(a.Value) != R(b.Value);
    public static bool operator <(PowerW a, PowerW b) => R(a.Value) < R(b.Value);
    public static bool operator >(PowerW a, PowerW b) => R(a.Value) > R(b.Value);
    public static bool operator <=(PowerW a, PowerW b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(PowerW a, PowerW b) => R(a.Value) >= R(b.Value);
    public bool Equals(PowerW other) => this == other;
    public override bool Equals(object? obj) => obj is PowerW p && this == p;
    public override int GetHashCode() => R(Value).GetHashCode();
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
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(EnergyJ a, EnergyJ b) => R(a.Value) == R(b.Value);
    public static bool operator !=(EnergyJ a, EnergyJ b) => R(a.Value) != R(b.Value);
    public static bool operator <(EnergyJ a, EnergyJ b) => R(a.Value) < R(b.Value);
    public static bool operator >(EnergyJ a, EnergyJ b) => R(a.Value) > R(b.Value);
    public static bool operator <=(EnergyJ a, EnergyJ b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(EnergyJ a, EnergyJ b) => R(a.Value) >= R(b.Value);
    public bool Equals(EnergyJ other) => this == other;
    public override bool Equals(object? obj) => obj is EnergyJ e && this == e;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} J";
}

/// <summary>Food energy, in kilocalories: what a meal carries and what the
/// stomach holds.</summary>
[Unit]
public readonly struct EnergyKcal : IEquatable<EnergyKcal>, IFormattable
{
    internal double Value { get; }
    public static EnergyKcal Zero { get; } = new(0.0);
    private EnergyKcal(double value) => Value = value;
    internal static EnergyKcal FromRaw(double value) => new(value);
    /// <summary>This energy as a number of kilocalories.</summary>
    public Fraction Kcal() => Fraction.Of(Value);

    public static EnergyKcal Kcal(Fraction number) => new(number.Value);

    /// <summary>Energies add and subtract as energies.</summary>
    public static EnergyKcal operator +(EnergyKcal a, EnergyKcal b) => new(a.Value + b.Value);
    public static EnergyKcal operator -(EnergyKcal a, EnergyKcal b) => new(a.Value - b.Value);

    /// <summary>One energy against another, for the empty-stomach tests.</summary>
    public static bool operator >(EnergyKcal a, EnergyKcal b) => R(a.Value) > R(b.Value);
    public static bool operator <(EnergyKcal a, EnergyKcal b) => R(a.Value) < R(b.Value);
    public static bool operator >=(EnergyKcal a, EnergyKcal b) => R(a.Value) >= R(b.Value);
    public static bool operator <=(EnergyKcal a, EnergyKcal b) => R(a.Value) <= R(b.Value);

    /// <summary>Ratio of two energies.</summary>
    public static Fraction operator /(EnergyKcal a, EnergyKcal b) => Fraction.Of(a.Value / b.Value);

    /// <summary>Energy scaled by a dimensionless factor.</summary>
    public static EnergyKcal operator *(EnergyKcal a, Fraction factor) => new(a.Value * factor.Value);

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(EnergyKcal a, EnergyKcal b) => R(a.Value) == R(b.Value);
    public static bool operator !=(EnergyKcal a, EnergyKcal b) => R(a.Value) != R(b.Value);
    public bool Equals(EnergyKcal other) => this == other;
    public override bool Equals(object? obj) => obj is EnergyKcal e && this == e;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} kcal";
}

// --- quantities: the body's percents

/// <summary>A percent of a tank or a store per world hour: the rate an
/// event inverts to find when a threshold is reached.</summary>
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

    public static PctPerHour PerHour(Fraction number) => PerHour(number.Value);

    public static PctPerHour FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>A rate scaled by a dimensionless factor.</summary>
    public static PctPerHour operator *(PctPerHour rate, Fraction factor) => new(rate.Value * factor.Value);

    /// <summary>How many times the second rate fits in the first.</summary>
    public static Fraction operator /(PctPerHour a, PctPerHour b) => Fraction.Of(a.Value / b.Value);

    /// <summary>The points a rate puts on a scale over a stretch of world
    /// time.</summary>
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
    public override bool Equals(object? obj) => obj is PctPerHour p && this == p;
    public override int GetHashCode() => R(Value).GetHashCode();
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
    public Fraction Percent() => Model.Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static StrengthPct Pct(Fraction number) => Pct(number.Value);

    public static StrengthPct FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static StrengthPct operator +(StrengthPct a, StrengthPct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading.</summary>
    public static StrengthPct operator *(StrengthPct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(StrengthPct a, StrengthPct b) => Model.Fraction.Of(a.Value / b.Value);
    public static StrengthPct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "strength is a percent of the fresh max: 0 to 100.")
        : pct);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(StrengthPct a, StrengthPct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(StrengthPct a, StrengthPct b) => R(a.Value) != R(b.Value);
    public static bool operator <(StrengthPct a, StrengthPct b) => R(a.Value) < R(b.Value);
    public static bool operator >(StrengthPct a, StrengthPct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(StrengthPct a, StrengthPct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(StrengthPct a, StrengthPct b) => R(a.Value) >= R(b.Value);
    public bool Equals(StrengthPct other) => this == other;
    public override bool Equals(object? obj) => obj is StrengthPct s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>A muscle group's reserve tank, as a percent of its own full.</summary>
[Unit]
public readonly struct ReserveTankPct : IEquatable<ReserveTankPct>, IFormattable
{
    internal double Value { get; }
    private ReserveTankPct(double value) => Value = value;
    internal static ReserveTankPct FromRaw(double value) => new(value);
    /// <summary>This tank as the number of percent of its own full it is.</summary>
    public Fraction Percent() => Model.Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static ReserveTankPct Pct(Fraction number) => Pct(number.Value);

    public static ReserveTankPct FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static ReserveTankPct operator +(ReserveTankPct a, ReserveTankPct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading.</summary>
    public static ReserveTankPct operator *(ReserveTankPct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(ReserveTankPct a, ReserveTankPct b) => Model.Fraction.Of(a.Value / b.Value);

    /// <summary>The tank drawn down by a rate's points.</summary>
    public static ReserveTankPct operator -(ReserveTankPct tank, PctPoints points) => new(tank.Value - points.Value);
    public static ReserveTankPct operator +(ReserveTankPct tank, PctPoints points) => new(tank.Value + points.Value);
    public static ReserveTankPct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "a tank is a percent of its own full: 0 to 100.")
        : pct);
    public static ReserveTankPct Zero { get; } = new(0.0);

    /// <summary>How far one tank sits above another reading, a difference
    /// on the same scale.</summary>
    public static ReserveTankPct operator -(ReserveTankPct a, ReserveTankPct b) => new(a.Value - b.Value);

    /// <summary>The world hours a tank takes to reach a threshold at a
    /// rate.</summary>
    public static WorldHours operator /(ReserveTankPct gap, PctPerHour rate)
        => WorldHours.FromRaw(gap.Value / rate.Value);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(ReserveTankPct a, ReserveTankPct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(ReserveTankPct a, ReserveTankPct b) => R(a.Value) != R(b.Value);
    public static bool operator <(ReserveTankPct a, ReserveTankPct b) => R(a.Value) < R(b.Value);
    public static bool operator >(ReserveTankPct a, ReserveTankPct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(ReserveTankPct a, ReserveTankPct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(ReserveTankPct a, ReserveTankPct b) => R(a.Value) >= R(b.Value);
    public bool Equals(ReserveTankPct other) => this == other;
    public override bool Equals(object? obj) => obj is ReserveTankPct r && this == r;
    public override int GetHashCode() => R(Value).GetHashCode();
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
    public Fraction Percent() => Model.Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static GlycogenPct Pct(Fraction number) => Pct(number.Value);

    public static GlycogenPct FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static GlycogenPct operator +(GlycogenPct a, GlycogenPct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading.</summary>
    public static GlycogenPct operator *(GlycogenPct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(GlycogenPct a, GlycogenPct b) => Model.Fraction.Of(a.Value / b.Value);

    /// <summary>The store drawn down by a rate's points.</summary>
    public static GlycogenPct operator -(GlycogenPct store, PctPoints points) => new(store.Value - points.Value);
    public static GlycogenPct operator +(GlycogenPct store, PctPoints points) => new(store.Value + points.Value);
    public static GlycogenPct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "the store is a percent of its full: 0 to 100.")
        : pct);

    /// <summary>An empty store.</summary>
    public static GlycogenPct Zero { get; } = new(0.0);

    /// <summary>How far the store sits above another reading.</summary>
    public static GlycogenPct operator -(GlycogenPct a, GlycogenPct b) => new(a.Value - b.Value);

    /// <summary>The world hours the store takes to reach a threshold at a
    /// rate.</summary>
    public static WorldHours operator /(GlycogenPct gap, PctPerHour rate)
        => WorldHours.FromRaw(gap.Value / rate.Value);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(GlycogenPct a, GlycogenPct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(GlycogenPct a, GlycogenPct b) => R(a.Value) != R(b.Value);
    public static bool operator <(GlycogenPct a, GlycogenPct b) => R(a.Value) < R(b.Value);
    public static bool operator >(GlycogenPct a, GlycogenPct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(GlycogenPct a, GlycogenPct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(GlycogenPct a, GlycogenPct b) => R(a.Value) >= R(b.Value);
    public bool Equals(GlycogenPct other) => this == other;
    public override bool Equals(object? obj) => obj is GlycogenPct g && this == g;
    public override int GetHashCode() => R(Value).GetHashCode();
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
    public Fraction Percent() => Model.Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static EimdPct Pct(Fraction number) => Pct(number.Value);

    public static EimdPct FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static EimdPct operator +(EimdPct a, EimdPct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading.</summary>
    public static EimdPct operator *(EimdPct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(EimdPct a, EimdPct b) => Model.Fraction.Of(a.Value / b.Value);

    /// <summary>Damage accrued, and damage paid down with time.</summary>
    public static EimdPct operator +(EimdPct damage, PctPoints points) => new(damage.Value + points.Value);
    public static EimdPct operator -(EimdPct damage, PctPoints points) => new(damage.Value - points.Value);
    public static EimdPct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "damage is a percent: 0 to 100.")
        : pct);
    public static EimdPct Zero { get; } = new(0.0);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(EimdPct a, EimdPct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(EimdPct a, EimdPct b) => R(a.Value) != R(b.Value);
    public static bool operator <(EimdPct a, EimdPct b) => R(a.Value) < R(b.Value);
    public static bool operator >(EimdPct a, EimdPct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(EimdPct a, EimdPct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(EimdPct a, EimdPct b) => R(a.Value) >= R(b.Value);
    public bool Equals(EimdPct other) => this == other;
    public override bool Equals(object? obj) => obj is EimdPct e && this == e;
    public override int GetHashCode() => R(Value).GetHashCode();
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
    public Fraction Percent() => Model.Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static DemandPct Pct(Fraction number) => Pct(number.Value);

    public static DemandPct FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static DemandPct operator +(DemandPct a, DemandPct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading.</summary>
    public static DemandPct operator *(DemandPct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(DemandPct a, DemandPct b) => Model.Fraction.Of(a.Value / b.Value);

    /// <summary>This demand read against what the group can do now,
    /// rather than against its fresh max — a different scale, and the
    /// reason the two types do not mix.</summary>
    public RelativeDemandPct RelativeTo(StrengthPct current)
        => RelativeDemandPct.FromRaw(100.0 * Value / current.Value);
    public static DemandPct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0 || R(pct) > 100.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "a demand is a percent of the fresh max: 0 to 100.")
        : pct);
    public static DemandPct Zero { get; } = new(0.0);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(DemandPct a, DemandPct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(DemandPct a, DemandPct b) => R(a.Value) != R(b.Value);
    public static bool operator <(DemandPct a, DemandPct b) => R(a.Value) < R(b.Value);
    public static bool operator >(DemandPct a, DemandPct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(DemandPct a, DemandPct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(DemandPct a, DemandPct b) => R(a.Value) >= R(b.Value);
    public bool Equals(DemandPct other) => this == other;
    public override bool Equals(object? obj) => obj is DemandPct d && this == d;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#}%";
}

/// <summary>A demand read against the group's current capacity, not its
/// fresh max — a different scale from <see cref="DemandPct"/>; mixing them
/// is the error this type prevents.</summary>
[Unit]
public readonly struct RelativeDemandPct : IEquatable<RelativeDemandPct>, IFormattable
{
    internal double Value { get; }
    private RelativeDemandPct(double value) => Value = value;
    internal static RelativeDemandPct FromRaw(double value) => new(value);
    /// <summary>This demand as the number of percent of current capacity it is.</summary>
    public Fraction Percent() => Model.Fraction.Of(Value);

    /// <summary>The same figure as a fraction of one: 62.5% is 0.625.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static RelativeDemandPct Pct(Fraction number) => Pct(number.Value);

    public static RelativeDemandPct FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Two readings of the same scale, added.</summary>
    public static RelativeDemandPct operator +(RelativeDemandPct a, RelativeDemandPct b) => new(a.Value + b.Value);

    /// <summary>A share of this reading.</summary>
    public static RelativeDemandPct operator *(RelativeDemandPct a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second reading fit in the first.</summary>
    public static Fraction operator /(RelativeDemandPct a, RelativeDemandPct b) => Model.Fraction.Of(a.Value / b.Value);
    public static RelativeDemandPct Pct(double pct) => new(System.Double.IsNaN(pct) || R(pct) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(pct), "a demand read against current capacity cannot be negative.")
        : pct);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) == R(b.Value);
    public static bool operator !=(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) != R(b.Value);
    public static bool operator <(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) < R(b.Value);
    public static bool operator >(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) > R(b.Value);
    public static bool operator <=(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(RelativeDemandPct a, RelativeDemandPct b) => R(a.Value) >= R(b.Value);
    public bool Equals(RelativeDemandPct other) => this == other;
    public override bool Equals(object? obj) => obj is RelativeDemandPct r && this == r;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#}% of current";
}

// --- dimensionless fractions with names

/// <summary>Food availability: the fraction of full feeding the body has.</summary>
[Unit]
public readonly struct FoodFraction : IEquatable<FoodFraction>, IFormattable
{
    internal double Value { get; }
    private FoodFraction(double value) => Value = value;
    internal static FoodFraction FromRaw(double value) => new(value);
    /// <summary>This availability as a plain fraction of full feeding.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value);

    /// <summary>This fraction built from a dimensionless figure.</summary>
    public static FoodFraction Fraction(Fraction number) => Fraction(number.Value);

    public static FoodFraction FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Scaled by a dimensionless factor.</summary>
    public static FoodFraction operator *(FoodFraction a, Fraction factor) => new(a.Value * factor.Value);
    public static FoodFraction Fraction(double frac) => new(System.Double.IsNaN(frac) || R(frac) < 0.0 || R(frac) > 1.0
        ? throw new System.ArgumentOutOfRangeException(nameof(frac), "food availability is a fraction of full feeding: 0 to 1.")
        : frac);
    public static FoodFraction Full { get; } = new(1.0);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(FoodFraction a, FoodFraction b) => R(a.Value) == R(b.Value);
    public static bool operator !=(FoodFraction a, FoodFraction b) => R(a.Value) != R(b.Value);
    public static bool operator <(FoodFraction a, FoodFraction b) => R(a.Value) < R(b.Value);
    public static bool operator >(FoodFraction a, FoodFraction b) => R(a.Value) > R(b.Value);
    public static bool operator <=(FoodFraction a, FoodFraction b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(FoodFraction a, FoodFraction b) => R(a.Value) >= R(b.Value);
    public bool Equals(FoodFraction other) => this == other;
    public override bool Equals(object? obj) => obj is FoodFraction e && this == e;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.##}";
}

/// <summary>The share of a strength dose apportioned to the slow pool,
/// interpolated between the published anchors.</summary>
[Unit]
public readonly struct SlowShareFraction : IEquatable<SlowShareFraction>, IFormattable
{
    internal double Value { get; }
    private SlowShareFraction(double value) => Value = value;
    internal static SlowShareFraction FromRaw(double value) => new(value);
    /// <summary>This share as a plain fraction.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value);

    /// <summary>This fraction built from a dimensionless figure.</summary>
    public static SlowShareFraction Fraction(Fraction number) => Fraction(number.Value);

    public static SlowShareFraction FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Scaled by a dimensionless factor.</summary>
    public static SlowShareFraction operator *(SlowShareFraction a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>Shares add: the fast, mid and slow pools take the whole of
    /// a dose between them.</summary>
    public static SlowShareFraction operator +(SlowShareFraction a, SlowShareFraction b) => new(a.Value + b.Value);
    public static SlowShareFraction operator -(SlowShareFraction a, SlowShareFraction b) => new(a.Value - b.Value);
    public static SlowShareFraction Fraction(double frac) => new(System.Double.IsNaN(frac) || R(frac) < 0.0 || R(frac) > 1.0
        ? throw new System.ArgumentOutOfRangeException(nameof(frac), "the slow pool takes a share: 0 to 1.")
        : frac);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(SlowShareFraction a, SlowShareFraction b) => R(a.Value) == R(b.Value);
    public static bool operator !=(SlowShareFraction a, SlowShareFraction b) => R(a.Value) != R(b.Value);
    public static bool operator <(SlowShareFraction a, SlowShareFraction b) => R(a.Value) < R(b.Value);
    public static bool operator >(SlowShareFraction a, SlowShareFraction b) => R(a.Value) > R(b.Value);
    public static bool operator <=(SlowShareFraction a, SlowShareFraction b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(SlowShareFraction a, SlowShareFraction b) => R(a.Value) >= R(b.Value);
    public bool Equals(SlowShareFraction other) => this == other;
    public override bool Equals(object? obj) => obj is SlowShareFraction s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###}";
}

/// <summary>The scale applied to refuel and recovery rates while food is
/// short.</summary>
[Unit]
public readonly struct RateScaleFraction : IEquatable<RateScaleFraction>, IFormattable
{
    internal double Value { get; }
    private RateScaleFraction(double value) => Value = value;
    internal static RateScaleFraction FromRaw(double value) => new(value);
    /// <summary>This scale as a plain fraction of the full rate.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value);

    /// <summary>This fraction built from a dimensionless figure.</summary>
    public static RateScaleFraction Fraction(Fraction number) => Fraction(number.Value);

    public static RateScaleFraction FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Scaled by a dimensionless factor.</summary>
    public static RateScaleFraction operator *(RateScaleFraction a, Fraction factor) => new(a.Value * factor.Value);
    public static RateScaleFraction Fraction(double frac) => new(System.Double.IsNaN(frac) || R(frac) < 0.0 || R(frac) > 1.0
        ? throw new System.ArgumentOutOfRangeException(nameof(frac), "the scale takes a rate down: 0 to 1.")
        : frac);
    public static RateScaleFraction Zero { get; } = new(0.0);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(RateScaleFraction a, RateScaleFraction b) => R(a.Value) == R(b.Value);
    public static bool operator !=(RateScaleFraction a, RateScaleFraction b) => R(a.Value) != R(b.Value);
    public static bool operator <(RateScaleFraction a, RateScaleFraction b) => R(a.Value) < R(b.Value);
    public static bool operator >(RateScaleFraction a, RateScaleFraction b) => R(a.Value) > R(b.Value);
    public static bool operator <=(RateScaleFraction a, RateScaleFraction b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(RateScaleFraction a, RateScaleFraction b) => R(a.Value) >= R(b.Value);
    public bool Equals(RateScaleFraction other) => this == other;
    public override bool Equals(object? obj) => obj is RateScaleFraction r && this == r;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###}";
}

/// <summary>A fraction of capacity — usable capacity after coupling, the
/// coupling penalty itself, the endurance floor.</summary>
[Unit]
public readonly struct CapacityFraction : IEquatable<CapacityFraction>, IFormattable
{
    internal double Value { get; }
    private CapacityFraction(double value) => Value = value;
    internal static CapacityFraction FromRaw(double value) => new(value);
    /// <summary>This share of capacity as a plain fraction.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value);

    /// <summary>This fraction built from a dimensionless figure.</summary>
    public static CapacityFraction Fraction(Fraction number) => Fraction(number.Value);

    public static CapacityFraction FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Scaled by a dimensionless factor.</summary>
    public static CapacityFraction operator *(CapacityFraction a, Fraction factor) => new(a.Value * factor.Value);
    public static CapacityFraction Fraction(double frac) => new(System.Double.IsNaN(frac) || R(frac) < 0.0 || R(frac) > 1.0
        ? throw new System.ArgumentOutOfRangeException(nameof(frac), "a fraction of capacity: 0 to 1.")
        : frac);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(CapacityFraction a, CapacityFraction b) => R(a.Value) == R(b.Value);
    public static bool operator !=(CapacityFraction a, CapacityFraction b) => R(a.Value) != R(b.Value);
    public static bool operator <(CapacityFraction a, CapacityFraction b) => R(a.Value) < R(b.Value);
    public static bool operator >(CapacityFraction a, CapacityFraction b) => R(a.Value) > R(b.Value);
    public static bool operator <=(CapacityFraction a, CapacityFraction b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(CapacityFraction a, CapacityFraction b) => R(a.Value) >= R(b.Value);
    public bool Equals(CapacityFraction other) => this == other;
    public override bool Equals(object? obj) => obj is CapacityFraction c && this == c;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###}";
}

/// <summary>A display scale: how many pixels one metre is drawn at. The
/// renderer's unit, not a physical quantity.</summary>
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
    public override bool Equals(object? obj) => obj is PixelsPerMetre p && this == p;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} px/m";
}

/// <summary>A surface's terrain multiplier on the movement terms of the
/// locomotion cost: neutral ground is 1.00, costlier ground above.</summary>
[Unit]
public readonly struct TerrainMultiplier : IEquatable<TerrainMultiplier>, IFormattable
{
    internal double Value { get; }
    private TerrainMultiplier(double value) => Value = value;
    internal static TerrainMultiplier FromRaw(double value) => new(value);
    /// <summary>This ground as a plain multiple of neutral ground.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value);

    /// <summary>This fraction built from a dimensionless figure.</summary>
    public static TerrainMultiplier Fraction(Fraction number) => Fraction(number.Value);

    public static TerrainMultiplier FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Scaled by a dimensionless factor.</summary>
    public static TerrainMultiplier operator *(TerrainMultiplier a, Fraction factor) => new(a.Value * factor.Value);
    public static TerrainMultiplier Fraction(double frac) => new(System.Double.IsNaN(frac) || R(frac) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(frac), "terrain costs at least the neutral 0.")
        : frac);
    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(TerrainMultiplier a, TerrainMultiplier b) => R(a.Value) == R(b.Value);
    public static bool operator !=(TerrainMultiplier a, TerrainMultiplier b) => R(a.Value) != R(b.Value);
    public static bool operator <(TerrainMultiplier a, TerrainMultiplier b) => R(a.Value) < R(b.Value);
    public static bool operator >(TerrainMultiplier a, TerrainMultiplier b) => R(a.Value) > R(b.Value);
    public static bool operator <=(TerrainMultiplier a, TerrainMultiplier b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(TerrainMultiplier a, TerrainMultiplier b) => R(a.Value) >= R(b.Value);
    public bool Equals(TerrainMultiplier other) => this == other;
    public override bool Equals(object? obj) => obj is TerrainMultiplier t && this == t;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.00}";
}

/// <summary>Points on a percent scale: what a rate puts on a tank or a
/// store over a stretch of world time, and the gap a threshold is measured
/// across. The reading the points belong to is named by the quantity they
/// are taken off.</summary>
[Unit]
public readonly struct PctPoints : IEquatable<PctPoints>, IFormattable
{
    internal double Value { get; }
    private PctPoints(double value) => Value = value;
    internal static PctPoints FromRaw(double value) => new(value);

    /// <summary>The points as a plain number.</summary>
    public Fraction Points() => Fraction.Of(Value);

    public static PctPoints FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>Points built from a fraction already in points.</summary>
    public static PctPoints Points(Fraction number) => new(number.Value);

    /// <summary>Points built from a figure in points; never negative.</summary>
    public static PctPoints Points(double points) => new(System.Double.IsNaN(points) || R(points) < 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(points), "points are not negative.")
        : points);

    public static PctPoints Zero { get; } = new(0.0);

    public static PctPoints operator +(PctPoints a, PctPoints b) => new(a.Value + b.Value);
    public static PctPoints operator -(PctPoints a, PctPoints b) => new(a.Value - b.Value);
    public static PctPoints operator -(PctPoints a) => new(-a.Value);

    /// <summary>Points scaled by a dimensionless factor.</summary>
    public static PctPoints operator *(PctPoints a, Fraction factor) => new(a.Value * factor.Value);

    /// <summary>How many of the second run of points fit in the first.</summary>
    public static Fraction operator /(PctPoints a, PctPoints b) => Fraction.Of(a.Value / b.Value);

    /// <summary>The rate these points went on at over a stretch of world
    /// time.</summary>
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
    public override bool Equals(object? obj) => obj is PctPoints p && this == p;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} pts";
}

// --- quantities: fluid volume, temperature, concentration, cardio rate

/// <summary>Fluid volume in litres (total body water, gut water, sweat, drink).</summary>
[Unit]
public readonly struct VolumeL : IEquatable<VolumeL>, IFormattable
{
    internal double Value { get; }
    private VolumeL(double value) => Value = value;
    internal static VolumeL FromRaw(double value) => new(value);

    public static VolumeL Zero { get; } = new(0.0);

    public static VolumeL L(double litres) => new(System.Double.IsNaN(litres) || litres < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(litres), "a fluid volume is not negative.")
        : litres);

    public static VolumeL L(Fraction number) => L(number.Value);
    public static VolumeL FromArithmetic(Fraction figure) => new(figure.Value);

    /// <summary>This volume as a number of litres.</summary>
    public Fraction Litres() => Fraction.Of(Value);

    public static VolumeL operator +(VolumeL a, VolumeL b) => new(a.Value + b.Value);
    public static VolumeL operator -(VolumeL a, VolumeL b) => new(a.Value - b.Value);
    public static VolumeL operator *(VolumeL a, Fraction factor) => new(a.Value * factor.Value);
    public static Fraction operator /(VolumeL a, VolumeL b) => Fraction.Of(a.Value / b.Value);
    public static VolumeL Min(VolumeL a, VolumeL b) => a <= b ? a : b;
    public static VolumeL Max(VolumeL a, VolumeL b) => a >= b ? a : b;

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(VolumeL a, VolumeL b) => R(a.Value) == R(b.Value);
    public static bool operator !=(VolumeL a, VolumeL b) => R(a.Value) != R(b.Value);
    public static bool operator <(VolumeL a, VolumeL b) => R(a.Value) < R(b.Value);
    public static bool operator >(VolumeL a, VolumeL b) => R(a.Value) > R(b.Value);
    public static bool operator <=(VolumeL a, VolumeL b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(VolumeL a, VolumeL b) => R(a.Value) >= R(b.Value);
    public bool Equals(VolumeL other) => this == other;
    public override bool Equals(object? obj) => obj is VolumeL v && this == v;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} L";
}

/// <summary>Temperature in degrees Celsius (ambient, core, skin).</summary>
[Unit]
public readonly struct TempC : IEquatable<TempC>, IFormattable
{
    internal double Value { get; }
    private TempC(double value) => Value = value;
    internal static TempC FromRaw(double value) => new(value);

    public static TempC C(double celsius) => new(System.Double.IsNaN(celsius) || celsius < -273.15 - 5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(celsius), "temperature cannot fall below absolute zero.")
        : celsius);

    public static TempC C(Fraction number) => C(number.Value);

    /// <summary>This temperature as a number of degrees Celsius.</summary>
    public Fraction Celsius() => Fraction.Of(Value);

    /// <summary>Temperature difference (a - b) in Kelvin / degrees Celsius.</summary>
    public static Fraction operator -(TempC a, TempC b) => Fraction.Of(a.Value - b.Value);

    /// <summary>Temperature shifted by a delta in degrees Celsius.</summary>
    public static TempC operator +(TempC temp, Fraction deltaC) => C(temp.Value + deltaC.Value);
    public static TempC operator -(TempC temp, Fraction deltaC) => C(temp.Value - deltaC.Value);

    public static TempC Min(TempC a, TempC b) => a <= b ? a : b;
    public static TempC Max(TempC a, TempC b) => a >= b ? a : b;

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(TempC a, TempC b) => R(a.Value) == R(b.Value);
    public static bool operator !=(TempC a, TempC b) => R(a.Value) != R(b.Value);
    public static bool operator <(TempC a, TempC b) => R(a.Value) < R(b.Value);
    public static bool operator >(TempC a, TempC b) => R(a.Value) > R(b.Value);
    public static bool operator <=(TempC a, TempC b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(TempC a, TempC b) => R(a.Value) >= R(b.Value);
    public bool Equals(TempC other) => this == other;
    public override bool Equals(object? obj) => obj is TempC t && this == t;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} °C";
}

/// <summary>Electrolyte concentration in millimoles per litre (plasma [Na+], sweat [Na+]).</summary>
[Unit]
public readonly struct ConcentrationMmolL : IEquatable<ConcentrationMmolL>, IFormattable
{
    internal double Value { get; }
    private ConcentrationMmolL(double value) => Value = value;
    internal static ConcentrationMmolL FromRaw(double value) => new(value);

    public static ConcentrationMmolL Zero { get; } = new(0.0);

    public static ConcentrationMmolL MmolL(double mmolPerL) => new(System.Double.IsNaN(mmolPerL) || mmolPerL < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(mmolPerL), "a concentration is not negative.")
        : mmolPerL);

    public static ConcentrationMmolL MmolL(Fraction number) => MmolL(number.Value);

    /// <summary>This concentration as a number of mmol/L.</summary>
    public Fraction MmolPerL() => Fraction.Of(Value);

    /// <summary>Total solute in millimoles for a fluid volume.</summary>
    public static Fraction operator *(ConcentrationMmolL conc, VolumeL vol)
        => Fraction.Of(conc.Value * vol.Value);

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(ConcentrationMmolL a, ConcentrationMmolL b) => R(a.Value) == R(b.Value);
    public static bool operator !=(ConcentrationMmolL a, ConcentrationMmolL b) => R(a.Value) != R(b.Value);
    public static bool operator <(ConcentrationMmolL a, ConcentrationMmolL b) => R(a.Value) < R(b.Value);
    public static bool operator >(ConcentrationMmolL a, ConcentrationMmolL b) => R(a.Value) > R(b.Value);
    public static bool operator <=(ConcentrationMmolL a, ConcentrationMmolL b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(ConcentrationMmolL a, ConcentrationMmolL b) => R(a.Value) >= R(b.Value);
    public bool Equals(ConcentrationMmolL other) => this == other;
    public override bool Equals(object? obj) => obj is ConcentrationMmolL c && this == c;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} mmol/L";
}

/// <summary>Physiological frequency in beats or breaths per minute.</summary>
[Unit]
public readonly struct RateBpm : IEquatable<RateBpm>, IFormattable
{
    internal double Value { get; }
    private RateBpm(double value) => Value = value;
    internal static RateBpm FromRaw(double value) => new(value);

    public static RateBpm Zero { get; } = new(0.0);

    public static RateBpm Bpm(double perMin) => new(System.Double.IsNaN(perMin) || perMin < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(perMin), "a rate is not negative.")
        : perMin);

    public static RateBpm Bpm(Fraction number) => Bpm(number.Value);

    /// <summary>This rate as beats or breaths per minute.</summary>
    public Fraction PerMin() => Fraction.Of(Value);

    public static RateBpm operator +(RateBpm a, RateBpm b) => new(a.Value + b.Value);
    public static RateBpm operator -(RateBpm a, RateBpm b) => new(a.Value - b.Value);
    public static RateBpm operator *(RateBpm a, Fraction factor) => new(a.Value * factor.Value);
    public static RateBpm Min(RateBpm a, RateBpm b) => a <= b ? a : b;
    public static RateBpm Max(RateBpm a, RateBpm b) => a >= b ? a : b;

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(RateBpm a, RateBpm b) => R(a.Value) == R(b.Value);
    public static bool operator !=(RateBpm a, RateBpm b) => R(a.Value) != R(b.Value);
    public static bool operator <(RateBpm a, RateBpm b) => R(a.Value) < R(b.Value);
    public static bool operator >(RateBpm a, RateBpm b) => R(a.Value) > R(b.Value);
    public static bool operator <=(RateBpm a, RateBpm b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(RateBpm a, RateBpm b) => R(a.Value) >= R(b.Value);
    public bool Equals(RateBpm other) => this == other;
    public override bool Equals(object? obj) => obj is RateBpm r && this == r;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} /min";
}

// --- quantities: nutrition mass, fluid/mass rates, solute, thermal insulation

/// <summary>Macro-nutrient or biochemical substrate mass in grams (glycogen, carbohydrate, protein, fat).</summary>
[Unit]
public readonly struct MassG : IEquatable<MassG>, IFormattable
{
    internal double Value { get; }
    private MassG(double value) => Value = value;
    internal static MassG FromRaw(double value) => new(value);

    public static MassG Zero { get; } = new(0.0);

    public static MassG G(double grams) => new(!System.Double.IsFinite(grams) || grams < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(grams), "a mass in grams must be finite and not negative.")
        : System.Math.Max(0.0, grams));

    public static MassG G(Fraction number) => G(number.Value);
    public static MassG FromArithmetic(Fraction figure) => new(!System.Double.IsFinite(figure.Value)
        ? throw new System.ArgumentOutOfRangeException(nameof(figure), "a mass in grams must be finite.")
        : System.Math.Max(0.0, figure.Value));
    public static MassG From(Kilogram kg) => new(kg.Value * 1000.0);
    public static MassG From(MassKg kg) => new(kg.Value * 1000.0);

    /// <summary>This mass as a number of grams.</summary>
    public Fraction Grams() => Fraction.Of(Value);
    public Kilogram ToKilogram() => Kilogram.FromRaw(Value / 1000.0);

    public static MassG operator +(MassG a, MassG b) => new(a.Value + b.Value);
    public static MassG operator -(MassG a, MassG b) => new(a.Value - b.Value);
    public static MassG operator *(MassG a, Fraction factor) => new(a.Value * factor.Value);
    public static Fraction operator /(MassG a, MassG b) => Fraction.Of(a.Value / b.Value);
    public static MassG Min(MassG a, MassG b) => a <= b ? a : b;
    public static MassG Max(MassG a, MassG b) => a >= b ? a : b;
    public MassG LimitTo(MassG low, MassG high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(MassG a, MassG b) => R(a.Value) == R(b.Value);
    public static bool operator !=(MassG a, MassG b) => R(a.Value) != R(b.Value);
    public static bool operator <(MassG a, MassG b) => R(a.Value) < R(b.Value);
    public static bool operator >(MassG a, MassG b) => R(a.Value) > R(b.Value);
    public static bool operator <=(MassG a, MassG b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(MassG a, MassG b) => R(a.Value) >= R(b.Value);
    public bool Equals(MassG other) => this == other;
    public override bool Equals(object? obj) => obj is MassG m && this == m;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.##} g";
}

/// <summary>Substrate flux rate in grams per minute.</summary>
[Unit]
public readonly struct MassRateGPerMin : IEquatable<MassRateGPerMin>, IFormattable
{
    internal double Value { get; }
    private MassRateGPerMin(double value) => Value = value;

    public static MassRateGPerMin Zero { get; } = new(0.0);

    public static MassRateGPerMin GPerMin(double gramsPerMin) => new(!System.Double.IsFinite(gramsPerMin) || gramsPerMin < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(gramsPerMin), "a mass rate must be finite and not negative.")
        : System.Math.Max(0.0, gramsPerMin));

    public static MassRateGPerMin GPerMin(Fraction number) => GPerMin(number.Value);

    /// <summary>This rate as grams per minute.</summary>
    public Fraction GramsPerMin() => Fraction.Of(Value);

    public static MassRateGPerMin operator +(MassRateGPerMin a, MassRateGPerMin b) => new(a.Value + b.Value);
    public static MassRateGPerMin operator -(MassRateGPerMin a, MassRateGPerMin b) => new(a.Value - b.Value);
    public static MassRateGPerMin operator *(MassRateGPerMin a, Fraction factor) => new(a.Value * factor.Value);
    public static MassG operator *(MassRateGPerMin rate, WorldMinutes minutes) => MassG.FromRaw(rate.Value * minutes.Value);
    public static MassRateGPerMin Min(MassRateGPerMin a, MassRateGPerMin b) => a <= b ? a : b;
    public static MassRateGPerMin Max(MassRateGPerMin a, MassRateGPerMin b) => a >= b ? a : b;

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(MassRateGPerMin a, MassRateGPerMin b) => R(a.Value) == R(b.Value);
    public static bool operator !=(MassRateGPerMin a, MassRateGPerMin b) => R(a.Value) != R(b.Value);
    public static bool operator <(MassRateGPerMin a, MassRateGPerMin b) => R(a.Value) < R(b.Value);
    public static bool operator >(MassRateGPerMin a, MassRateGPerMin b) => R(a.Value) > R(b.Value);
    public static bool operator <=(MassRateGPerMin a, MassRateGPerMin b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(MassRateGPerMin a, MassRateGPerMin b) => R(a.Value) >= R(b.Value);
    public bool Equals(MassRateGPerMin other) => this == other;
    public override bool Equals(object? obj) => obj is MassRateGPerMin r && this == r;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} g/min";
}

/// <summary>Fluid flow rate in litres per hour (sweat, urine, gut absorption).</summary>
[Unit]
public readonly struct VolumeRateLPerHour : IEquatable<VolumeRateLPerHour>, IFormattable
{
    internal double Value { get; }
    private VolumeRateLPerHour(double value) => Value = value;

    public static VolumeRateLPerHour Zero { get; } = new(0.0);

    public static VolumeRateLPerHour LPerHour(double litresPerHour) => new(!System.Double.IsFinite(litresPerHour) || litresPerHour < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(litresPerHour), "a fluid rate must be finite and not negative.")
        : System.Math.Max(0.0, litresPerHour));

    public static VolumeRateLPerHour LPerHour(Fraction number) => LPerHour(number.Value);

    /// <summary>This rate as litres per hour.</summary>
    public Fraction LitresPerHour() => Fraction.Of(Value);

    public static VolumeRateLPerHour operator +(VolumeRateLPerHour a, VolumeRateLPerHour b) => new(a.Value + b.Value);
    public static VolumeRateLPerHour operator -(VolumeRateLPerHour a, VolumeRateLPerHour b) => new(a.Value - b.Value);
    public static VolumeRateLPerHour operator *(VolumeRateLPerHour a, Fraction factor) => new(a.Value * factor.Value);
    public static VolumeL operator *(VolumeRateLPerHour rate, WorldHours hours) => VolumeL.FromRaw(rate.Value * hours.Value);
    public static VolumeRateLPerHour Min(VolumeRateLPerHour a, VolumeRateLPerHour b) => a <= b ? a : b;
    public static VolumeRateLPerHour Max(VolumeRateLPerHour a, VolumeRateLPerHour b) => a >= b ? a : b;

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(VolumeRateLPerHour a, VolumeRateLPerHour b) => R(a.Value) == R(b.Value);
    public static bool operator !=(VolumeRateLPerHour a, VolumeRateLPerHour b) => R(a.Value) != R(b.Value);
    public static bool operator <(VolumeRateLPerHour a, VolumeRateLPerHour b) => R(a.Value) < R(b.Value);
    public static bool operator >(VolumeRateLPerHour a, VolumeRateLPerHour b) => R(a.Value) > R(b.Value);
    public static bool operator <=(VolumeRateLPerHour a, VolumeRateLPerHour b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(VolumeRateLPerHour a, VolumeRateLPerHour b) => R(a.Value) >= R(b.Value);
    public bool Equals(VolumeRateLPerHour other) => this == other;
    public override bool Equals(object? obj) => obj is VolumeRateLPerHour r && this == r;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} L/h";
}

/// <summary>Electrolyte amount in millimoles (total exchangeable sodium pool, sweat/urine loss).</summary>
[Unit]
public readonly struct SoluteMmol : IEquatable<SoluteMmol>, IFormattable
{
    internal double Value { get; }
    private SoluteMmol(double value) => Value = value;
    internal static SoluteMmol FromRaw(double value) => new(value);

    public static SoluteMmol Zero { get; } = new(0.0);

    public static SoluteMmol Mmol(double millimoles) => new(!System.Double.IsFinite(millimoles) || millimoles < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(millimoles), "a solute amount must be finite and not negative.")
        : System.Math.Max(0.0, millimoles));

    public static SoluteMmol Mmol(Fraction number) => Mmol(number.Value);
    public static SoluteMmol FromArithmetic(Fraction figure) => new(!System.Double.IsFinite(figure.Value)
        ? throw new System.ArgumentOutOfRangeException(nameof(figure), "a solute amount must be finite.")
        : System.Math.Max(0.0, figure.Value));

    /// <summary>This solute quantity as millimoles.</summary>
    public Fraction Millimoles() => Fraction.Of(Value);

    public static SoluteMmol operator +(SoluteMmol a, SoluteMmol b) => new(a.Value + b.Value);
    public static SoluteMmol operator -(SoluteMmol a, SoluteMmol b) => new(a.Value - b.Value);
    public static SoluteMmol operator *(SoluteMmol a, Fraction factor) => new(a.Value * factor.Value);
    public static ConcentrationMmolL operator /(SoluteMmol amount, VolumeL vol) => ConcentrationMmolL.FromRaw(amount.Value / vol.Value);
    public static SoluteMmol Min(SoluteMmol a, SoluteMmol b) => a <= b ? a : b;
    public static SoluteMmol Max(SoluteMmol a, SoluteMmol b) => a >= b ? a : b;

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(SoluteMmol a, SoluteMmol b) => R(a.Value) == R(b.Value);
    public static bool operator !=(SoluteMmol a, SoluteMmol b) => R(a.Value) != R(b.Value);
    public static bool operator <(SoluteMmol a, SoluteMmol b) => R(a.Value) < R(b.Value);
    public static bool operator >(SoluteMmol a, SoluteMmol b) => R(a.Value) > R(b.Value);
    public static bool operator <=(SoluteMmol a, SoluteMmol b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(SoluteMmol a, SoluteMmol b) => R(a.Value) >= R(b.Value);
    public bool Equals(SoluteMmol other) => this == other;
    public override bool Equals(object? obj) => obj is SoluteMmol s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} mmol";
}

/// <summary>Clothing or boundary-layer thermal insulation in clo (1 clo = 0.155 m^2*K/W).</summary>
[Unit]
public readonly struct ThermalInsulationClo : IEquatable<ThermalInsulationClo>, IFormattable
{
    internal double Value { get; }
    private ThermalInsulationClo(double value) => Value = value;

    public static ThermalInsulationClo Zero { get; } = new(0.0);

    public static ThermalInsulationClo Clo(double clo) => new(!System.Double.IsFinite(clo) || clo < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(clo), "thermal insulation must be finite and not negative.")
        : System.Math.Max(0.0, clo));

    public static ThermalInsulationClo Clo(Fraction number) => Clo(number.Value);

    /// <summary>This insulation as clo.</summary>
    public Fraction InsulationClo() => Fraction.Of(Value);

    public static ThermalInsulationClo operator +(ThermalInsulationClo a, ThermalInsulationClo b) => new(a.Value + b.Value);
    public static ThermalInsulationClo operator -(ThermalInsulationClo a, ThermalInsulationClo b) => new(a.Value - b.Value);
    public static ThermalInsulationClo operator *(ThermalInsulationClo a, Fraction factor) => new(a.Value * factor.Value);
    public static ThermalInsulationClo Min(ThermalInsulationClo a, ThermalInsulationClo b) => a <= b ? a : b;
    public static ThermalInsulationClo Max(ThermalInsulationClo a, ThermalInsulationClo b) => a >= b ? a : b;
    public ThermalInsulationClo LimitTo(ThermalInsulationClo low, ThermalInsulationClo high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(ThermalInsulationClo a, ThermalInsulationClo b) => R(a.Value) == R(b.Value);
    public static bool operator !=(ThermalInsulationClo a, ThermalInsulationClo b) => R(a.Value) != R(b.Value);
    public static bool operator <(ThermalInsulationClo a, ThermalInsulationClo b) => R(a.Value) < R(b.Value);
    public static bool operator >(ThermalInsulationClo a, ThermalInsulationClo b) => R(a.Value) > R(b.Value);
    public static bool operator <=(ThermalInsulationClo a, ThermalInsulationClo b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(ThermalInsulationClo a, ThermalInsulationClo b) => R(a.Value) >= R(b.Value);
    public bool Equals(ThermalInsulationClo other) => this == other;
    public override bool Equals(object? obj) => obj is ThermalInsulationClo c && this == c;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.##} clo";
}

// --- quantities: open-channel hydrology and hydraulics

/// <summary>Volumetric stream or river discharge in cubic metres per second (m^3/s).</summary>
[Unit]
public readonly struct DischargeM3PerSec : IEquatable<DischargeM3PerSec>, IFormattable
{
    internal double Value { get; }
    private DischargeM3PerSec(double value) => Value = value;

    public static DischargeM3PerSec Zero { get; } = new(0.0);

    public static DischargeM3PerSec M3PerSec(double cubicMetersPerSec) => new(!System.Double.IsFinite(cubicMetersPerSec) || cubicMetersPerSec < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(cubicMetersPerSec), "discharge must be finite and non-negative.")
        : System.Math.Max(0.0, cubicMetersPerSec));

    public static DischargeM3PerSec M3PerSec(Fraction number) => M3PerSec(number.Value);

    /// <summary>Continuity product Q = W * D * V for mean depth D and cross-section width W.</summary>
    public static DischargeM3PerSec FromContinuity(Meter widthMeters, Meter meanDepthMeters, SpeedMps velocityMps)
    {
        if (!System.Double.IsFinite(widthMeters.Value) || widthMeters.Value < -5e-10)
            throw new System.ArgumentOutOfRangeException(nameof(widthMeters), "channel width must be finite and non-negative.");
        if (!System.Double.IsFinite(meanDepthMeters.Value) || meanDepthMeters.Value < -5e-10)
            throw new System.ArgumentOutOfRangeException(nameof(meanDepthMeters), "hydraulic depth must be finite and non-negative.");
        if (!System.Double.IsFinite(velocityMps.Value) || velocityMps.Value < -5e-10)
            throw new System.ArgumentOutOfRangeException(nameof(velocityMps), "velocity must be finite and non-negative.");
        return M3PerSec(System.Math.Max(0.0, widthMeters.Value) * System.Math.Max(0.0, meanDepthMeters.Value) * System.Math.Max(0.0, velocityMps.Value));
    }

    /// <summary>This discharge as a number of cubic metres per second.</summary>
    public Fraction CubicMetersPerSec() => Fraction.Of(Value);

    public static DischargeM3PerSec operator +(DischargeM3PerSec a, DischargeM3PerSec b) => M3PerSec(a.Value + b.Value);
    public static DischargeM3PerSec operator -(DischargeM3PerSec a, DischargeM3PerSec b) => M3PerSec(a.Value - b.Value);
    public static DischargeM3PerSec operator *(DischargeM3PerSec a, Fraction factor) => M3PerSec(a.Value * factor.Value);
    public static Fraction operator /(DischargeM3PerSec a, DischargeM3PerSec b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero discharge.")
        : Fraction.Of(a.Value / b.Value);
    public static DischargeM3PerSec Min(DischargeM3PerSec a, DischargeM3PerSec b) => a <= b ? a : b;
    public static DischargeM3PerSec Max(DischargeM3PerSec a, DischargeM3PerSec b) => a >= b ? a : b;

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(DischargeM3PerSec a, DischargeM3PerSec b) => R(a.Value) == R(b.Value);
    public static bool operator !=(DischargeM3PerSec a, DischargeM3PerSec b) => R(a.Value) != R(b.Value);
    public static bool operator <(DischargeM3PerSec a, DischargeM3PerSec b) => R(a.Value) < R(b.Value);
    public static bool operator >(DischargeM3PerSec a, DischargeM3PerSec b) => R(a.Value) > R(b.Value);
    public static bool operator <=(DischargeM3PerSec a, DischargeM3PerSec b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(DischargeM3PerSec a, DischargeM3PerSec b) => R(a.Value) >= R(b.Value);
    public bool Equals(DischargeM3PerSec other) => this == other;
    public override bool Equals(object? obj) => obj is DischargeM3PerSec d && this == d;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} m^3/s";
}

/// <summary>Channel energy/bed slope as a non-negative dimensionless rise-over-run ratio (m/m).</summary>
[Unit]
public readonly struct ChannelSlope : IEquatable<ChannelSlope>, IFormattable
{
    internal double Value { get; }
    private ChannelSlope(double value) => Value = value;

    public static ChannelSlope Zero { get; } = new(0.0);

    public static ChannelSlope Ratio(double riseOverRun) => new(!System.Double.IsFinite(riseOverRun) || riseOverRun < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(riseOverRun), "channel slope must be finite and non-negative.")
        : System.Math.Max(0.0, riseOverRun));

    public static ChannelSlope Ratio(Fraction number) => Ratio(number.Value);

    /// <summary>This slope as a dimensionless rise-over-run ratio.</summary>
    public Fraction RiseOverRun() => Fraction.Of(Value);

    public static ChannelSlope Min(ChannelSlope a, ChannelSlope b) => a <= b ? a : b;
    public static ChannelSlope Max(ChannelSlope a, ChannelSlope b) => a >= b ? a : b;
    public ChannelSlope LimitTo(ChannelSlope low, ChannelSlope high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(ChannelSlope a, ChannelSlope b) => R(a.Value) == R(b.Value);
    public static bool operator !=(ChannelSlope a, ChannelSlope b) => R(a.Value) != R(b.Value);
    public static bool operator <(ChannelSlope a, ChannelSlope b) => R(a.Value) < R(b.Value);
    public static bool operator >(ChannelSlope a, ChannelSlope b) => R(a.Value) > R(b.Value);
    public static bool operator <=(ChannelSlope a, ChannelSlope b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(ChannelSlope a, ChannelSlope b) => R(a.Value) >= R(b.Value);
    public bool Equals(ChannelSlope other) => this == other;
    public override bool Equals(object? obj) => obj is ChannelSlope s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value * 100.0:0.##}%";
}

/// <summary>Manning open-channel hydraulic roughness coefficient n (s/m^(1/3)).</summary>
[Unit]
public readonly struct ManningRoughness : IEquatable<ManningRoughness>, IFormattable
{
    internal double Value { get; }
    private ManningRoughness(double value) => Value = value;

    public static ManningRoughness Of(double n) => new(!System.Double.IsFinite(n) || n <= 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(n), "Manning roughness n must be finite and positive.")
        : n);

    public static ManningRoughness Of(Fraction number) => Of(number.Value);

    /// <summary>This roughness as a dimensionless numeric coefficient in SI units.</summary>
    public Fraction N() => Fraction.Of(Value);

    public static ManningRoughness Min(ManningRoughness a, ManningRoughness b) => a <= b ? a : b;
    public static ManningRoughness Max(ManningRoughness a, ManningRoughness b) => a >= b ? a : b;
    public ManningRoughness LimitTo(ManningRoughness low, ManningRoughness high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(ManningRoughness a, ManningRoughness b) => R(a.Value) == R(b.Value);
    public static bool operator !=(ManningRoughness a, ManningRoughness b) => R(a.Value) != R(b.Value);
    public static bool operator <(ManningRoughness a, ManningRoughness b) => R(a.Value) < R(b.Value);
    public static bool operator >(ManningRoughness a, ManningRoughness b) => R(a.Value) > R(b.Value);
    public static bool operator <=(ManningRoughness a, ManningRoughness b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(ManningRoughness a, ManningRoughness b) => R(a.Value) >= R(b.Value);
    public bool Equals(ManningRoughness other) => this == other;
    public override bool Equals(object? obj) => obj is ManningRoughness n && this == n;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"n={Value:0.###}";
}

/// <summary>Open-channel Froude number Fr = V / sqrt(g * D) governing subcritical vs supercritical whitewater flow.</summary>
[Unit]
public readonly struct FroudeNumber : IEquatable<FroudeNumber>, IFormattable
{
    private const double GravityMps2 = 9.80665;
    internal double Value { get; }
    private FroudeNumber(double value) => Value = value;

    public static FroudeNumber Zero { get; } = new(0.0);

    public static FroudeNumber Of(double fr) => new(!System.Double.IsFinite(fr) || fr < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(fr), "Froude number must be finite and non-negative.")
        : System.Math.Max(0.0, fr));

    public static FroudeNumber Of(Fraction number) => Of(number.Value);

    /// <summary>Computes Fr = V / sqrt(g * D) from flow velocity and hydraulic depth.</summary>
    public static FroudeNumber From(SpeedMps velocityMps, Meter hydraulicDepthMeters)
    {
        if (!System.Double.IsFinite(hydraulicDepthMeters.Value) || hydraulicDepthMeters.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(hydraulicDepthMeters), "hydraulic depth must be finite and positive.");
        return Of(velocityMps.Value / System.Math.Sqrt(GravityMps2 * hydraulicDepthMeters.Value));
    }

    /// <summary>This Froude number as a dimensionless value.</summary>
    public Fraction Number() => Fraction.Of(Value);

    public static FroudeNumber Min(FroudeNumber a, FroudeNumber b) => a <= b ? a : b;
    public static FroudeNumber Max(FroudeNumber a, FroudeNumber b) => a >= b ? a : b;
    public FroudeNumber LimitTo(FroudeNumber low, FroudeNumber high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(FroudeNumber a, FroudeNumber b) => R(a.Value) == R(b.Value);
    public static bool operator !=(FroudeNumber a, FroudeNumber b) => R(a.Value) != R(b.Value);
    public static bool operator <(FroudeNumber a, FroudeNumber b) => R(a.Value) < R(b.Value);
    public static bool operator >(FroudeNumber a, FroudeNumber b) => R(a.Value) > R(b.Value);
    public static bool operator <=(FroudeNumber a, FroudeNumber b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(FroudeNumber a, FroudeNumber b) => R(a.Value) >= R(b.Value);
    public bool Equals(FroudeNumber other) => this == other;
    public override bool Equals(object? obj) => obj is FroudeNumber f && this == f;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"Fr={Value:0.##}";
}

