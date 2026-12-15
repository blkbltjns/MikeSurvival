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
/// - Comparisons on fixed-scale physical quantities round before they decide:
///   lengths to the micrometre, times and percents to nine decimals. Stored
///   values keep full precision; only the yes/no answers absorb arithmetic dust.
///   Dimensionless <see cref="Fraction"/> uses exact IEEE-754 comparisons so
///   small physical ratios and powers (e.g. 1e-10) never underflow to zero.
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
    public static Fraction Pi { get; } = new(System.Math.PI);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsNaN() => System.Double.IsNaN(Value);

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
    public Fraction Atan() => new(System.Math.Atan(Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Atan2(Fraction y, Fraction x) => new(System.Math.Atan2(y.Value, x.Value));

    /// <summary>Integer rounding doors for grid/cell indexing inside the unit system.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int FloorToInt() => (int)System.Math.Floor(Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long FloorToLong() => (long)System.Math.Floor(Value);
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
    public static Fraction Min(Fraction a, Fraction b) => a <= b ? a : b;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Max(Fraction a, Fraction b) => a >= b ? a : b;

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Fraction a, Fraction b) => a.Value == b.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Fraction a, Fraction b) => a.Value != b.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <(Fraction a, Fraction b) => a.Value < b.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >(Fraction a, Fraction b) => a.Value > b.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <=(Fraction a, Fraction b) => a.Value <= b.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >=(Fraction a, Fraction b) => a.Value >= b.Value;
    public bool Equals(Fraction other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is Fraction f && Value == f.Value;
    public override int GetHashCode() => (Value == 0.0 ? 0.0 : Value).GetHashCode();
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

    /// <summary>A length divided by a dimensionless factor.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator /(Meter a, Fraction divisor) => new(a.Value / divisor.Value);

    /// <summary>How many of the second length fit in the first.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(Meter a, Meter b) => Fraction.Of(a.Value / b.Value);

    /// <summary>Average speed over a positive duration.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator /(Meter distance, Second time) => SpeedMps.Create(distance, time);

    /// <summary>Optical extinction coefficient from optical depth and Koschmieder visibility.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ExtinctionPerMeter operator /(Fraction opticalDepth, Meter visibilityMeters)
        => visibilityMeters.Value <= 0.0
            ? throw new System.DivideByZeroException("cannot divide optical depth by non-positive visibility.")
            : ExtinctionPerMeter.PerMeter(opticalDepth.Value / visibilityMeters.Value);

    /// <summary>The shorter and the longer of two lengths.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter Min(Meter a, Meter b) => a <= b ? a : b;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter Max(Meter a, Meter b) => a >= b ? a : b;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter LimitTo(Meter low, Meter high) => Min(high, Max(low, this));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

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
    public static Second operator *(Second a, Fraction factor) => Create(a.Value * factor.Value);
    public static Second operator /(Second a, Fraction divisor) => Create(a.Value / divisor.Value);
    public static Second Min(Second a, Second b) => a <= b ? a : b;
    public static Second Max(Second a, Second b) => a >= b ? a : b;
    public Second LimitTo(Second low, Second high) => Min(high, Max(low, this));
    public bool IsFinite() => System.Double.IsFinite(Value);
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
    public bool IsFinite() => System.Double.IsFinite(Value);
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
    public static MassKg Min(MassKg a, MassKg b) => a <= b ? a : b;
    public static MassKg Max(MassKg a, MassKg b) => a >= b ? a : b;
    public MassKg LimitTo(MassKg low, MassKg high) => Min(high, Max(low, this));
    public bool IsFinite() => System.Double.IsFinite(Value);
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
    public static LoadKg operator +(LoadKg a, LoadKg b) => new(a.Value + b.Value);
    public static LoadKg operator -(LoadKg a, LoadKg b) => new(a.Value - b.Value);
    public static LoadKg Min(LoadKg a, LoadKg b) => a <= b ? a : b;
    public static LoadKg Max(LoadKg a, LoadKg b) => a >= b ? a : b;
    public LoadKg LimitTo(LoadKg low, LoadKg high) => Min(high, Max(low, this));
    public bool IsFinite() => System.Double.IsFinite(Value);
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
    public static SpeedMps operator /(SpeedMps pace, Fraction divisor) => new(pace.Value / divisor.Value);
    public static SpeedMps operator +(SpeedMps a, SpeedMps b) => new(a.Value + b.Value);
    public static SpeedMps operator -(SpeedMps a, SpeedMps b) => new(a.Value - b.Value);

    /// <summary>How many times the second pace fits in the first.</summary>
    public static Fraction operator /(SpeedMps a, SpeedMps b) => Fraction.Of(a.Value / b.Value);

    /// <summary>The faster and the slower of two paces.</summary>
    public static SpeedMps Min(SpeedMps a, SpeedMps b) => a <= b ? a : b;
    public static SpeedMps Max(SpeedMps a, SpeedMps b) => a >= b ? a : b;
    public SpeedMps LimitTo(SpeedMps low, SpeedMps high) => Min(high, Max(low, this));
    public bool IsFinite() => System.Double.IsFinite(Value);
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
    public static Meter operator *(SpeedMps pace, Second time)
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

    public static TerrainMultiplier One { get; } = new(1.0);
    public static TerrainMultiplier Min(TerrainMultiplier a, TerrainMultiplier b) => a <= b ? a : b;
    public static TerrainMultiplier Max(TerrainMultiplier a, TerrainMultiplier b) => a >= b ? a : b;
    public TerrainMultiplier LimitTo(TerrainMultiplier low, TerrainMultiplier high) => Min(high, Max(low, this));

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

    public static VolumeL L(double litres) => new(!System.Double.IsFinite(litres) || litres < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(litres), "a fluid volume must be finite and not negative.")
        : litres);

    public static VolumeL L(Fraction number) => L(number.Value);
    public static VolumeL FromArithmetic(Fraction figure) => L(figure.Value);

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

    public static TempC C(double celsius) => new(!System.Double.IsFinite(celsius) || celsius < -273.15 - 5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(celsius), "temperature must be finite and cannot fall below absolute zero.")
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
    public TempC LimitTo(TempC low, TempC high) => Min(high, Max(low, this));
    public bool IsFinite() => System.Double.IsFinite(Value);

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
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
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

    /// <summary>Catchment runoff discharge Q = R * A from runoff rate R (m/s) and drainage area A (m^2).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec FromRunoff(SpeedMps runoffRateMps, AreaM2 drainageAreaM2)
    {
        if (!System.Double.IsFinite(runoffRateMps.Value) || runoffRateMps.Value < -5e-10)
            throw new System.ArgumentOutOfRangeException(nameof(runoffRateMps), "runoff rate must be finite and non-negative.");
        if (!System.Double.IsFinite(drainageAreaM2.Value) || drainageAreaM2.Value < -5e-10)
            throw new System.ArgumentOutOfRangeException(nameof(drainageAreaM2), "drainage area must be finite and non-negative.");
        return M3PerSec(System.Math.Max(0.0, runoffRateMps.Value) * System.Math.Max(0.0, drainageAreaM2.Value));
    }

    /// <summary>Effective catchment drainage area A = Q / R from discharge Q (m^3/s) and reference runoff rate R (m/s).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator /(DischargeM3PerSec q, SpeedMps runoffRateMps)
        => runoffRateMps.Value <= 0.0
            ? throw new System.DivideByZeroException("cannot divide discharge by non-positive runoff rate.")
            : AreaM2.SquareMeters(q.Value / runoffRateMps.Value);

    /// <summary>This discharge as a number of cubic metres per second.</summary>
    public Fraction CubicMetersPerSec() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator +(DischargeM3PerSec a, DischargeM3PerSec b) => M3PerSec(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator -(DischargeM3PerSec a, DischargeM3PerSec b) => M3PerSec(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator *(DischargeM3PerSec a, Fraction factor) => M3PerSec(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator /(DischargeM3PerSec a, Fraction divisor) => M3PerSec(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(DischargeM3PerSec q, WorldSeconds dt) => VolumeM3.CubicMeters(q.Value * dt.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(WorldSeconds dt, DischargeM3PerSec q) => VolumeM3.CubicMeters(q.Value * dt.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(DischargeM3PerSec q, Second dt) => VolumeM3.CubicMeters(q.Value * dt.Value);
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

// --- quantities: snowpack, meteorology, and atmospheric optics

/// <summary>Mechanical pressure or compressive stress in kilopascals (kPa).</summary>
[Unit]
public readonly struct PressureKpa : IEquatable<PressureKpa>, IFormattable
{
    internal double Value { get; }
    private PressureKpa(double value) => Value = value;

    public static PressureKpa Zero { get; } = new(0.0);

    public static PressureKpa Kpa(double kpa) => new(!System.Double.IsFinite(kpa) || kpa < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(kpa), "pressure must be finite and non-negative.")
        : System.Math.Max(0.0, kpa));

    public static PressureKpa Kpa(Fraction number) => Kpa(number.Value);

    /// <summary>This pressure in kilopascals.</summary>
    public Fraction Kpa() => Fraction.Of(Value);

    public static PressureKpa operator +(PressureKpa a, PressureKpa b) => Kpa(a.Value + b.Value);
    public static PressureKpa operator -(PressureKpa a, PressureKpa b) => Kpa(a.Value - b.Value);
    public static PressureKpa operator *(PressureKpa a, Fraction factor) => Kpa(a.Value * factor.Value);
    public static PressureKpa operator /(PressureKpa a, Fraction divisor) => Kpa(a.Value / divisor.Value);
    public static Fraction operator /(PressureKpa a, PressureKpa b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero pressure.")
        : Fraction.Of(a.Value / b.Value);
    public static PressureKpa Min(PressureKpa a, PressureKpa b) => a <= b ? a : b;
    public static PressureKpa Max(PressureKpa a, PressureKpa b) => a >= b ? a : b;
    public PressureKpa LimitTo(PressureKpa low, PressureKpa high) => Min(high, Max(low, this));
    public bool IsFinite() => System.Double.IsFinite(Value);

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(PressureKpa a, PressureKpa b) => R(a.Value) == R(b.Value);
    public static bool operator !=(PressureKpa a, PressureKpa b) => R(a.Value) != R(b.Value);
    public static bool operator <(PressureKpa a, PressureKpa b) => R(a.Value) < R(b.Value);
    public static bool operator >(PressureKpa a, PressureKpa b) => R(a.Value) > R(b.Value);
    public static bool operator <=(PressureKpa a, PressureKpa b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(PressureKpa a, PressureKpa b) => R(a.Value) >= R(b.Value);
    public bool Equals(PressureKpa other) => this == other;
    public override bool Equals(object? obj) => obj is PressureKpa p && this == p;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.##} kPa";
}

/// <summary>Signed barometric pressure tendency in kilopascals per hour (kPa/h; 1 kPa/h = 10 hPa/h).</summary>
[Unit]
public readonly struct PressureTendencyKpaPerHour : IEquatable<PressureTendencyKpaPerHour>, IFormattable
{
    internal double Value { get; }
    private PressureTendencyKpaPerHour(double value) => Value = value;

    public static PressureTendencyKpaPerHour Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour KpaPerHour(double kpaPerHour) => new(!System.Double.IsFinite(kpaPerHour)
        ? throw new System.ArgumentOutOfRangeException(nameof(kpaPerHour), "pressure tendency must be finite.")
        : kpaPerHour);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour KpaPerHour(Fraction number) => KpaPerHour(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour HpaPerHour(double hpaPerHour) => KpaPerHour(hpaPerHour * 0.1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour HpaPerHour(Fraction hpaPerHour) => KpaPerHour(hpaPerHour.Value * 0.1);

    /// <summary>Signed barometric tendency (later - earlier) / duration in kPa/h.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour FromDelta(PressureKpa later, PressureKpa earlier, WorldHours duration)
    {
        if (!System.Double.IsFinite(duration.Value) || duration.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(duration), "duration must be finite and positive.");
        return KpaPerHour((later.Value - earlier.Value) / duration.Value);
    }

    /// <summary>This tendency in kPa/h.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction KpaPerHour() => Fraction.Of(Value);

    /// <summary>This tendency in hPa/h (millibars per hour).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction HpaPerHour() => Fraction.Of(Value * 10.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PressureTendencyKpaPerHour Abs() => new(System.Math.Abs(Value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator +(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => KpaPerHour(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator -(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => KpaPerHour(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator -(PressureTendencyKpaPerHour a) => new(-a.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator *(PressureTendencyKpaPerHour a, Fraction factor) => KpaPerHour(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator *(Fraction factor, PressureTendencyKpaPerHour a) => KpaPerHour(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator /(PressureTendencyKpaPerHour a, Fraction divisor) => KpaPerHour(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(PressureTendencyKpaPerHour tendency, WorldHours hours) => Fraction.Of(tendency.Value * hours.Value);

    public static PressureTendencyKpaPerHour Min(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => a <= b ? a : b;
    public static PressureTendencyKpaPerHour Max(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => a >= b ? a : b;
    public PressureTendencyKpaPerHour LimitTo(PressureTendencyKpaPerHour low, PressureTendencyKpaPerHour high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => R(a.Value) == R(b.Value);
    public static bool operator !=(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => R(a.Value) != R(b.Value);
    public static bool operator <(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => R(a.Value) < R(b.Value);
    public static bool operator >(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => R(a.Value) > R(b.Value);
    public static bool operator <=(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => R(a.Value) >= R(b.Value);
    public bool Equals(PressureTendencyKpaPerHour other) => this == other;
    public override bool Equals(object? obj) => obj is PressureTendencyKpaPerHour p && this == p;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:+0.##;-0.##;0} kPa/h";
}

/// <summary>Bulk or crystal mass density in kilograms per cubic metre (kg/m^3).</summary>
[Unit]
public readonly struct DensityKgPerM3 : IEquatable<DensityKgPerM3>, IFormattable
{
    internal double Value { get; }
    private DensityKgPerM3(double value) => Value = value;

    public static DensityKgPerM3 Zero { get; } = new(0.0);

    public static DensityKgPerM3 KgPerM3(double kgPerM3) => new(!System.Double.IsFinite(kgPerM3) || kgPerM3 < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(kgPerM3), "density must be finite and non-negative.")
        : System.Math.Max(0.0, kgPerM3));

    public static DensityKgPerM3 KgPerM3(Fraction number) => KgPerM3(number.Value);

    /// <summary>This density in kilograms per cubic metre.</summary>
    public Fraction KgPerM3() => Fraction.Of(Value);

    public static DensityKgPerM3 operator +(DensityKgPerM3 a, DensityKgPerM3 b) => KgPerM3(a.Value + b.Value);
    public static DensityKgPerM3 operator -(DensityKgPerM3 a, DensityKgPerM3 b) => KgPerM3(a.Value - b.Value);
    public static DensityKgPerM3 operator *(DensityKgPerM3 a, Fraction factor) => KgPerM3(a.Value * factor.Value);
    public static DensityKgPerM3 operator /(DensityKgPerM3 a, Fraction divisor) => KgPerM3(a.Value / divisor.Value);
    public static Fraction operator /(DensityKgPerM3 a, DensityKgPerM3 b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero density.")
        : Fraction.Of(a.Value / b.Value);
    public static DensityKgPerM3 Min(DensityKgPerM3 a, DensityKgPerM3 b) => a <= b ? a : b;
    public static DensityKgPerM3 Max(DensityKgPerM3 a, DensityKgPerM3 b) => a >= b ? a : b;
    public DensityKgPerM3 LimitTo(DensityKgPerM3 low, DensityKgPerM3 high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(DensityKgPerM3 a, DensityKgPerM3 b) => R(a.Value) == R(b.Value);
    public static bool operator !=(DensityKgPerM3 a, DensityKgPerM3 b) => R(a.Value) != R(b.Value);
    public static bool operator <(DensityKgPerM3 a, DensityKgPerM3 b) => R(a.Value) < R(b.Value);
    public static bool operator >(DensityKgPerM3 a, DensityKgPerM3 b) => R(a.Value) > R(b.Value);
    public static bool operator <=(DensityKgPerM3 a, DensityKgPerM3 b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(DensityKgPerM3 a, DensityKgPerM3 b) => R(a.Value) >= R(b.Value);
    public bool Equals(DensityKgPerM3 other) => this == other;
    public override bool Equals(object? obj) => obj is DensityKgPerM3 d && this == d;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} kg/m³";
}

/// <summary>Plane angle in radians (yaw, heading, obstacle orientation, slope angle).</summary>
[Unit]
public readonly struct AngleRad : IEquatable<AngleRad>, IFormattable
{
    internal double Value { get; }
    private AngleRad(double value) => Value = value;

    public static AngleRad Zero { get; } = new(0.0);
    public static AngleRad Pi { get; } = new(System.Math.PI);
    public static AngleRad TwoPi { get; } = new(2.0 * System.Math.PI);

    public static AngleRad Radians(double radians) => new(!System.Double.IsFinite(radians)
        ? throw new System.ArgumentOutOfRangeException(nameof(radians), "angle must be finite.")
        : radians);

    public static AngleRad Radians(Fraction number) => Radians(number.Value);

    public static AngleRad Degrees(double degrees) => new(!System.Double.IsFinite(degrees)
        ? throw new System.ArgumentOutOfRangeException(nameof(degrees), "angle must be finite.")
        : degrees * (System.Math.PI / 180.0));

    public static AngleRad Degrees(Fraction number) => Degrees(number.Value);

    /// <summary>This angle in radians.</summary>
    public Fraction Radians() => Fraction.Of(Value);

    /// <summary>This angle in degrees.</summary>
    public Fraction Degrees() => Fraction.Of(Value * (180.0 / System.Math.PI));

    public Fraction Sin() => Fraction.Of(System.Math.Sin(Value));
    public Fraction Cos() => Fraction.Of(System.Math.Cos(Value));
    public Fraction Tan() => Fraction.Of(System.Math.Tan(Value));
    public static AngleRad Atan(Fraction slope) => Radians(System.Math.Atan(slope.Value));
    public static AngleRad Atan2(Fraction y, Fraction x) => Radians(System.Math.Atan2(y.Value, x.Value));
    public AngleRad Abs() => new(System.Math.Abs(Value));
    public bool IsFinite() => System.Double.IsFinite(Value);

    public static AngleRad operator +(AngleRad a, AngleRad b) => Radians(a.Value + b.Value);
    public static AngleRad operator -(AngleRad a, AngleRad b) => Radians(a.Value - b.Value);
    public static AngleRad operator -(AngleRad a) => new(-a.Value);
    public static AngleRad operator *(AngleRad a, Fraction factor) => Radians(a.Value * factor.Value);
    public static AngleRad operator /(AngleRad a, Fraction divisor) => Radians(a.Value / divisor.Value);
    public static Fraction operator /(AngleRad a, AngleRad b) => Fraction.Of(a.Value / b.Value);
    public static AngleRad Min(AngleRad a, AngleRad b) => a <= b ? a : b;
    public static AngleRad Max(AngleRad a, AngleRad b) => a >= b ? a : b;
    public AngleRad LimitTo(AngleRad low, AngleRad high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(AngleRad a, AngleRad b) => R(a.Value) == R(b.Value);
    public static bool operator !=(AngleRad a, AngleRad b) => R(a.Value) != R(b.Value);
    public static bool operator <(AngleRad a, AngleRad b) => R(a.Value) < R(b.Value);
    public static bool operator >(AngleRad a, AngleRad b) => R(a.Value) > R(b.Value);
    public static bool operator <=(AngleRad a, AngleRad b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(AngleRad a, AngleRad b) => R(a.Value) >= R(b.Value);
    public bool Equals(AngleRad other) => this == other;
    public override bool Equals(object? obj) => obj is AngleRad a && this == a;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} rad";
}

/// <summary>Liquid-equivalent precipitation rate in millimetres per hour (mm/h).</summary>
[Unit]
public readonly struct PrecipRateMmPerHour : IEquatable<PrecipRateMmPerHour>, IFormattable
{
    internal double Value { get; }
    private PrecipRateMmPerHour(double value) => Value = value;

    public static PrecipRateMmPerHour Zero { get; } = new(0.0);

    public static PrecipRateMmPerHour MmPerHour(double mmPerHour) => new(!System.Double.IsFinite(mmPerHour) || mmPerHour < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(mmPerHour), "precipitation rate must be finite and non-negative.")
        : System.Math.Max(0.0, mmPerHour));

    public static PrecipRateMmPerHour MmPerHour(Fraction number) => MmPerHour(number.Value);

    /// <summary>This precipitation rate in millimetres per hour.</summary>
    public Fraction MmPerHour() => Fraction.Of(Value);

    /// <summary>Liquid-equivalent water depth accumulated over <paramref name="duration"/>.</summary>
    public Meter WaterEquivalentOver(Second duration) => Meter.FromRaw((Value * 0.001 / 3600.0) * duration.Value);

    public static PrecipRateMmPerHour operator +(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => MmPerHour(a.Value + b.Value);
    public static PrecipRateMmPerHour operator -(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => MmPerHour(a.Value - b.Value);
    public static PrecipRateMmPerHour operator *(PrecipRateMmPerHour a, Fraction factor) => MmPerHour(a.Value * factor.Value);
    public static PrecipRateMmPerHour operator /(PrecipRateMmPerHour a, Fraction divisor) => MmPerHour(a.Value / divisor.Value);
    public static Fraction operator /(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero precipitation rate.")
        : Fraction.Of(a.Value / b.Value);
    public static PrecipRateMmPerHour Min(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => a <= b ? a : b;
    public static PrecipRateMmPerHour Max(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => a >= b ? a : b;
    public PrecipRateMmPerHour LimitTo(PrecipRateMmPerHour low, PrecipRateMmPerHour high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => R(a.Value) == R(b.Value);
    public static bool operator !=(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => R(a.Value) != R(b.Value);
    public static bool operator <(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => R(a.Value) < R(b.Value);
    public static bool operator >(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => R(a.Value) > R(b.Value);
    public static bool operator <=(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => R(a.Value) >= R(b.Value);
    public bool Equals(PrecipRateMmPerHour other) => this == other;
    public override bool Equals(object? obj) => obj is PrecipRateMmPerHour r && this == r;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.##} mm/h";
}

/// <summary>Radiative irradiance in watts per square metre (W/m^2).</summary>
[Unit]
public readonly struct IrradianceWPerM2 : IEquatable<IrradianceWPerM2>, IFormattable
{
    internal double Value { get; }
    private IrradianceWPerM2(double value) => Value = value;

    public static IrradianceWPerM2 Zero { get; } = new(0.0);

    public static IrradianceWPerM2 WPerM2(double wattsPerM2) => new(!System.Double.IsFinite(wattsPerM2) || wattsPerM2 < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(wattsPerM2), "irradiance must be finite and non-negative.")
        : System.Math.Max(0.0, wattsPerM2));

    public static IrradianceWPerM2 WPerM2(Fraction number) => WPerM2(number.Value);

    /// <summary>This irradiance in watts per square metre.</summary>
    public Fraction WPerM2() => Fraction.Of(Value);

    public static IrradianceWPerM2 operator +(IrradianceWPerM2 a, IrradianceWPerM2 b) => WPerM2(a.Value + b.Value);
    public static IrradianceWPerM2 operator -(IrradianceWPerM2 a, IrradianceWPerM2 b) => WPerM2(a.Value - b.Value);
    public static IrradianceWPerM2 operator *(IrradianceWPerM2 a, Fraction factor) => WPerM2(a.Value * factor.Value);
    public static IrradianceWPerM2 operator /(IrradianceWPerM2 a, Fraction divisor) => WPerM2(a.Value / divisor.Value);
    public static Fraction operator /(IrradianceWPerM2 a, IrradianceWPerM2 b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero irradiance.")
        : Fraction.Of(a.Value / b.Value);
    public static IrradianceWPerM2 Min(IrradianceWPerM2 a, IrradianceWPerM2 b) => a <= b ? a : b;
    public static IrradianceWPerM2 Max(IrradianceWPerM2 a, IrradianceWPerM2 b) => a >= b ? a : b;
    public IrradianceWPerM2 LimitTo(IrradianceWPerM2 low, IrradianceWPerM2 high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(IrradianceWPerM2 a, IrradianceWPerM2 b) => R(a.Value) == R(b.Value);
    public static bool operator !=(IrradianceWPerM2 a, IrradianceWPerM2 b) => R(a.Value) != R(b.Value);
    public static bool operator <(IrradianceWPerM2 a, IrradianceWPerM2 b) => R(a.Value) < R(b.Value);
    public static bool operator >(IrradianceWPerM2 a, IrradianceWPerM2 b) => R(a.Value) > R(b.Value);
    public static bool operator <=(IrradianceWPerM2 a, IrradianceWPerM2 b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(IrradianceWPerM2 a, IrradianceWPerM2 b) => R(a.Value) >= R(b.Value);
    public bool Equals(IrradianceWPerM2 other) => this == other;
    public override bool Equals(object? obj) => obj is IrradianceWPerM2 w && this == w;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} W/m²";
}

/// <summary>Oscillation frequency in hertz (Hz = s^-1).</summary>
[Unit]
public readonly struct FrequencyHz : IEquatable<FrequencyHz>, IFormattable
{
    internal double Value { get; }
    private FrequencyHz(double value) => Value = value;

    public static FrequencyHz Zero { get; } = new(0.0);

    public static FrequencyHz Hz(double hz) => new(!System.Double.IsFinite(hz) || hz < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(hz), "frequency must be finite and non-negative.")
        : System.Math.Max(0.0, hz));

    public static FrequencyHz Hz(Fraction number) => Hz(number.Value);

    /// <summary>This frequency in hertz.</summary>
    public Fraction Hz() => Fraction.Of(Value);

    public static FrequencyHz operator +(FrequencyHz a, FrequencyHz b) => Hz(a.Value + b.Value);
    public static FrequencyHz operator -(FrequencyHz a, FrequencyHz b) => Hz(a.Value - b.Value);
    public static FrequencyHz operator *(FrequencyHz a, Fraction factor) => Hz(a.Value * factor.Value);
    public static FrequencyHz operator /(FrequencyHz a, Fraction divisor) => Hz(a.Value / divisor.Value);
    public static Fraction operator /(FrequencyHz a, FrequencyHz b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero frequency.")
        : Fraction.Of(a.Value / b.Value);
    public static FrequencyHz Min(FrequencyHz a, FrequencyHz b) => a <= b ? a : b;
    public static FrequencyHz Max(FrequencyHz a, FrequencyHz b) => a >= b ? a : b;
    public FrequencyHz LimitTo(FrequencyHz low, FrequencyHz high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(FrequencyHz a, FrequencyHz b) => R(a.Value) == R(b.Value);
    public static bool operator !=(FrequencyHz a, FrequencyHz b) => R(a.Value) != R(b.Value);
    public static bool operator <(FrequencyHz a, FrequencyHz b) => R(a.Value) < R(b.Value);
    public static bool operator >(FrequencyHz a, FrequencyHz b) => R(a.Value) > R(b.Value);
    public static bool operator <=(FrequencyHz a, FrequencyHz b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(FrequencyHz a, FrequencyHz b) => R(a.Value) >= R(b.Value);
    public bool Equals(FrequencyHz other) => this == other;
    public override bool Equals(object? obj) => obj is FrequencyHz f && this == f;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.##} Hz";
}

/// <summary>Particle number concentration per cubic metre (m^-3).</summary>
[Unit]
public readonly struct NumberDensityPerM3 : IEquatable<NumberDensityPerM3>, IFormattable
{
    internal double Value { get; }
    private NumberDensityPerM3(double value) => Value = value;

    public static NumberDensityPerM3 Zero { get; } = new(0.0);

    public static NumberDensityPerM3 PerM3(double countPerM3) => new(!System.Double.IsFinite(countPerM3) || countPerM3 < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(countPerM3), "number density must be finite and non-negative.")
        : System.Math.Max(0.0, countPerM3));

    public static NumberDensityPerM3 PerM3(Fraction number) => PerM3(number.Value);

    /// <summary>This particle concentration per cubic metre.</summary>
    public Fraction PerM3() => Fraction.Of(Value);

    public static NumberDensityPerM3 operator +(NumberDensityPerM3 a, NumberDensityPerM3 b) => PerM3(a.Value + b.Value);
    public static NumberDensityPerM3 operator -(NumberDensityPerM3 a, NumberDensityPerM3 b) => PerM3(a.Value - b.Value);
    public static NumberDensityPerM3 operator *(NumberDensityPerM3 a, Fraction factor) => PerM3(a.Value * factor.Value);
    public static NumberDensityPerM3 operator /(NumberDensityPerM3 a, Fraction divisor) => PerM3(a.Value / divisor.Value);
    public static Fraction operator /(NumberDensityPerM3 a, NumberDensityPerM3 b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero number density.")
        : Fraction.Of(a.Value / b.Value);
    public static NumberDensityPerM3 Min(NumberDensityPerM3 a, NumberDensityPerM3 b) => a <= b ? a : b;
    public static NumberDensityPerM3 Max(NumberDensityPerM3 a, NumberDensityPerM3 b) => a >= b ? a : b;
    public NumberDensityPerM3 LimitTo(NumberDensityPerM3 low, NumberDensityPerM3 high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(NumberDensityPerM3 a, NumberDensityPerM3 b) => R(a.Value) == R(b.Value);
    public static bool operator !=(NumberDensityPerM3 a, NumberDensityPerM3 b) => R(a.Value) != R(b.Value);
    public static bool operator <(NumberDensityPerM3 a, NumberDensityPerM3 b) => R(a.Value) < R(b.Value);
    public static bool operator >(NumberDensityPerM3 a, NumberDensityPerM3 b) => R(a.Value) > R(b.Value);
    public static bool operator <=(NumberDensityPerM3 a, NumberDensityPerM3 b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(NumberDensityPerM3 a, NumberDensityPerM3 b) => R(a.Value) >= R(b.Value);
    public bool Equals(NumberDensityPerM3 other) => this == other;
    public override bool Equals(object? obj) => obj is NumberDensityPerM3 n && this == n;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} /m³";
}

/// <summary>Optical extinction coefficient per metre (m^-1).</summary>
[Unit]
public readonly struct ExtinctionPerMeter : IEquatable<ExtinctionPerMeter>, IFormattable
{
    internal double Value { get; }
    private ExtinctionPerMeter(double value) => Value = value;

    public static ExtinctionPerMeter Zero { get; } = new(0.0);

    public static ExtinctionPerMeter PerMeter(double perMeter) => new(!System.Double.IsFinite(perMeter) || perMeter < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(perMeter), "extinction coefficient must be finite and non-negative.")
        : System.Math.Max(0.0, perMeter));

    public static ExtinctionPerMeter PerMeter(Fraction number) => PerMeter(number.Value);

    /// <summary>This extinction coefficient per metre.</summary>
    public Fraction PerMeter() => Fraction.Of(Value);

    public static ExtinctionPerMeter operator +(ExtinctionPerMeter a, ExtinctionPerMeter b) => PerMeter(a.Value + b.Value);
    public static ExtinctionPerMeter operator -(ExtinctionPerMeter a, ExtinctionPerMeter b) => PerMeter(a.Value - b.Value);
    public static ExtinctionPerMeter operator *(ExtinctionPerMeter a, Fraction factor) => PerMeter(a.Value * factor.Value);
    public static ExtinctionPerMeter operator /(ExtinctionPerMeter a, Fraction divisor) => PerMeter(a.Value / divisor.Value);
    public static Fraction operator /(ExtinctionPerMeter a, ExtinctionPerMeter b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero extinction coefficient.")
        : Fraction.Of(a.Value / b.Value);
    public static Meter operator /(Fraction opticalDepth, ExtinctionPerMeter extinction) => extinction.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide optical depth by zero extinction.")
        : Meter.FromRaw(opticalDepth.Value / extinction.Value);
    public static ExtinctionPerMeter Min(ExtinctionPerMeter a, ExtinctionPerMeter b) => a <= b ? a : b;
    public static ExtinctionPerMeter Max(ExtinctionPerMeter a, ExtinctionPerMeter b) => a >= b ? a : b;
    public ExtinctionPerMeter LimitTo(ExtinctionPerMeter low, ExtinctionPerMeter high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(ExtinctionPerMeter a, ExtinctionPerMeter b) => R(a.Value) == R(b.Value);
    public static bool operator !=(ExtinctionPerMeter a, ExtinctionPerMeter b) => R(a.Value) != R(b.Value);
    public static bool operator <(ExtinctionPerMeter a, ExtinctionPerMeter b) => R(a.Value) < R(b.Value);
    public static bool operator >(ExtinctionPerMeter a, ExtinctionPerMeter b) => R(a.Value) > R(b.Value);
    public static bool operator <=(ExtinctionPerMeter a, ExtinctionPerMeter b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(ExtinctionPerMeter a, ExtinctionPerMeter b) => R(a.Value) >= R(b.Value);
    public bool Equals(ExtinctionPerMeter other) => this == other;
    public override bool Equals(object? obj) => obj is ExtinctionPerMeter e && this == e;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.####} /m";
}

// --- quantities: geomorphology and landscape evolution

/// <summary>Planar or catchment surface area in square metres (m^2).</summary>
[Unit]
public readonly struct AreaM2 : IEquatable<AreaM2>, IFormattable
{
    internal double Value { get; }
    private AreaM2(double value) => Value = value;

    public static AreaM2 Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 SquareMeters(double squareMeters) => new(!System.Double.IsFinite(squareMeters) || squareMeters < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(squareMeters), "area must be finite and non-negative.")
        : System.Math.Max(0.0, squareMeters));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 SquareMeters(Fraction number) => SquareMeters(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 FromRect(Meter widthMeters, Meter lengthMeters)
        => SquareMeters(System.Math.Max(0.0, widthMeters.Value) * System.Math.Max(0.0, lengthMeters.Value));

    /// <summary>This area in square metres.</summary>
    public Fraction SquareMeters() => Fraction.Of(Value);

    /// <summary>Equivalent linear length sqrt(A) in metres.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter SqrtMeters() => Meter.FromRaw(System.Math.Sqrt(System.Math.Max(0.0, Value)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator /(DischargeM3PerSec flow, AreaM2 area)
        => area.Value > 0 ? SpeedMps.FromRaw(flow.Value / area.Value) : throw new System.DivideByZeroException();
    public static Meter operator /(AreaM2 area, Meter width)
        => width.Value > 0 ? Meter.FromRaw(area.Value / width.Value) : throw new System.DivideByZeroException();

    public static AreaM2 operator +(AreaM2 a, AreaM2 b) => SquareMeters(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator -(AreaM2 a, AreaM2 b) => SquareMeters(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator *(AreaM2 a, Fraction factor) => SquareMeters(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator /(AreaM2 a, Fraction divisor) => SquareMeters(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(AreaM2 area, Meter depth) => VolumeM3.CubicMeters(area.Value * depth.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(Meter depth, AreaM2 area) => VolumeM3.CubicMeters(area.Value * depth.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(AreaM2 a, AreaM2 b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero area.")
        : Fraction.Of(a.Value / b.Value);

    public static AreaM2 Min(AreaM2 a, AreaM2 b) => a <= b ? a : b;
    public static AreaM2 Max(AreaM2 a, AreaM2 b) => a >= b ? a : b;
    public AreaM2 LimitTo(AreaM2 low, AreaM2 high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(AreaM2 a, AreaM2 b) => R(a.Value) == R(b.Value);
    public static bool operator !=(AreaM2 a, AreaM2 b) => R(a.Value) != R(b.Value);
    public static bool operator <(AreaM2 a, AreaM2 b) => R(a.Value) < R(b.Value);
    public static bool operator >(AreaM2 a, AreaM2 b) => R(a.Value) > R(b.Value);
    public static bool operator <=(AreaM2 a, AreaM2 b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(AreaM2 a, AreaM2 b) => R(a.Value) >= R(b.Value);
    public bool Equals(AreaM2 other) => this == other;
    public override bool Equals(object? obj) => obj is AreaM2 a && this == a;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.##} m^2";
}

/// <summary>Geomorphic landscape evolution duration in years (yr).</summary>
[Unit]
public readonly struct WorldYears : IEquatable<WorldYears>, IFormattable
{
    internal double Value { get; }
    private WorldYears(double value) => Value = value;

    public static WorldYears Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears Years(double years) => new(!System.Double.IsFinite(years) || years < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(years), "geomorphic years must be finite and non-negative.")
        : System.Math.Max(0.0, years));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears Years(Fraction number) => Years(number.Value);

    /// <summary>This geomorphic span in years.</summary>
    public Fraction Years() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears operator +(WorldYears a, WorldYears b) => Years(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears operator -(WorldYears a, WorldYears b) => Years(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears operator *(WorldYears a, Fraction factor) => Years(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears operator /(WorldYears a, Fraction divisor) => Years(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(WorldYears a, WorldYears b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero geomorphic years.")
        : Fraction.Of(a.Value / b.Value);

    public static WorldYears Min(WorldYears a, WorldYears b) => a <= b ? a : b;
    public static WorldYears Max(WorldYears a, WorldYears b) => a >= b ? a : b;
    public WorldYears LimitTo(WorldYears low, WorldYears high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(WorldYears a, WorldYears b) => R(a.Value) == R(b.Value);
    public static bool operator !=(WorldYears a, WorldYears b) => R(a.Value) != R(b.Value);
    public static bool operator <(WorldYears a, WorldYears b) => R(a.Value) < R(b.Value);
    public static bool operator >(WorldYears a, WorldYears b) => R(a.Value) > R(b.Value);
    public static bool operator <=(WorldYears a, WorldYears b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(WorldYears a, WorldYears b) => R(a.Value) >= R(b.Value);
    public bool Equals(WorldYears other) => this == other;
    public override bool Equals(object? obj) => obj is WorldYears y && this == y;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} yr";
}

/// <summary>Hillslope soil-creep diffusivity in square metres per year (m^2/yr).</summary>
[Unit]
public readonly struct DiffusivityM2PerYear : IEquatable<DiffusivityM2PerYear>, IFormattable
{
    internal double Value { get; }
    private DiffusivityM2PerYear(double value) => Value = value;

    public static DiffusivityM2PerYear Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear M2PerYear(double m2PerYear) => new(!System.Double.IsFinite(m2PerYear) || m2PerYear < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(m2PerYear), "diffusivity must be finite and non-negative.")
        : System.Math.Max(0.0, m2PerYear));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear M2PerYear(Fraction number) => M2PerYear(number.Value);

    /// <summary>This hillslope diffusivity in m^2/yr.</summary>
    public Fraction M2PerYear() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear operator +(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => M2PerYear(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear operator -(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => M2PerYear(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear operator *(DiffusivityM2PerYear a, Fraction factor) => M2PerYear(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear operator /(DiffusivityM2PerYear a, Fraction divisor) => M2PerYear(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator *(DiffusivityM2PerYear d, WorldYears dt) => AreaM2.SquareMeters(d.Value * dt.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero diffusivity.")
        : Fraction.Of(a.Value / b.Value);

    public static DiffusivityM2PerYear Min(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => a <= b ? a : b;
    public static DiffusivityM2PerYear Max(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => a >= b ? a : b;
    public DiffusivityM2PerYear LimitTo(DiffusivityM2PerYear low, DiffusivityM2PerYear high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => R(a.Value) == R(b.Value);
    public static bool operator !=(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => R(a.Value) != R(b.Value);
    public static bool operator <(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => R(a.Value) < R(b.Value);
    public static bool operator >(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => R(a.Value) > R(b.Value);
    public static bool operator <=(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => R(a.Value) >= R(b.Value);
    public bool Equals(DiffusivityM2PerYear other) => this == other;
    public override bool Equals(object? obj) => obj is DiffusivityM2PerYear d && this == d;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.####} m^2/yr";
}

/// <summary>Fluvial stream-power erodibility coefficient K in inverse years (1/yr for m^0.5 area exponent).</summary>
[Unit]
public readonly struct ErodibilityPerYear : IEquatable<ErodibilityPerYear>, IFormattable
{
    internal double Value { get; }
    private ErodibilityPerYear(double value) => Value = value;

    public static ErodibilityPerYear Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear PerYear(double perYear) => new(!System.Double.IsFinite(perYear) || perYear < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(perYear), "erodibility must be finite and non-negative.")
        : System.Math.Max(0.0, perYear));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear PerYear(Fraction number) => PerYear(number.Value);

    /// <summary>This stream-power erodibility in 1/yr.</summary>
    public Fraction PerYear() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear operator +(ErodibilityPerYear a, ErodibilityPerYear b) => PerYear(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear operator -(ErodibilityPerYear a, ErodibilityPerYear b) => PerYear(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear operator *(ErodibilityPerYear a, Fraction factor) => PerYear(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear operator /(ErodibilityPerYear a, Fraction divisor) => PerYear(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(ErodibilityPerYear k, WorldYears dt) => Fraction.Of(k.Value * dt.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(ErodibilityPerYear a, ErodibilityPerYear b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero erodibility.")
        : Fraction.Of(a.Value / b.Value);

    public static ErodibilityPerYear Min(ErodibilityPerYear a, ErodibilityPerYear b) => a <= b ? a : b;
    public static ErodibilityPerYear Max(ErodibilityPerYear a, ErodibilityPerYear b) => a >= b ? a : b;
    public ErodibilityPerYear LimitTo(ErodibilityPerYear low, ErodibilityPerYear high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(ErodibilityPerYear a, ErodibilityPerYear b) => R(a.Value) == R(b.Value);
    public static bool operator !=(ErodibilityPerYear a, ErodibilityPerYear b) => R(a.Value) != R(b.Value);
    public static bool operator <(ErodibilityPerYear a, ErodibilityPerYear b) => R(a.Value) < R(b.Value);
    public static bool operator >(ErodibilityPerYear a, ErodibilityPerYear b) => R(a.Value) > R(b.Value);
    public static bool operator <=(ErodibilityPerYear a, ErodibilityPerYear b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(ErodibilityPerYear a, ErodibilityPerYear b) => R(a.Value) >= R(b.Value);
    public bool Equals(ErodibilityPerYear other) => this == other;
    public override bool Equals(object? obj) => obj is ErodibilityPerYear e && this == e;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.######} /yr";
}

// --- quantities: watershed history and volume/sediment conservation

/// <summary>Finite signed world timestamp in seconds relative to Day 0 00:00
/// (supports negative pre-Day-0 timestamps such as -3,000 yr and Oct 1 water-year start).</summary>
[Unit]
public readonly struct WorldTimeSeconds : IEquatable<WorldTimeSeconds>, IFormattable
{
    private const double SecondsPerHour = 3600.0;
    private const double SecondsPerDay = 86400.0;
    private const double SecondsPerYear = 365.0 * SecondsPerDay;

    internal double Value { get; }
    private WorldTimeSeconds(double value) => Value = value;
    internal static WorldTimeSeconds FromRaw(double value) => new(value);

    public static WorldTimeSeconds Epoch { get; } = new(0.0);
    public static WorldTimeSeconds Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds Seconds(double seconds) => new(!System.Double.IsFinite(seconds)
        ? throw new System.ArgumentOutOfRangeException(nameof(seconds), "world timestamp must be finite.")
        : seconds);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds Seconds(Fraction seconds) => Seconds(seconds.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds FromHours(double hours) => Seconds(hours * SecondsPerHour);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds FromHours(Fraction hours) => Seconds(hours.Value * SecondsPerHour);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds FromDays(double days) => Seconds(days * SecondsPerDay);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds FromDays(Fraction days) => Seconds(days.Value * SecondsPerDay);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds FromYears(double years) => Seconds(years * SecondsPerYear);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds FromYears(Fraction years) => Seconds(years.Value * SecondsPerYear);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds FromElapsed(WorldSeconds elapsed) => Seconds(elapsed.Value);

    /// <summary>This signed timestamp in seconds relative to Day 0 00:00.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Seconds() => Fraction.Of(Value);

    /// <summary>This signed timestamp in hours relative to Day 0 00:00.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction ToWorldHours() => Fraction.Of(Value / SecondsPerHour);

    /// <summary>This signed timestamp in days relative to Day 0 00:00.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction ToWorldDays() => Fraction.Of(Value / SecondsPerDay);

    /// <summary>This signed timestamp in 365-day years relative to Day 0 00:00.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction ToWorldYears() => Fraction.Of(Value / SecondsPerYear);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    /// <summary>Signed elapsed difference (this - earlier) in seconds as a Fraction.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction SignedDeltaSeconds(WorldTimeSeconds earlier) => Fraction.Of(Value - earlier.Value);

    /// <summary>Signed difference (a - b) in seconds as a Fraction.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction SignedDelta(WorldTimeSeconds a, WorldTimeSeconds b) => Fraction.Of(a.Value - b.Value);

    /// <summary>Non-negative elapsed duration (later - earlier); throws if later &lt; earlier.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldSeconds operator -(WorldTimeSeconds later, WorldTimeSeconds earlier)
    {
        double diff = later.Value - earlier.Value;
        if (!System.Double.IsFinite(diff) || diff < -5e-7)
            throw new System.ArgumentOutOfRangeException(nameof(later),
                "later timestamp must not precede earlier timestamp; use SignedDelta for signed differences.");
        return WorldSeconds.FromRaw(System.Math.Max(0.0, diff));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds operator +(WorldTimeSeconds t, WorldSeconds delta) => Seconds(t.Value + delta.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds operator +(WorldSeconds delta, WorldTimeSeconds t) => Seconds(t.Value + delta.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds operator -(WorldTimeSeconds t, WorldSeconds delta) => Seconds(t.Value - delta.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds operator +(WorldTimeSeconds t, WorldHours delta) => Seconds(t.Value + delta.Value * SecondsPerHour);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds operator -(WorldTimeSeconds t, WorldHours delta) => Seconds(t.Value - delta.Value * SecondsPerHour);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds Min(WorldTimeSeconds a, WorldTimeSeconds b) => a <= b ? a : b;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds Max(WorldTimeSeconds a, WorldTimeSeconds b) => a >= b ? a : b;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public WorldTimeSeconds LimitTo(WorldTimeSeconds low, WorldTimeSeconds high) => Min(high, Max(low, this));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(WorldTimeSeconds a, WorldTimeSeconds b) => a.Value == b.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(WorldTimeSeconds a, WorldTimeSeconds b) => a.Value != b.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <(WorldTimeSeconds a, WorldTimeSeconds b) => a.Value < b.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >(WorldTimeSeconds a, WorldTimeSeconds b) => a.Value > b.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <=(WorldTimeSeconds a, WorldTimeSeconds b) => a.Value <= b.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >=(WorldTimeSeconds a, WorldTimeSeconds b) => a.Value >= b.Value;
    public bool Equals(WorldTimeSeconds other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is WorldTimeSeconds t && Value == t.Value;
    public override int GetHashCode() => (Value == 0.0 ? 0.0 : Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} s";
}

/// <summary>Water or sediment volume in cubic metres (m^3).</summary>
[Unit]
public readonly struct VolumeM3 : IEquatable<VolumeM3>, IFormattable
{
    internal double Value { get; }
    private VolumeM3(double value) => Value = value;
    internal static VolumeM3 FromRaw(double value) => new(value);

    public static VolumeM3 Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 CubicMeters(double cubicMeters) => new(!System.Double.IsFinite(cubicMeters) || cubicMeters < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(cubicMeters), "volume must be finite and non-negative.")
        : System.Math.Max(0.0, cubicMeters));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 CubicMeters(Fraction number) => CubicMeters(number.Value);

    /// <summary>This volume in cubic metres.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction CubicMeters() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    /// <summary>Non-throwing saturating subtraction clamped at Zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public VolumeM3 SubtractClamped(VolumeM3 other) => CubicMeters(System.Math.Max(0.0, Value - other.Value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator +(VolumeM3 a, VolumeM3 b) => CubicMeters(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator -(VolumeM3 a, VolumeM3 b) => CubicMeters(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(VolumeM3 a, Fraction factor) => CubicMeters(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(Fraction factor, VolumeM3 a) => CubicMeters(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator /(VolumeM3 a, Fraction divisor) => CubicMeters(a.Value / divisor.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator /(VolumeM3 volume, WorldSeconds dt) => dt.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide volume by non-positive duration.")
        : DischargeM3PerSec.M3PerSec(volume.Value / dt.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator /(VolumeM3 volume, Second dt) => dt.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide volume by non-positive duration.")
        : DischargeM3PerSec.M3PerSec(volume.Value / dt.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator /(VolumeM3 volume, AreaM2 area) => area.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide volume by non-positive area.")
        : Meter.FromRaw(volume.Value / area.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator /(VolumeM3 volume, Meter depth) => depth.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide volume by non-positive depth.")
        : AreaM2.SquareMeters(volume.Value / depth.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(VolumeM3 a, VolumeM3 b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero volume.")
        : Fraction.Of(a.Value / b.Value);

    public static VolumeM3 Min(VolumeM3 a, VolumeM3 b) => a <= b ? a : b;
    public static VolumeM3 Max(VolumeM3 a, VolumeM3 b) => a >= b ? a : b;
    public VolumeM3 LimitTo(VolumeM3 low, VolumeM3 high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(VolumeM3 a, VolumeM3 b) => R(a.Value) == R(b.Value);
    public static bool operator !=(VolumeM3 a, VolumeM3 b) => R(a.Value) != R(b.Value);
    public static bool operator <(VolumeM3 a, VolumeM3 b) => R(a.Value) < R(b.Value);
    public static bool operator >(VolumeM3 a, VolumeM3 b) => R(a.Value) > R(b.Value);
    public static bool operator <=(VolumeM3 a, VolumeM3 b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(VolumeM3 a, VolumeM3 b) => R(a.Value) >= R(b.Value);
    public bool Equals(VolumeM3 other) => this == other;
    public override bool Equals(object? obj) => obj is VolumeM3 v && this == v;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} m^3";
}

/// <summary>Solid fluvial sediment volumetric flux in cubic metres per second (m^3/s).</summary>
[Unit]
public readonly struct SedimentFluxM3PerSec : IEquatable<SedimentFluxM3PerSec>, IFormattable
{
    internal double Value { get; }
    private SedimentFluxM3PerSec(double value) => Value = value;

    public static SedimentFluxM3PerSec Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SedimentFluxM3PerSec M3PerSec(double cubicMetersPerSec) => new(!System.Double.IsFinite(cubicMetersPerSec) || cubicMetersPerSec < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(cubicMetersPerSec), "sediment flux must be finite and non-negative.")
        : System.Math.Max(0.0, cubicMetersPerSec));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SedimentFluxM3PerSec M3PerSec(Fraction number) => M3PerSec(number.Value);

    /// <summary>Volumetric sediment flux Q_s = V / dt from sediment volume and positive duration.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SedimentFluxM3PerSec FromVolumeRate(VolumeM3 volume, WorldSeconds duration)
    {
        if (!System.Double.IsFinite(duration.Value) || duration.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(duration), "duration must be finite and positive.");
        return M3PerSec(volume.Value / duration.Value);
    }

    /// <summary>This sediment flux in cubic metres per second.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction CubicMetersPerSec() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SedimentFluxM3PerSec operator +(SedimentFluxM3PerSec a, SedimentFluxM3PerSec b) => M3PerSec(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SedimentFluxM3PerSec operator -(SedimentFluxM3PerSec a, SedimentFluxM3PerSec b) => M3PerSec(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SedimentFluxM3PerSec operator *(SedimentFluxM3PerSec a, Fraction factor) => M3PerSec(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SedimentFluxM3PerSec operator *(Fraction factor, SedimentFluxM3PerSec a) => M3PerSec(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SedimentFluxM3PerSec operator /(SedimentFluxM3PerSec a, Fraction divisor) => M3PerSec(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(SedimentFluxM3PerSec qs, WorldSeconds dt) => VolumeM3.CubicMeters(qs.Value * dt.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(WorldSeconds dt, SedimentFluxM3PerSec qs) => VolumeM3.CubicMeters(qs.Value * dt.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(SedimentFluxM3PerSec qs, Second dt) => VolumeM3.CubicMeters(qs.Value * dt.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(SedimentFluxM3PerSec a, SedimentFluxM3PerSec b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero sediment flux.")
        : Fraction.Of(a.Value / b.Value);

    public static SedimentFluxM3PerSec Min(SedimentFluxM3PerSec a, SedimentFluxM3PerSec b) => a <= b ? a : b;
    public static SedimentFluxM3PerSec Max(SedimentFluxM3PerSec a, SedimentFluxM3PerSec b) => a >= b ? a : b;
    public SedimentFluxM3PerSec LimitTo(SedimentFluxM3PerSec low, SedimentFluxM3PerSec high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(SedimentFluxM3PerSec a, SedimentFluxM3PerSec b) => R(a.Value) == R(b.Value);
    public static bool operator !=(SedimentFluxM3PerSec a, SedimentFluxM3PerSec b) => R(a.Value) != R(b.Value);
    public static bool operator <(SedimentFluxM3PerSec a, SedimentFluxM3PerSec b) => R(a.Value) < R(b.Value);
    public static bool operator >(SedimentFluxM3PerSec a, SedimentFluxM3PerSec b) => R(a.Value) > R(b.Value);
    public static bool operator <=(SedimentFluxM3PerSec a, SedimentFluxM3PerSec b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(SedimentFluxM3PerSec a, SedimentFluxM3PerSec b) => R(a.Value) >= R(b.Value);
    public bool Equals(SedimentFluxM3PerSec other) => this == other;
    public override bool Equals(object? obj) => obj is SedimentFluxM3PerSec s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.####} m^3/s";
}

// --- quantities: vegetation and ecohydrology

/// <summary>Projected one-sided leaf area per unit ground area (m^2_leaf / m^2_ground).</summary>
[Unit]
public readonly struct LeafAreaIndex : IEquatable<LeafAreaIndex>, IFormattable
{
    internal double Value { get; }
    private LeafAreaIndex(double value) => Value = value;

    public static LeafAreaIndex Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex Of(double lai) => new(!System.Double.IsFinite(lai) || lai < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(lai), "leaf area index must be finite and non-negative.")
        : System.Math.Max(0.0, lai));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex Of(Fraction number) => Of(number.Value);

    /// <summary>Constructs LAI = leafArea / groundArea without altering AreaM2 / AreaM2 -&gt; Fraction.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex FromCanopyArea(AreaM2 leafArea, AreaM2 groundArea)
    {
        if (!System.Double.IsFinite(groundArea.Value) || groundArea.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(groundArea), "ground area must be finite and positive.");
        return Of(leafArea.Value / groundArea.Value);
    }

    /// <summary>This leaf area index as a dimensionless number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Index() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator +(LeafAreaIndex a, LeafAreaIndex b) => Of(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator -(LeafAreaIndex a, LeafAreaIndex b) => Of(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator *(LeafAreaIndex a, Fraction factor) => Of(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator *(Fraction factor, LeafAreaIndex a) => Of(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator /(LeafAreaIndex a, Fraction divisor) => Of(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator *(LeafAreaIndex lai, AreaM2 groundArea) => AreaM2.SquareMeters(lai.Value * groundArea.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator *(AreaM2 groundArea, LeafAreaIndex lai) => AreaM2.SquareMeters(lai.Value * groundArea.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(LeafAreaIndex a, LeafAreaIndex b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero leaf area index.")
        : Fraction.Of(a.Value / b.Value);

    public static LeafAreaIndex Min(LeafAreaIndex a, LeafAreaIndex b) => a <= b ? a : b;
    public static LeafAreaIndex Max(LeafAreaIndex a, LeafAreaIndex b) => a >= b ? a : b;
    public LeafAreaIndex LimitTo(LeafAreaIndex low, LeafAreaIndex high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(LeafAreaIndex a, LeafAreaIndex b) => R(a.Value) == R(b.Value);
    public static bool operator !=(LeafAreaIndex a, LeafAreaIndex b) => R(a.Value) != R(b.Value);
    public static bool operator <(LeafAreaIndex a, LeafAreaIndex b) => R(a.Value) < R(b.Value);
    public static bool operator >(LeafAreaIndex a, LeafAreaIndex b) => R(a.Value) > R(b.Value);
    public static bool operator <=(LeafAreaIndex a, LeafAreaIndex b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(LeafAreaIndex a, LeafAreaIndex b) => R(a.Value) >= R(b.Value);
    public bool Equals(LeafAreaIndex other) => this == other;
    public override bool Equals(object? obj) => obj is LeafAreaIndex l && this == l;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} LAI";
}

/// <summary>Dry phytomass areal density in kilograms per square metre (kg/m^2).</summary>
[Unit]
public readonly struct BiomassKgPerM2 : IEquatable<BiomassKgPerM2>, IFormattable
{
    internal double Value { get; }
    private BiomassKgPerM2(double value) => Value = value;

    public static BiomassKgPerM2 Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 KgPerM2(double kgPerM2) => new(!System.Double.IsFinite(kgPerM2) || kgPerM2 < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(kgPerM2), "biomass areal density must be finite and non-negative.")
        : System.Math.Max(0.0, kgPerM2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 KgPerM2(Fraction number) => KgPerM2(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 FromArealMass(MassKg mass, AreaM2 area)
    {
        if (!System.Double.IsFinite(area.Value) || area.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(area), "area must be finite and positive.");
        return KgPerM2(mass.Value / area.Value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 FromArealMass(Kilogram mass, AreaM2 area)
    {
        if (!System.Double.IsFinite(area.Value) || area.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(area), "area must be finite and positive.");
        return KgPerM2(mass.Value / area.Value);
    }

    /// <summary>This biomass areal density in kg/m^2.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction KgPerM2() => Fraction.Of(Value);

    /// <summary>Total dry phytomass as base SI Kilogram over <paramref name="area"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Kilogram ToKilogram(AreaM2 area) => Kilogram.Create(Value * area.Value);

    /// <summary>Non-throwing saturating subtraction clamped at Zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public BiomassKgPerM2 SubtractClamped(BiomassKgPerM2 other) => KgPerM2(System.Math.Max(0.0, Value - other.Value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator +(BiomassKgPerM2 a, BiomassKgPerM2 b) => KgPerM2(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator -(BiomassKgPerM2 a, BiomassKgPerM2 b) => KgPerM2(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator *(BiomassKgPerM2 a, Fraction factor) => KgPerM2(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator *(Fraction factor, BiomassKgPerM2 a) => KgPerM2(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator /(BiomassKgPerM2 a, Fraction divisor) => KgPerM2(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MassKg operator *(BiomassKgPerM2 biomass, AreaM2 area) => MassKg.FromRaw(biomass.Value * area.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MassKg operator *(AreaM2 area, BiomassKgPerM2 biomass) => MassKg.FromRaw(biomass.Value * area.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator *(BiomassKgPerM2 biomass, SpecificLeafAreaM2PerKg sla)
        => LeafAreaIndex.Of(biomass.Value * sla.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator *(SpecificLeafAreaM2PerKg sla, BiomassKgPerM2 biomass)
        => LeafAreaIndex.Of(biomass.Value * sla.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(BiomassKgPerM2 a, BiomassKgPerM2 b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero biomass density.")
        : Fraction.Of(a.Value / b.Value);

    public static BiomassKgPerM2 Min(BiomassKgPerM2 a, BiomassKgPerM2 b) => a <= b ? a : b;
    public static BiomassKgPerM2 Max(BiomassKgPerM2 a, BiomassKgPerM2 b) => a >= b ? a : b;
    public BiomassKgPerM2 LimitTo(BiomassKgPerM2 low, BiomassKgPerM2 high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(BiomassKgPerM2 a, BiomassKgPerM2 b) => R(a.Value) == R(b.Value);
    public static bool operator !=(BiomassKgPerM2 a, BiomassKgPerM2 b) => R(a.Value) != R(b.Value);
    public static bool operator <(BiomassKgPerM2 a, BiomassKgPerM2 b) => R(a.Value) < R(b.Value);
    public static bool operator >(BiomassKgPerM2 a, BiomassKgPerM2 b) => R(a.Value) > R(b.Value);
    public static bool operator <=(BiomassKgPerM2 a, BiomassKgPerM2 b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(BiomassKgPerM2 a, BiomassKgPerM2 b) => R(a.Value) >= R(b.Value);
    public bool Equals(BiomassKgPerM2 other) => this == other;
    public override bool Equals(object? obj) => obj is BiomassKgPerM2 b && this == b;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.###} kg/m^2";
}

/// <summary>Specific leaf area (SLA) in square metres of projected leaf area per kilogram dry foliage mass (m^2/kg).</summary>
[Unit]
public readonly struct SpecificLeafAreaM2PerKg : IEquatable<SpecificLeafAreaM2PerKg>, IFormattable
{
    internal double Value { get; }
    private SpecificLeafAreaM2PerKg(double value) => Value = value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg M2PerKg(double m2PerKg) => new(!System.Double.IsFinite(m2PerKg) || m2PerKg <= 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(m2PerKg), "specific leaf area must be finite and strictly positive.")
        : m2PerKg);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg M2PerKg(Fraction number) => M2PerKg(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg FromFraction(Fraction number) => M2PerKg(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg FromRatio(AreaM2 leafArea, Kilogram dryMass)
    {
        if (!System.Double.IsFinite(leafArea.Value) || leafArea.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(leafArea), "leaf area must be finite and strictly positive.");
        if (!System.Double.IsFinite(dryMass.Value) || dryMass.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(dryMass), "dry mass must be finite and strictly positive.");
        return M2PerKg(leafArea.Value / dryMass.Value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg FromRatio(AreaM2 leafArea, MassKg dryMass)
    {
        if (!System.Double.IsFinite(leafArea.Value) || leafArea.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(leafArea), "leaf area must be finite and strictly positive.");
        if (!System.Double.IsFinite(dryMass.Value) || dryMass.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(dryMass), "dry mass must be finite and strictly positive.");
        return M2PerKg(leafArea.Value / dryMass.Value);
    }

    /// <summary>This specific leaf area in m^2/kg.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction M2PerKg() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg operator *(SpecificLeafAreaM2PerKg a, Fraction factor) => M2PerKg(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg operator *(Fraction factor, SpecificLeafAreaM2PerKg a) => M2PerKg(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg operator /(SpecificLeafAreaM2PerKg a, Fraction divisor) => M2PerKg(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => Fraction.Of(a.Value / b.Value);

    public static SpecificLeafAreaM2PerKg Min(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => a <= b ? a : b;
    public static SpecificLeafAreaM2PerKg Max(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => a >= b ? a : b;
    public SpecificLeafAreaM2PerKg LimitTo(SpecificLeafAreaM2PerKg low, SpecificLeafAreaM2PerKg high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => R(a.Value) == R(b.Value);
    public static bool operator !=(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => R(a.Value) != R(b.Value);
    public static bool operator <(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => R(a.Value) < R(b.Value);
    public static bool operator >(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => R(a.Value) > R(b.Value);
    public static bool operator <=(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => R(a.Value) >= R(b.Value);
    public bool Equals(SpecificLeafAreaM2PerKg other) => this == other;
    public override bool Equals(object? obj) => obj is SpecificLeafAreaM2PerKg s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.##} m^2/kg";
}

/// <summary>Stomatal, canopy, or aerodynamic vapor conductance in metres per second (m/s).</summary>
[Unit]
public readonly struct ConductanceMps : IEquatable<ConductanceMps>, IFormattable
{
    internal double Value { get; }
    private ConductanceMps(double value) => Value = value;

    public static ConductanceMps Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps Mps(double metersPerSec) => new(!System.Double.IsFinite(metersPerSec) || metersPerSec < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(metersPerSec), "conductance must be finite and non-negative.")
        : System.Math.Max(0.0, metersPerSec));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps Mps(Fraction number) => Mps(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps FromSpeed(SpeedMps speed) => Mps(speed.Value);

    /// <summary>This conductance in m/s.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Mps() => Fraction.Of(Value);

    /// <summary>This conductance as an equivalent velocity scale (m/s).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SpeedMps ToSpeed() => SpeedMps.FromRaw(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps operator +(ConductanceMps a, ConductanceMps b) => Mps(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps operator -(ConductanceMps a, ConductanceMps b) => Mps(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps operator *(ConductanceMps a, Fraction factor) => Mps(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps operator *(Fraction factor, ConductanceMps a) => Mps(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps operator /(ConductanceMps a, Fraction divisor) => Mps(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(ConductanceMps a, ConductanceMps b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero conductance.")
        : Fraction.Of(a.Value / b.Value);

    public static ConductanceMps Min(ConductanceMps a, ConductanceMps b) => a <= b ? a : b;
    public static ConductanceMps Max(ConductanceMps a, ConductanceMps b) => a >= b ? a : b;
    public ConductanceMps LimitTo(ConductanceMps low, ConductanceMps high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(ConductanceMps a, ConductanceMps b) => R(a.Value) == R(b.Value);
    public static bool operator !=(ConductanceMps a, ConductanceMps b) => R(a.Value) != R(b.Value);
    public static bool operator <(ConductanceMps a, ConductanceMps b) => R(a.Value) < R(b.Value);
    public static bool operator >(ConductanceMps a, ConductanceMps b) => R(a.Value) > R(b.Value);
    public static bool operator <=(ConductanceMps a, ConductanceMps b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(ConductanceMps a, ConductanceMps b) => R(a.Value) >= R(b.Value);
    public bool Equals(ConductanceMps other) => this == other;
    public override bool Equals(object? obj) => obj is ConductanceMps g && this == g;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#####} m/s";
}

/// <summary>Saturation vapor-pressure slope (Delta = de_s/dT) or psychrometric constant (gamma) in kPa/C.</summary>
[Unit]
public readonly struct VaporPressureSlopeKpaPerC : IEquatable<VaporPressureSlopeKpaPerC>, IFormattable
{
    internal double Value { get; }
    private VaporPressureSlopeKpaPerC(double value) => Value = value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VaporPressureSlopeKpaPerC KpaPerC(double kpaPerC) => new(!System.Double.IsFinite(kpaPerC) || kpaPerC <= 0.0
        ? throw new System.ArgumentOutOfRangeException(nameof(kpaPerC), "vapor-pressure slope must be finite and strictly positive.")
        : kpaPerC);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VaporPressureSlopeKpaPerC KpaPerC(Fraction number) => KpaPerC(number.Value);

    /// <summary>This slope in kPa/C.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction KpaPerC() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VaporPressureSlopeKpaPerC operator +(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b)
        => KpaPerC(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VaporPressureSlopeKpaPerC operator *(VaporPressureSlopeKpaPerC a, Fraction factor)
        => KpaPerC(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VaporPressureSlopeKpaPerC operator *(Fraction factor, VaporPressureSlopeKpaPerC a)
        => KpaPerC(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VaporPressureSlopeKpaPerC operator /(VaporPressureSlopeKpaPerC a, Fraction divisor)
        => KpaPerC(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b)
        => Fraction.Of(a.Value / b.Value);

    /// <summary>Equivalent temperature delta (deg C) from vapor pressure divided by slope (kPa / (kPa/C)).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(PressureKpa pressure, VaporPressureSlopeKpaPerC slope)
        => Fraction.Of(pressure.Value / slope.Value);

    public static VaporPressureSlopeKpaPerC Min(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => a <= b ? a : b;
    public static VaporPressureSlopeKpaPerC Max(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => a >= b ? a : b;
    public VaporPressureSlopeKpaPerC LimitTo(VaporPressureSlopeKpaPerC low, VaporPressureSlopeKpaPerC high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => R(a.Value) == R(b.Value);
    public static bool operator !=(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => R(a.Value) != R(b.Value);
    public static bool operator <(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => R(a.Value) < R(b.Value);
    public static bool operator >(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => R(a.Value) > R(b.Value);
    public static bool operator <=(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => R(a.Value) >= R(b.Value);
    public bool Equals(VaporPressureSlopeKpaPerC other) => this == other;
    public override bool Equals(object? obj) => obj is VaporPressureSlopeKpaPerC v && this == v;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.####} kPa/°C";
}

/// <summary>Forest stand stem density in stems per hectare (ha^-1, where 1 ha = 10,000 m^2).</summary>
[Unit]
public readonly struct StemsPerHectare : IEquatable<StemsPerHectare>, IFormattable
{
    private const double SquareMetersPerHectare = 10000.0;

    internal double Value { get; }
    private StemsPerHectare(double value) => Value = value;

    public static StemsPerHectare Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare PerHectare(double stemsPerHectare) => new(!System.Double.IsFinite(stemsPerHectare) || stemsPerHectare < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(stemsPerHectare), "stem density must be finite and non-negative.")
        : System.Math.Max(0.0, stemsPerHectare));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare PerHectare(Fraction number) => PerHectare(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare FromCountInArea(int stemCount, AreaM2 area)
    {
        if (stemCount < 0)
            throw new System.ArgumentOutOfRangeException(nameof(stemCount), "stem count must be non-negative.");
        if (!System.Double.IsFinite(area.Value) || area.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(area), "area must be finite and positive.");
        return PerHectare(stemCount * (SquareMetersPerHectare / area.Value));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare FromCountInArea(Fraction stemCount, AreaM2 area)
    {
        if (!System.Double.IsFinite(stemCount.Value) || stemCount.Value < -5e-10)
            throw new System.ArgumentOutOfRangeException(nameof(stemCount), "stem count must be finite and non-negative.");
        if (!System.Double.IsFinite(area.Value) || area.Value <= 0.0)
            throw new System.ArgumentOutOfRangeException(nameof(area), "area must be finite and positive.");
        return PerHectare(System.Math.Max(0.0, stemCount.Value) * (SquareMetersPerHectare / area.Value));
    }

    /// <summary>This stand density in stems per hectare.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction PerHectare() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare operator +(StemsPerHectare a, StemsPerHectare b) => PerHectare(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare operator -(StemsPerHectare a, StemsPerHectare b) => PerHectare(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare operator *(StemsPerHectare a, Fraction factor) => PerHectare(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare operator *(Fraction factor, StemsPerHectare a) => PerHectare(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare operator /(StemsPerHectare a, Fraction divisor) => PerHectare(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(StemsPerHectare density, AreaM2 area)
        => Fraction.Of(density.Value * (area.Value / SquareMetersPerHectare));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(AreaM2 area, StemsPerHectare density)
        => Fraction.Of(density.Value * (area.Value / SquareMetersPerHectare));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(StemsPerHectare a, StemsPerHectare b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero stem density.")
        : Fraction.Of(a.Value / b.Value);

    public static StemsPerHectare Min(StemsPerHectare a, StemsPerHectare b) => a <= b ? a : b;
    public static StemsPerHectare Max(StemsPerHectare a, StemsPerHectare b) => a >= b ? a : b;
    public StemsPerHectare LimitTo(StemsPerHectare low, StemsPerHectare high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(StemsPerHectare a, StemsPerHectare b) => R(a.Value) == R(b.Value);
    public static bool operator !=(StemsPerHectare a, StemsPerHectare b) => R(a.Value) != R(b.Value);
    public static bool operator <(StemsPerHectare a, StemsPerHectare b) => R(a.Value) < R(b.Value);
    public static bool operator >(StemsPerHectare a, StemsPerHectare b) => R(a.Value) > R(b.Value);
    public static bool operator <=(StemsPerHectare a, StemsPerHectare b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(StemsPerHectare a, StemsPerHectare b) => R(a.Value) >= R(b.Value);
    public bool Equals(StemsPerHectare other) => this == other;
    public override bool Equals(object? obj) => obj is StemsPerHectare s && this == s;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} stems/ha";
}

/// <summary>Accumulated thermal growing degree-days or chill-days in degree-Celsius-days (C*d).</summary>
[Unit]
public readonly struct DegreeDaysC : IEquatable<DegreeDaysC>, IFormattable
{
    internal double Value { get; }
    private DegreeDaysC(double value) => Value = value;

    public static DegreeDaysC Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC DegreeDays(double degreeDaysC) => new(!System.Double.IsFinite(degreeDaysC) || degreeDaysC < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(degreeDaysC), "degree-days must be finite and non-negative.")
        : System.Math.Max(0.0, degreeDaysC));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC DegreeDays(Fraction number) => DegreeDays(number.Value);

    /// <summary>Thermal degree-days max(0, airTempC - baseTempC) * days.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC FromDailyExcess(TempC airTempC, TempC baseTempC, Fraction days)
    {
        if (!System.Double.IsFinite(days.Value) || days.Value < -5e-10)
            throw new System.ArgumentOutOfRangeException(nameof(days), "day count must be finite and non-negative.");
        return DegreeDays(System.Math.Max(0.0, airTempC.Value - baseTempC.Value) * System.Math.Max(0.0, days.Value));
    }

    /// <summary>This thermal sum in degree-Celsius-days.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction DegreeDays() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC operator +(DegreeDaysC a, DegreeDaysC b) => DegreeDays(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC operator -(DegreeDaysC a, DegreeDaysC b) => DegreeDays(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC operator *(DegreeDaysC a, Fraction factor) => DegreeDays(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC operator *(Fraction factor, DegreeDaysC a) => DegreeDays(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC operator /(DegreeDaysC a, Fraction divisor) => DegreeDays(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(DegreeDaysC a, DegreeDaysC b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero degree-days.")
        : Fraction.Of(a.Value / b.Value);

    public static DegreeDaysC Min(DegreeDaysC a, DegreeDaysC b) => a <= b ? a : b;
    public static DegreeDaysC Max(DegreeDaysC a, DegreeDaysC b) => a >= b ? a : b;
    public DegreeDaysC LimitTo(DegreeDaysC low, DegreeDaysC high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(DegreeDaysC a, DegreeDaysC b) => R(a.Value) == R(b.Value);
    public static bool operator !=(DegreeDaysC a, DegreeDaysC b) => R(a.Value) != R(b.Value);
    public static bool operator <(DegreeDaysC a, DegreeDaysC b) => R(a.Value) < R(b.Value);
    public static bool operator >(DegreeDaysC a, DegreeDaysC b) => R(a.Value) > R(b.Value);
    public static bool operator <=(DegreeDaysC a, DegreeDaysC b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(DegreeDaysC a, DegreeDaysC b) => R(a.Value) >= R(b.Value);
    public bool Equals(DegreeDaysC other) => this == other;
    public override bool Equals(object? obj) => obj is DegreeDaysC d && this == d;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.#} °C·d";
}

/// <summary>Phytomass production, respiration, or turnover rate in kg/(m^2*day).</summary>
[Unit]
public readonly struct BiomassRateKgPerM2PerDay : IEquatable<BiomassRateKgPerM2PerDay>, IFormattable
{
    private const double SecondsPerDay = 86400.0;
    private const double HoursPerDay = 24.0;

    internal double Value { get; }
    private BiomassRateKgPerM2PerDay(double value) => Value = value;

    public static BiomassRateKgPerM2PerDay Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassRateKgPerM2PerDay KgPerM2PerDay(double kgPerM2PerDay) => new(!System.Double.IsFinite(kgPerM2PerDay) || kgPerM2PerDay < -5e-10
        ? throw new System.ArgumentOutOfRangeException(nameof(kgPerM2PerDay), "biomass rate must be finite and non-negative.")
        : System.Math.Max(0.0, kgPerM2PerDay));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassRateKgPerM2PerDay KgPerM2PerDay(Fraction number) => KgPerM2PerDay(number.Value);

    /// <summary>This biomass rate in kg/(m^2*day).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction KgPerM2PerDay() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => System.Double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassRateKgPerM2PerDay operator +(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b)
        => KgPerM2PerDay(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassRateKgPerM2PerDay operator -(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b)
        => KgPerM2PerDay(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassRateKgPerM2PerDay operator *(BiomassRateKgPerM2PerDay a, Fraction factor)
        => KgPerM2PerDay(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassRateKgPerM2PerDay operator *(Fraction factor, BiomassRateKgPerM2PerDay a)
        => KgPerM2PerDay(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassRateKgPerM2PerDay operator /(BiomassRateKgPerM2PerDay a, Fraction divisor)
        => KgPerM2PerDay(a.Value / divisor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator *(BiomassRateKgPerM2PerDay rate, WorldSeconds dt)
        => BiomassKgPerM2.KgPerM2(rate.Value * (dt.Value / SecondsPerDay));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator *(WorldSeconds dt, BiomassRateKgPerM2PerDay rate)
        => BiomassKgPerM2.KgPerM2(rate.Value * (dt.Value / SecondsPerDay));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator *(BiomassRateKgPerM2PerDay rate, Second dt)
        => BiomassKgPerM2.KgPerM2(rate.Value * (dt.Value / SecondsPerDay));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator *(BiomassRateKgPerM2PerDay rate, WorldHours dt)
        => BiomassKgPerM2.KgPerM2(rate.Value * (dt.Value / HoursPerDay));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => b.Value <= 0.0
        ? throw new System.DivideByZeroException("cannot divide by zero biomass rate.")
        : Fraction.Of(a.Value / b.Value);

    public static BiomassRateKgPerM2PerDay Min(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => a <= b ? a : b;
    public static BiomassRateKgPerM2PerDay Max(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => a >= b ? a : b;
    public BiomassRateKgPerM2PerDay LimitTo(BiomassRateKgPerM2PerDay low, BiomassRateKgPerM2PerDay high) => Min(high, Max(low, this));

    private static double R(double v) => System.Math.Round(v, 9);
    public static bool operator ==(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => R(a.Value) == R(b.Value);
    public static bool operator !=(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => R(a.Value) != R(b.Value);
    public static bool operator <(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => R(a.Value) < R(b.Value);
    public static bool operator >(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => R(a.Value) > R(b.Value);
    public static bool operator <=(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => R(a.Value) <= R(b.Value);
    public static bool operator >=(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => R(a.Value) >= R(b.Value);
    public bool Equals(BiomassRateKgPerM2PerDay other) => this == other;
    public override bool Equals(object? obj) => obj is BiomassRateKgPerM2PerDay r && this == r;
    public override int GetHashCode() => R(Value).GetHashCode();
    public string ToString(string? format, System.IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => $"{Value:0.####} kg/m^2/d";
}

