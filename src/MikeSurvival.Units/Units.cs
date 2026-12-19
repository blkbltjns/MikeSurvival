using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

// =============================================================================
// 1. Unit Core — Attributes, Rounding Policy, and Validation Helpers
// =============================================================================
//
// Typed-value architecture for MikeSurvival.Model:
//
// - Every physical quantity in the simulation is represented by a readonly
//   struct marked with [Unit]. Its raw double Value is internal to this
//   assembly so model physics composes strictly through validated factories,
//   unit-named conversion methods, and dimensional operators.
// - Base SI types marked with [BaseUnit] (Meter, Second) and validated domain
//   quantity factories enforce finiteness and physical domain bounds on entry
//   (clamping accepted floating-point rounding noise within 5e-10 or 5e-7 at
//   range edges into the valid interval, and rejecting NaN, Infinity, and
//   out-of-domain values).
// - Dimensionless Fraction is the raw numeric bridge for published constants,
//   transcendentals, and unit-named conversion methods (Meters(), Seconds(),
//   Days(), Kg(), Liters(), Percent(), Factor(), Ratio(), etc.).
//   ToDisplayDouble() is exclusively for UI, serialization, and test/boundary
//   interop outside MikeSurvival.Model. ToSerializedNumber() is exclusively
//   for Persistence/SaveCodec.cs.
// - Comparison policy:
//   * Fixed-scale physical quantities round relational/equality comparisons and
//     hash codes to 6 decimals (Meter, WorldSeconds, WorldMinutes) or 9
//     decimals (most other physical quantities) below the IEEE-754 exact-
//     rounding threshold (2^52 / 10^digits), falling back seamlessly to exact
//     IEEE-754 comparisons above that limit so transitivity and hash parity
//     hold across all magnitudes.
//   * Dimensionless Fraction, signed WorldTimeSeconds, and tiny-scale per-
//     second physical rate coefficients (RatePerSec, FlashDensityPerKm2PerSec,
//     SnowMeltTempFactorMpsPerC, SnowMeltRadFactorMpsPerCWm2,
//     SublimationRateCoeffMpsPerKpa) use exact IEEE-754 comparisons so small
//     scientific ratios never collapse to zero.
//   * Min, Max, and LimitTo on ALL unit types compare exact raw values so
//     sub-epsilon bounds and floors never invert.

/// <summary>Marks a typed physical measurement struct so contract tests can
/// verify strict-unit encapsulation and domain validation.</summary>
[AttributeUsage(AttributeTargets.Struct)]
public sealed class UnitAttribute : Attribute { }

/// <summary>Marks the base SI unit structs (<see cref="Meter"/> and
/// <see cref="Second"/>) whose <c>Create</c> factories construct validated SI
/// values directly from raw numbers at definition and parse boundaries.</summary>
[AttributeUsage(AttributeTargets.Struct)]
public sealed class BaseUnitAttribute : Attribute { }

internal static class UnitMath
{
    // Below 2^52 / 10^digits, IEEE-754 binary64 has at least 10^-digits ULP
    // resolution so Math.Round(v, digits) is exact and defines a total preorder:
    //   2^52 / 10^9 = 4,503,599.627... -> Limit9 = 4,500,000.0
    //   2^52 / 10^6 = 4,503,599,627.37... -> Limit6 = 4,500,000,000.0
    // Above these limits comparisons fall back to exact IEEE-754 comparisons.
    //
    // Time-unit precision policy:
    // - Second and WorldHours round to 9 decimals (1e-9).
    // - WorldSeconds and WorldMinutes round to 6 decimals (1e-6) so multi-year
    //   simulation spans up to ~142 years stay within Limit6.
    // - WorldTimeSeconds uses exact IEEE-754 comparisons across multi-millennium
    //   signed timestamps, with a 5e-7 s tolerance on non-negative elapsed
    //   subtraction (operator -).
    internal const double Eps9 = 0.000000002;
    internal const double Limit9 = 4_500_000.0;
    internal const double Eps6 = 0.000002;
    internal const double Limit6 = 4_500_000_000.0;
    internal const double BoundaryTol9 = 5e-10;
    internal const double BoundaryTol6 = 5e-7;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double RequireFinite(double v, string paramName, string message = "Value must be finite.")
    {
        if (!double.IsFinite(v))
            throw new ArgumentOutOfRangeException(paramName, v, message);
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double RequireNonNegative(double v, string paramName, string message)
    {
        if (!double.IsFinite(v) || v < -BoundaryTol9)
            throw new ArgumentOutOfRangeException(paramName, v, message);
        return v <= 0.0 ? 0.0 : v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double RequireNonNegativeExact(double v, string paramName, string message)
    {
        if (!double.IsFinite(v) || v < 0.0)
            throw new ArgumentOutOfRangeException(paramName, v, message);
        return v == 0.0 ? 0.0 : v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double RequireNonNegativeAllowPositiveInfinity6(double v, string paramName, string message)
    {
        if (double.IsNaN(v) || v < -BoundaryTol6)
            throw new ArgumentOutOfRangeException(paramName, v, message);
        return v <= 0.0 ? 0.0 : v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double RequirePositive(double v, string paramName, string message)
    {
        if (!double.IsFinite(v) || v <= 0.0)
            throw new ArgumentOutOfRangeException(paramName, v, message);
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double RequireRange(double v, double min, double max, string paramName, string message)
    {
        if (!double.IsFinite(v) || v < min - BoundaryTol9 || v > max + BoundaryTol9)
            throw new ArgumentOutOfRangeException(paramName, v, message);
        if (v <= min) return min;
        if (v >= max) return max;
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double RequireAtLeast(double v, double min, string paramName, string message)
    {
        if (!double.IsFinite(v) || v < min - BoundaryTol9)
            throw new ArgumentOutOfRangeException(paramName, v, message);
        return v <= min ? min : v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double RequireNonZeroDivisor(double divisor, string message)
    {
        if (!double.IsFinite(divisor))
            throw new ArgumentOutOfRangeException(nameof(divisor), divisor, "Divisor must be finite.");
        if (divisor == 0.0)
            throw new DivideByZeroException(message);
        return divisor;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double RequirePositiveDivisor(double divisor, string message)
    {
        if (!double.IsFinite(divisor))
            throw new ArgumentOutOfRangeException(nameof(divisor), divisor, "Divisor must be finite.");
        if (divisor <= 0.0)
            throw new DivideByZeroException(message);
        return divisor;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Eq(double a, double b, double eps, double limit, int digits)
    {
        if (a == b) return true;
        double d = a - b;
        if (d > eps || d < -eps) return false;
        return Math.Abs(a) < limit && Math.Abs(b) < limit && Math.Round(a, digits) == Math.Round(b, digits);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Lt(double a, double b, double eps, double limit, int digits)
    {
        double d = a - b;
        if (d < -eps) return true;
        if (d > eps) return false;
        return Math.Abs(a) < limit && Math.Abs(b) < limit
            ? Math.Round(a, digits) < Math.Round(b, digits)
            : a < b;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Le(double a, double b, double eps, double limit, int digits)
    {
        double d = a - b;
        if (d < -eps) return true;
        if (d > eps) return false;
        return Math.Abs(a) < limit && Math.Abs(b) < limit
            ? Math.Round(a, digits) <= Math.Round(b, digits)
            : a <= b;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Gt(double a, double b, double eps, double limit, int digits)
        => Lt(b, a, eps, limit, digits);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Ge(double a, double b, double eps, double limit, int digits)
        => Le(b, a, eps, limit, digits);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Hash(double v, double limit, int digits)
        => ((Math.Abs(v) < limit ? Math.Round(v, digits) : v) + 0.0).GetHashCode();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Eq9(double a, double b) => Eq(a, b, Eps9, Limit9, 9);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Lt9(double a, double b) => Lt(a, b, Eps9, Limit9, 9);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Le9(double a, double b) => Le(a, b, Eps9, Limit9, 9);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Gt9(double a, double b) => Gt(a, b, Eps9, Limit9, 9);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Ge9(double a, double b) => Ge(a, b, Eps9, Limit9, 9);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Hash9(double v) => Hash(v, Limit9, 9);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Compare9(double a, double b) => Lt9(a, b) ? -1 : Gt9(a, b) ? 1 : 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Eq6(double a, double b) => Eq(a, b, Eps6, Limit6, 6);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Lt6(double a, double b) => Lt(a, b, Eps6, Limit6, 6);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Le6(double a, double b) => Le(a, b, Eps6, Limit6, 6);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Gt6(double a, double b) => Gt(a, b, Eps6, Limit6, 6);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Ge6(double a, double b) => Ge(a, b, Eps6, Limit6, 6);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Hash6(double v) => Hash(v, Limit6, 6);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Compare6(double a, double b) => Lt6(a, b) ? -1 : Gt6(a, b) ? 1 : 0;
}

// =============================================================================
// 2. Base Units — Dimensionless Fraction and Base SI Types (Meter, Second)
// =============================================================================

/// <summary>A dimensionless number: a share, ratio, coefficient, or exponent.
/// Published coefficients enter through <see cref="Of(double)"/>, and
/// transcendentals live here. Comparisons use exact IEEE-754 semantics.</summary>
[Unit]
public readonly struct Fraction : IEquatable<Fraction>, IComparable<Fraction>, IFormattable
{
    internal double Value { get; }
    private Fraction(double value) => Value = value;

    /// <summary>Constructs a dimensionless number; rejects NaN.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Of(double raw) => new(double.IsNaN(raw)
        ? throw new ArgumentOutOfRangeException(nameof(raw), "Value cannot be NaN.")
        : raw);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Of(int raw) => new(raw);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Of(long raw) => new(raw);
    public static Fraction One { get; } = new(1.0);
    public static Fraction Zero { get; } = new(0.0);
    public static Fraction Pi { get; } = new(Math.PI);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsNaN() => double.IsNaN(Value);

    /// <summary>Display and boundary readout: exposes the raw number for UI,
    /// export, and test assertions outside <c>MikeSurvival.Model</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double ToDisplayDouble() => Value;

    /// <summary>Boxes the raw number for JSON persistence in <c>SaveCodec.cs</c>,
    /// normalizing IEEE-754 <c>-0.0</c> to <c>+0.0</c> via <c>Value + 0.0</c>.</summary>
    public object ToSerializedNumber() => Value + 0.0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Abs() => new(Math.Abs(Value));

    /// <summary>e raised to this number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Exp() => new(Math.Exp(Value));

    /// <summary>The natural logarithm of a strictly positive number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Log()
    {
        if (double.IsNaN(Value) || Value <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(Value), Value, "Natural logarithm requires a strictly positive number.");
        return new(Math.Log(Value));
    }

    /// <summary>This number raised to another; rejects NaN operands or results.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Pow(Fraction exponent)
    {
        if (double.IsNaN(Value) || double.IsNaN(exponent.Value))
            throw new ArgumentOutOfRangeException(nameof(exponent), exponent.Value, "Power operands cannot be NaN.");
        double result = Math.Pow(Value, exponent.Value);
        if (double.IsNaN(result))
            throw new ArgumentOutOfRangeException(nameof(exponent), exponent.Value, "Power result cannot be NaN.");
        return new(result);
    }

    /// <summary>The non-negative square root of this number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Sqrt() => new(double.IsNaN(Value) || Value < -UnitMath.BoundaryTol9
        ? throw new ArgumentOutOfRangeException(nameof(Value), "Square root requires a non-negative number.")
        : Math.Sqrt(Math.Max(0.0, Value)));

    /// <summary>Trigonometric functions on radian inputs.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Cos() => new(Math.Cos(Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Sin() => new(Math.Sin(Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Atan() => new(Math.Atan(Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Atan2(Fraction y, Fraction x) => new(Math.Atan2(y.Value, x.Value));

    /// <summary>Integer rounding conversions for grid and cell indexing inside the unit system.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int FloorToInt()
    {
        double f = Math.Floor(UnitMath.RequireFinite(Value, nameof(Value), "Value must be finite for integer conversion."));
        if (f < int.MinValue || f > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(Value), Value, "Value is outside the 32-bit integer range.");
        return (int)f;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long FloorToLong()
    {
        double f = Math.Floor(UnitMath.RequireFinite(Value, nameof(Value), "Value must be finite for integer conversion."));
        if (f < -9223372036854775808.0 || f >= 9223372036854775808.0)
            throw new ArgumentOutOfRangeException(nameof(Value), Value, "Value is outside the 64-bit integer range.");
        return (long)f;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CeilingToInt()
    {
        double c = Math.Ceiling(UnitMath.RequireFinite(Value, nameof(Value), "Value must be finite for integer conversion."));
        if (c < int.MinValue || c > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(Value), Value, "Value is outside the 32-bit integer range.");
        return (int)c;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long CeilingToLong()
    {
        double c = Math.Ceiling(UnitMath.RequireFinite(Value, nameof(Value), "Value must be finite for integer conversion."));
        if (c < -9223372036854775808.0 || c >= 9223372036854775808.0)
            throw new ArgumentOutOfRangeException(nameof(Value), Value, "Value is outside the 64-bit integer range.");
        return (long)c;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long RoundToLong()
    {
        double r = Math.Round(UnitMath.RequireFinite(Value, nameof(Value), "Value must be finite for integer conversion."));
        if (r < -9223372036854775808.0 || r >= 9223372036854775808.0)
            throw new ArgumentOutOfRangeException(nameof(Value), Value, "Value is outside the 64-bit integer range.");
        return (long)r;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Floor() => new(Math.Floor(Value));

    /// <summary>Clamps this number into <c>[low, high]</c> or <c>[0, 1]</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction LimitTo(Fraction low, Fraction high)
        => new(Math.Min(high.Value, Math.Max(low.Value, Value)));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Limit01() => new(Math.Min(1.0, Math.Max(0.0, Value)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Min(Fraction other) => new(Math.Min(Value, other.Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Max(Fraction other) => new(Math.Max(Value, other.Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Min(Fraction a, Fraction b) => new(Math.Min(a.Value, b.Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction Max(Fraction a, Fraction b) => new(Math.Max(a.Value, b.Value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator +(Fraction a, Fraction b) => new(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator -(Fraction a, Fraction b) => new(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator -(Fraction a) => new(-a.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(Fraction a, Fraction b) => new(a.Value * b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(Fraction a, Fraction b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero.");
        double result = a.Value / b.Value;
        if (double.IsNaN(result))
            throw new ArgumentOutOfRangeException(nameof(a), a.Value, "Quotient cannot be NaN.");
        return new(result);
    }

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
    public int CompareTo(Fraction other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#####}");
}

/// <summary>Signed linear distance, coordinate, depth, height, or elevation in meters (m).</summary>
[Unit]
[BaseUnit]
public readonly struct Meter : IEquatable<Meter>, IComparable<Meter>, IFormattable
{
    internal double Value { get; }
    private Meter(double value) => Value = value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter Create(double raw) => new(UnitMath.RequireFinite(raw, nameof(raw), "Length must be finite."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Meter FromRaw(double value) => new(UnitMath.RequireFinite(value, nameof(value), "Length must be finite."));

    /// <summary>This length as a number of meters.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Meters() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter Meters(Fraction number) => new(UnitMath.RequireFinite(number.Value, nameof(number), "Length must be finite."));

    /// <summary>Euclidean distance <c>sqrt(dx^2 + dz^2)</c> computed without intermediate overflow.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter Hypot(Meter dx, Meter dz)
    {
        double ax = Math.Abs(UnitMath.RequireFinite(dx.Value, nameof(dx), "Length must be finite."));
        double az = Math.Abs(UnitMath.RequireFinite(dz.Value, nameof(dz), "Length must be finite."));
        if (ax < az) (ax, az) = (az, ax);
        if (ax == 0.0) return Zero;
        double r = az / ax;
        return Create(ax * Math.Sqrt(1.0 + r * r));
    }

    /// <summary>A length scaled by a dimensionless factor.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator *(Meter a, Fraction factor) => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled length must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator *(Fraction factor, Meter a) => a * factor;

    /// <summary>Area from the product of two lengths.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator *(Meter a, Meter b)
        => AreaM2.SquareMeters(UnitMath.RequireFinite(a.Value, nameof(a), "Length must be finite.")
            * UnitMath.RequireFinite(b.Value, nameof(b), "Length must be finite."));

    /// <summary>A length divided by a dimensionless factor.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator /(Meter a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide length by zero.");
        return new(UnitMath.RequireFinite(a.Value / divisor.Value, nameof(divisor), "Quotient length must be finite."));
    }

    /// <summary>Dimensionless ratio of two lengths.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(Meter a, Meter b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero length.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Length ratio must be finite."));
    }

    /// <summary>Average speed over a positive duration.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator /(Meter distance, Second time) => SpeedMps.Create(distance, time);

    /// <summary>Optical extinction coefficient from optical depth and Koschmieder visibility.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ExtinctionPerMeter operator /(Fraction opticalDepth, Meter visibilityMeters)
    {
        double tau = UnitMath.RequireNonNegative(opticalDepth.Value, nameof(opticalDepth), "Optical depth must be finite and non-negative.");
        if (!double.IsFinite(visibilityMeters.Value))
            throw new ArgumentOutOfRangeException(nameof(visibilityMeters), visibilityMeters.Value, "Visibility must be finite.");
        if (visibilityMeters.Value <= 0.0)
            throw new DivideByZeroException("Cannot divide optical depth by non-positive visibility.");
        return ExtinctionPerMeter.PerMeter(tau / visibilityMeters.Value);
    }

    /// <summary>Exact minimum, maximum, and clamp comparing raw values without rounding inversion.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter Min(Meter a, Meter b) => a.Value <= b.Value ? a : b;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter Max(Meter a, Meter b) => a.Value >= b.Value ? a : b;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter LimitTo(Meter low, Meter high) => Min(high, Max(low, this));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsNaN() => double.IsNaN(Value);

    public static Meter Zero => new(0.0);

    /// <summary>Lengths add and subtract as lengths.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator +(Meter a, Meter b) => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Length sum must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator -(Meter a, Meter b) => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Length difference must be finite."));

    /// <summary>Negated length.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator -(Meter a) => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Length must be finite."));

    /// <summary>Vertical rise along a horizontal run at a slope grade.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator *(Meter run, GradePct grade)
        => new(UnitMath.RequireFinite(run.Value * grade.Value / 100.0, nameof(run), "Vertical rise must be finite."));

    /// <summary>Travel duration over a distance at a positive speed, in world seconds.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldSeconds operator /(Meter distance, SpeedMps pace)
    {
        UnitMath.RequirePositiveDivisor(pace.Value, "Cannot divide distance by non-positive speed.");
        return WorldSeconds.Seconds(UnitMath.RequireFinite(distance.Value / pace.Value, nameof(distance), "Travel duration must be finite."));
    }

    /// <summary>Absolute magnitude of this length.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter Abs() => new(Math.Abs(Value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Meter a, Meter b) => UnitMath.Eq6(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Meter a, Meter b) => !UnitMath.Eq6(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <(Meter a, Meter b) => UnitMath.Lt6(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >(Meter a, Meter b) => UnitMath.Gt6(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <=(Meter a, Meter b) => UnitMath.Le6(a.Value, b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >=(Meter a, Meter b) => UnitMath.Ge6(a.Value, b.Value);
    public bool Equals(Meter other) => this == other;
    public override bool Equals(object? obj) => obj is Meter m && this == m;
    public override int GetHashCode() => UnitMath.Hash6(Value);
    public int CompareTo(Meter other) => UnitMath.Compare6(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} m");
}

/// <summary>Real wall-clock or step duration in seconds (s).</summary>
[Unit]
[BaseUnit]
public readonly struct Second : IEquatable<Second>, IComparable<Second>, IFormattable
{
    internal double Value { get; }
    private Second(double value) => Value = value;
    public static Second Create(double raw) => new(UnitMath.RequireNonNegative(raw, nameof(raw), "Duration must be finite and non-negative."));

    /// <summary>This duration as a number of seconds.</summary>
    public Fraction Seconds() => Fraction.Of(Value);

    public static Second Seconds(Fraction number) => Create(number.Value);

    /// <summary>Ratio of two durations.</summary>
    public static Fraction operator /(Second a, Second b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by non-positive duration.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Duration ratio must be finite."));
    }
    public static Second operator *(Second a, Fraction factor) => Create(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled duration must be finite."));
    public static Second operator *(Fraction factor, Second a) => a * factor;
    public static Second operator /(Second a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide duration by zero.");
        return Create(a.Value / divisor.Value);
    }
    public static Second Min(Second a, Second b) => a.Value <= b.Value ? a : b;
    public static Second Max(Second a, Second b) => a.Value >= b.Value ? a : b;
    public Second LimitTo(Second low, Second high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);
    public static Second Zero => new(0.0);

    public static Second operator +(Second a, Second b) => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Duration sum must be finite."));
    public static Second operator -(Second a, Second b) => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Duration difference must be finite."));

    public static bool operator ==(Second a, Second b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(Second a, Second b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(Second a, Second b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(Second a, Second b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(Second a, Second b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(Second a, Second b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(Second other) => this == other;
    public override bool Equals(object? obj) => obj is Second s && this == s;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(Second other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} s");
}

// =============================================================================
// 3. Time Units — Simulated Durations, Clock Phase, and Signed World Timestamps
// =============================================================================

/// <summary>A simulated duration on the world clock, in hours (h).</summary>
[Unit]
public readonly struct WorldHours : IEquatable<WorldHours>, IComparable<WorldHours>, IFormattable
{
    internal double Value { get; }
    private WorldHours(double value) => Value = value;
    internal static WorldHours FromRaw(double value) => new(UnitMath.RequireFinite(value, nameof(value), "Duration in hours must be finite."));

    /// <summary>This duration as a number of hours.</summary>
    public Fraction Hours() => Fraction.Of(Value);

    public static WorldHours Hours(Fraction number) => Hours(number.Value);
    public static WorldHours Hours(double hours) => new(UnitMath.RequireNonNegative(hours, nameof(hours), "Duration in hours must be finite and non-negative."));
    public static WorldHours Zero => new(0.0);

    /// <summary>Converts this duration to world seconds.</summary>
    public WorldSeconds ToWorldSeconds() => WorldSeconds.FromRaw(UnitMath.RequireFinite(Value * 3600.0, nameof(Value), "Duration in seconds must be finite."));

    /// <summary>Negated duration (used for backward clock-phase offsets).</summary>
    public static WorldHours operator -(WorldHours a) => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Duration in hours must be finite."));

    public static WorldHours operator *(WorldHours a, Fraction factor) => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled duration must be finite."));
    public static WorldHours operator *(Fraction factor, WorldHours a) => a * factor;
    public static WorldHours operator /(WorldHours a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide duration by zero.");
        return new(UnitMath.RequireFinite(a.Value / divisor.Value, nameof(divisor), "Quotient duration must be finite."));
    }
    public static Fraction operator /(WorldHours a, WorldHours b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero duration.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Duration ratio must be finite."));
    }

    public static WorldHours operator +(WorldHours a, WorldHours b) => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Duration sum must be finite."));
    public static WorldHours operator -(WorldHours a, WorldHours b) => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Duration difference must be finite."));

    public static WorldHours Min(WorldHours a, WorldHours b) => a.Value <= b.Value ? a : b;
    public static WorldHours Max(WorldHours a, WorldHours b) => a.Value >= b.Value ? a : b;
    public WorldHours LimitTo(WorldHours low, WorldHours high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(WorldHours a, WorldHours b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(WorldHours a, WorldHours b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(WorldHours a, WorldHours b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(WorldHours a, WorldHours b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(WorldHours a, WorldHours b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(WorldHours a, WorldHours b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(WorldHours other) => this == other;
    public override bool Equals(object? obj) => obj is WorldHours h && this == h;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(WorldHours other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} h");
}

/// <summary>A simulated duration in world-clock seconds (s). Supports
/// <see cref="PositiveInfinity"/> as an open-ended event sentinel.</summary>
[Unit]
public readonly struct WorldSeconds : IEquatable<WorldSeconds>, IComparable<WorldSeconds>, IFormattable
{
    internal double Value { get; }
    private WorldSeconds(double value) => Value = value;

    internal static WorldSeconds FromRaw(double value)
    {
        if (double.IsNaN(value) || double.IsNegativeInfinity(value))
            throw new ArgumentOutOfRangeException(nameof(value), value, "Duration in seconds cannot be NaN or negative infinity.");
        return new(value);
    }

    /// <summary>This duration as a number of seconds.</summary>
    public Fraction Seconds() => Fraction.Of(Value);

    public static WorldSeconds Seconds(Fraction number) => Seconds(number.Value);
    public static WorldSeconds Seconds(double worldSeconds)
        => new(UnitMath.RequireNonNegativeAllowPositiveInfinity6(worldSeconds, nameof(worldSeconds),
            "Duration in seconds must be non-negative and not NaN."));

    public static WorldSeconds Zero => new(0.0);
    public static WorldSeconds PositiveInfinity => new(double.PositiveInfinity);

    /// <summary>Converts this duration to world hours.</summary>
    public WorldHours ToHours() => WorldHours.FromRaw(UnitMath.RequireFinite(Value / 3600.0, nameof(Value), "Duration in hours must be finite."));

    /// <summary>Remainder of this duration after removing whole multiples of <paramref name="span"/>.</summary>
    public WorldSeconds Remainder(WorldSeconds span)
    {
        UnitMath.RequireFinite(Value, nameof(Value), "Duration must be finite.");
        UnitMath.RequirePositiveDivisor(span.Value, "Cannot compute remainder with non-positive span.");
        return new(UnitMath.RequireFinite(Value % span.Value, nameof(span), "Remainder duration must be finite."));
    }

    public static WorldSeconds operator *(WorldSeconds a, Fraction factor)
        => Seconds(a.Value * factor.Value);
    public static WorldSeconds operator *(Fraction factor, WorldSeconds a) => a * factor;
    public static WorldSeconds operator /(WorldSeconds a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide duration by zero.");
        return Seconds(UnitMath.RequireFinite(a.Value / divisor.Value, nameof(divisor), "Quotient duration must be finite."));
    }
    public static Fraction operator /(WorldSeconds a, WorldSeconds b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by non-positive duration.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Duration ratio must be finite."));
    }

    public static WorldSeconds operator +(WorldSeconds a, WorldSeconds b)
    {
        double sum = a.Value + b.Value;
        if (double.IsNaN(sum) || double.IsNegativeInfinity(sum))
            throw new ArgumentOutOfRangeException(nameof(a), sum, "Duration sum cannot be NaN or negative infinity.");
        return new(sum);
    }

    /// <summary>Signed duration difference; may be negative for intermediate delta calculations.</summary>
    public static WorldSeconds operator -(WorldSeconds a, WorldSeconds b)
    {
        double diff = a.Value - b.Value;
        if (double.IsNaN(diff) || double.IsNegativeInfinity(diff))
            throw new ArgumentOutOfRangeException(nameof(a), diff, "Duration difference cannot be NaN or negative infinity.");
        return new(diff);
    }

    public static WorldSeconds Min(WorldSeconds a, WorldSeconds b) => a.Value <= b.Value ? a : b;
    public static WorldSeconds Max(WorldSeconds a, WorldSeconds b) => a.Value >= b.Value ? a : b;
    public WorldSeconds LimitTo(WorldSeconds low, WorldSeconds high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(WorldSeconds a, WorldSeconds b) => UnitMath.Eq6(a.Value, b.Value);
    public static bool operator !=(WorldSeconds a, WorldSeconds b) => !UnitMath.Eq6(a.Value, b.Value);
    public static bool operator <(WorldSeconds a, WorldSeconds b) => UnitMath.Lt6(a.Value, b.Value);
    public static bool operator >(WorldSeconds a, WorldSeconds b) => UnitMath.Gt6(a.Value, b.Value);
    public static bool operator <=(WorldSeconds a, WorldSeconds b) => UnitMath.Le6(a.Value, b.Value);
    public static bool operator >=(WorldSeconds a, WorldSeconds b) => UnitMath.Ge6(a.Value, b.Value);
    public bool Equals(WorldSeconds other) => this == other;
    public override bool Equals(object? obj) => obj is WorldSeconds s && this == s;
    public override int GetHashCode() => UnitMath.Hash6(Value);
    public int CompareTo(WorldSeconds other) => UnitMath.Compare6(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} s");
}

/// <summary>Simulated duration in world-clock minutes (min).</summary>
[Unit]
public readonly struct WorldMinutes : IEquatable<WorldMinutes>, IComparable<WorldMinutes>, IFormattable
{
    internal double Value { get; }
    private WorldMinutes(double value) => Value = value;

    /// <summary>This duration as a number of minutes.</summary>
    public Fraction Minutes() => Fraction.Of(Value);

    public static WorldMinutes Minutes(double minutes) => new(UnitMath.RequireFinite(minutes, nameof(minutes), "Duration in minutes must be finite."));
    public static WorldMinutes Minutes(Fraction number) => Minutes(number.Value);
    public static WorldMinutes Zero => new(0.0);

    /// <summary>Converts world hours to world minutes.</summary>
    public static WorldMinutes From(WorldHours hours) => new(UnitMath.RequireFinite(hours.Value * 60.0, nameof(hours), "Duration in minutes must be finite."));

    public static WorldMinutes operator *(WorldMinutes a, Fraction factor) => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled duration must be finite."));
    public static WorldMinutes operator *(Fraction factor, WorldMinutes a) => a * factor;
    public static Fraction operator /(WorldMinutes a, WorldMinutes b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero duration.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Duration ratio must be finite."));
    }

    public static WorldMinutes operator +(WorldMinutes a, WorldMinutes b) => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Duration sum must be finite."));
    public static WorldMinutes operator -(WorldMinutes a, WorldMinutes b) => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Duration difference must be finite."));

    public static WorldMinutes Min(WorldMinutes a, WorldMinutes b) => a.Value <= b.Value ? a : b;
    public static WorldMinutes Max(WorldMinutes a, WorldMinutes b) => a.Value >= b.Value ? a : b;
    public WorldMinutes LimitTo(WorldMinutes low, WorldMinutes high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(WorldMinutes a, WorldMinutes b) => UnitMath.Eq6(a.Value, b.Value);
    public static bool operator !=(WorldMinutes a, WorldMinutes b) => !UnitMath.Eq6(a.Value, b.Value);
    public static bool operator <(WorldMinutes a, WorldMinutes b) => UnitMath.Lt6(a.Value, b.Value);
    public static bool operator >(WorldMinutes a, WorldMinutes b) => UnitMath.Gt6(a.Value, b.Value);
    public static bool operator <=(WorldMinutes a, WorldMinutes b) => UnitMath.Le6(a.Value, b.Value);
    public static bool operator >=(WorldMinutes a, WorldMinutes b) => UnitMath.Ge6(a.Value, b.Value);
    public bool Equals(WorldMinutes other) => this == other;
    public override bool Equals(object? obj) => obj is WorldMinutes m && this == m;
    public override int GetHashCode() => UnitMath.Hash6(Value);
    public int CompareTo(WorldMinutes other) => UnitMath.Compare6(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} min");
}

/// <summary>The in-world hour of day in [0, 24) — a clock phase, not a duration.</summary>
[Unit]
public readonly struct HourOfDay : IEquatable<HourOfDay>, IComparable<HourOfDay>, IFormattable
{
    internal double Value { get; }
    private HourOfDay(double value) => Value = value;

    /// <summary>This hour of day as a number of hours past midnight.</summary>
    public Fraction Hours() => Fraction.Of(Value);

    public static HourOfDay Hours(Fraction number) => Hours(number.Value);

    /// <summary>Constructs an hour of day in [0, 24); exact 24.0 normalizes to 0.0 (midnight).</summary>
    public static HourOfDay Hours(double hours)
    {
        double clamped = UnitMath.RequireRange(hours, 0.0, 24.0, nameof(hours),
            "Hour of day must be finite and within [0, 24].");
        return new(clamped >= 24.0 ? 0.0 : clamped);
    }

    /// <summary>Signed difference between two hours of day, in world hours.</summary>
    public static WorldHours operator -(HourOfDay a, HourOfDay b)
        => WorldHours.FromRaw(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Hour difference must be finite."));

    /// <summary>Advances this clock phase by a finite offset in world hours, wrapping into [0, 24).</summary>
    public HourOfDay HoursLater(WorldHours later)
    {
        UnitMath.RequireFinite(later.Value, nameof(later), "Hour offset must be finite.");
        double moved = (Value + later.Value) % 24.0;
        if (moved < 0.0) moved += 24.0;
        if (moved >= 24.0) moved = 0.0;
        return new(moved);
    }

    /// <summary>Formats this clock phase as 24-hour <c>HH:mm</c> text using invariant culture.</summary>
    public string ToClockText()
    {
        int totalMinutes = (int)Math.Floor(Value * 60.0 + 1e-6);
        if (totalMinutes < 0) totalMinutes = 0;
        else if (totalMinutes > 1439) totalMinutes = 1439;
        int h = totalMinutes / 60;
        int m = totalMinutes % 60;
        return FormattableString.Invariant($"{h:00}:{m:00}");
    }

    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(HourOfDay a, HourOfDay b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(HourOfDay a, HourOfDay b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(HourOfDay a, HourOfDay b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(HourOfDay a, HourOfDay b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(HourOfDay a, HourOfDay b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(HourOfDay a, HourOfDay b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(HourOfDay other) => this == other;
    public override bool Equals(object? obj) => obj is HourOfDay t && this == t;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(HourOfDay other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##} h");
}

/// <summary>Simulated duration in years (yr).</summary>
[Unit]
public readonly struct WorldYears : IEquatable<WorldYears>, IComparable<WorldYears>, IFormattable
{
    internal double Value { get; }
    private WorldYears(double value) => Value = value;

    public static WorldYears Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears Years(double years) => new(UnitMath.RequireNonNegative(years, nameof(years), "Duration in years must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears Years(Fraction number) => Years(number.Value);

    /// <summary>This duration in years.</summary>
    public Fraction Years() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears operator +(WorldYears a, WorldYears b) => Years(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears operator -(WorldYears a, WorldYears b) => Years(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears operator *(WorldYears a, Fraction factor) => Years(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears operator *(Fraction factor, WorldYears a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldYears operator /(WorldYears a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide duration in years by zero.");
        return Years(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(WorldYears a, WorldYears b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero duration in years.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Year ratio must be finite."));
    }

    public static WorldYears Min(WorldYears a, WorldYears b) => a.Value <= b.Value ? a : b;
    public static WorldYears Max(WorldYears a, WorldYears b) => a.Value >= b.Value ? a : b;
    public WorldYears LimitTo(WorldYears low, WorldYears high) => Min(high, Max(low, this));

    public static bool operator ==(WorldYears a, WorldYears b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(WorldYears a, WorldYears b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(WorldYears a, WorldYears b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(WorldYears a, WorldYears b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(WorldYears a, WorldYears b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(WorldYears a, WorldYears b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(WorldYears other) => this == other;
    public override bool Equals(object? obj) => obj is WorldYears y && this == y;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(WorldYears other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} yr");
}

/// <summary>Finite signed world timestamp in seconds relative to Day 0 00:00
/// (supports negative pre-Day-0 timestamps such as -3,000 yr and Oct 1 water-year start).</summary>
[Unit]
public readonly struct WorldTimeSeconds : IEquatable<WorldTimeSeconds>, IComparable<WorldTimeSeconds>, IFormattable
{
    private const double SecondsPerHour = 3600.0;
    private const double SecondsPerDay = 86400.0;
    private const double SecondsPerYear = 365.0 * SecondsPerDay;

    internal double Value { get; }
    private WorldTimeSeconds(double value) => Value = value;

    public static WorldTimeSeconds Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds Seconds(double seconds) => new(UnitMath.RequireFinite(seconds, nameof(seconds), "World timestamp must be finite."));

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

    /// <summary>This signed timestamp in days relative to Day 0 00:00.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Days() => Fraction.Of(Value / SecondsPerDay);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    /// <summary>Signed elapsed difference <c>(this - earlier)</c> in seconds as a <see cref="Fraction"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction SignedDeltaSeconds(WorldTimeSeconds earlier)
        => Fraction.Of(UnitMath.RequireFinite(Value - earlier.Value, nameof(earlier), "Timestamp difference must be finite."));

    /// <summary>Signed difference <c>(a - b)</c> in seconds as a <see cref="Fraction"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction SignedDelta(WorldTimeSeconds a, WorldTimeSeconds b)
        => Fraction.Of(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Timestamp difference must be finite."));

    /// <summary>Non-negative elapsed duration <c>(later - earlier)</c>; throws if <c>later &lt; earlier</c> beyond 5e-7 s.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldSeconds operator -(WorldTimeSeconds later, WorldTimeSeconds earlier)
    {
        double diff = later.Value - earlier.Value;
        if (!double.IsFinite(diff) || diff < -UnitMath.BoundaryTol6)
            throw new ArgumentOutOfRangeException(nameof(later),
                "Later timestamp must not precede earlier timestamp; use SignedDelta for signed differences.");
        return WorldSeconds.FromRaw(Math.Max(0.0, diff));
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
    public static WorldTimeSeconds Min(WorldTimeSeconds a, WorldTimeSeconds b) => a.Value <= b.Value ? a : b;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static WorldTimeSeconds Max(WorldTimeSeconds a, WorldTimeSeconds b) => a.Value >= b.Value ? a : b;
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
    public int CompareTo(WorldTimeSeconds other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} s");
}

// =============================================================================
// 4. Mechanics and Energy Units
// =============================================================================

/// <summary>Mass in kilograms (kg).</summary>
[Unit]
public readonly struct MassKg : IEquatable<MassKg>, IComparable<MassKg>, IFormattable
{
    internal double Value { get; }
    private MassKg(double value) => Value = value;
    internal static MassKg FromRaw(double value) => new(UnitMath.RequireFinite(value, nameof(value), "Mass must be finite."));

    public static MassKg Zero { get; } = new(0.0);

    public static MassKg Kg(double kilograms)
        => new(UnitMath.RequireNonNegative(kilograms, nameof(kilograms), "Mass must be finite and non-negative."));

    public static MassKg Kg(Fraction number) => Kg(number.Value);

    /// <summary>This mass as a number of kilograms.</summary>
    public Fraction Kg() => Fraction.Of(Value);

    /// <summary>Total mass of a body plus carried load.</summary>
    public static MassKg operator +(MassKg mass, LoadKg load)
        => new(UnitMath.RequireFinite(mass.Value + load.Value, nameof(mass), "Total mass must be finite."));

    public static MassKg operator +(MassKg a, MassKg b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Mass sum must be finite."));
    /// <summary>Signed mass difference; may be negative for intermediate delta calculations.</summary>
    public static MassKg operator -(MassKg a, MassKg b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Mass difference must be finite."));

    /// <summary>A mass scaled by a non-negative dimensionless factor.</summary>
    public static MassKg operator *(MassKg mass, Fraction factor)
        => Kg(mass.Value * factor.Value);
    public static MassKg operator *(Fraction factor, MassKg mass) => mass * factor;
    public static MassKg operator /(MassKg mass, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide mass by zero.");
        return Kg(mass.Value / divisor.Value);
    }

    /// <summary>Ratio of two masses.</summary>
    public static Fraction operator /(MassKg a, MassKg b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by non-positive mass.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Mass ratio must be finite."));
    }

    public static MassKg Min(MassKg a, MassKg b) => a.Value <= b.Value ? a : b;
    public static MassKg Max(MassKg a, MassKg b) => a.Value >= b.Value ? a : b;
    public MassKg LimitTo(MassKg low, MassKg high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(MassKg a, MassKg b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(MassKg a, MassKg b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(MassKg a, MassKg b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(MassKg a, MassKg b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(MassKg a, MassKg b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(MassKg a, MassKg b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(MassKg other) => this == other;
    public override bool Equals(object? obj) => obj is MassKg m && this == m;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(MassKg other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} kg");
}

/// <summary>A carried load in kilograms (kg).</summary>
[Unit]
public readonly struct LoadKg : IEquatable<LoadKg>, IComparable<LoadKg>, IFormattable
{
    internal double Value { get; }
    private LoadKg(double value) => Value = value;

    public static LoadKg Zero { get; } = new(0.0);

    public static LoadKg Kg(double kilograms)
        => new(UnitMath.RequireNonNegative(kilograms, nameof(kilograms), "Load mass must be finite and non-negative."));

    public static LoadKg Kg(Fraction number) => Kg(number.Value);

    /// <summary>This load as a number of kilograms.</summary>
    public Fraction Kg() => Fraction.Of(Value);

    /// <summary>A load scaled by a non-negative dimensionless factor.</summary>
    public static LoadKg operator *(LoadKg load, Fraction factor)
        => Kg(load.Value * factor.Value);
    public static LoadKg operator *(Fraction factor, LoadKg load) => load * factor;

    /// <summary>Ratio of carried load to body mass.</summary>
    public static Fraction operator /(LoadKg load, MassKg mass)
    {
        UnitMath.RequirePositiveDivisor(mass.Value, "Cannot divide load by non-positive body mass.");
        return Fraction.Of(UnitMath.RequireFinite(load.Value / mass.Value, nameof(mass), "Load-to-mass ratio must be finite."));
    }

    public static LoadKg operator +(LoadKg a, LoadKg b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Load sum must be finite."));
    /// <summary>Signed load difference; may be negative for intermediate delta calculations.</summary>
    public static LoadKg operator -(LoadKg a, LoadKg b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Load difference must be finite."));

    public static LoadKg Min(LoadKg a, LoadKg b) => a.Value <= b.Value ? a : b;
    public static LoadKg Max(LoadKg a, LoadKg b) => a.Value >= b.Value ? a : b;
    public LoadKg LimitTo(LoadKg low, LoadKg high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(LoadKg a, LoadKg b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(LoadKg a, LoadKg b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(LoadKg a, LoadKg b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(LoadKg a, LoadKg b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(LoadKg a, LoadKg b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(LoadKg a, LoadKg b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(LoadKg other) => this == other;
    public override bool Equals(object? obj) => obj is LoadKg l && this == l;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(LoadKg other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} kg");
}

/// <summary>Linear speed or velocity in meters per second (m/s).</summary>
[Unit]
public readonly struct SpeedMps : IEquatable<SpeedMps>, IComparable<SpeedMps>, IFormattable
{
    internal double Value { get; }
    private SpeedMps(double value) => Value = value;
    internal static SpeedMps FromRaw(double value) => new(UnitMath.RequireFinite(value, nameof(value), "Speed must be finite."));

    public static SpeedMps Zero { get; } = new(0.0);

    public static SpeedMps Mps(double metersPerSec)
        => new(UnitMath.RequireFinite(metersPerSec, nameof(metersPerSec), "Speed must be finite."));

    public static SpeedMps Mps(Fraction number) => Mps(number.Value);

    /// <summary>Average speed over a non-negative distance and strictly positive duration.</summary>
    public static SpeedMps Create(Meter distance, Second time)
    {
        double d = UnitMath.RequireNonNegative(distance.Value, nameof(distance), "Distance must be finite and non-negative.");
        double t = UnitMath.RequirePositive(time.Value, nameof(time), "Duration must be finite and strictly positive.");
        return new(UnitMath.RequireFinite(d / t, nameof(time), "Computed speed must be finite."));
    }

    /// <summary>This speed as a number of meters per second.</summary>
    public Fraction Mps() => Fraction.Of(Value);

    /// <summary>This speed in kilometers per hour.</summary>
    public Fraction Kmh() => Fraction.Of(Value * 3.6);

    public static SpeedMps operator *(SpeedMps pace, Fraction factor)
        => new(UnitMath.RequireFinite(pace.Value * factor.Value, nameof(factor), "Scaled speed must be finite."));
    public static SpeedMps operator *(Fraction factor, SpeedMps pace) => pace * factor;
    public static SpeedMps operator /(SpeedMps pace, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide speed by zero.");
        return new(UnitMath.RequireFinite(pace.Value / divisor.Value, nameof(divisor), "Quotient speed must be finite."));
    }
    public static SpeedMps operator +(SpeedMps a, SpeedMps b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Speed sum must be finite."));
    public static SpeedMps operator -(SpeedMps a, SpeedMps b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Speed difference must be finite."));
    public static SpeedMps operator -(SpeedMps a)
        => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Speed must be finite."));

    /// <summary>Dimensionless ratio of two speeds.</summary>
    public static Fraction operator /(SpeedMps a, SpeedMps b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero speed.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Speed ratio must be finite."));
    }

    /// <summary>Distance traveled at this speed over a duration.</summary>
    public static Meter operator *(SpeedMps pace, WorldSeconds time)
        => Meter.FromRaw(UnitMath.RequireFinite(pace.Value * time.Value, nameof(time), "Traveled distance must be finite."));
    public static Meter operator *(WorldSeconds time, SpeedMps pace) => pace * time;
    public static Meter operator *(SpeedMps pace, Second time)
        => Meter.FromRaw(UnitMath.RequireFinite(pace.Value * time.Value, nameof(time), "Traveled distance must be finite."));
    public static Meter operator *(Second time, SpeedMps pace) => pace * time;

    /// <summary>Unit-width discharge q = h * v from flow depth and velocity.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnitDischargeM2PerSec operator *(Meter depth, SpeedMps velocity)
        => UnitDischargeM2PerSec.M2PerSec(depth.Value * velocity.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnitDischargeM2PerSec operator *(SpeedMps velocity, Meter depth) => depth * velocity;

    public static SpeedMps Min(SpeedMps a, SpeedMps b) => a.Value <= b.Value ? a : b;
    public static SpeedMps Max(SpeedMps a, SpeedMps b) => a.Value >= b.Value ? a : b;
    public SpeedMps LimitTo(SpeedMps low, SpeedMps high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);
    public bool IsNaN() => double.IsNaN(Value);

    public static bool operator ==(SpeedMps a, SpeedMps b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(SpeedMps a, SpeedMps b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(SpeedMps a, SpeedMps b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(SpeedMps a, SpeedMps b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(SpeedMps a, SpeedMps b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(SpeedMps a, SpeedMps b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(SpeedMps other) => this == other;
    public override bool Equals(object? obj) => obj is SpeedMps s && this == s;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(SpeedMps other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} m/s");
}

/// <summary>Signed linear acceleration in meters per second squared (m/s^2).</summary>
[Unit]
public readonly struct AccelerationMps2 : IEquatable<AccelerationMps2>, IComparable<AccelerationMps2>, IFormattable
{
    internal double Value { get; }
    private AccelerationMps2(double value) => Value = value;

    public static AccelerationMps2 Zero { get; } = new(0.0);
    public static readonly AccelerationMps2 StandardGravity = Mps2(9.80665);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AccelerationMps2 Mps2(double metersPerSec2)
        => new(UnitMath.RequireFinite(metersPerSec2, nameof(metersPerSec2), "Acceleration must be finite."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AccelerationMps2 Mps2(Fraction number) => Mps2(number.Value);

    /// <summary>This acceleration in meters per second squared.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Mps2() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AccelerationMps2 Abs() => new(Math.Abs(Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AccelerationMps2 operator +(AccelerationMps2 a, AccelerationMps2 b) => Mps2(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AccelerationMps2 operator -(AccelerationMps2 a, AccelerationMps2 b) => Mps2(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AccelerationMps2 operator -(AccelerationMps2 a) => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Acceleration must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AccelerationMps2 operator *(AccelerationMps2 a, Fraction factor) => Mps2(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AccelerationMps2 operator *(Fraction factor, AccelerationMps2 a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AccelerationMps2 operator /(AccelerationMps2 a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide acceleration by zero.");
        return Mps2(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(AccelerationMps2 a, AccelerationMps2 b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero acceleration.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Acceleration ratio must be finite."));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator *(AccelerationMps2 accel, Second time)
        => SpeedMps.Mps(UnitMath.RequireFinite(accel.Value * time.Value, nameof(time), "Velocity delta must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator *(Second time, AccelerationMps2 accel) => accel * time;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator *(AccelerationMps2 accel, WorldSeconds time)
        => SpeedMps.Mps(UnitMath.RequireFinite(accel.Value * time.Value, nameof(time), "Velocity delta must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator *(WorldSeconds time, AccelerationMps2 accel) => accel * time;

    public static AccelerationMps2 Min(AccelerationMps2 a, AccelerationMps2 b) => a.Value <= b.Value ? a : b;
    public static AccelerationMps2 Max(AccelerationMps2 a, AccelerationMps2 b) => a.Value >= b.Value ? a : b;
    public AccelerationMps2 LimitTo(AccelerationMps2 low, AccelerationMps2 high) => Min(high, Max(low, this));

    public static bool operator ==(AccelerationMps2 a, AccelerationMps2 b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(AccelerationMps2 a, AccelerationMps2 b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(AccelerationMps2 a, AccelerationMps2 b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(AccelerationMps2 a, AccelerationMps2 b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(AccelerationMps2 a, AccelerationMps2 b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(AccelerationMps2 a, AccelerationMps2 b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(AccelerationMps2 other) => this == other;
    public override bool Equals(object? obj) => obj is AccelerationMps2 a && this == a;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(AccelerationMps2 other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} m/s^2");
}

/// <summary>Signed terrain slope grade in percent [-100%, +100%].</summary>
[Unit]
public readonly struct GradePct : IEquatable<GradePct>, IComparable<GradePct>, IFormattable
{
    internal double Value { get; }
    private GradePct(double value) => Value = value;

    public static GradePct Zero { get; } = new(0.0);

    /// <summary>This grade as a percentage (e.g. 12.0 for a 12% slope).</summary>
    public Fraction Percent() => Model.Fraction.Of(Value);

    public static GradePct Percent(Fraction number) => Pct(number.Value);

    /// <summary>The grade as a rise-over-run fraction (e.g. 0.12 for a 12% slope).</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static GradePct Pct(double pct)
        => new(UnitMath.RequireRange(pct, -100.0, 100.0, nameof(pct), "Grade must be finite and within [-100%, +100%]."));

    /// <summary>Absolute magnitude of this grade.</summary>
    public GradePct Abs() => new(Math.Abs(Value));

    public static GradePct operator +(GradePct a, GradePct b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Grade sum must be finite."));
    public static GradePct operator -(GradePct a, GradePct b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Grade difference must be finite."));
    public static GradePct operator -(GradePct grade)
        => new(-UnitMath.RequireFinite(grade.Value, nameof(grade), "Grade must be finite."));
    public static GradePct operator *(GradePct grade, Fraction factor)
        => new(UnitMath.RequireFinite(grade.Value * factor.Value, nameof(factor), "Scaled grade must be finite."));
    public static GradePct operator *(Fraction factor, GradePct grade) => grade * factor;

    /// <summary>Ratio of two grades.</summary>
    public static Fraction operator /(GradePct a, GradePct b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero grade.");
        return Model.Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Grade ratio must be finite."));
    }

    public static GradePct Min(GradePct a, GradePct b) => a.Value <= b.Value ? a : b;
    public static GradePct Max(GradePct a, GradePct b) => a.Value >= b.Value ? a : b;
    public GradePct LimitTo(GradePct low, GradePct high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(GradePct a, GradePct b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(GradePct a, GradePct b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(GradePct a, GradePct b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(GradePct a, GradePct b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(GradePct a, GradePct b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(GradePct a, GradePct b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(GradePct other) => this == other;
    public override bool Equals(object? obj) => obj is GradePct g && this == g;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(GradePct other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#}%");
}

/// <summary>Surface locomotion energy multiplier (&gt;= 1.0): firm level ground is 1.00,
/// softer or rougher ground is greater.</summary>
[Unit]
public readonly struct TerrainMultiplier : IEquatable<TerrainMultiplier>, IComparable<TerrainMultiplier>, IFormattable
{
    internal double Value { get; }
    private TerrainMultiplier(double value) => Value = value;

    public static TerrainMultiplier One { get; } = new(1.0);

    public static TerrainMultiplier Factor(double factor)
        => new(UnitMath.RequireAtLeast(factor, 1.0, nameof(factor), "Terrain multiplier must be finite and at least 1.0."));

    public static TerrainMultiplier Factor(Fraction number) => Factor(number.Value);

    /// <summary>This terrain multiplier as a dimensionless factor.</summary>
    public Fraction Factor() => Fraction.Of(Value);

    public static TerrainMultiplier Min(TerrainMultiplier a, TerrainMultiplier b) => a.Value <= b.Value ? a : b;
    public static TerrainMultiplier Max(TerrainMultiplier a, TerrainMultiplier b) => a.Value >= b.Value ? a : b;
    public TerrainMultiplier LimitTo(TerrainMultiplier low, TerrainMultiplier high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    /// <summary>Scaled by a dimensionless factor.</summary>
    public static TerrainMultiplier operator *(TerrainMultiplier a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled terrain multiplier must be finite."));
    public static TerrainMultiplier operator *(Fraction factor, TerrainMultiplier a) => a * factor;

    public static bool operator ==(TerrainMultiplier a, TerrainMultiplier b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(TerrainMultiplier a, TerrainMultiplier b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(TerrainMultiplier a, TerrainMultiplier b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(TerrainMultiplier a, TerrainMultiplier b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(TerrainMultiplier a, TerrainMultiplier b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(TerrainMultiplier a, TerrainMultiplier b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(TerrainMultiplier other) => this == other;
    public override bool Equals(object? obj) => obj is TerrainMultiplier t && this == t;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(TerrainMultiplier other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.00}");
}

/// <summary>Metabolic, thermal, or mechanical power in watts (W).</summary>
[Unit]
public readonly struct PowerW : IEquatable<PowerW>, IComparable<PowerW>, IFormattable
{
    internal double Value { get; }
    private PowerW(double value) => Value = value;
    internal static PowerW FromRaw(double value) => new(UnitMath.RequireFinite(value, nameof(value), "Power must be finite."));

    public static PowerW Zero { get; } = new(0.0);

    public static PowerW W(double watts)
        => new(UnitMath.RequireFinite(watts, nameof(watts), "Power must be finite."));

    public static PowerW W(Fraction number) => W(number.Value);

    /// <summary>This power as a number of watts.</summary>
    public Fraction W() => Fraction.Of(Value);

    public PowerW Abs() => new(Math.Abs(Value));

    public static PowerW operator +(PowerW a, PowerW b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Power sum must be finite."));
    public static PowerW operator -(PowerW a, PowerW b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Power difference must be finite."));
    public static PowerW operator -(PowerW a)
        => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Power must be finite."));

    /// <summary>Ratio of two powers.</summary>
    public static Fraction operator /(PowerW a, PowerW b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero power.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Power ratio must be finite."));
    }

    public static PowerW operator *(PowerW a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled power must be finite."));
    public static PowerW operator *(Fraction factor, PowerW a) => a * factor;
    public static PowerW operator /(PowerW a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide power by zero.");
        return new(UnitMath.RequireFinite(a.Value / divisor.Value, nameof(divisor), "Quotient power must be finite."));
    }

    /// <summary>Energy transferred at this power over a duration.</summary>
    public static EnergyJ operator *(PowerW power, WorldSeconds time)
        => EnergyJ.FromRaw(UnitMath.RequireFinite(power.Value * time.Value, nameof(time), "Energy must be finite."));
    public static EnergyJ operator *(WorldSeconds time, PowerW power) => power * time;
    public static EnergyJ operator *(PowerW power, WorldHours time)
        => EnergyJ.FromRaw(UnitMath.RequireFinite(power.Value * time.Value * 3600.0, nameof(time), "Energy must be finite."));
    public static EnergyJ operator *(WorldHours time, PowerW power) => power * time;

    public static PowerW Min(PowerW a, PowerW b) => a.Value <= b.Value ? a : b;
    public static PowerW Max(PowerW a, PowerW b) => a.Value >= b.Value ? a : b;
    public PowerW LimitTo(PowerW low, PowerW high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(PowerW a, PowerW b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(PowerW a, PowerW b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(PowerW a, PowerW b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(PowerW a, PowerW b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(PowerW a, PowerW b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(PowerW a, PowerW b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(PowerW other) => this == other;
    public override bool Equals(object? obj) => obj is PowerW p && this == p;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(PowerW other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} W");
}

/// <summary>Energy in joules (J).</summary>
[Unit]
public readonly struct EnergyJ : IEquatable<EnergyJ>, IComparable<EnergyJ>, IFormattable
{
    private const double JoulesPerKcal = 4184.0;

    internal double Value { get; }
    private EnergyJ(double value) => Value = value;
    internal static EnergyJ FromRaw(double value) => new(UnitMath.RequireFinite(value, nameof(value), "Energy must be finite."));

    public static EnergyJ Zero { get; } = new(0.0);

    public static EnergyJ J(double joules)
        => new(UnitMath.RequireFinite(joules, nameof(joules), "Energy must be finite."));

    public static EnergyJ J(Fraction number) => J(number.Value);

    /// <summary>This energy as a number of joules.</summary>
    public Fraction J() => Fraction.Of(Value);

    /// <summary>Converts this energy to nutritional kilocalories (4,184 J/kcal).</summary>
    public EnergyKcal ToKcal() => EnergyKcal.Kcal(Value / JoulesPerKcal);

    public static EnergyJ operator +(EnergyJ a, EnergyJ b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Energy sum must be finite."));
    public static EnergyJ operator -(EnergyJ a, EnergyJ b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Energy difference must be finite."));
    public static EnergyJ operator -(EnergyJ a)
        => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Energy must be finite."));

    /// <summary>Ratio of two energies.</summary>
    public static Fraction operator /(EnergyJ a, EnergyJ b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero energy.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Energy ratio must be finite."));
    }

    public static EnergyJ operator *(EnergyJ a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled energy must be finite."));
    public static EnergyJ operator *(Fraction factor, EnergyJ a) => a * factor;
    public static EnergyJ operator /(EnergyJ a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide energy by zero.");
        return new(UnitMath.RequireFinite(a.Value / divisor.Value, nameof(divisor), "Quotient energy must be finite."));
    }

    /// <summary>Average power transferring this energy over a positive duration.</summary>
    public static PowerW operator /(EnergyJ energy, WorldSeconds time)
    {
        UnitMath.RequirePositiveDivisor(time.Value, "Cannot divide energy by non-positive duration.");
        return PowerW.FromRaw(UnitMath.RequireFinite(energy.Value / time.Value, nameof(time), "Power must be finite."));
    }
    public static PowerW operator /(EnergyJ energy, WorldHours time)
    {
        UnitMath.RequirePositiveDivisor(time.Value, "Cannot divide energy by non-positive duration.");
        return PowerW.FromRaw(UnitMath.RequireFinite(energy.Value / (time.Value * 3600.0), nameof(time), "Power must be finite."));
    }

    public static EnergyJ Min(EnergyJ a, EnergyJ b) => a.Value <= b.Value ? a : b;
    public static EnergyJ Max(EnergyJ a, EnergyJ b) => a.Value >= b.Value ? a : b;
    public EnergyJ LimitTo(EnergyJ low, EnergyJ high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(EnergyJ a, EnergyJ b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(EnergyJ a, EnergyJ b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(EnergyJ a, EnergyJ b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(EnergyJ a, EnergyJ b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(EnergyJ a, EnergyJ b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(EnergyJ a, EnergyJ b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(EnergyJ other) => this == other;
    public override bool Equals(object? obj) => obj is EnergyJ e && this == e;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(EnergyJ other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} J");
}

/// <summary>Nutritional food energy in kilocalories (kcal).</summary>
[Unit]
public readonly struct EnergyKcal : IEquatable<EnergyKcal>, IComparable<EnergyKcal>, IFormattable
{
    private const double JoulesPerKcal = 4184.0;

    internal double Value { get; }
    private EnergyKcal(double value) => Value = value;

    public static EnergyKcal Zero { get; } = new(0.0);

    public static EnergyKcal Kcal(double kcal)
        => new(UnitMath.RequireFinite(kcal, nameof(kcal), "Food energy must be finite."));

    public static EnergyKcal Kcal(Fraction number) => Kcal(number.Value);

    /// <summary>This energy as a number of kilocalories.</summary>
    public Fraction Kcal() => Fraction.Of(Value);

    /// <summary>Converts this nutritional energy to joules (4,184 J/kcal).</summary>
    public EnergyJ ToJoules()
        => EnergyJ.J(UnitMath.RequireFinite(Value * JoulesPerKcal, nameof(Value), "Energy in joules must be finite."));

    public static EnergyKcal operator +(EnergyKcal a, EnergyKcal b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Food energy sum must be finite."));
    public static EnergyKcal operator -(EnergyKcal a, EnergyKcal b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Food energy difference must be finite."));

    /// <summary>Ratio of two food energies.</summary>
    public static Fraction operator /(EnergyKcal a, EnergyKcal b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero food energy.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Food energy ratio must be finite."));
    }

    public static EnergyKcal operator *(EnergyKcal a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled food energy must be finite."));
    public static EnergyKcal operator *(Fraction factor, EnergyKcal a) => a * factor;
    public static EnergyKcal operator /(EnergyKcal a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide food energy by zero.");
        return new(UnitMath.RequireFinite(a.Value / divisor.Value, nameof(divisor), "Quotient food energy must be finite."));
    }

    public static EnergyKcal Min(EnergyKcal a, EnergyKcal b) => a.Value <= b.Value ? a : b;
    public static EnergyKcal Max(EnergyKcal a, EnergyKcal b) => a.Value >= b.Value ? a : b;
    public EnergyKcal LimitTo(EnergyKcal low, EnergyKcal high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(EnergyKcal a, EnergyKcal b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(EnergyKcal a, EnergyKcal b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(EnergyKcal a, EnergyKcal b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(EnergyKcal a, EnergyKcal b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(EnergyKcal a, EnergyKcal b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(EnergyKcal a, EnergyKcal b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(EnergyKcal other) => this == other;
    public override bool Equals(object? obj) => obj is EnergyKcal e && this == e;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(EnergyKcal other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} kcal");
}

/// <summary>Oscillation frequency in hertz (Hz = s^-1).</summary>
[Unit]
public readonly struct FrequencyHz : IEquatable<FrequencyHz>, IComparable<FrequencyHz>, IFormattable
{
    internal double Value { get; }
    private FrequencyHz(double value) => Value = value;

    public static FrequencyHz Zero { get; } = new(0.0);

    public static FrequencyHz Hz(double hz)
        => new(UnitMath.RequireNonNegative(hz, nameof(hz), "Frequency must be finite and non-negative."));

    public static FrequencyHz Hz(Fraction number) => Hz(number.Value);

    /// <summary>This frequency in hertz.</summary>
    public Fraction Hz() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    public static FrequencyHz operator +(FrequencyHz a, FrequencyHz b) => Hz(a.Value + b.Value);
    public static FrequencyHz operator -(FrequencyHz a, FrequencyHz b) => Hz(a.Value - b.Value);
    public static FrequencyHz operator *(FrequencyHz a, Fraction factor) => Hz(a.Value * factor.Value);
    public static FrequencyHz operator *(Fraction factor, FrequencyHz a) => a * factor;
    public static FrequencyHz operator /(FrequencyHz a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide frequency by zero.");
        return Hz(a.Value / divisor.Value);
    }
    public static Fraction operator /(FrequencyHz a, FrequencyHz b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero frequency.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Frequency ratio must be finite."));
    }
    public static FrequencyHz Min(FrequencyHz a, FrequencyHz b) => a.Value <= b.Value ? a : b;
    public static FrequencyHz Max(FrequencyHz a, FrequencyHz b) => a.Value >= b.Value ? a : b;
    public FrequencyHz LimitTo(FrequencyHz low, FrequencyHz high) => Min(high, Max(low, this));

    public static bool operator ==(FrequencyHz a, FrequencyHz b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(FrequencyHz a, FrequencyHz b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(FrequencyHz a, FrequencyHz b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(FrequencyHz a, FrequencyHz b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(FrequencyHz a, FrequencyHz b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(FrequencyHz a, FrequencyHz b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(FrequencyHz other) => this == other;
    public override bool Equals(object? obj) => obj is FrequencyHz f && this == f;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(FrequencyHz other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##} Hz");
}

/// <summary>First-order fractional rate per second (s^-1), such as canopy snow unloading rate.
/// Uses exact IEEE-754 comparisons so small per-second rates do not underflow to zero.</summary>
[Unit]
public readonly struct RatePerSec : IEquatable<RatePerSec>, IComparable<RatePerSec>, IFormattable
{
    internal double Value { get; }
    private RatePerSec(double value) => Value = value;

    public static RatePerSec Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RatePerSec PerSec(double perSec)
        => new(UnitMath.RequireNonNegativeExact(perSec, nameof(perSec), "Rate per second must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RatePerSec PerSec(Fraction number) => PerSec(number.Value);

    /// <summary>This fractional rate in s^-1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction PerSec() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RatePerSec operator +(RatePerSec a, RatePerSec b) => PerSec(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RatePerSec operator -(RatePerSec a, RatePerSec b) => PerSec(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RatePerSec operator *(RatePerSec a, Fraction factor) => PerSec(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RatePerSec operator *(Fraction factor, RatePerSec a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RatePerSec operator /(RatePerSec a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide rate per second by zero.");
        return PerSec(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(RatePerSec a, RatePerSec b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero rate per second.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Rate ratio must be finite."));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(RatePerSec rate, WorldSeconds dt)
        => Fraction.Of(UnitMath.RequireFinite(rate.Value * dt.Value, nameof(dt), "Integrated dimensionless rate must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(WorldSeconds dt, RatePerSec rate) => rate * dt;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(RatePerSec rate, Second dt)
        => Fraction.Of(UnitMath.RequireFinite(rate.Value * dt.Value, nameof(dt), "Integrated dimensionless rate must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(Second dt, RatePerSec rate) => rate * dt;

    public static RatePerSec Min(RatePerSec a, RatePerSec b) => a.Value <= b.Value ? a : b;
    public static RatePerSec Max(RatePerSec a, RatePerSec b) => a.Value >= b.Value ? a : b;
    public RatePerSec LimitTo(RatePerSec low, RatePerSec high) => Min(high, Max(low, this));

    public static bool operator ==(RatePerSec a, RatePerSec b) => a.Value == b.Value;
    public static bool operator !=(RatePerSec a, RatePerSec b) => a.Value != b.Value;
    public static bool operator <(RatePerSec a, RatePerSec b) => a.Value < b.Value;
    public static bool operator >(RatePerSec a, RatePerSec b) => a.Value > b.Value;
    public static bool operator <=(RatePerSec a, RatePerSec b) => a.Value <= b.Value;
    public static bool operator >=(RatePerSec a, RatePerSec b) => a.Value >= b.Value;
    public bool Equals(RatePerSec other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is RatePerSec r && Value == r.Value;
    public override int GetHashCode() => (Value == 0.0 ? 0.0 : Value).GetHashCode();
    public int CompareTo(RatePerSec other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##########} /s");
}

// =============================================================================
// 5. Body and Physiology Units
// =============================================================================

/// <summary>A rate of change in percentage points per world hour (%/h).</summary>
[Unit]
public readonly struct PctPerHour : IEquatable<PctPerHour>, IComparable<PctPerHour>, IFormattable
{
    internal double Value { get; }
    private PctPerHour(double value) => Value = value;

    public static PctPerHour Zero { get; } = new(0.0);

    public static PctPerHour PerHour(double raw)
        => new(UnitMath.RequireNonNegative(raw, nameof(raw), "Percentage rate must be finite and non-negative."));

    public static PctPerHour PerHour(Fraction number) => PerHour(number.Value);

    /// <summary>This rate as percentage points per hour.</summary>
    public Fraction PerHour() => Fraction.Of(Value);

    public static PctPerHour operator *(PctPerHour rate, Fraction factor)
        => PerHour(rate.Value * factor.Value);
    public static PctPerHour operator *(Fraction factor, PctPerHour rate) => rate * factor;

    /// <summary>Ratio of two percentage rates.</summary>
    public static Fraction operator /(PctPerHour a, PctPerHour b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by non-positive percentage rate.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Percentage rate ratio must be finite."));
    }

    /// <summary>Percentage points accrued at this rate over a duration in world hours.</summary>
    public static PctPoints operator *(PctPerHour rate, WorldHours time)
        => PctPoints.FromRaw(UnitMath.RequireFinite(rate.Value * time.Value, nameof(time), "Accrued percentage points must be finite."));
    public static PctPoints operator *(WorldHours time, PctPerHour rate) => rate * time;

    public static PctPerHour operator +(PctPerHour a, PctPerHour b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Percentage rate sum must be finite."));
    /// <summary>Signed rate difference; may be negative for intermediate delta calculations.</summary>
    public static PctPerHour operator -(PctPerHour a, PctPerHour b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Percentage rate difference must be finite."));

    public static PctPerHour Min(PctPerHour a, PctPerHour b) => a.Value <= b.Value ? a : b;
    public static PctPerHour Max(PctPerHour a, PctPerHour b) => a.Value >= b.Value ? a : b;
    public PctPerHour LimitTo(PctPerHour low, PctPerHour high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(PctPerHour a, PctPerHour b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(PctPerHour a, PctPerHour b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(PctPerHour a, PctPerHour b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(PctPerHour a, PctPerHour b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(PctPerHour a, PctPerHour b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(PctPerHour a, PctPerHour b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(PctPerHour other) => this == other;
    public override bool Equals(object? obj) => obj is PctPerHour p && this == p;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(PctPerHour other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} %/h");
}

/// <summary>Muscle group strength as a percent of its fresh maximum [0, 100]%.</summary>
[Unit]
public readonly struct StrengthPct : IEquatable<StrengthPct>, IComparable<StrengthPct>, IFormattable
{
    internal double Value { get; }
    private StrengthPct(double value) => Value = value;

    public static StrengthPct Pct(double pct)
        => new(UnitMath.RequireRange(pct, 0.0, 100.0, nameof(pct), "Strength must be finite and within [0, 100]%."));

    public static StrengthPct Pct(Fraction number) => Pct(number.Value);

    /// <summary>Constructs an intermediate finite strength value without range clamping.</summary>
    public static StrengthPct FromFinite(Fraction figure)
        => new(UnitMath.RequireFinite(figure.Value, nameof(figure), "Strength percentage must be finite."));

    /// <summary>This strength as a percentage of the fresh maximum.</summary>
    public Fraction Percent() => Model.Fraction.Of(Value);

    /// <summary>This strength as a [0, 1] fraction (e.g. 62.5% is 0.625).</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static StrengthPct operator +(StrengthPct a, StrengthPct b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Strength sum must be finite."));
    public static StrengthPct operator -(StrengthPct a, StrengthPct b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Strength difference must be finite."));
    public static StrengthPct operator *(StrengthPct a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled strength must be finite."));
    public static StrengthPct operator *(Fraction factor, StrengthPct a) => a * factor;
    public static Fraction operator /(StrengthPct a, StrengthPct b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero strength.");
        return Model.Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Strength ratio must be finite."));
    }

    public static StrengthPct Min(StrengthPct a, StrengthPct b) => a.Value <= b.Value ? a : b;
    public static StrengthPct Max(StrengthPct a, StrengthPct b) => a.Value >= b.Value ? a : b;
    public StrengthPct LimitTo(StrengthPct low, StrengthPct high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(StrengthPct a, StrengthPct b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(StrengthPct a, StrengthPct b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(StrengthPct a, StrengthPct b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(StrengthPct a, StrengthPct b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(StrengthPct a, StrengthPct b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(StrengthPct a, StrengthPct b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(StrengthPct other) => this == other;
    public override bool Equals(object? obj) => obj is StrengthPct s && this == s;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(StrengthPct other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#}%");
}

/// <summary>A muscle group's anaerobic reserve as a percent of its full capacity [0, 100]%.</summary>
[Unit]
public readonly struct ReserveTankPct : IEquatable<ReserveTankPct>, IComparable<ReserveTankPct>, IFormattable
{
    internal double Value { get; }
    private ReserveTankPct(double value) => Value = value;

    public static ReserveTankPct Zero { get; } = new(0.0);

    public static ReserveTankPct Pct(double pct)
        => new(UnitMath.RequireRange(pct, 0.0, 100.0, nameof(pct), "Reserve percentage must be finite and within [0, 100]%."));

    public static ReserveTankPct Pct(Fraction number) => Pct(number.Value);

    /// <summary>Constructs an intermediate finite reserve percentage without range clamping.</summary>
    public static ReserveTankPct FromFinite(Fraction figure)
        => new(UnitMath.RequireFinite(figure.Value, nameof(figure), "Reserve percentage must be finite."));

    /// <summary>This reserve as a percentage of full capacity.</summary>
    public Fraction Percent() => Model.Fraction.Of(Value);

    /// <summary>This reserve as a [0, 1] fraction (e.g. 62.5% is 0.625).</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static ReserveTankPct operator +(ReserveTankPct a, ReserveTankPct b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Reserve sum must be finite."));
    public static ReserveTankPct operator -(ReserveTankPct a, ReserveTankPct b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Reserve difference must be finite."));
    public static ReserveTankPct operator *(ReserveTankPct a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled reserve must be finite."));
    public static ReserveTankPct operator *(Fraction factor, ReserveTankPct a) => a * factor;
    public static Fraction operator /(ReserveTankPct a, ReserveTankPct b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero reserve.");
        return Model.Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Reserve ratio must be finite."));
    }

    public static ReserveTankPct operator -(ReserveTankPct tank, PctPoints points)
        => new(UnitMath.RequireFinite(tank.Value - points.Value, nameof(tank), "Adjusted reserve must be finite."));
    public static ReserveTankPct operator +(ReserveTankPct tank, PctPoints points)
        => new(UnitMath.RequireFinite(tank.Value + points.Value, nameof(tank), "Adjusted reserve must be finite."));

    /// <summary>World hours required to close this reserve gap at a positive rate.</summary>
    public static WorldHours operator /(ReserveTankPct gap, PctPerHour rate)
    {
        UnitMath.RequirePositiveDivisor(rate.Value, "Cannot divide reserve gap by non-positive rate.");
        return WorldHours.FromRaw(UnitMath.RequireFinite(gap.Value / rate.Value, nameof(rate), "Time to threshold must be finite."));
    }

    public static ReserveTankPct Min(ReserveTankPct a, ReserveTankPct b) => a.Value <= b.Value ? a : b;
    public static ReserveTankPct Max(ReserveTankPct a, ReserveTankPct b) => a.Value >= b.Value ? a : b;
    public ReserveTankPct LimitTo(ReserveTankPct low, ReserveTankPct high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(ReserveTankPct a, ReserveTankPct b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(ReserveTankPct a, ReserveTankPct b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(ReserveTankPct a, ReserveTankPct b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(ReserveTankPct a, ReserveTankPct b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(ReserveTankPct a, ReserveTankPct b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(ReserveTankPct a, ReserveTankPct b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(ReserveTankPct other) => this == other;
    public override bool Equals(object? obj) => obj is ReserveTankPct r && this == r;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(ReserveTankPct other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#}%");
}

/// <summary>Muscle glycogen store as a percent of its full capacity [0, 100]%.</summary>
[Unit]
public readonly struct GlycogenPct : IEquatable<GlycogenPct>, IComparable<GlycogenPct>, IFormattable
{
    internal double Value { get; }
    private GlycogenPct(double value) => Value = value;

    public static GlycogenPct Zero { get; } = new(0.0);

    public static GlycogenPct Pct(double pct)
        => new(UnitMath.RequireRange(pct, 0.0, 100.0, nameof(pct), "Glycogen percentage must be finite and within [0, 100]%."));

    public static GlycogenPct Pct(Fraction number) => Pct(number.Value);

    /// <summary>Constructs an intermediate finite glycogen percentage without range clamping.</summary>
    public static GlycogenPct FromFinite(Fraction figure)
        => new(UnitMath.RequireFinite(figure.Value, nameof(figure), "Glycogen percentage must be finite."));

    /// <summary>This glycogen store as a percentage of full capacity.</summary>
    public Fraction Percent() => Model.Fraction.Of(Value);

    /// <summary>This glycogen store as a [0, 1] fraction (e.g. 62.5% is 0.625).</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static GlycogenPct operator +(GlycogenPct a, GlycogenPct b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Glycogen sum must be finite."));
    public static GlycogenPct operator -(GlycogenPct a, GlycogenPct b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Glycogen difference must be finite."));
    public static GlycogenPct operator *(GlycogenPct a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled glycogen must be finite."));
    public static GlycogenPct operator *(Fraction factor, GlycogenPct a) => a * factor;
    public static Fraction operator /(GlycogenPct a, GlycogenPct b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero glycogen store.");
        return Model.Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Glycogen ratio must be finite."));
    }

    public static GlycogenPct operator -(GlycogenPct store, PctPoints points)
        => new(UnitMath.RequireFinite(store.Value - points.Value, nameof(store), "Adjusted glycogen must be finite."));
    public static GlycogenPct operator +(GlycogenPct store, PctPoints points)
        => new(UnitMath.RequireFinite(store.Value + points.Value, nameof(store), "Adjusted glycogen must be finite."));

    /// <summary>World hours required to close this glycogen gap at a positive rate.</summary>
    public static WorldHours operator /(GlycogenPct gap, PctPerHour rate)
    {
        UnitMath.RequirePositiveDivisor(rate.Value, "Cannot divide glycogen gap by non-positive rate.");
        return WorldHours.FromRaw(UnitMath.RequireFinite(gap.Value / rate.Value, nameof(rate), "Time to threshold must be finite."));
    }

    public static GlycogenPct Min(GlycogenPct a, GlycogenPct b) => a.Value <= b.Value ? a : b;
    public static GlycogenPct Max(GlycogenPct a, GlycogenPct b) => a.Value >= b.Value ? a : b;
    public GlycogenPct LimitTo(GlycogenPct low, GlycogenPct high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(GlycogenPct a, GlycogenPct b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(GlycogenPct a, GlycogenPct b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(GlycogenPct a, GlycogenPct b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(GlycogenPct a, GlycogenPct b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(GlycogenPct a, GlycogenPct b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(GlycogenPct a, GlycogenPct b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(GlycogenPct other) => this == other;
    public override bool Equals(object? obj) => obj is GlycogenPct g && this == g;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(GlycogenPct other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#}%");
}

/// <summary>Accumulated downhill muscle damage as a percent [0, 100]%.</summary>
[Unit]
public readonly struct MuscleDamagePct : IEquatable<MuscleDamagePct>, IComparable<MuscleDamagePct>, IFormattable
{
    internal double Value { get; }
    private MuscleDamagePct(double value) => Value = value;

    public static MuscleDamagePct Zero { get; } = new(0.0);

    public static MuscleDamagePct Pct(double pct)
        => new(UnitMath.RequireRange(pct, 0.0, 100.0, nameof(pct), "Muscle damage must be finite and within [0, 100]%."));

    public static MuscleDamagePct Pct(Fraction number) => Pct(number.Value);

    /// <summary>This muscle damage as a percentage.</summary>
    public Fraction Percent() => Model.Fraction.Of(Value);

    /// <summary>This muscle damage as a [0, 1] fraction (e.g. 62.5% is 0.625).</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static MuscleDamagePct operator +(MuscleDamagePct a, MuscleDamagePct b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Muscle damage sum must be finite."));
    public static MuscleDamagePct operator -(MuscleDamagePct a, MuscleDamagePct b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Muscle damage difference must be finite."));
    public static MuscleDamagePct operator *(MuscleDamagePct a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled muscle damage must be finite."));
    public static MuscleDamagePct operator *(Fraction factor, MuscleDamagePct a) => a * factor;
    public static Fraction operator /(MuscleDamagePct a, MuscleDamagePct b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero muscle damage.");
        return Model.Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Muscle damage ratio must be finite."));
    }

    public static MuscleDamagePct operator +(MuscleDamagePct damage, PctPoints points)
        => new(UnitMath.RequireFinite(damage.Value + points.Value, nameof(damage), "Adjusted muscle damage must be finite."));
    public static MuscleDamagePct operator -(MuscleDamagePct damage, PctPoints points)
        => new(UnitMath.RequireFinite(damage.Value - points.Value, nameof(damage), "Adjusted muscle damage must be finite."));

    public static MuscleDamagePct Min(MuscleDamagePct a, MuscleDamagePct b) => a.Value <= b.Value ? a : b;
    public static MuscleDamagePct Max(MuscleDamagePct a, MuscleDamagePct b) => a.Value >= b.Value ? a : b;
    public MuscleDamagePct LimitTo(MuscleDamagePct low, MuscleDamagePct high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(MuscleDamagePct a, MuscleDamagePct b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(MuscleDamagePct a, MuscleDamagePct b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(MuscleDamagePct a, MuscleDamagePct b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(MuscleDamagePct a, MuscleDamagePct b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(MuscleDamagePct a, MuscleDamagePct b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(MuscleDamagePct a, MuscleDamagePct b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(MuscleDamagePct other) => this == other;
    public override bool Equals(object? obj) => obj is MuscleDamagePct e && this == e;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(MuscleDamagePct other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#}%");
}

/// <summary>Force demand as a percent of the muscle group's fresh maximum [0, 100]%.</summary>
[Unit]
public readonly struct DemandPct : IEquatable<DemandPct>, IComparable<DemandPct>, IFormattable
{
    internal double Value { get; }
    private DemandPct(double value) => Value = value;

    public static DemandPct Zero { get; } = new(0.0);

    public static DemandPct Pct(double pct)
        => new(UnitMath.RequireRange(pct, 0.0, 100.0, nameof(pct), "Force demand must be finite and within [0, 100]%."));

    public static DemandPct Pct(Fraction number) => Pct(number.Value);

    /// <summary>This demand as a percentage of fresh maximum force.</summary>
    public Fraction Percent() => Model.Fraction.Of(Value);

    /// <summary>This demand as a [0, 1] fraction (e.g. 62.5% is 0.625).</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value / 100.0);

    public static DemandPct operator +(DemandPct a, DemandPct b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Demand sum must be finite."));
    public static DemandPct operator *(DemandPct a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled demand must be finite."));
    public static DemandPct operator *(Fraction factor, DemandPct a) => a * factor;
    public static Fraction operator /(DemandPct a, DemandPct b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero demand.");
        return Model.Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Demand ratio must be finite."));
    }

    public static DemandPct Min(DemandPct a, DemandPct b) => a.Value <= b.Value ? a : b;
    public static DemandPct Max(DemandPct a, DemandPct b) => a.Value >= b.Value ? a : b;
    public DemandPct LimitTo(DemandPct low, DemandPct high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(DemandPct a, DemandPct b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(DemandPct a, DemandPct b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(DemandPct a, DemandPct b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(DemandPct a, DemandPct b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(DemandPct a, DemandPct b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(DemandPct a, DemandPct b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(DemandPct other) => this == other;
    public override bool Equals(object? obj) => obj is DemandPct d && this == d;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(DemandPct other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#}%");
}

/// <summary>Food availability as a fraction of full feeding [0, 1].</summary>
[Unit]
public readonly struct FoodFraction : IEquatable<FoodFraction>, IComparable<FoodFraction>, IFormattable
{
    internal double Value { get; }
    private FoodFraction(double value) => Value = value;

    public static FoodFraction Full { get; } = new(1.0);

    public static FoodFraction Fraction(double frac)
        => new(UnitMath.RequireRange(frac, 0.0, 1.0, nameof(frac), "Food availability must be finite and within [0, 1]."));

    public static FoodFraction Fraction(Fraction number) => Fraction(number.Value);

    /// <summary>This food availability as a [0, 1] fraction.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value);

    public static FoodFraction operator *(FoodFraction a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled food fraction must be finite."));
    public static FoodFraction operator *(Fraction factor, FoodFraction a) => a * factor;

    public static FoodFraction Min(FoodFraction a, FoodFraction b) => a.Value <= b.Value ? a : b;
    public static FoodFraction Max(FoodFraction a, FoodFraction b) => a.Value >= b.Value ? a : b;
    public FoodFraction LimitTo(FoodFraction low, FoodFraction high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(FoodFraction a, FoodFraction b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(FoodFraction a, FoodFraction b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(FoodFraction a, FoodFraction b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(FoodFraction a, FoodFraction b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(FoodFraction a, FoodFraction b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(FoodFraction a, FoodFraction b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(FoodFraction other) => this == other;
    public override bool Equals(object? obj) => obj is FoodFraction e && this == e;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(FoodFraction other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##}");
}

/// <summary>Share of a strength-fatigue dose assigned to the slow recovery pool [0, 1].</summary>
[Unit]
public readonly struct SlowShareFraction : IEquatable<SlowShareFraction>, IComparable<SlowShareFraction>, IFormattable
{
    internal double Value { get; }
    private SlowShareFraction(double value) => Value = value;

    public static SlowShareFraction Fraction(double frac)
        => new(UnitMath.RequireRange(frac, 0.0, 1.0, nameof(frac), "Slow-pool share must be finite and within [0, 1]."));

    public static SlowShareFraction Fraction(Fraction number) => Fraction(number.Value);

    /// <summary>This slow-pool share as a [0, 1] fraction.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value);

    public static SlowShareFraction operator *(SlowShareFraction a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled slow-pool share must be finite."));
    public static SlowShareFraction operator *(Fraction factor, SlowShareFraction a) => a * factor;
    public static SlowShareFraction operator +(SlowShareFraction a, SlowShareFraction b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Slow-pool share sum must be finite."));
    public static SlowShareFraction operator -(SlowShareFraction a, SlowShareFraction b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Slow-pool share difference must be finite."));

    public static SlowShareFraction Min(SlowShareFraction a, SlowShareFraction b) => a.Value <= b.Value ? a : b;
    public static SlowShareFraction Max(SlowShareFraction a, SlowShareFraction b) => a.Value >= b.Value ? a : b;
    public SlowShareFraction LimitTo(SlowShareFraction low, SlowShareFraction high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(SlowShareFraction a, SlowShareFraction b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(SlowShareFraction a, SlowShareFraction b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(SlowShareFraction a, SlowShareFraction b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(SlowShareFraction a, SlowShareFraction b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(SlowShareFraction a, SlowShareFraction b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(SlowShareFraction a, SlowShareFraction b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(SlowShareFraction other) => this == other;
    public override bool Equals(object? obj) => obj is SlowShareFraction s && this == s;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(SlowShareFraction other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###}");
}

/// <summary>Scaling factor applied to refuel and recovery rates when food is scarce [0, 1].</summary>
[Unit]
public readonly struct RateScaleFraction : IEquatable<RateScaleFraction>, IComparable<RateScaleFraction>, IFormattable
{
    internal double Value { get; }
    private RateScaleFraction(double value) => Value = value;

    public static RateScaleFraction Zero { get; } = new(0.0);

    public static RateScaleFraction Fraction(double frac)
        => new(UnitMath.RequireRange(frac, 0.0, 1.0, nameof(frac), "Rate scale must be finite and within [0, 1]."));

    public static RateScaleFraction Fraction(Fraction number) => Fraction(number.Value);

    /// <summary>This scale as a [0, 1] fraction of the full rate.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value);

    public static RateScaleFraction operator *(RateScaleFraction a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled rate factor must be finite."));
    public static RateScaleFraction operator *(Fraction factor, RateScaleFraction a) => a * factor;

    public static RateScaleFraction Min(RateScaleFraction a, RateScaleFraction b) => a.Value <= b.Value ? a : b;
    public static RateScaleFraction Max(RateScaleFraction a, RateScaleFraction b) => a.Value >= b.Value ? a : b;
    public RateScaleFraction LimitTo(RateScaleFraction low, RateScaleFraction high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(RateScaleFraction a, RateScaleFraction b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(RateScaleFraction a, RateScaleFraction b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(RateScaleFraction a, RateScaleFraction b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(RateScaleFraction a, RateScaleFraction b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(RateScaleFraction a, RateScaleFraction b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(RateScaleFraction a, RateScaleFraction b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(RateScaleFraction other) => this == other;
    public override bool Equals(object? obj) => obj is RateScaleFraction r && this == r;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(RateScaleFraction other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###}");
}

/// <summary>Fraction of capacity [0, 1] — usable capacity after coupling, coupling penalty, or endurance floor.</summary>
[Unit]
public readonly struct CapacityFraction : IEquatable<CapacityFraction>, IComparable<CapacityFraction>, IFormattable
{
    internal double Value { get; }
    private CapacityFraction(double value) => Value = value;

    public static CapacityFraction Fraction(double frac)
        => new(UnitMath.RequireRange(frac, 0.0, 1.0, nameof(frac), "Capacity fraction must be finite and within [0, 1]."));

    public static CapacityFraction Fraction(Fraction number) => Fraction(number.Value);

    /// <summary>This capacity share as a [0, 1] fraction.</summary>
    public Fraction Fraction() => Model.Fraction.Of(Value);

    public static CapacityFraction operator *(CapacityFraction a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled capacity fraction must be finite."));
    public static CapacityFraction operator *(Fraction factor, CapacityFraction a) => a * factor;

    public static CapacityFraction Min(CapacityFraction a, CapacityFraction b) => a.Value <= b.Value ? a : b;
    public static CapacityFraction Max(CapacityFraction a, CapacityFraction b) => a.Value >= b.Value ? a : b;
    public CapacityFraction LimitTo(CapacityFraction low, CapacityFraction high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(CapacityFraction a, CapacityFraction b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(CapacityFraction a, CapacityFraction b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(CapacityFraction a, CapacityFraction b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(CapacityFraction a, CapacityFraction b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(CapacityFraction a, CapacityFraction b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(CapacityFraction a, CapacityFraction b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(CapacityFraction other) => this == other;
    public override bool Equals(object? obj) => obj is CapacityFraction c && this == c;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(CapacityFraction other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###}");
}

/// <summary>Percentage-point delta or deficit on a 0–100% scale (pts).</summary>
[Unit]
public readonly struct PctPoints : IEquatable<PctPoints>, IComparable<PctPoints>, IFormattable
{
    internal double Value { get; }
    private PctPoints(double value) => Value = value;
    internal static PctPoints FromRaw(double value) => new(UnitMath.RequireFinite(value, nameof(value), "Percentage points must be finite."));

    public static PctPoints Zero { get; } = new(0.0);

    /// <summary>Constructs non-negative percentage points.</summary>
    public static PctPoints Points(double points)
        => new(UnitMath.RequireNonNegative(points, nameof(points), "Percentage points must be finite and non-negative."));

    /// <summary>Constructs non-negative percentage points from a <see cref="Fraction"/>.</summary>
    public static PctPoints Points(Fraction number) => Points(number.Value);

    /// <summary>Constructs an intermediate finite percentage-point value without lower-bound checking.</summary>
    public static PctPoints FromFinite(Fraction figure)
        => new(UnitMath.RequireFinite(figure.Value, nameof(figure), "Percentage points must be finite."));

    /// <summary>These percentage points as a dimensionless number.</summary>
    public Fraction Points() => Fraction.Of(Value);

    public static PctPoints operator +(PctPoints a, PctPoints b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Percentage points sum must be finite."));
    public static PctPoints operator -(PctPoints a, PctPoints b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Percentage points difference must be finite."));
    public static PctPoints operator -(PctPoints a)
        => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Percentage points must be finite."));
    public static PctPoints operator *(PctPoints a, Fraction factor)
        => new(UnitMath.RequireFinite(a.Value * factor.Value, nameof(factor), "Scaled percentage points must be finite."));
    public static PctPoints operator *(Fraction factor, PctPoints a) => a * factor;

    /// <summary>Ratio of two percentage-point spans.</summary>
    public static Fraction operator /(PctPoints a, PctPoints b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero percentage points.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Percentage points ratio must be finite."));
    }

    /// <summary>Percentage rate over a positive duration in world hours.</summary>
    public static PctPerHour operator /(PctPoints points, WorldHours time)
    {
        UnitMath.RequirePositiveDivisor(time.Value, "Cannot divide percentage points by non-positive duration.");
        return PctPerHour.PerHour(points.Value / time.Value);
    }

    public static PctPoints Min(PctPoints a, PctPoints b) => a.Value <= b.Value ? a : b;
    public static PctPoints Max(PctPoints a, PctPoints b) => a.Value >= b.Value ? a : b;
    public PctPoints LimitTo(PctPoints low, PctPoints high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(PctPoints a, PctPoints b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(PctPoints a, PctPoints b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(PctPoints a, PctPoints b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(PctPoints a, PctPoints b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(PctPoints a, PctPoints b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(PctPoints a, PctPoints b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(PctPoints other) => this == other;
    public override bool Equals(object? obj) => obj is PctPoints p && this == p;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(PctPoints other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} pts");
}

/// <summary>Fluid volume in liters (total body water, stomach water, sweat, drink).</summary>
[Unit]
public readonly struct VolumeL : IEquatable<VolumeL>, IComparable<VolumeL>, IFormattable
{
    internal double Value { get; }
    private VolumeL(double value) => Value = value;
    internal static VolumeL FromRaw(double value) => new(UnitMath.RequireFinite(value, nameof(value), "Fluid volume must be finite."));

    public static VolumeL Zero { get; } = new(0.0);

    public static VolumeL L(double liters)
        => new(UnitMath.RequireNonNegative(liters, nameof(liters), "Fluid volume must be finite and non-negative."));

    public static VolumeL L(Fraction number) => L(number.Value);

    /// <summary>This volume as a number of liters.</summary>
    public Fraction Liters() => Fraction.Of(Value);

    public static VolumeL operator +(VolumeL a, VolumeL b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Fluid volume sum must be finite."));
    /// <summary>Signed volume difference; may be negative for intermediate delta calculations.</summary>
    public static VolumeL operator -(VolumeL a, VolumeL b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Fluid volume difference must be finite."));
    public static VolumeL operator *(VolumeL a, Fraction factor)
        => L(a.Value * factor.Value);
    public static VolumeL operator *(Fraction factor, VolumeL a) => a * factor;
    public static Fraction operator /(VolumeL a, VolumeL b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by non-positive fluid volume.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Fluid volume ratio must be finite."));
    }
    public static VolumeL Min(VolumeL a, VolumeL b) => a.Value <= b.Value ? a : b;
    public static VolumeL Max(VolumeL a, VolumeL b) => a.Value >= b.Value ? a : b;
    public VolumeL LimitTo(VolumeL low, VolumeL high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(VolumeL a, VolumeL b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(VolumeL a, VolumeL b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(VolumeL a, VolumeL b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(VolumeL a, VolumeL b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(VolumeL a, VolumeL b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(VolumeL a, VolumeL b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(VolumeL other) => this == other;
    public override bool Equals(object? obj) => obj is VolumeL v && this == v;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(VolumeL other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} L");
}

/// <summary>Absolute temperature in degrees Celsius (ambient, core, skin).</summary>
[Unit]
public readonly struct TempC : IEquatable<TempC>, IComparable<TempC>, IFormattable
{
    internal double Value { get; }
    private TempC(double value) => Value = value;

    public static TempC C(double celsius)
        => new(UnitMath.RequireAtLeast(celsius, -273.15, nameof(celsius),
            "Temperature must be finite and at or above absolute zero (-273.15 C)."));

    public static TempC C(Fraction number) => C(number.Value);

    /// <summary>This temperature as a number of degrees Celsius.</summary>
    public Fraction Celsius() => Fraction.Of(Value);

    /// <summary>Temperature difference <c>(a - b)</c> in degrees Celsius (or Kelvin).</summary>
    public static Fraction operator -(TempC a, TempC b)
        => Fraction.Of(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Temperature difference must be finite."));

    /// <summary>Temperature shifted by a delta in degrees Celsius.</summary>
    public static TempC operator +(TempC temp, Fraction deltaC) => C(temp.Value + deltaC.Value);
    public static TempC operator -(TempC temp, Fraction deltaC) => C(temp.Value - deltaC.Value);
    public static TempC operator +(TempC temp, TempDeltaC delta) => C(temp.Value + delta.Value);
    public static TempC operator -(TempC temp, TempDeltaC delta) => C(temp.Value - delta.Value);

    public static TempC Min(TempC a, TempC b) => a.Value <= b.Value ? a : b;
    public static TempC Max(TempC a, TempC b) => a.Value >= b.Value ? a : b;
    public TempC LimitTo(TempC low, TempC high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(TempC a, TempC b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(TempC a, TempC b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(TempC a, TempC b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(TempC a, TempC b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(TempC a, TempC b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(TempC a, TempC b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(TempC other) => this == other;
    public override bool Equals(object? obj) => obj is TempC t && this == t;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(TempC other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} °C");
}

/// <summary>Signed temperature difference or offset in degrees Celsius (or Kelvin).</summary>
[Unit]
public readonly struct TempDeltaC : IEquatable<TempDeltaC>, IComparable<TempDeltaC>, IFormattable
{
    internal double Value { get; }
    private TempDeltaC(double value) => Value = value;

    public static TempDeltaC Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempDeltaC DeltaC(double celsius)
        => new(UnitMath.RequireFinite(celsius, nameof(celsius), "Temperature delta must be finite."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempDeltaC DeltaC(Fraction number) => DeltaC(number.Value);

    /// <summary>This signed temperature delta in degrees Celsius.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction DeltaC() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TempDeltaC Abs() => new(Math.Abs(Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempDeltaC operator +(TempDeltaC a, TempDeltaC b) => DeltaC(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempDeltaC operator -(TempDeltaC a, TempDeltaC b) => DeltaC(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempDeltaC operator -(TempDeltaC a) => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Temperature delta must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempDeltaC operator *(TempDeltaC a, Fraction factor) => DeltaC(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempDeltaC operator *(Fraction factor, TempDeltaC a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempDeltaC operator /(TempDeltaC a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide temperature delta by zero.");
        return DeltaC(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(TempDeltaC a, TempDeltaC b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero temperature delta.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Temperature delta ratio must be finite."));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempC operator +(TempDeltaC delta, TempC temp) => TempC.C(temp.Value + delta.Value);

    public static TempDeltaC Min(TempDeltaC a, TempDeltaC b) => a.Value <= b.Value ? a : b;
    public static TempDeltaC Max(TempDeltaC a, TempDeltaC b) => a.Value >= b.Value ? a : b;
    public TempDeltaC LimitTo(TempDeltaC low, TempDeltaC high) => Min(high, Max(low, this));

    public static bool operator ==(TempDeltaC a, TempDeltaC b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(TempDeltaC a, TempDeltaC b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(TempDeltaC a, TempDeltaC b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(TempDeltaC a, TempDeltaC b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(TempDeltaC a, TempDeltaC b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(TempDeltaC a, TempDeltaC b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(TempDeltaC other) => this == other;
    public override bool Equals(object? obj) => obj is TempDeltaC d && this == d;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(TempDeltaC other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:+0.##;-0.##;0} °C");
}

/// <summary>Electrolyte concentration in millimoles per liter (blood sodium, sweat sodium).</summary>
[Unit]
public readonly struct ConcentrationMmolL : IEquatable<ConcentrationMmolL>, IComparable<ConcentrationMmolL>, IFormattable
{
    internal double Value { get; }
    private ConcentrationMmolL(double value) => Value = value;
    internal static ConcentrationMmolL FromRaw(double value) => new(UnitMath.RequireFinite(value, nameof(value), "Concentration must be finite."));

    public static ConcentrationMmolL Zero { get; } = new(0.0);

    public static ConcentrationMmolL MmolL(double mmolPerL)
        => new(UnitMath.RequireNonNegative(mmolPerL, nameof(mmolPerL), "Concentration must be finite and non-negative."));

    public static ConcentrationMmolL MmolL(Fraction number) => MmolL(number.Value);

    /// <summary>This concentration in mmol/L.</summary>
    public Fraction MmolPerL() => Fraction.Of(Value);

    /// <summary>Total solute in millimoles for a fluid volume.</summary>
    public static SoluteMmol operator *(ConcentrationMmolL conc, VolumeL vol)
        => SoluteMmol.FromRaw(Math.Max(0.0, UnitMath.RequireFinite(conc.Value * vol.Value, nameof(vol), "Solute amount must be finite.")));

    /// <summary>Total solute in millimoles for a fluid volume.</summary>
    public static SoluteMmol operator *(VolumeL vol, ConcentrationMmolL conc) => conc * vol;

    public static ConcentrationMmolL Min(ConcentrationMmolL a, ConcentrationMmolL b) => a.Value <= b.Value ? a : b;
    public static ConcentrationMmolL Max(ConcentrationMmolL a, ConcentrationMmolL b) => a.Value >= b.Value ? a : b;
    public ConcentrationMmolL LimitTo(ConcentrationMmolL low, ConcentrationMmolL high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(ConcentrationMmolL a, ConcentrationMmolL b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(ConcentrationMmolL a, ConcentrationMmolL b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(ConcentrationMmolL a, ConcentrationMmolL b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(ConcentrationMmolL a, ConcentrationMmolL b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(ConcentrationMmolL a, ConcentrationMmolL b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(ConcentrationMmolL a, ConcentrationMmolL b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(ConcentrationMmolL other) => this == other;
    public override bool Equals(object? obj) => obj is ConcentrationMmolL c && this == c;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(ConcentrationMmolL other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} mmol/L");
}

/// <summary>Heart rate in beats per minute (bpm). Use <see cref="BreathingRatePerMin"/> for respiration.</summary>
[Unit]
public readonly struct RateBpm : IEquatable<RateBpm>, IComparable<RateBpm>, IFormattable
{
    internal double Value { get; }
    private RateBpm(double value) => Value = value;

    public static RateBpm Zero { get; } = new(0.0);

    public static RateBpm Bpm(double perMin)
        => new(UnitMath.RequireNonNegative(perMin, nameof(perMin), "Heart rate must be finite and non-negative."));

    public static RateBpm Bpm(Fraction number) => Bpm(number.Value);

    /// <summary>This heart rate in beats per minute.</summary>
    public Fraction PerMin() => Fraction.Of(Value);

    public static RateBpm operator +(RateBpm a, RateBpm b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Heart rate sum must be finite."));
    /// <summary>Signed heart rate difference; may be negative for intermediate delta calculations.</summary>
    public static RateBpm operator -(RateBpm a, RateBpm b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Heart rate difference must be finite."));
    public static RateBpm operator *(RateBpm a, Fraction factor)
        => Bpm(a.Value * factor.Value);
    public static RateBpm operator *(Fraction factor, RateBpm a) => a * factor;
    public static RateBpm operator /(RateBpm a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide heart rate by zero.");
        return Bpm(a.Value / divisor.Value);
    }

    public static RateBpm Min(RateBpm a, RateBpm b) => a.Value <= b.Value ? a : b;
    public static RateBpm Max(RateBpm a, RateBpm b) => a.Value >= b.Value ? a : b;
    public RateBpm LimitTo(RateBpm low, RateBpm high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(RateBpm a, RateBpm b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(RateBpm a, RateBpm b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(RateBpm a, RateBpm b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(RateBpm a, RateBpm b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(RateBpm a, RateBpm b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(RateBpm a, RateBpm b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(RateBpm other) => this == other;
    public override bool Equals(object? obj) => obj is RateBpm r && this == r;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(RateBpm other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} bpm");
}

/// <summary>Respiratory breathing rate in breaths per minute.</summary>
[Unit]
public readonly struct BreathingRatePerMin : IEquatable<BreathingRatePerMin>, IComparable<BreathingRatePerMin>, IFormattable
{
    internal double Value { get; }
    private BreathingRatePerMin(double value) => Value = value;

    public static BreathingRatePerMin Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BreathingRatePerMin BreathsPerMin(double breathsPerMin)
        => new(UnitMath.RequireNonNegative(breathsPerMin, nameof(breathsPerMin), "Breathing rate must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BreathingRatePerMin BreathsPerMin(Fraction number) => BreathsPerMin(number.Value);

    /// <summary>This breathing rate in breaths per minute.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction BreathsPerMin() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    public static BreathingRatePerMin operator +(BreathingRatePerMin a, BreathingRatePerMin b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Breathing rate sum must be finite."));
    /// <summary>Signed breathing rate difference; may be negative for intermediate delta calculations.</summary>
    public static BreathingRatePerMin operator -(BreathingRatePerMin a, BreathingRatePerMin b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Breathing rate difference must be finite."));
    public static BreathingRatePerMin operator *(BreathingRatePerMin a, Fraction factor)
        => BreathsPerMin(a.Value * factor.Value);
    public static BreathingRatePerMin operator *(Fraction factor, BreathingRatePerMin a) => a * factor;
    public static BreathingRatePerMin operator /(BreathingRatePerMin a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide breathing rate by zero.");
        return BreathsPerMin(a.Value / divisor.Value);
    }
    public static Fraction operator /(BreathingRatePerMin a, BreathingRatePerMin b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by non-positive breathing rate.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Breathing rate ratio must be finite."));
    }

    public static BreathingRatePerMin Min(BreathingRatePerMin a, BreathingRatePerMin b) => a.Value <= b.Value ? a : b;
    public static BreathingRatePerMin Max(BreathingRatePerMin a, BreathingRatePerMin b) => a.Value >= b.Value ? a : b;
    public BreathingRatePerMin LimitTo(BreathingRatePerMin low, BreathingRatePerMin high) => Min(high, Max(low, this));

    public static bool operator ==(BreathingRatePerMin a, BreathingRatePerMin b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(BreathingRatePerMin a, BreathingRatePerMin b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(BreathingRatePerMin a, BreathingRatePerMin b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(BreathingRatePerMin a, BreathingRatePerMin b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(BreathingRatePerMin a, BreathingRatePerMin b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(BreathingRatePerMin a, BreathingRatePerMin b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(BreathingRatePerMin other) => this == other;
    public override bool Equals(object? obj) => obj is BreathingRatePerMin r && this == r;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(BreathingRatePerMin other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} breaths/min");
}

/// <summary>Macronutrient or biochemical substrate mass in grams (glycogen, carbohydrate, protein, fat).</summary>
[Unit]
public readonly struct MassG : IEquatable<MassG>, IComparable<MassG>, IFormattable
{
    internal double Value { get; }
    private MassG(double value) => Value = value;
    internal static MassG FromRaw(double value) => new(UnitMath.RequireFinite(value, nameof(value), "Mass in grams must be finite."));

    public static MassG Zero { get; } = new(0.0);

    public static MassG G(double grams)
        => new(UnitMath.RequireNonNegative(grams, nameof(grams), "Mass in grams must be finite and non-negative."));

    public static MassG G(Fraction number) => G(number.Value);

    /// <summary>Constructs a non-negative mass in grams by clamping finite values below zero to <see cref="Zero"/>.</summary>
    public static MassG FromClamped(Fraction figure)
    {
        double v = UnitMath.RequireFinite(figure.Value, nameof(figure), "Mass in grams must be finite.");
        return new(v <= 0.0 ? 0.0 : v);
    }

    public static MassG From(MassKg kg)
        => new(UnitMath.RequireFinite(kg.Value * 1000.0, nameof(kg), "Mass in grams must be finite."));

    /// <summary>This mass as a number of grams.</summary>
    public Fraction Grams() => Fraction.Of(Value);

    /// <summary>Converts this mass in grams to kilograms.</summary>
    public MassKg ToMassKg() => MassKg.Kg(Value / 1000.0);

    public static MassG operator +(MassG a, MassG b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Mass sum must be finite."));
    /// <summary>Signed mass difference; may be negative for intermediate delta calculations.</summary>
    public static MassG operator -(MassG a, MassG b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Mass difference must be finite."));
    public static MassG operator *(MassG a, Fraction factor)
        => G(a.Value * factor.Value);
    public static MassG operator *(Fraction factor, MassG a) => a * factor;
    public static MassG operator /(MassG a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide mass by zero.");
        return G(a.Value / divisor.Value);
    }
    public static Fraction operator /(MassG a, MassG b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by non-positive mass.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Mass ratio must be finite."));
    }
    public static MassG Min(MassG a, MassG b) => a.Value <= b.Value ? a : b;
    public static MassG Max(MassG a, MassG b) => a.Value >= b.Value ? a : b;
    public MassG LimitTo(MassG low, MassG high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(MassG a, MassG b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(MassG a, MassG b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(MassG a, MassG b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(MassG a, MassG b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(MassG a, MassG b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(MassG a, MassG b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(MassG other) => this == other;
    public override bool Equals(object? obj) => obj is MassG m && this == m;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(MassG other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##} g");
}

/// <summary>Substrate mass flux rate in grams per minute (g/min).</summary>
[Unit]
public readonly struct MassRateGPerMin : IEquatable<MassRateGPerMin>, IComparable<MassRateGPerMin>, IFormattable
{
    internal double Value { get; }
    private MassRateGPerMin(double value) => Value = value;

    public static MassRateGPerMin Zero { get; } = new(0.0);

    public static MassRateGPerMin GPerMin(double gramsPerMin)
        => new(UnitMath.RequireNonNegative(gramsPerMin, nameof(gramsPerMin), "Mass rate must be finite and non-negative."));

    public static MassRateGPerMin GPerMin(Fraction number) => GPerMin(number.Value);

    /// <summary>This rate in grams per minute.</summary>
    public Fraction GramsPerMin() => Fraction.Of(Value);

    public static MassRateGPerMin operator +(MassRateGPerMin a, MassRateGPerMin b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Mass rate sum must be finite."));
    /// <summary>Signed mass rate difference; may be negative for intermediate delta calculations.</summary>
    public static MassRateGPerMin operator -(MassRateGPerMin a, MassRateGPerMin b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Mass rate difference must be finite."));
    public static MassRateGPerMin operator *(MassRateGPerMin a, Fraction factor)
        => GPerMin(a.Value * factor.Value);
    public static MassRateGPerMin operator *(Fraction factor, MassRateGPerMin a) => a * factor;
    public static MassG operator *(MassRateGPerMin rate, WorldMinutes minutes)
        => MassG.FromRaw(UnitMath.RequireFinite(rate.Value * minutes.Value, nameof(minutes), "Transferred mass must be finite."));
    public static MassG operator *(WorldMinutes minutes, MassRateGPerMin rate) => rate * minutes;

    public static MassRateGPerMin Min(MassRateGPerMin a, MassRateGPerMin b) => a.Value <= b.Value ? a : b;
    public static MassRateGPerMin Max(MassRateGPerMin a, MassRateGPerMin b) => a.Value >= b.Value ? a : b;
    public MassRateGPerMin LimitTo(MassRateGPerMin low, MassRateGPerMin high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(MassRateGPerMin a, MassRateGPerMin b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(MassRateGPerMin a, MassRateGPerMin b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(MassRateGPerMin a, MassRateGPerMin b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(MassRateGPerMin a, MassRateGPerMin b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(MassRateGPerMin a, MassRateGPerMin b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(MassRateGPerMin a, MassRateGPerMin b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(MassRateGPerMin other) => this == other;
    public override bool Equals(object? obj) => obj is MassRateGPerMin r && this == r;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(MassRateGPerMin other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} g/min");
}

/// <summary>Fluid flow rate in liters per hour (sweat, urine, stomach absorption).</summary>
[Unit]
public readonly struct VolumeRateLPerHour : IEquatable<VolumeRateLPerHour>, IComparable<VolumeRateLPerHour>, IFormattable
{
    internal double Value { get; }
    private VolumeRateLPerHour(double value) => Value = value;

    public static VolumeRateLPerHour Zero { get; } = new(0.0);

    public static VolumeRateLPerHour LPerHour(double litersPerHour)
        => new(UnitMath.RequireNonNegative(litersPerHour, nameof(litersPerHour), "Fluid rate must be finite and non-negative."));

    public static VolumeRateLPerHour LPerHour(Fraction number) => LPerHour(number.Value);

    /// <summary>This rate in liters per hour.</summary>
    public Fraction LitersPerHour() => Fraction.Of(Value);

    public static VolumeRateLPerHour operator +(VolumeRateLPerHour a, VolumeRateLPerHour b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Fluid rate sum must be finite."));
    /// <summary>Signed fluid rate difference; may be negative for intermediate delta calculations.</summary>
    public static VolumeRateLPerHour operator -(VolumeRateLPerHour a, VolumeRateLPerHour b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Fluid rate difference must be finite."));
    public static VolumeRateLPerHour operator *(VolumeRateLPerHour a, Fraction factor)
        => LPerHour(a.Value * factor.Value);
    public static VolumeRateLPerHour operator *(Fraction factor, VolumeRateLPerHour a) => a * factor;
    public static VolumeL operator *(VolumeRateLPerHour rate, WorldHours hours)
        => VolumeL.FromRaw(UnitMath.RequireFinite(rate.Value * hours.Value, nameof(hours), "Fluid volume must be finite."));
    public static VolumeL operator *(WorldHours hours, VolumeRateLPerHour rate) => rate * hours;

    public static VolumeRateLPerHour Min(VolumeRateLPerHour a, VolumeRateLPerHour b) => a.Value <= b.Value ? a : b;
    public static VolumeRateLPerHour Max(VolumeRateLPerHour a, VolumeRateLPerHour b) => a.Value >= b.Value ? a : b;
    public VolumeRateLPerHour LimitTo(VolumeRateLPerHour low, VolumeRateLPerHour high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(VolumeRateLPerHour a, VolumeRateLPerHour b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(VolumeRateLPerHour a, VolumeRateLPerHour b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(VolumeRateLPerHour a, VolumeRateLPerHour b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(VolumeRateLPerHour a, VolumeRateLPerHour b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(VolumeRateLPerHour a, VolumeRateLPerHour b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(VolumeRateLPerHour a, VolumeRateLPerHour b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(VolumeRateLPerHour other) => this == other;
    public override bool Equals(object? obj) => obj is VolumeRateLPerHour r && this == r;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(VolumeRateLPerHour other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} L/h");
}

/// <summary>Electrolyte amount in millimoles (total exchangeable sodium pool, sweat/urine loss).</summary>
[Unit]
public readonly struct SoluteMmol : IEquatable<SoluteMmol>, IComparable<SoluteMmol>, IFormattable
{
    internal double Value { get; }
    private SoluteMmol(double value) => Value = value;
    internal static SoluteMmol FromRaw(double value) => new(UnitMath.RequireFinite(value, nameof(value), "Solute amount must be finite."));

    public static SoluteMmol Zero { get; } = new(0.0);

    public static SoluteMmol Mmol(double millimoles)
        => new(UnitMath.RequireNonNegative(millimoles, nameof(millimoles), "Solute amount must be finite and non-negative."));

    public static SoluteMmol Mmol(Fraction number) => Mmol(number.Value);

    /// <summary>Constructs a non-negative solute amount by clamping finite values below zero to <see cref="Zero"/>.</summary>
    public static SoluteMmol FromClamped(Fraction figure)
    {
        double v = UnitMath.RequireFinite(figure.Value, nameof(figure), "Solute amount must be finite.");
        return new(v <= 0.0 ? 0.0 : v);
    }

    /// <summary>This solute quantity in millimoles.</summary>
    public Fraction Millimoles() => Fraction.Of(Value);

    public static SoluteMmol operator +(SoluteMmol a, SoluteMmol b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Solute sum must be finite."));
    /// <summary>Signed solute difference; may be negative for intermediate delta calculations.</summary>
    public static SoluteMmol operator -(SoluteMmol a, SoluteMmol b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Solute difference must be finite."));
    public static SoluteMmol operator *(SoluteMmol a, Fraction factor)
        => Mmol(a.Value * factor.Value);
    public static SoluteMmol operator *(Fraction factor, SoluteMmol a) => a * factor;
    public static ConcentrationMmolL operator /(SoluteMmol amount, VolumeL vol)
    {
        UnitMath.RequirePositiveDivisor(vol.Value, "Cannot divide solute amount by non-positive fluid volume.");
        return ConcentrationMmolL.FromRaw(UnitMath.RequireFinite(amount.Value / vol.Value, nameof(vol), "Concentration must be finite."));
    }
    public static SoluteMmol Min(SoluteMmol a, SoluteMmol b) => a.Value <= b.Value ? a : b;
    public static SoluteMmol Max(SoluteMmol a, SoluteMmol b) => a.Value >= b.Value ? a : b;
    public SoluteMmol LimitTo(SoluteMmol low, SoluteMmol high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(SoluteMmol a, SoluteMmol b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(SoluteMmol a, SoluteMmol b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(SoluteMmol a, SoluteMmol b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(SoluteMmol a, SoluteMmol b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(SoluteMmol a, SoluteMmol b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(SoluteMmol a, SoluteMmol b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(SoluteMmol other) => this == other;
    public override bool Equals(object? obj) => obj is SoluteMmol s && this == s;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(SoluteMmol other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} mmol");
}

/// <summary>Clothing or boundary-layer thermal insulation in clo (1 clo = 0.155 m^2*K/W).</summary>
[Unit]
public readonly struct ThermalInsulationClo : IEquatable<ThermalInsulationClo>, IComparable<ThermalInsulationClo>, IFormattable
{
    internal double Value { get; }
    private ThermalInsulationClo(double value) => Value = value;

    public static ThermalInsulationClo Zero { get; } = new(0.0);

    public static ThermalInsulationClo Clo(double clo)
        => new(UnitMath.RequireNonNegative(clo, nameof(clo), "Thermal insulation must be finite and non-negative."));

    public static ThermalInsulationClo Clo(Fraction number) => Clo(number.Value);

    /// <summary>This insulation in clo.</summary>
    public Fraction InsulationClo() => Fraction.Of(Value);

    public static ThermalInsulationClo operator +(ThermalInsulationClo a, ThermalInsulationClo b)
        => new(UnitMath.RequireFinite(a.Value + b.Value, nameof(a), "Thermal insulation sum must be finite."));
    /// <summary>Signed thermal insulation difference; may be negative for intermediate delta calculations.</summary>
    public static ThermalInsulationClo operator -(ThermalInsulationClo a, ThermalInsulationClo b)
        => new(UnitMath.RequireFinite(a.Value - b.Value, nameof(a), "Thermal insulation difference must be finite."));
    public static ThermalInsulationClo operator *(ThermalInsulationClo a, Fraction factor)
        => Clo(a.Value * factor.Value);
    public static ThermalInsulationClo operator *(Fraction factor, ThermalInsulationClo a) => a * factor;
    public static ThermalInsulationClo Min(ThermalInsulationClo a, ThermalInsulationClo b) => a.Value <= b.Value ? a : b;
    public static ThermalInsulationClo Max(ThermalInsulationClo a, ThermalInsulationClo b) => a.Value >= b.Value ? a : b;
    public ThermalInsulationClo LimitTo(ThermalInsulationClo low, ThermalInsulationClo high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(ThermalInsulationClo a, ThermalInsulationClo b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(ThermalInsulationClo a, ThermalInsulationClo b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(ThermalInsulationClo a, ThermalInsulationClo b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(ThermalInsulationClo a, ThermalInsulationClo b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(ThermalInsulationClo a, ThermalInsulationClo b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(ThermalInsulationClo a, ThermalInsulationClo b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(ThermalInsulationClo other) => this == other;
    public override bool Equals(object? obj) => obj is ThermalInsulationClo c && this == c;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(ThermalInsulationClo other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##} clo");
}

// =============================================================================
// 6. Hydrology and Hydraulics Units
// =============================================================================

/// <summary>Volumetric stream or river discharge in cubic meters per second (m^3/s).</summary>
[Unit]
public readonly struct DischargeM3PerSec : IEquatable<DischargeM3PerSec>, IComparable<DischargeM3PerSec>, IFormattable
{
    internal double Value { get; }
    private DischargeM3PerSec(double value) => Value = value;

    public static DischargeM3PerSec Zero { get; } = new(0.0);

    public static DischargeM3PerSec M3PerSec(double cubicMetersPerSec)
        => new(UnitMath.RequireNonNegative(cubicMetersPerSec, nameof(cubicMetersPerSec), "Discharge must be finite and non-negative."));

    public static DischargeM3PerSec M3PerSec(Fraction number) => M3PerSec(number.Value);

    /// <summary>Continuity product Q = W * D * V for channel width W, hydraulic depth D, and velocity V.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec FromContinuity(Meter widthMeters, Meter meanDepthMeters, SpeedMps velocityMps)
    {
        double w = UnitMath.RequireNonNegative(widthMeters.Value, nameof(widthMeters), "Channel width must be finite and non-negative.");
        double d = UnitMath.RequireNonNegative(meanDepthMeters.Value, nameof(meanDepthMeters), "Hydraulic depth must be finite and non-negative.");
        double v = UnitMath.RequireNonNegative(velocityMps.Value, nameof(velocityMps), "Velocity must be finite and non-negative.");
        return M3PerSec(w * d * v);
    }

    /// <summary>Catchment runoff discharge Q = R * A from runoff rate R (m/s) and drainage area A (m^2).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec FromRunoff(SpeedMps runoffRateMps, AreaM2 drainageAreaM2)
    {
        double r = UnitMath.RequireNonNegative(runoffRateMps.Value, nameof(runoffRateMps), "Runoff rate must be finite and non-negative.");
        double a = UnitMath.RequireNonNegative(drainageAreaM2.Value, nameof(drainageAreaM2), "Drainage area must be finite and non-negative.");
        return M3PerSec(r * a);
    }

    /// <summary>Effective catchment drainage area A = Q / R from discharge Q (m^3/s) and reference runoff rate R (m/s).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator /(DischargeM3PerSec q, SpeedMps runoffRateMps)
    {
        UnitMath.RequirePositiveDivisor(runoffRateMps.Value, "Cannot divide discharge by non-positive runoff rate.");
        return AreaM2.SquareMeters(q.Value / runoffRateMps.Value);
    }

    /// <summary>This discharge in cubic meters per second.</summary>
    public Fraction CubicMetersPerSec() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator +(DischargeM3PerSec a, DischargeM3PerSec b) => M3PerSec(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator -(DischargeM3PerSec a, DischargeM3PerSec b) => M3PerSec(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator *(DischargeM3PerSec a, Fraction factor) => M3PerSec(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator *(Fraction factor, DischargeM3PerSec a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator /(DischargeM3PerSec a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide discharge by zero.");
        return M3PerSec(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(DischargeM3PerSec q, WorldSeconds dt) => VolumeM3.CubicMeters(q.Value * dt.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(WorldSeconds dt, DischargeM3PerSec q) => VolumeM3.CubicMeters(q.Value * dt.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(DischargeM3PerSec q, Second dt) => VolumeM3.CubicMeters(q.Value * dt.Value);
    public static Fraction operator /(DischargeM3PerSec a, DischargeM3PerSec b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero discharge.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Discharge ratio must be finite."));
    }
    public static DischargeM3PerSec Min(DischargeM3PerSec a, DischargeM3PerSec b) => a.Value <= b.Value ? a : b;
    public static DischargeM3PerSec Max(DischargeM3PerSec a, DischargeM3PerSec b) => a.Value >= b.Value ? a : b;
    public DischargeM3PerSec LimitTo(DischargeM3PerSec low, DischargeM3PerSec high) => Min(high, Max(low, this));

    public static bool operator ==(DischargeM3PerSec a, DischargeM3PerSec b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(DischargeM3PerSec a, DischargeM3PerSec b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(DischargeM3PerSec a, DischargeM3PerSec b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(DischargeM3PerSec a, DischargeM3PerSec b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(DischargeM3PerSec a, DischargeM3PerSec b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(DischargeM3PerSec a, DischargeM3PerSec b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(DischargeM3PerSec other) => this == other;
    public override bool Equals(object? obj) => obj is DischargeM3PerSec d && this == d;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(DischargeM3PerSec other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} m^3/s");
}

/// <summary>Signed unit-width water discharge (qx or qz) in square meters per second (m^2/s).</summary>
[Unit]
public readonly struct UnitDischargeM2PerSec : IEquatable<UnitDischargeM2PerSec>, IComparable<UnitDischargeM2PerSec>, IFormattable
{
    internal double Value { get; }
    private UnitDischargeM2PerSec(double value) => Value = value;

    public static UnitDischargeM2PerSec Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnitDischargeM2PerSec M2PerSec(double m2PerSec)
        => new(UnitMath.RequireFinite(m2PerSec, nameof(m2PerSec), "Unit discharge must be finite."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnitDischargeM2PerSec M2PerSec(Fraction number) => M2PerSec(number.Value);

    /// <summary>This signed unit-width discharge in m^2/s.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction M2PerSec() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnitDischargeM2PerSec Abs() => new(Math.Abs(Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnitDischargeM2PerSec operator +(UnitDischargeM2PerSec a, UnitDischargeM2PerSec b) => M2PerSec(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnitDischargeM2PerSec operator -(UnitDischargeM2PerSec a, UnitDischargeM2PerSec b) => M2PerSec(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnitDischargeM2PerSec operator -(UnitDischargeM2PerSec a) => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Unit discharge must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnitDischargeM2PerSec operator *(UnitDischargeM2PerSec a, Fraction factor) => M2PerSec(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnitDischargeM2PerSec operator *(Fraction factor, UnitDischargeM2PerSec a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnitDischargeM2PerSec operator /(UnitDischargeM2PerSec a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide unit discharge by zero.");
        return M2PerSec(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(UnitDischargeM2PerSec a, UnitDischargeM2PerSec b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero unit discharge.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Unit discharge ratio must be finite."));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator /(UnitDischargeM2PerSec q, Meter depth)
    {
        UnitMath.RequirePositiveDivisor(depth.Value, "Cannot divide unit discharge by non-positive depth.");
        return SpeedMps.Mps(UnitMath.RequireFinite(q.Value / depth.Value, nameof(depth), "Flow velocity must be finite."));
    }

    public static UnitDischargeM2PerSec Min(UnitDischargeM2PerSec a, UnitDischargeM2PerSec b) => a.Value <= b.Value ? a : b;
    public static UnitDischargeM2PerSec Max(UnitDischargeM2PerSec a, UnitDischargeM2PerSec b) => a.Value >= b.Value ? a : b;
    public UnitDischargeM2PerSec LimitTo(UnitDischargeM2PerSec low, UnitDischargeM2PerSec high) => Min(high, Max(low, this));

    public static bool operator ==(UnitDischargeM2PerSec a, UnitDischargeM2PerSec b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(UnitDischargeM2PerSec a, UnitDischargeM2PerSec b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(UnitDischargeM2PerSec a, UnitDischargeM2PerSec b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(UnitDischargeM2PerSec a, UnitDischargeM2PerSec b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(UnitDischargeM2PerSec a, UnitDischargeM2PerSec b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(UnitDischargeM2PerSec a, UnitDischargeM2PerSec b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(UnitDischargeM2PerSec other) => this == other;
    public override bool Equals(object? obj) => obj is UnitDischargeM2PerSec q && this == q;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(UnitDischargeM2PerSec other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} m^2/s");
}

/// <summary>Channel energy/bed slope as a non-negative dimensionless rise-over-run ratio (m/m).</summary>
[Unit]
public readonly struct ChannelSlope : IEquatable<ChannelSlope>, IComparable<ChannelSlope>, IFormattable
{
    internal double Value { get; }
    private ChannelSlope(double value) => Value = value;

    public static ChannelSlope Zero { get; } = new(0.0);

    public static ChannelSlope Ratio(double riseOverRun)
        => new(UnitMath.RequireNonNegative(riseOverRun, nameof(riseOverRun), "Channel slope must be finite and non-negative."));

    public static ChannelSlope Ratio(Fraction number) => Ratio(number.Value);

    /// <summary>This channel slope as a dimensionless rise-over-run ratio (m/m).</summary>
    public Fraction Ratio() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    public static ChannelSlope Min(ChannelSlope a, ChannelSlope b) => a.Value <= b.Value ? a : b;
    public static ChannelSlope Max(ChannelSlope a, ChannelSlope b) => a.Value >= b.Value ? a : b;
    public ChannelSlope LimitTo(ChannelSlope low, ChannelSlope high) => Min(high, Max(low, this));

    public static bool operator ==(ChannelSlope a, ChannelSlope b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(ChannelSlope a, ChannelSlope b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(ChannelSlope a, ChannelSlope b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(ChannelSlope a, ChannelSlope b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(ChannelSlope a, ChannelSlope b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(ChannelSlope a, ChannelSlope b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(ChannelSlope other) => this == other;
    public override bool Equals(object? obj) => obj is ChannelSlope s && this == s;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(ChannelSlope other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.####} m/m");
}

/// <summary>Manning open-channel hydraulic roughness coefficient n (s/m^(1/3)).</summary>
[Unit]
public readonly struct ManningRoughness : IEquatable<ManningRoughness>, IComparable<ManningRoughness>, IFormattable
{
    internal double Value { get; }
    private ManningRoughness(double value) => Value = value;

    public static ManningRoughness Of(double n)
        => new(UnitMath.RequirePositive(n, nameof(n), "Manning roughness n must be finite and strictly positive."));

    public static ManningRoughness Of(Fraction number) => Of(number.Value);

    /// <summary>This roughness as a dimensionless numeric coefficient in SI units.</summary>
    public Fraction N() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    public static ManningRoughness Min(ManningRoughness a, ManningRoughness b) => a.Value <= b.Value ? a : b;
    public static ManningRoughness Max(ManningRoughness a, ManningRoughness b) => a.Value >= b.Value ? a : b;
    public ManningRoughness LimitTo(ManningRoughness low, ManningRoughness high) => Min(high, Max(low, this));

    public static bool operator ==(ManningRoughness a, ManningRoughness b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(ManningRoughness a, ManningRoughness b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(ManningRoughness a, ManningRoughness b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(ManningRoughness a, ManningRoughness b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(ManningRoughness a, ManningRoughness b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(ManningRoughness a, ManningRoughness b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(ManningRoughness other) => this == other;
    public override bool Equals(object? obj) => obj is ManningRoughness n && this == n;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(ManningRoughness other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"n={Value:0.###}");
}

/// <summary>Open-channel Froude number Fr = V / sqrt(g * D) governing subcritical vs supercritical flow.</summary>
[Unit]
public readonly struct FroudeNumber : IEquatable<FroudeNumber>, IComparable<FroudeNumber>, IFormattable
{
    private const double GravityMps2 = 9.80665;
    internal double Value { get; }
    private FroudeNumber(double value) => Value = value;

    public static FroudeNumber Zero { get; } = new(0.0);

    public static FroudeNumber Of(double fr)
        => new(UnitMath.RequireNonNegative(fr, nameof(fr), "Froude number must be finite and non-negative."));

    public static FroudeNumber Of(Fraction number) => Of(number.Value);

    /// <summary>Computes Fr = V / sqrt(g * D) from non-negative velocity and positive hydraulic depth.</summary>
    public static FroudeNumber From(SpeedMps velocityMps, Meter hydraulicDepthMeters)
    {
        double v = UnitMath.RequireNonNegative(velocityMps.Value, nameof(velocityMps), "Flow velocity must be finite and non-negative.");
        double d = UnitMath.RequirePositive(hydraulicDepthMeters.Value, nameof(hydraulicDepthMeters), "Hydraulic depth must be finite and strictly positive.");
        return Of(v / Math.Sqrt(GravityMps2 * d));
    }

    /// <summary>This Froude number as a dimensionless value.</summary>
    public Fraction Number() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    public static FroudeNumber Min(FroudeNumber a, FroudeNumber b) => a.Value <= b.Value ? a : b;
    public static FroudeNumber Max(FroudeNumber a, FroudeNumber b) => a.Value >= b.Value ? a : b;
    public FroudeNumber LimitTo(FroudeNumber low, FroudeNumber high) => Min(high, Max(low, this));

    public static bool operator ==(FroudeNumber a, FroudeNumber b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(FroudeNumber a, FroudeNumber b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(FroudeNumber a, FroudeNumber b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(FroudeNumber a, FroudeNumber b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(FroudeNumber a, FroudeNumber b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(FroudeNumber a, FroudeNumber b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(FroudeNumber other) => this == other;
    public override bool Equals(object? obj) => obj is FroudeNumber f && this == f;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(FroudeNumber other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"Fr={Value:0.##}");
}

/// <summary>Water, wood, or sediment volume in cubic meters (m^3).</summary>
[Unit]
public readonly struct VolumeM3 : IEquatable<VolumeM3>, IComparable<VolumeM3>, IFormattable
{
    internal double Value { get; }
    private VolumeM3(double value) => Value = value;

    public static VolumeM3 Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 CubicMeters(double cubicMeters)
        => new(UnitMath.RequireNonNegative(cubicMeters, nameof(cubicMeters), "Volume must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 CubicMeters(Fraction number) => CubicMeters(number.Value);

    /// <summary>This volume in cubic meters.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction CubicMeters() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    /// <summary>Non-throwing saturating subtraction clamped at <see cref="Zero"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public VolumeM3 SubtractClamped(VolumeM3 other) => CubicMeters(Math.Max(0.0, Value - other.Value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator +(VolumeM3 a, VolumeM3 b) => CubicMeters(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator -(VolumeM3 a, VolumeM3 b) => CubicMeters(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(VolumeM3 a, Fraction factor) => CubicMeters(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(Fraction factor, VolumeM3 a) => CubicMeters(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator /(VolumeM3 a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide volume by zero.");
        return CubicMeters(a.Value / divisor.Value);
    }

    /// <summary>Mass from volume multiplied by bulk density.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MassKg operator *(VolumeM3 volume, DensityKgPerM3 density)
        => MassKg.Kg(UnitMath.RequireFinite(volume.Value * density.Value, nameof(density), "Mass must be finite."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MassKg operator *(DensityKgPerM3 density, VolumeM3 volume) => volume * density;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator /(VolumeM3 volume, WorldSeconds dt)
    {
        UnitMath.RequirePositiveDivisor(dt.Value, "Cannot divide volume by non-positive duration.");
        return DischargeM3PerSec.M3PerSec(volume.Value / dt.Value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DischargeM3PerSec operator /(VolumeM3 volume, Second dt)
    {
        UnitMath.RequirePositiveDivisor(dt.Value, "Cannot divide volume by non-positive duration.");
        return DischargeM3PerSec.M3PerSec(volume.Value / dt.Value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator /(VolumeM3 volume, AreaM2 area)
    {
        UnitMath.RequirePositiveDivisor(area.Value, "Cannot divide volume by non-positive area.");
        return Meter.FromRaw(UnitMath.RequireFinite(volume.Value / area.Value, nameof(area), "Depth must be finite."));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator /(VolumeM3 volume, Meter depth)
    {
        UnitMath.RequirePositiveDivisor(depth.Value, "Cannot divide volume by non-positive depth.");
        return AreaM2.SquareMeters(volume.Value / depth.Value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(VolumeM3 a, VolumeM3 b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero volume.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Volume ratio must be finite."));
    }

    public static VolumeM3 Min(VolumeM3 a, VolumeM3 b) => a.Value <= b.Value ? a : b;
    public static VolumeM3 Max(VolumeM3 a, VolumeM3 b) => a.Value >= b.Value ? a : b;
    public VolumeM3 LimitTo(VolumeM3 low, VolumeM3 high) => Min(high, Max(low, this));

    public static bool operator ==(VolumeM3 a, VolumeM3 b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(VolumeM3 a, VolumeM3 b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(VolumeM3 a, VolumeM3 b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(VolumeM3 a, VolumeM3 b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(VolumeM3 a, VolumeM3 b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(VolumeM3 a, VolumeM3 b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(VolumeM3 other) => this == other;
    public override bool Equals(object? obj) => obj is VolumeM3 v && this == v;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(VolumeM3 other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} m^3");
}

// =============================================================================
// 7. Atmosphere, Meteorology, and Snowpack Units
// =============================================================================

/// <summary>Atmospheric pressure, vapor pressure, or mechanical stress in kilopascals (kPa).</summary>
[Unit]
public readonly struct PressureKpa : IEquatable<PressureKpa>, IComparable<PressureKpa>, IFormattable
{
    internal double Value { get; }
    private PressureKpa(double value) => Value = value;

    public static PressureKpa Zero { get; } = new(0.0);

    public static PressureKpa Kpa(double kpa)
        => new(UnitMath.RequireNonNegative(kpa, nameof(kpa), "Pressure must be finite and non-negative."));

    public static PressureKpa Kpa(Fraction number) => Kpa(number.Value);

    /// <summary>This pressure in kilopascals.</summary>
    public Fraction Kpa() => Fraction.Of(Value);

    public static PressureKpa operator +(PressureKpa a, PressureKpa b) => Kpa(a.Value + b.Value);
    public static PressureKpa operator -(PressureKpa a, PressureKpa b) => Kpa(a.Value - b.Value);
    public static PressureKpa operator *(PressureKpa a, Fraction factor) => Kpa(a.Value * factor.Value);
    public static PressureKpa operator *(Fraction factor, PressureKpa a) => a * factor;
    public static PressureKpa operator /(PressureKpa a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide pressure by zero.");
        return Kpa(a.Value / divisor.Value);
    }
    public static Fraction operator /(PressureKpa a, PressureKpa b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero pressure.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Pressure ratio must be finite."));
    }
    public static PressureKpa Min(PressureKpa a, PressureKpa b) => a.Value <= b.Value ? a : b;
    public static PressureKpa Max(PressureKpa a, PressureKpa b) => a.Value >= b.Value ? a : b;
    public PressureKpa LimitTo(PressureKpa low, PressureKpa high) => Min(high, Max(low, this));
    public bool IsFinite() => double.IsFinite(Value);

    public static bool operator ==(PressureKpa a, PressureKpa b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(PressureKpa a, PressureKpa b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(PressureKpa a, PressureKpa b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(PressureKpa a, PressureKpa b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(PressureKpa a, PressureKpa b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(PressureKpa a, PressureKpa b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(PressureKpa other) => this == other;
    public override bool Equals(object? obj) => obj is PressureKpa p && this == p;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(PressureKpa other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##} kPa");
}

/// <summary>Mechanical stress or bedrock tensile strength in megapascals (MPa).</summary>
[Unit]
public readonly struct PressureMpa : IEquatable<PressureMpa>, IComparable<PressureMpa>, IFormattable
{
    internal double Value { get; }
    private PressureMpa(double value) => Value = value;

    public static PressureMpa Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureMpa Mpa(double mpa)
        => new(UnitMath.RequireNonNegative(mpa, nameof(mpa), "Pressure in megapascals must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureMpa Mpa(Fraction number) => Mpa(number.Value);

    /// <summary>This stress or pressure in megapascals.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Mpa() => Fraction.Of(Value);

    /// <summary>Converts this stress from megapascals to kilopascals.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PressureKpa ToKpa() => PressureKpa.Kpa(Value * 1000.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureMpa operator +(PressureMpa a, PressureMpa b) => Mpa(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureMpa operator -(PressureMpa a, PressureMpa b) => Mpa(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureMpa operator *(PressureMpa a, Fraction factor) => Mpa(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureMpa operator *(Fraction factor, PressureMpa a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureMpa operator /(PressureMpa a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide pressure by zero.");
        return Mpa(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(PressureMpa a, PressureMpa b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero pressure.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Pressure ratio must be finite."));
    }

    public static PressureMpa Min(PressureMpa a, PressureMpa b) => a.Value <= b.Value ? a : b;
    public static PressureMpa Max(PressureMpa a, PressureMpa b) => a.Value >= b.Value ? a : b;
    public PressureMpa LimitTo(PressureMpa low, PressureMpa high) => Min(high, Max(low, this));

    public static bool operator ==(PressureMpa a, PressureMpa b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(PressureMpa a, PressureMpa b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(PressureMpa a, PressureMpa b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(PressureMpa a, PressureMpa b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(PressureMpa a, PressureMpa b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(PressureMpa a, PressureMpa b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(PressureMpa other) => this == other;
    public override bool Equals(object? obj) => obj is PressureMpa p && this == p;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(PressureMpa other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##} MPa");
}

/// <summary>Inverse-pressure sensitivity coefficient in kPa^-1 (e.g. stomatal VPD decay).</summary>
[Unit]
public readonly struct InversePressurePerKpa : IEquatable<InversePressurePerKpa>, IComparable<InversePressurePerKpa>, IFormattable
{
    internal double Value { get; }
    private InversePressurePerKpa(double value) => Value = value;

    public static InversePressurePerKpa Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static InversePressurePerKpa PerKpa(double perKpa)
        => new(UnitMath.RequireNonNegative(perKpa, nameof(perKpa), "Inverse pressure sensitivity must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static InversePressurePerKpa PerKpa(Fraction number) => PerKpa(number.Value);

    /// <summary>This inverse-pressure sensitivity in kPa^-1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction PerKpa() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static InversePressurePerKpa operator +(InversePressurePerKpa a, InversePressurePerKpa b) => PerKpa(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static InversePressurePerKpa operator -(InversePressurePerKpa a, InversePressurePerKpa b) => PerKpa(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static InversePressurePerKpa operator *(InversePressurePerKpa a, Fraction factor) => PerKpa(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static InversePressurePerKpa operator *(Fraction factor, InversePressurePerKpa a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static InversePressurePerKpa operator /(InversePressurePerKpa a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide inverse pressure sensitivity by zero.");
        return PerKpa(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(InversePressurePerKpa a, InversePressurePerKpa b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero inverse pressure sensitivity.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Inverse pressure ratio must be finite."));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(InversePressurePerKpa sensitivity, PressureKpa pressure)
        => Fraction.Of(UnitMath.RequireFinite(sensitivity.Value * pressure.Value, nameof(pressure), "Dimensionless product must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(PressureKpa pressure, InversePressurePerKpa sensitivity) => sensitivity * pressure;

    public static InversePressurePerKpa Min(InversePressurePerKpa a, InversePressurePerKpa b) => a.Value <= b.Value ? a : b;
    public static InversePressurePerKpa Max(InversePressurePerKpa a, InversePressurePerKpa b) => a.Value >= b.Value ? a : b;
    public InversePressurePerKpa LimitTo(InversePressurePerKpa low, InversePressurePerKpa high) => Min(high, Max(low, this));

    public static bool operator ==(InversePressurePerKpa a, InversePressurePerKpa b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(InversePressurePerKpa a, InversePressurePerKpa b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(InversePressurePerKpa a, InversePressurePerKpa b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(InversePressurePerKpa a, InversePressurePerKpa b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(InversePressurePerKpa a, InversePressurePerKpa b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(InversePressurePerKpa a, InversePressurePerKpa b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(InversePressurePerKpa other) => this == other;
    public override bool Equals(object? obj) => obj is InversePressurePerKpa p && this == p;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(InversePressurePerKpa other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} /kPa");
}

/// <summary>Signed barometric pressure tendency in kilopascals per hour (kPa/h; 1 kPa/h = 10 hPa/h).</summary>
[Unit]
public readonly struct PressureTendencyKpaPerHour : IEquatable<PressureTendencyKpaPerHour>, IComparable<PressureTendencyKpaPerHour>, IFormattable
{
    internal double Value { get; }
    private PressureTendencyKpaPerHour(double value) => Value = value;

    public static PressureTendencyKpaPerHour Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour KpaPerHour(double kpaPerHour)
        => new(UnitMath.RequireFinite(kpaPerHour, nameof(kpaPerHour), "Pressure tendency must be finite."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour KpaPerHour(Fraction number) => KpaPerHour(number.Value);

    /// <summary>Signed barometric tendency <c>(later - earlier) / duration</c> in kPa/h.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour FromDelta(PressureKpa later, PressureKpa earlier, WorldHours duration)
    {
        double dt = UnitMath.RequirePositive(duration.Value, nameof(duration), "Duration must be finite and strictly positive.");
        return KpaPerHour((later.Value - earlier.Value) / dt);
    }

    /// <summary>This tendency in kPa/h.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction KpaPerHour() => Fraction.Of(Value);

    /// <summary>This tendency in hPa/h (millibars per hour).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction HpaPerHour() => Fraction.Of(Value * 10.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PressureTendencyKpaPerHour Abs() => new(Math.Abs(Value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator +(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => KpaPerHour(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator -(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => KpaPerHour(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator -(PressureTendencyKpaPerHour a) => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Pressure tendency must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator *(PressureTendencyKpaPerHour a, Fraction factor) => KpaPerHour(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator *(Fraction factor, PressureTendencyKpaPerHour a) => KpaPerHour(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PressureTendencyKpaPerHour operator /(PressureTendencyKpaPerHour a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide pressure tendency by zero.");
        return KpaPerHour(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(PressureTendencyKpaPerHour tendency, WorldHours hours)
        => Fraction.Of(UnitMath.RequireFinite(tendency.Value * hours.Value, nameof(hours), "Pressure change must be finite."));

    public static PressureTendencyKpaPerHour Min(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => a.Value <= b.Value ? a : b;
    public static PressureTendencyKpaPerHour Max(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => a.Value >= b.Value ? a : b;
    public PressureTendencyKpaPerHour LimitTo(PressureTendencyKpaPerHour low, PressureTendencyKpaPerHour high) => Min(high, Max(low, this));

    public static bool operator ==(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(PressureTendencyKpaPerHour a, PressureTendencyKpaPerHour b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(PressureTendencyKpaPerHour other) => this == other;
    public override bool Equals(object? obj) => obj is PressureTendencyKpaPerHour p && this == p;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(PressureTendencyKpaPerHour other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:+0.##;-0.##;0} kPa/h");
}

/// <summary>Bulk, fluid, air, wood, or crystal mass density in kilograms per cubic meter (kg/m^3).</summary>
[Unit]
public readonly struct DensityKgPerM3 : IEquatable<DensityKgPerM3>, IComparable<DensityKgPerM3>, IFormattable
{
    internal double Value { get; }
    private DensityKgPerM3(double value) => Value = value;

    public static DensityKgPerM3 Zero { get; } = new(0.0);

    public static DensityKgPerM3 KgPerM3(double kgPerM3)
        => new(UnitMath.RequireNonNegative(kgPerM3, nameof(kgPerM3), "Density must be finite and non-negative."));

    public static DensityKgPerM3 KgPerM3(Fraction number) => KgPerM3(number.Value);

    /// <summary>This density in kilograms per cubic meter.</summary>
    public Fraction KgPerM3() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    public static DensityKgPerM3 operator +(DensityKgPerM3 a, DensityKgPerM3 b) => KgPerM3(a.Value + b.Value);
    public static DensityKgPerM3 operator -(DensityKgPerM3 a, DensityKgPerM3 b) => KgPerM3(a.Value - b.Value);
    public static DensityKgPerM3 operator *(DensityKgPerM3 a, Fraction factor) => KgPerM3(a.Value * factor.Value);
    public static DensityKgPerM3 operator *(Fraction factor, DensityKgPerM3 a) => a * factor;
    public static DensityKgPerM3 operator /(DensityKgPerM3 a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide density by zero.");
        return KgPerM3(a.Value / divisor.Value);
    }
    public static Fraction operator /(DensityKgPerM3 a, DensityKgPerM3 b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero density.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Density ratio must be finite."));
    }
    /// <summary>Specific weight rho * g from bulk density and gravitational acceleration.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificWeightNPerM3 operator *(DensityKgPerM3 density, AccelerationMps2 acceleration)
        => SpecificWeightNPerM3.NPerM3(density.Value * acceleration.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificWeightNPerM3 operator *(AccelerationMps2 acceleration, DensityKgPerM3 density)
        => density * acceleration;
    public static DensityKgPerM3 Min(DensityKgPerM3 a, DensityKgPerM3 b) => a.Value <= b.Value ? a : b;
    public static DensityKgPerM3 Max(DensityKgPerM3 a, DensityKgPerM3 b) => a.Value >= b.Value ? a : b;
    public DensityKgPerM3 LimitTo(DensityKgPerM3 low, DensityKgPerM3 high) => Min(high, Max(low, this));

    public static bool operator ==(DensityKgPerM3 a, DensityKgPerM3 b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(DensityKgPerM3 a, DensityKgPerM3 b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(DensityKgPerM3 a, DensityKgPerM3 b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(DensityKgPerM3 a, DensityKgPerM3 b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(DensityKgPerM3 a, DensityKgPerM3 b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(DensityKgPerM3 a, DensityKgPerM3 b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(DensityKgPerM3 other) => this == other;
    public override bool Equals(object? obj) => obj is DensityKgPerM3 d && this == d;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(DensityKgPerM3 other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} kg/m^3");
}

/// <summary>Plane angle in radians (yaw, heading, obstacle orientation, azimuth, slope angle).</summary>
[Unit]
public readonly struct AngleRad : IEquatable<AngleRad>, IComparable<AngleRad>, IFormattable
{
    internal double Value { get; }
    private AngleRad(double value) => Value = value;

    public static AngleRad Zero { get; } = new(0.0);
    public static AngleRad Pi { get; } = new(Math.PI);
    public static AngleRad TwoPi { get; } = new(2.0 * Math.PI);

    public static AngleRad Radians(double radians)
        => new(UnitMath.RequireFinite(radians, nameof(radians), "Angle must be finite."));

    public static AngleRad Radians(Fraction number) => Radians(number.Value);

    public static AngleRad Degrees(double degrees)
        => new(UnitMath.RequireFinite(degrees, nameof(degrees), "Angle must be finite.") * (Math.PI / 180.0));

    public static AngleRad Degrees(Fraction number) => Degrees(number.Value);

    /// <summary>This angle in radians.</summary>
    public Fraction Radians() => Fraction.Of(Value);

    /// <summary>This angle in degrees.</summary>
    public Fraction Degrees() => Fraction.Of(Value * (180.0 / Math.PI));

    public Fraction Sin() => Fraction.Of(Math.Sin(Value));
    public Fraction Cos() => Fraction.Of(Math.Cos(Value));
    public Fraction Tan() => Fraction.Of(Math.Tan(Value));
    public static AngleRad Atan(Fraction slope) => Radians(Math.Atan(slope.Value));
    public static AngleRad Atan2(Fraction y, Fraction x) => Radians(Math.Atan2(y.Value, x.Value));
    public AngleRad Abs() => new(Math.Abs(Value));
    public bool IsFinite() => double.IsFinite(Value);

    /// <summary>Wraps this angle into the half-open interval <c>[0, 2*pi)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AngleRad Wrap0To2Pi()
    {
        const double twoPi = 2.0 * Math.PI;
        double wrapped = UnitMath.RequireFinite(Value, nameof(Value), "Angle must be finite.") % twoPi;
        if (wrapped < 0.0) wrapped += twoPi;
        if (wrapped >= twoPi) wrapped = 0.0;
        return new(wrapped);
    }

    public static AngleRad operator +(AngleRad a, AngleRad b) => Radians(a.Value + b.Value);
    public static AngleRad operator -(AngleRad a, AngleRad b) => Radians(a.Value - b.Value);
    public static AngleRad operator -(AngleRad a) => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Angle must be finite."));
    public static AngleRad operator *(AngleRad a, Fraction factor) => Radians(a.Value * factor.Value);
    public static AngleRad operator *(Fraction factor, AngleRad a) => a * factor;
    public static AngleRad operator /(AngleRad a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide angle by zero.");
        return Radians(a.Value / divisor.Value);
    }
    public static Fraction operator /(AngleRad a, AngleRad b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero angle.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Angle ratio must be finite."));
    }
    public static AngleRad Min(AngleRad a, AngleRad b) => a.Value <= b.Value ? a : b;
    public static AngleRad Max(AngleRad a, AngleRad b) => a.Value >= b.Value ? a : b;
    public AngleRad LimitTo(AngleRad low, AngleRad high) => Min(high, Max(low, this));

    public static bool operator ==(AngleRad a, AngleRad b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(AngleRad a, AngleRad b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(AngleRad a, AngleRad b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(AngleRad a, AngleRad b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(AngleRad a, AngleRad b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(AngleRad a, AngleRad b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(AngleRad other) => this == other;
    public override bool Equals(object? obj) => obj is AngleRad a && this == a;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(AngleRad other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} rad");
}

/// <summary>Liquid-equivalent precipitation rate in millimeters per hour (mm/h).</summary>
[Unit]
public readonly struct PrecipRateMmPerHour : IEquatable<PrecipRateMmPerHour>, IComparable<PrecipRateMmPerHour>, IFormattable
{
    internal double Value { get; }
    private PrecipRateMmPerHour(double value) => Value = value;

    public static PrecipRateMmPerHour Zero { get; } = new(0.0);

    public static PrecipRateMmPerHour MmPerHour(double mmPerHour)
        => new(UnitMath.RequireNonNegative(mmPerHour, nameof(mmPerHour), "Precipitation rate must be finite and non-negative."));

    public static PrecipRateMmPerHour MmPerHour(Fraction number) => MmPerHour(number.Value);

    /// <summary>This precipitation rate in millimeters per hour.</summary>
    public Fraction MmPerHour() => Fraction.Of(Value);

    /// <summary>Liquid-equivalent water depth accumulated over <paramref name="duration"/>.</summary>
    public Meter WaterEquivalentOver(Second duration)
        => Meter.FromRaw(UnitMath.RequireFinite((Value * 0.001 / 3600.0) * duration.Value, nameof(duration), "Accumulated water depth must be finite."));

    public bool IsFinite() => double.IsFinite(Value);

    public static PrecipRateMmPerHour operator +(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => MmPerHour(a.Value + b.Value);
    public static PrecipRateMmPerHour operator -(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => MmPerHour(a.Value - b.Value);
    public static PrecipRateMmPerHour operator *(PrecipRateMmPerHour a, Fraction factor) => MmPerHour(a.Value * factor.Value);
    public static PrecipRateMmPerHour operator *(Fraction scale, PrecipRateMmPerHour value) => value * scale;
    public static PrecipRateMmPerHour operator /(PrecipRateMmPerHour a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide precipitation rate by zero.");
        return MmPerHour(a.Value / divisor.Value);
    }
    public static Fraction operator /(PrecipRateMmPerHour a, PrecipRateMmPerHour b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero precipitation rate.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Precipitation rate ratio must be finite."));
    }
    public static PrecipRateMmPerHour Min(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => a.Value <= b.Value ? a : b;
    public static PrecipRateMmPerHour Max(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => a.Value >= b.Value ? a : b;
    public PrecipRateMmPerHour LimitTo(PrecipRateMmPerHour low, PrecipRateMmPerHour high) => Min(high, Max(low, this));

    public static bool operator ==(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(PrecipRateMmPerHour a, PrecipRateMmPerHour b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(PrecipRateMmPerHour other) => this == other;
    public override bool Equals(object? obj) => obj is PrecipRateMmPerHour r && this == r;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(PrecipRateMmPerHour other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##} mm/h");
}

/// <summary>Radiative irradiance in watts per square meter (W/m^2).</summary>
[Unit]
public readonly struct IrradianceWPerM2 : IEquatable<IrradianceWPerM2>, IComparable<IrradianceWPerM2>, IFormattable
{
    internal double Value { get; }
    private IrradianceWPerM2(double value) => Value = value;

    public static IrradianceWPerM2 Zero { get; } = new(0.0);

    public static IrradianceWPerM2 WPerM2(double wattsPerM2)
        => new(UnitMath.RequireNonNegative(wattsPerM2, nameof(wattsPerM2), "Irradiance must be finite and non-negative."));

    public static IrradianceWPerM2 WPerM2(Fraction number) => WPerM2(number.Value);

    /// <summary>This irradiance in watts per square meter.</summary>
    public Fraction WPerM2() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    public static IrradianceWPerM2 operator +(IrradianceWPerM2 a, IrradianceWPerM2 b) => WPerM2(a.Value + b.Value);
    public static IrradianceWPerM2 operator -(IrradianceWPerM2 a, IrradianceWPerM2 b) => WPerM2(a.Value - b.Value);
    public static IrradianceWPerM2 operator *(IrradianceWPerM2 a, Fraction factor) => WPerM2(a.Value * factor.Value);
    public static IrradianceWPerM2 operator *(Fraction scale, IrradianceWPerM2 value) => value * scale;
    public static IrradianceWPerM2 operator /(IrradianceWPerM2 a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide irradiance by zero.");
        return WPerM2(a.Value / divisor.Value);
    }
    public static Fraction operator /(IrradianceWPerM2 a, IrradianceWPerM2 b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero irradiance.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Irradiance ratio must be finite."));
    }
    public static IrradianceWPerM2 Min(IrradianceWPerM2 a, IrradianceWPerM2 b) => a.Value <= b.Value ? a : b;
    public static IrradianceWPerM2 Max(IrradianceWPerM2 a, IrradianceWPerM2 b) => a.Value >= b.Value ? a : b;
    public IrradianceWPerM2 LimitTo(IrradianceWPerM2 low, IrradianceWPerM2 high) => Min(high, Max(low, this));

    public static bool operator ==(IrradianceWPerM2 a, IrradianceWPerM2 b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(IrradianceWPerM2 a, IrradianceWPerM2 b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(IrradianceWPerM2 a, IrradianceWPerM2 b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(IrradianceWPerM2 a, IrradianceWPerM2 b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(IrradianceWPerM2 a, IrradianceWPerM2 b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(IrradianceWPerM2 a, IrradianceWPerM2 b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(IrradianceWPerM2 other) => this == other;
    public override bool Equals(object? obj) => obj is IrradianceWPerM2 w && this == w;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(IrradianceWPerM2 other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} W/m^2");
}

/// <summary>Particle number concentration per cubic meter (m^-3).</summary>
[Unit]
public readonly struct NumberDensityPerM3 : IEquatable<NumberDensityPerM3>, IComparable<NumberDensityPerM3>, IFormattable
{
    internal double Value { get; }
    private NumberDensityPerM3(double value) => Value = value;

    public static NumberDensityPerM3 Zero { get; } = new(0.0);

    public static NumberDensityPerM3 PerM3(double countPerM3)
        => new(UnitMath.RequireNonNegative(countPerM3, nameof(countPerM3), "Number density must be finite and non-negative."));

    public static NumberDensityPerM3 PerM3(Fraction number) => PerM3(number.Value);

    /// <summary>This particle concentration per cubic meter.</summary>
    public Fraction PerM3() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    public static NumberDensityPerM3 operator +(NumberDensityPerM3 a, NumberDensityPerM3 b) => PerM3(a.Value + b.Value);
    public static NumberDensityPerM3 operator -(NumberDensityPerM3 a, NumberDensityPerM3 b) => PerM3(a.Value - b.Value);
    public static NumberDensityPerM3 operator *(NumberDensityPerM3 a, Fraction factor) => PerM3(a.Value * factor.Value);
    public static NumberDensityPerM3 operator *(Fraction factor, NumberDensityPerM3 a) => a * factor;
    public static NumberDensityPerM3 operator /(NumberDensityPerM3 a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide number density by zero.");
        return PerM3(a.Value / divisor.Value);
    }
    public static Fraction operator /(NumberDensityPerM3 a, NumberDensityPerM3 b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero number density.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Number density ratio must be finite."));
    }
    public static NumberDensityPerM3 Min(NumberDensityPerM3 a, NumberDensityPerM3 b) => a.Value <= b.Value ? a : b;
    public static NumberDensityPerM3 Max(NumberDensityPerM3 a, NumberDensityPerM3 b) => a.Value >= b.Value ? a : b;
    public NumberDensityPerM3 LimitTo(NumberDensityPerM3 low, NumberDensityPerM3 high) => Min(high, Max(low, this));

    public static bool operator ==(NumberDensityPerM3 a, NumberDensityPerM3 b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(NumberDensityPerM3 a, NumberDensityPerM3 b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(NumberDensityPerM3 a, NumberDensityPerM3 b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(NumberDensityPerM3 a, NumberDensityPerM3 b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(NumberDensityPerM3 a, NumberDensityPerM3 b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(NumberDensityPerM3 a, NumberDensityPerM3 b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(NumberDensityPerM3 other) => this == other;
    public override bool Equals(object? obj) => obj is NumberDensityPerM3 n && this == n;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(NumberDensityPerM3 other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} /m^3");
}

/// <summary>Optical extinction coefficient per meter (m^-1).</summary>
[Unit]
public readonly struct ExtinctionPerMeter : IEquatable<ExtinctionPerMeter>, IComparable<ExtinctionPerMeter>, IFormattable
{
    internal double Value { get; }
    private ExtinctionPerMeter(double value) => Value = value;

    public static ExtinctionPerMeter Zero { get; } = new(0.0);

    public static ExtinctionPerMeter PerMeter(double perMeter)
        => new(UnitMath.RequireNonNegative(perMeter, nameof(perMeter), "Extinction coefficient must be finite and non-negative."));

    public static ExtinctionPerMeter PerMeter(Fraction number) => PerMeter(number.Value);

    /// <summary>This extinction coefficient per meter.</summary>
    public Fraction PerMeter() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    public static ExtinctionPerMeter operator +(ExtinctionPerMeter a, ExtinctionPerMeter b) => PerMeter(a.Value + b.Value);
    public static ExtinctionPerMeter operator -(ExtinctionPerMeter a, ExtinctionPerMeter b) => PerMeter(a.Value - b.Value);
    public static ExtinctionPerMeter operator *(ExtinctionPerMeter a, Fraction factor) => PerMeter(a.Value * factor.Value);
    public static ExtinctionPerMeter operator *(Fraction factor, ExtinctionPerMeter a) => a * factor;
    public static ExtinctionPerMeter operator /(ExtinctionPerMeter a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide extinction coefficient by zero.");
        return PerMeter(a.Value / divisor.Value);
    }
    public static Fraction operator /(ExtinctionPerMeter a, ExtinctionPerMeter b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero extinction coefficient.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Extinction ratio must be finite."));
    }
    public static Meter operator /(Fraction opticalDepth, ExtinctionPerMeter extinction)
    {
        double tau = UnitMath.RequireFinite(opticalDepth.Value, nameof(opticalDepth), "Optical depth must be finite.");
        UnitMath.RequirePositiveDivisor(extinction.Value, "Cannot divide optical depth by zero extinction.");
        return Meter.FromRaw(UnitMath.RequireFinite(tau / extinction.Value, nameof(extinction), "Visibility must be finite."));
    }
    public static ExtinctionPerMeter Min(ExtinctionPerMeter a, ExtinctionPerMeter b) => a.Value <= b.Value ? a : b;
    public static ExtinctionPerMeter Max(ExtinctionPerMeter a, ExtinctionPerMeter b) => a.Value >= b.Value ? a : b;
    public ExtinctionPerMeter LimitTo(ExtinctionPerMeter low, ExtinctionPerMeter high) => Min(high, Max(low, this));

    public static bool operator ==(ExtinctionPerMeter a, ExtinctionPerMeter b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(ExtinctionPerMeter a, ExtinctionPerMeter b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(ExtinctionPerMeter a, ExtinctionPerMeter b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(ExtinctionPerMeter a, ExtinctionPerMeter b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(ExtinctionPerMeter a, ExtinctionPerMeter b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(ExtinctionPerMeter a, ExtinctionPerMeter b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(ExtinctionPerMeter other) => this == other;
    public override bool Equals(object? obj) => obj is ExtinctionPerMeter e && this == e;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(ExtinctionPerMeter other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.####} /m");
}

/// <summary>Signed vertical temperature lapse rate in degrees Celsius per meter (C/m).</summary>
[Unit]
public readonly struct TempLapseCPerMeter : IEquatable<TempLapseCPerMeter>, IComparable<TempLapseCPerMeter>, IFormattable
{
    internal double Value { get; }
    private TempLapseCPerMeter(double value) => Value = value;

    public static TempLapseCPerMeter Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempLapseCPerMeter CPerMeter(double cPerMeter)
        => new(UnitMath.RequireFinite(cPerMeter, nameof(cPerMeter), "Temperature lapse rate must be finite."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempLapseCPerMeter CPerMeter(Fraction number) => CPerMeter(number.Value);

    /// <summary>Constructs a vertical temperature lapse rate from degrees Celsius per kilometer (C/km).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempLapseCPerMeter FromCPerKm(double cPerKm)
        => CPerMeter(UnitMath.RequireFinite(cPerKm, nameof(cPerKm), "Temperature lapse rate must be finite.") * 0.001);

    /// <summary>Constructs a vertical temperature lapse rate from degrees Celsius per kilometer (C/km).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempLapseCPerMeter FromCPerKm(Fraction number) => FromCPerKm(number.Value);

    /// <summary>This lapse rate in degrees Celsius per meter.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction CPerMeter() => Fraction.Of(Value);

    /// <summary>This lapse rate in degrees Celsius per kilometer (C/km).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction CPerKm() => Fraction.Of(Value * 1000.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TempLapseCPerMeter Abs() => new(Math.Abs(Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempLapseCPerMeter operator +(TempLapseCPerMeter a, TempLapseCPerMeter b) => CPerMeter(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempLapseCPerMeter operator -(TempLapseCPerMeter a, TempLapseCPerMeter b) => CPerMeter(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempLapseCPerMeter operator -(TempLapseCPerMeter a) => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Temperature lapse rate must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempLapseCPerMeter operator *(TempLapseCPerMeter a, Fraction factor) => CPerMeter(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempLapseCPerMeter operator *(Fraction factor, TempLapseCPerMeter a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempLapseCPerMeter operator /(TempLapseCPerMeter a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide temperature lapse rate by zero.");
        return CPerMeter(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(TempLapseCPerMeter a, TempLapseCPerMeter b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero temperature lapse rate.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Lapse rate ratio must be finite."));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempDeltaC operator *(TempLapseCPerMeter lapse, Meter elevationDelta)
        => TempDeltaC.DeltaC(lapse.Value * elevationDelta.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TempDeltaC operator *(Meter elevationDelta, TempLapseCPerMeter lapse) => lapse * elevationDelta;

    public static TempLapseCPerMeter Min(TempLapseCPerMeter a, TempLapseCPerMeter b) => a.Value <= b.Value ? a : b;
    public static TempLapseCPerMeter Max(TempLapseCPerMeter a, TempLapseCPerMeter b) => a.Value >= b.Value ? a : b;
    public TempLapseCPerMeter LimitTo(TempLapseCPerMeter low, TempLapseCPerMeter high) => Min(high, Max(low, this));

    public static bool operator ==(TempLapseCPerMeter a, TempLapseCPerMeter b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(TempLapseCPerMeter a, TempLapseCPerMeter b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(TempLapseCPerMeter a, TempLapseCPerMeter b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(TempLapseCPerMeter a, TempLapseCPerMeter b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(TempLapseCPerMeter a, TempLapseCPerMeter b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(TempLapseCPerMeter a, TempLapseCPerMeter b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(TempLapseCPerMeter other) => this == other;
    public override bool Equals(object? obj) => obj is TempLapseCPerMeter r && this == r;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(TempLapseCPerMeter other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#####} °C/m");
}

/// <summary>Electrical peak current magnitude in kiloamperes (kA), used for lightning strikes.</summary>
[Unit]
public readonly struct CurrentKiloAmps : IEquatable<CurrentKiloAmps>, IComparable<CurrentKiloAmps>, IFormattable
{
    internal double Value { get; }
    private CurrentKiloAmps(double value) => Value = value;

    public static CurrentKiloAmps Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurrentKiloAmps KiloAmps(double kiloAmps)
        => new(UnitMath.RequireNonNegative(kiloAmps, nameof(kiloAmps), "Peak current must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurrentKiloAmps KiloAmps(Fraction number) => KiloAmps(number.Value);

    /// <summary>This current magnitude in kiloamperes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction KiloAmps() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurrentKiloAmps operator +(CurrentKiloAmps a, CurrentKiloAmps b) => KiloAmps(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurrentKiloAmps operator -(CurrentKiloAmps a, CurrentKiloAmps b) => KiloAmps(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurrentKiloAmps operator *(CurrentKiloAmps a, Fraction factor) => KiloAmps(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurrentKiloAmps operator *(Fraction factor, CurrentKiloAmps a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurrentKiloAmps operator /(CurrentKiloAmps a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide peak current by zero.");
        return KiloAmps(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(CurrentKiloAmps a, CurrentKiloAmps b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero peak current.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Current ratio must be finite."));
    }

    public static CurrentKiloAmps Min(CurrentKiloAmps a, CurrentKiloAmps b) => a.Value <= b.Value ? a : b;
    public static CurrentKiloAmps Max(CurrentKiloAmps a, CurrentKiloAmps b) => a.Value >= b.Value ? a : b;
    public CurrentKiloAmps LimitTo(CurrentKiloAmps low, CurrentKiloAmps high) => Min(high, Max(low, this));

    public static bool operator ==(CurrentKiloAmps a, CurrentKiloAmps b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(CurrentKiloAmps a, CurrentKiloAmps b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(CurrentKiloAmps a, CurrentKiloAmps b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(CurrentKiloAmps a, CurrentKiloAmps b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(CurrentKiloAmps a, CurrentKiloAmps b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(CurrentKiloAmps a, CurrentKiloAmps b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(CurrentKiloAmps other) => this == other;
    public override bool Equals(object? obj) => obj is CurrentKiloAmps c && this == c;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(CurrentKiloAmps other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} kA");
}

/// <summary>Cloud-to-ground lightning flash density rate in flashes per square kilometer per hour (flashes/km^2/h).</summary>
[Unit]
public readonly struct FlashDensityPerKm2PerHour : IEquatable<FlashDensityPerKm2PerHour>, IComparable<FlashDensityPerKm2PerHour>, IFormattable
{
    internal double Value { get; }
    private FlashDensityPerKm2PerHour(double value) => Value = value;

    public static FlashDensityPerKm2PerHour Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerHour PerKm2PerHour(double flashesPerKm2PerHour)
        => new(UnitMath.RequireNonNegative(flashesPerKm2PerHour, nameof(flashesPerKm2PerHour), "Flash density must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerHour PerKm2PerHour(Fraction number) => PerKm2PerHour(number.Value);

    /// <summary>This flash density in flashes per square kilometer per hour.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction PerKm2PerHour() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerHour operator +(FlashDensityPerKm2PerHour a, FlashDensityPerKm2PerHour b) => PerKm2PerHour(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerHour operator -(FlashDensityPerKm2PerHour a, FlashDensityPerKm2PerHour b) => PerKm2PerHour(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerHour operator *(FlashDensityPerKm2PerHour a, Fraction factor) => PerKm2PerHour(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerHour operator *(Fraction factor, FlashDensityPerKm2PerHour a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerHour operator /(FlashDensityPerKm2PerHour a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide flash density by zero.");
        return PerKm2PerHour(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(FlashDensityPerKm2PerHour a, FlashDensityPerKm2PerHour b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero flash density.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Flash density ratio must be finite."));
    }

    public static FlashDensityPerKm2PerHour Min(FlashDensityPerKm2PerHour a, FlashDensityPerKm2PerHour b) => a.Value <= b.Value ? a : b;
    public static FlashDensityPerKm2PerHour Max(FlashDensityPerKm2PerHour a, FlashDensityPerKm2PerHour b) => a.Value >= b.Value ? a : b;
    public FlashDensityPerKm2PerHour LimitTo(FlashDensityPerKm2PerHour low, FlashDensityPerKm2PerHour high) => Min(high, Max(low, this));

    public static bool operator ==(FlashDensityPerKm2PerHour a, FlashDensityPerKm2PerHour b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(FlashDensityPerKm2PerHour a, FlashDensityPerKm2PerHour b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(FlashDensityPerKm2PerHour a, FlashDensityPerKm2PerHour b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(FlashDensityPerKm2PerHour a, FlashDensityPerKm2PerHour b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(FlashDensityPerKm2PerHour a, FlashDensityPerKm2PerHour b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(FlashDensityPerKm2PerHour a, FlashDensityPerKm2PerHour b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(FlashDensityPerKm2PerHour other) => this == other;
    public override bool Equals(object? obj) => obj is FlashDensityPerKm2PerHour f && this == f;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(FlashDensityPerKm2PerHour other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} /km^2/h");
}

/// <summary>Cloud-to-ground lightning flash density rate in flashes per square kilometer per year (flashes/km^2/yr).</summary>
[Unit]
public readonly struct FlashDensityPerKm2PerYear : IEquatable<FlashDensityPerKm2PerYear>, IComparable<FlashDensityPerKm2PerYear>, IFormattable
{
    internal double Value { get; }
    private FlashDensityPerKm2PerYear(double value) => Value = value;

    public static FlashDensityPerKm2PerYear Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerYear PerKm2PerYear(double flashesPerKm2PerYear)
        => new(UnitMath.RequireNonNegative(flashesPerKm2PerYear, nameof(flashesPerKm2PerYear), "Annual flash density must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerYear PerKm2PerYear(Fraction number) => PerKm2PerYear(number.Value);

    /// <summary>This flash density in flashes per square kilometer per year.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction PerKm2PerYear() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerYear operator +(FlashDensityPerKm2PerYear a, FlashDensityPerKm2PerYear b) => PerKm2PerYear(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerYear operator -(FlashDensityPerKm2PerYear a, FlashDensityPerKm2PerYear b) => PerKm2PerYear(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerYear operator *(FlashDensityPerKm2PerYear a, Fraction factor) => PerKm2PerYear(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerYear operator *(Fraction factor, FlashDensityPerKm2PerYear a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerYear operator /(FlashDensityPerKm2PerYear a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide annual flash density by zero.");
        return PerKm2PerYear(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(FlashDensityPerKm2PerYear a, FlashDensityPerKm2PerYear b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero annual flash density.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Annual flash density ratio must be finite."));
    }

    public static FlashDensityPerKm2PerYear Min(FlashDensityPerKm2PerYear a, FlashDensityPerKm2PerYear b) => a.Value <= b.Value ? a : b;
    public static FlashDensityPerKm2PerYear Max(FlashDensityPerKm2PerYear a, FlashDensityPerKm2PerYear b) => a.Value >= b.Value ? a : b;
    public FlashDensityPerKm2PerYear LimitTo(FlashDensityPerKm2PerYear low, FlashDensityPerKm2PerYear high) => Min(high, Max(low, this));

    public static bool operator ==(FlashDensityPerKm2PerYear a, FlashDensityPerKm2PerYear b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(FlashDensityPerKm2PerYear a, FlashDensityPerKm2PerYear b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(FlashDensityPerKm2PerYear a, FlashDensityPerKm2PerYear b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(FlashDensityPerKm2PerYear a, FlashDensityPerKm2PerYear b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(FlashDensityPerKm2PerYear a, FlashDensityPerKm2PerYear b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(FlashDensityPerKm2PerYear a, FlashDensityPerKm2PerYear b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(FlashDensityPerKm2PerYear other) => this == other;
    public override bool Equals(object? obj) => obj is FlashDensityPerKm2PerYear f && this == f;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(FlashDensityPerKm2PerYear other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} /km^2/yr");
}

/// <summary>Cloud-to-ground lightning flash density rate in flashes per square kilometer per second (flashes/km^2/s).
/// Uses exact IEEE-754 comparisons so small per-second flash rates do not underflow to zero.</summary>
[Unit]
public readonly struct FlashDensityPerKm2PerSec : IEquatable<FlashDensityPerKm2PerSec>, IComparable<FlashDensityPerKm2PerSec>, IFormattable
{
    internal double Value { get; }
    private FlashDensityPerKm2PerSec(double value) => Value = value;

    public static FlashDensityPerKm2PerSec Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerSec PerKm2PerSec(double flashesPerKm2PerSec)
        => new(UnitMath.RequireNonNegativeExact(flashesPerKm2PerSec, nameof(flashesPerKm2PerSec), "Per-second flash density must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerSec PerKm2PerSec(Fraction number) => PerKm2PerSec(number.Value);

    /// <summary>This flash density in flashes per square kilometer per second.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction PerKm2PerSec() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerSec operator +(FlashDensityPerKm2PerSec a, FlashDensityPerKm2PerSec b) => PerKm2PerSec(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerSec operator -(FlashDensityPerKm2PerSec a, FlashDensityPerKm2PerSec b) => PerKm2PerSec(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerSec operator *(FlashDensityPerKm2PerSec a, Fraction factor) => PerKm2PerSec(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerSec operator *(Fraction factor, FlashDensityPerKm2PerSec a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FlashDensityPerKm2PerSec operator /(FlashDensityPerKm2PerSec a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide per-second flash density by zero.");
        return PerKm2PerSec(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(FlashDensityPerKm2PerSec a, FlashDensityPerKm2PerSec b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero per-second flash density.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Per-second flash density ratio must be finite."));
    }

    public static FlashDensityPerKm2PerSec Min(FlashDensityPerKm2PerSec a, FlashDensityPerKm2PerSec b) => a.Value <= b.Value ? a : b;
    public static FlashDensityPerKm2PerSec Max(FlashDensityPerKm2PerSec a, FlashDensityPerKm2PerSec b) => a.Value >= b.Value ? a : b;
    public FlashDensityPerKm2PerSec LimitTo(FlashDensityPerKm2PerSec low, FlashDensityPerKm2PerSec high) => Min(high, Max(low, this));

    public static bool operator ==(FlashDensityPerKm2PerSec a, FlashDensityPerKm2PerSec b) => a.Value == b.Value;
    public static bool operator !=(FlashDensityPerKm2PerSec a, FlashDensityPerKm2PerSec b) => a.Value != b.Value;
    public static bool operator <(FlashDensityPerKm2PerSec a, FlashDensityPerKm2PerSec b) => a.Value < b.Value;
    public static bool operator >(FlashDensityPerKm2PerSec a, FlashDensityPerKm2PerSec b) => a.Value > b.Value;
    public static bool operator <=(FlashDensityPerKm2PerSec a, FlashDensityPerKm2PerSec b) => a.Value <= b.Value;
    public static bool operator >=(FlashDensityPerKm2PerSec a, FlashDensityPerKm2PerSec b) => a.Value >= b.Value;
    public bool Equals(FlashDensityPerKm2PerSec other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is FlashDensityPerKm2PerSec f && Value == f.Value;
    public override int GetHashCode() => (Value == 0.0 ? 0.0 : Value).GetHashCode();
    public int CompareTo(FlashDensityPerKm2PerSec other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##########} /km^2/s");
}

/// <summary>Temperature-index snowmelt factor in meters per second per degree Celsius (m/(s*C)).
/// Uses exact IEEE-754 comparisons so small per-second snowmelt factors do not underflow to zero.</summary>
[Unit]
public readonly struct SnowMeltTempFactorMpsPerC : IEquatable<SnowMeltTempFactorMpsPerC>, IComparable<SnowMeltTempFactorMpsPerC>, IFormattable
{
    private const double MmPerDayToMpsDivisor = 86_400_000.0;

    internal double Value { get; }
    private SnowMeltTempFactorMpsPerC(double value) => Value = value;

    public static SnowMeltTempFactorMpsPerC Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltTempFactorMpsPerC MpsPerC(double mpsPerC)
        => new(UnitMath.RequireNonNegativeExact(mpsPerC, nameof(mpsPerC), "Snowmelt temperature factor must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltTempFactorMpsPerC MpsPerC(Fraction number) => MpsPerC(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltTempFactorMpsPerC FromMmPerDayPerC(double mmPerDayPerC)
        => MpsPerC(UnitMath.RequireNonNegativeExact(mmPerDayPerC, nameof(mmPerDayPerC), "Snowmelt temperature factor must be finite and non-negative.") / MmPerDayToMpsDivisor);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltTempFactorMpsPerC FromMmPerDayPerC(Fraction number) => FromMmPerDayPerC(number.Value);

    /// <summary>This snowmelt factor in m/(s*C).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction MpsPerC() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltTempFactorMpsPerC operator +(SnowMeltTempFactorMpsPerC a, SnowMeltTempFactorMpsPerC b) => MpsPerC(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltTempFactorMpsPerC operator -(SnowMeltTempFactorMpsPerC a, SnowMeltTempFactorMpsPerC b) => MpsPerC(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltTempFactorMpsPerC operator *(SnowMeltTempFactorMpsPerC a, Fraction factor) => MpsPerC(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltTempFactorMpsPerC operator *(Fraction factor, SnowMeltTempFactorMpsPerC a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltTempFactorMpsPerC operator /(SnowMeltTempFactorMpsPerC a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide snowmelt temperature factor by zero.");
        return MpsPerC(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(SnowMeltTempFactorMpsPerC a, SnowMeltTempFactorMpsPerC b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero snowmelt temperature factor.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Snowmelt factor ratio must be finite."));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator *(SnowMeltTempFactorMpsPerC factor, TempDeltaC deltaC)
        => SpeedMps.Mps(UnitMath.RequireFinite(factor.Value * deltaC.Value, nameof(deltaC), "Snowmelt rate must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator *(TempDeltaC deltaC, SnowMeltTempFactorMpsPerC factor) => factor * deltaC;

    public static SnowMeltTempFactorMpsPerC Min(SnowMeltTempFactorMpsPerC a, SnowMeltTempFactorMpsPerC b) => a.Value <= b.Value ? a : b;
    public static SnowMeltTempFactorMpsPerC Max(SnowMeltTempFactorMpsPerC a, SnowMeltTempFactorMpsPerC b) => a.Value >= b.Value ? a : b;
    public SnowMeltTempFactorMpsPerC LimitTo(SnowMeltTempFactorMpsPerC low, SnowMeltTempFactorMpsPerC high) => Min(high, Max(low, this));

    public static bool operator ==(SnowMeltTempFactorMpsPerC a, SnowMeltTempFactorMpsPerC b) => a.Value == b.Value;
    public static bool operator !=(SnowMeltTempFactorMpsPerC a, SnowMeltTempFactorMpsPerC b) => a.Value != b.Value;
    public static bool operator <(SnowMeltTempFactorMpsPerC a, SnowMeltTempFactorMpsPerC b) => a.Value < b.Value;
    public static bool operator >(SnowMeltTempFactorMpsPerC a, SnowMeltTempFactorMpsPerC b) => a.Value > b.Value;
    public static bool operator <=(SnowMeltTempFactorMpsPerC a, SnowMeltTempFactorMpsPerC b) => a.Value <= b.Value;
    public static bool operator >=(SnowMeltTempFactorMpsPerC a, SnowMeltTempFactorMpsPerC b) => a.Value >= b.Value;
    public bool Equals(SnowMeltTempFactorMpsPerC other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is SnowMeltTempFactorMpsPerC m && Value == m.Value;
    public override int GetHashCode() => (Value == 0.0 ? 0.0 : Value).GetHashCode();
    public int CompareTo(SnowMeltTempFactorMpsPerC other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##########} m/(s*C)");
}

/// <summary>Shortwave radiation snowmelt coefficient in m/(s*C*(W/m^2)).
/// Uses exact IEEE-754 comparisons so small radiation melt coefficients (~1e-10) never underflow to zero.</summary>
[Unit]
public readonly struct SnowMeltRadFactorMpsPerCWm2 : IEquatable<SnowMeltRadFactorMpsPerCWm2>, IComparable<SnowMeltRadFactorMpsPerCWm2>, IFormattable
{
    private const double MmPerDayToMpsDivisor = 86_400_000.0;

    internal double Value { get; }
    private SnowMeltRadFactorMpsPerCWm2(double value) => Value = value;

    public static SnowMeltRadFactorMpsPerCWm2 Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltRadFactorMpsPerCWm2 MpsPerCWm2(double mpsPerCWm2)
        => new(UnitMath.RequireNonNegativeExact(mpsPerCWm2, nameof(mpsPerCWm2), "Snowmelt radiation factor must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltRadFactorMpsPerCWm2 MpsPerCWm2(Fraction number) => MpsPerCWm2(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltRadFactorMpsPerCWm2 FromMmPerDayPerCWm2(double mmPerDayPerCWm2)
        => MpsPerCWm2(UnitMath.RequireNonNegativeExact(mmPerDayPerCWm2, nameof(mmPerDayPerCWm2), "Snowmelt radiation factor must be finite and non-negative.") / MmPerDayToMpsDivisor);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltRadFactorMpsPerCWm2 FromMmPerDayPerCWm2(Fraction number) => FromMmPerDayPerCWm2(number.Value);

    /// <summary>This radiation snowmelt factor in m/(s*C*(W/m^2)).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction MpsPerCWm2() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltRadFactorMpsPerCWm2 operator +(SnowMeltRadFactorMpsPerCWm2 a, SnowMeltRadFactorMpsPerCWm2 b) => MpsPerCWm2(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltRadFactorMpsPerCWm2 operator -(SnowMeltRadFactorMpsPerCWm2 a, SnowMeltRadFactorMpsPerCWm2 b) => MpsPerCWm2(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltRadFactorMpsPerCWm2 operator *(SnowMeltRadFactorMpsPerCWm2 a, Fraction factor) => MpsPerCWm2(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltRadFactorMpsPerCWm2 operator *(Fraction factor, SnowMeltRadFactorMpsPerCWm2 a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltRadFactorMpsPerCWm2 operator /(SnowMeltRadFactorMpsPerCWm2 a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide snowmelt radiation factor by zero.");
        return MpsPerCWm2(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(SnowMeltRadFactorMpsPerCWm2 a, SnowMeltRadFactorMpsPerCWm2 b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero snowmelt radiation factor.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Snowmelt radiation factor ratio must be finite."));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltTempFactorMpsPerC operator *(SnowMeltRadFactorMpsPerCWm2 factor, IrradianceWPerM2 irradiance)
        => SnowMeltTempFactorMpsPerC.MpsPerC(UnitMath.RequireFinite(factor.Value * irradiance.Value, nameof(irradiance), "Radiative melt factor must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SnowMeltTempFactorMpsPerC operator *(IrradianceWPerM2 irradiance, SnowMeltRadFactorMpsPerCWm2 factor) => factor * irradiance;

    public static SnowMeltRadFactorMpsPerCWm2 Min(SnowMeltRadFactorMpsPerCWm2 a, SnowMeltRadFactorMpsPerCWm2 b) => a.Value <= b.Value ? a : b;
    public static SnowMeltRadFactorMpsPerCWm2 Max(SnowMeltRadFactorMpsPerCWm2 a, SnowMeltRadFactorMpsPerCWm2 b) => a.Value >= b.Value ? a : b;
    public SnowMeltRadFactorMpsPerCWm2 LimitTo(SnowMeltRadFactorMpsPerCWm2 low, SnowMeltRadFactorMpsPerCWm2 high) => Min(high, Max(low, this));

    public static bool operator ==(SnowMeltRadFactorMpsPerCWm2 a, SnowMeltRadFactorMpsPerCWm2 b) => a.Value == b.Value;
    public static bool operator !=(SnowMeltRadFactorMpsPerCWm2 a, SnowMeltRadFactorMpsPerCWm2 b) => a.Value != b.Value;
    public static bool operator <(SnowMeltRadFactorMpsPerCWm2 a, SnowMeltRadFactorMpsPerCWm2 b) => a.Value < b.Value;
    public static bool operator >(SnowMeltRadFactorMpsPerCWm2 a, SnowMeltRadFactorMpsPerCWm2 b) => a.Value > b.Value;
    public static bool operator <=(SnowMeltRadFactorMpsPerCWm2 a, SnowMeltRadFactorMpsPerCWm2 b) => a.Value <= b.Value;
    public static bool operator >=(SnowMeltRadFactorMpsPerCWm2 a, SnowMeltRadFactorMpsPerCWm2 b) => a.Value >= b.Value;
    public bool Equals(SnowMeltRadFactorMpsPerCWm2 other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is SnowMeltRadFactorMpsPerCWm2 m && Value == m.Value;
    public override int GetHashCode() => (Value == 0.0 ? 0.0 : Value).GetHashCode();
    public int CompareTo(SnowMeltRadFactorMpsPerCWm2 other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.############} m/(s*C*W/m^2)");
}

/// <summary>Aerodynamic snowpack sublimation rate coefficient in meters per second per kilopascal (m/(s*kPa)).
/// Uses exact IEEE-754 comparisons so small sublimation coefficients never underflow to zero.</summary>
[Unit]
public readonly struct SublimationRateCoeffMpsPerKpa : IEquatable<SublimationRateCoeffMpsPerKpa>, IComparable<SublimationRateCoeffMpsPerKpa>, IFormattable
{
    private const double MmPerDayToMpsDivisor = 86_400_000.0;

    internal double Value { get; }
    private SublimationRateCoeffMpsPerKpa(double value) => Value = value;

    public static SublimationRateCoeffMpsPerKpa Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SublimationRateCoeffMpsPerKpa MpsPerKpa(double mpsPerKpa)
        => new(UnitMath.RequireNonNegativeExact(mpsPerKpa, nameof(mpsPerKpa), "Sublimation rate coefficient must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SublimationRateCoeffMpsPerKpa MpsPerKpa(Fraction number) => MpsPerKpa(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SublimationRateCoeffMpsPerKpa FromMmPerDayPerKpa(double mmPerDayPerKpa)
        => MpsPerKpa(UnitMath.RequireNonNegativeExact(mmPerDayPerKpa, nameof(mmPerDayPerKpa), "Sublimation rate coefficient must be finite and non-negative.") / MmPerDayToMpsDivisor);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SublimationRateCoeffMpsPerKpa FromMmPerDayPerKpa(Fraction number) => FromMmPerDayPerKpa(number.Value);

    /// <summary>This sublimation coefficient in m/(s*kPa).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction MpsPerKpa() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SublimationRateCoeffMpsPerKpa operator +(SublimationRateCoeffMpsPerKpa a, SublimationRateCoeffMpsPerKpa b) => MpsPerKpa(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SublimationRateCoeffMpsPerKpa operator -(SublimationRateCoeffMpsPerKpa a, SublimationRateCoeffMpsPerKpa b) => MpsPerKpa(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SublimationRateCoeffMpsPerKpa operator *(SublimationRateCoeffMpsPerKpa a, Fraction factor) => MpsPerKpa(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SublimationRateCoeffMpsPerKpa operator *(Fraction factor, SublimationRateCoeffMpsPerKpa a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SublimationRateCoeffMpsPerKpa operator /(SublimationRateCoeffMpsPerKpa a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide sublimation coefficient by zero.");
        return MpsPerKpa(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(SublimationRateCoeffMpsPerKpa a, SublimationRateCoeffMpsPerKpa b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero sublimation coefficient.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Sublimation coefficient ratio must be finite."));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator *(SublimationRateCoeffMpsPerKpa coeff, PressureKpa vpd)
        => SpeedMps.Mps(UnitMath.RequireFinite(coeff.Value * vpd.Value, nameof(vpd), "Sublimation rate must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator *(PressureKpa vpd, SublimationRateCoeffMpsPerKpa coeff) => coeff * vpd;

    public static SublimationRateCoeffMpsPerKpa Min(SublimationRateCoeffMpsPerKpa a, SublimationRateCoeffMpsPerKpa b) => a.Value <= b.Value ? a : b;
    public static SublimationRateCoeffMpsPerKpa Max(SublimationRateCoeffMpsPerKpa a, SublimationRateCoeffMpsPerKpa b) => a.Value >= b.Value ? a : b;
    public SublimationRateCoeffMpsPerKpa LimitTo(SublimationRateCoeffMpsPerKpa low, SublimationRateCoeffMpsPerKpa high) => Min(high, Max(low, this));

    public static bool operator ==(SublimationRateCoeffMpsPerKpa a, SublimationRateCoeffMpsPerKpa b) => a.Value == b.Value;
    public static bool operator !=(SublimationRateCoeffMpsPerKpa a, SublimationRateCoeffMpsPerKpa b) => a.Value != b.Value;
    public static bool operator <(SublimationRateCoeffMpsPerKpa a, SublimationRateCoeffMpsPerKpa b) => a.Value < b.Value;
    public static bool operator >(SublimationRateCoeffMpsPerKpa a, SublimationRateCoeffMpsPerKpa b) => a.Value > b.Value;
    public static bool operator <=(SublimationRateCoeffMpsPerKpa a, SublimationRateCoeffMpsPerKpa b) => a.Value <= b.Value;
    public static bool operator >=(SublimationRateCoeffMpsPerKpa a, SublimationRateCoeffMpsPerKpa b) => a.Value >= b.Value;
    public bool Equals(SublimationRateCoeffMpsPerKpa other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is SublimationRateCoeffMpsPerKpa s && Value == s.Value;
    public override int GetHashCode() => (Value == 0.0 ? 0.0 : Value).GetHashCode();
    public int CompareTo(SublimationRateCoeffMpsPerKpa other) => Value.CompareTo(other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##########} m/(s*kPa)");
}

/// <summary>Volumetric latent heat of vaporization (rho_w * lambda_v) in joules per cubic meter (J/m^3).</summary>
[Unit]
public readonly struct VolumetricLatentHeatJPerM3 : IEquatable<VolumetricLatentHeatJPerM3>, IComparable<VolumetricLatentHeatJPerM3>, IFormattable
{
    internal double Value { get; }
    private VolumetricLatentHeatJPerM3(double value) => Value = value;

    public static VolumetricLatentHeatJPerM3 Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumetricLatentHeatJPerM3 JPerM3(double jPerM3)
        => new(UnitMath.RequireNonNegative(jPerM3, nameof(jPerM3), "Volumetric latent heat must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumetricLatentHeatJPerM3 JPerM3(Fraction number) => JPerM3(number.Value);

    /// <summary>This volumetric latent heat in J/m^3.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction JPerM3() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumetricLatentHeatJPerM3 operator +(VolumetricLatentHeatJPerM3 a, VolumetricLatentHeatJPerM3 b) => JPerM3(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumetricLatentHeatJPerM3 operator -(VolumetricLatentHeatJPerM3 a, VolumetricLatentHeatJPerM3 b) => JPerM3(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumetricLatentHeatJPerM3 operator *(VolumetricLatentHeatJPerM3 a, Fraction factor) => JPerM3(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumetricLatentHeatJPerM3 operator *(Fraction factor, VolumetricLatentHeatJPerM3 a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumetricLatentHeatJPerM3 operator /(VolumetricLatentHeatJPerM3 a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide volumetric latent heat by zero.");
        return JPerM3(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(VolumetricLatentHeatJPerM3 a, VolumetricLatentHeatJPerM3 b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero volumetric latent heat.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Volumetric latent heat ratio must be finite."));
    }
    /// <summary>Evaporative liquid-depth flux rate (m/s) from energy flux (W/m^2) divided by volumetric latent heat (J/m^3).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator /(IrradianceWPerM2 flux, VolumetricLatentHeatJPerM3 latentHeat)
    {
        UnitMath.RequirePositiveDivisor(latentHeat.Value, "Cannot divide irradiance by non-positive volumetric latent heat.");
        return SpeedMps.Mps(UnitMath.RequireFinite(flux.Value / latentHeat.Value, nameof(latentHeat), "Evaporation rate must be finite."));
    }

    public static VolumetricLatentHeatJPerM3 Min(VolumetricLatentHeatJPerM3 a, VolumetricLatentHeatJPerM3 b) => a.Value <= b.Value ? a : b;
    public static VolumetricLatentHeatJPerM3 Max(VolumetricLatentHeatJPerM3 a, VolumetricLatentHeatJPerM3 b) => a.Value >= b.Value ? a : b;
    public VolumetricLatentHeatJPerM3 LimitTo(VolumetricLatentHeatJPerM3 low, VolumetricLatentHeatJPerM3 high) => Min(high, Max(low, this));

    public static bool operator ==(VolumetricLatentHeatJPerM3 a, VolumetricLatentHeatJPerM3 b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(VolumetricLatentHeatJPerM3 a, VolumetricLatentHeatJPerM3 b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(VolumetricLatentHeatJPerM3 a, VolumetricLatentHeatJPerM3 b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(VolumetricLatentHeatJPerM3 a, VolumetricLatentHeatJPerM3 b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(VolumetricLatentHeatJPerM3 a, VolumetricLatentHeatJPerM3 b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(VolumetricLatentHeatJPerM3 a, VolumetricLatentHeatJPerM3 b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(VolumetricLatentHeatJPerM3 other) => this == other;
    public override bool Equals(object? obj) => obj is VolumetricLatentHeatJPerM3 v && this == v;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(VolumetricLatentHeatJPerM3 other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} J/m^3");
}

// =============================================================================
// 8. Geomorphology and Landscape Evolution Units
// =============================================================================

/// <summary>Planar or catchment surface area in square meters (m^2).</summary>
[Unit]
public readonly struct AreaM2 : IEquatable<AreaM2>, IComparable<AreaM2>, IFormattable
{
    internal double Value { get; }
    private AreaM2(double value) => Value = value;

    public static AreaM2 Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 SquareMeters(double squareMeters)
        => new(UnitMath.RequireNonNegative(squareMeters, nameof(squareMeters), "Area must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 SquareMeters(Fraction number) => SquareMeters(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 FromRect(Meter widthMeters, Meter lengthMeters)
    {
        double w = UnitMath.RequireNonNegative(widthMeters.Value, nameof(widthMeters), "Rectangle width must be finite and non-negative.");
        double l = UnitMath.RequireNonNegative(lengthMeters.Value, nameof(lengthMeters), "Rectangle length must be finite and non-negative.");
        return SquareMeters(w * l);
    }

    /// <summary>This area in square meters.</summary>
    public Fraction SquareMeters() => Fraction.Of(Value);

    /// <summary>Equivalent linear length <c>sqrt(A)</c> in meters.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Meter Sqrt()
        => Meter.FromRaw(Math.Sqrt(Math.Max(0.0, UnitMath.RequireFinite(Value, nameof(Value), "Area must be finite."))));

    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpeedMps operator /(DischargeM3PerSec flow, AreaM2 area)
    {
        UnitMath.RequirePositiveDivisor(area.Value, "Cannot divide discharge by non-positive area.");
        return SpeedMps.FromRaw(UnitMath.RequireFinite(flow.Value / area.Value, nameof(area), "Flow velocity must be finite."));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator /(AreaM2 area, Meter width)
    {
        UnitMath.RequirePositiveDivisor(width.Value, "Cannot divide area by non-positive length.");
        return Meter.FromRaw(UnitMath.RequireFinite(area.Value / width.Value, nameof(width), "Quotient length must be finite."));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator +(AreaM2 a, AreaM2 b) => SquareMeters(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator -(AreaM2 a, AreaM2 b) => SquareMeters(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator *(AreaM2 a, Fraction factor) => SquareMeters(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator *(Fraction factor, AreaM2 a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator /(AreaM2 a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide area by zero.");
        return SquareMeters(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(AreaM2 area, Meter depth) => VolumeM3.CubicMeters(area.Value * depth.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VolumeM3 operator *(Meter depth, AreaM2 area) => VolumeM3.CubicMeters(area.Value * depth.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(AreaM2 a, AreaM2 b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero area.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Area ratio must be finite."));
    }

    public static AreaM2 Min(AreaM2 a, AreaM2 b) => a.Value <= b.Value ? a : b;
    public static AreaM2 Max(AreaM2 a, AreaM2 b) => a.Value >= b.Value ? a : b;
    public AreaM2 LimitTo(AreaM2 low, AreaM2 high) => Min(high, Max(low, this));

    public static bool operator ==(AreaM2 a, AreaM2 b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(AreaM2 a, AreaM2 b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(AreaM2 a, AreaM2 b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(AreaM2 a, AreaM2 b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(AreaM2 a, AreaM2 b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(AreaM2 a, AreaM2 b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(AreaM2 other) => this == other;
    public override bool Equals(object? obj) => obj is AreaM2 a && this == a;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(AreaM2 other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##} m^2");
}

/// <summary>Hillslope soil-creep diffusivity in square meters per year (m^2/yr).</summary>
[Unit]
public readonly struct DiffusivityM2PerYear : IEquatable<DiffusivityM2PerYear>, IComparable<DiffusivityM2PerYear>, IFormattable
{
    internal double Value { get; }
    private DiffusivityM2PerYear(double value) => Value = value;

    public static DiffusivityM2PerYear Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear M2PerYear(double m2PerYear)
        => new(UnitMath.RequireNonNegative(m2PerYear, nameof(m2PerYear), "Diffusivity must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear M2PerYear(Fraction number) => M2PerYear(number.Value);

    /// <summary>This hillslope diffusivity in m^2/yr.</summary>
    public Fraction M2PerYear() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear operator +(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => M2PerYear(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear operator -(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => M2PerYear(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear operator *(DiffusivityM2PerYear a, Fraction factor) => M2PerYear(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear operator *(Fraction factor, DiffusivityM2PerYear a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DiffusivityM2PerYear operator /(DiffusivityM2PerYear a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide diffusivity by zero.");
        return M2PerYear(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator *(DiffusivityM2PerYear d, WorldYears dt) => AreaM2.SquareMeters(d.Value * dt.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator *(WorldYears dt, DiffusivityM2PerYear d) => d * dt;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(DiffusivityM2PerYear a, DiffusivityM2PerYear b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero diffusivity.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Diffusivity ratio must be finite."));
    }

    public static DiffusivityM2PerYear Min(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => a.Value <= b.Value ? a : b;
    public static DiffusivityM2PerYear Max(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => a.Value >= b.Value ? a : b;
    public DiffusivityM2PerYear LimitTo(DiffusivityM2PerYear low, DiffusivityM2PerYear high) => Min(high, Max(low, this));

    public static bool operator ==(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(DiffusivityM2PerYear a, DiffusivityM2PerYear b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(DiffusivityM2PerYear other) => this == other;
    public override bool Equals(object? obj) => obj is DiffusivityM2PerYear d && this == d;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(DiffusivityM2PerYear other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.####} m^2/yr");
}

/// <summary>Fluvial stream-power erodibility coefficient K in inverse years (1/yr for m^0.5 area exponent).</summary>
[Unit]
public readonly struct ErodibilityPerYear : IEquatable<ErodibilityPerYear>, IComparable<ErodibilityPerYear>, IFormattable
{
    internal double Value { get; }
    private ErodibilityPerYear(double value) => Value = value;

    public static ErodibilityPerYear Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear PerYear(double perYear)
        => new(UnitMath.RequireNonNegative(perYear, nameof(perYear), "Erodibility must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear PerYear(Fraction number) => PerYear(number.Value);

    /// <summary>This stream-power erodibility in 1/yr.</summary>
    public Fraction PerYear() => Fraction.Of(Value);

    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear operator +(ErodibilityPerYear a, ErodibilityPerYear b) => PerYear(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear operator -(ErodibilityPerYear a, ErodibilityPerYear b) => PerYear(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear operator *(ErodibilityPerYear a, Fraction factor) => PerYear(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear operator *(Fraction factor, ErodibilityPerYear a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ErodibilityPerYear operator /(ErodibilityPerYear a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide erodibility by zero.");
        return PerYear(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(ErodibilityPerYear k, WorldYears dt)
        => Fraction.Of(UnitMath.RequireFinite(k.Value * dt.Value, nameof(dt), "Integrated erodibility must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(WorldYears dt, ErodibilityPerYear k) => k * dt;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(ErodibilityPerYear a, ErodibilityPerYear b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero erodibility.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Erodibility ratio must be finite."));
    }

    public static ErodibilityPerYear Min(ErodibilityPerYear a, ErodibilityPerYear b) => a.Value <= b.Value ? a : b;
    public static ErodibilityPerYear Max(ErodibilityPerYear a, ErodibilityPerYear b) => a.Value >= b.Value ? a : b;
    public ErodibilityPerYear LimitTo(ErodibilityPerYear low, ErodibilityPerYear high) => Min(high, Max(low, this));

    public static bool operator ==(ErodibilityPerYear a, ErodibilityPerYear b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(ErodibilityPerYear a, ErodibilityPerYear b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(ErodibilityPerYear a, ErodibilityPerYear b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(ErodibilityPerYear a, ErodibilityPerYear b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(ErodibilityPerYear a, ErodibilityPerYear b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(ErodibilityPerYear a, ErodibilityPerYear b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(ErodibilityPerYear other) => this == other;
    public override bool Equals(object? obj) => obj is ErodibilityPerYear e && this == e;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(ErodibilityPerYear other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.######} /yr");
}

/// <summary>Specific weight (density times gravitational acceleration, rho * g) in newtons per cubic meter (N/m^3).</summary>
[Unit]
public readonly struct SpecificWeightNPerM3 : IEquatable<SpecificWeightNPerM3>, IComparable<SpecificWeightNPerM3>, IFormattable
{
    internal double Value { get; }
    private SpecificWeightNPerM3(double value) => Value = value;

    public static SpecificWeightNPerM3 Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificWeightNPerM3 NPerM3(double nPerM3)
        => new(UnitMath.RequireNonNegative(nPerM3, nameof(nPerM3), "Specific weight must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificWeightNPerM3 NPerM3(Fraction number) => NPerM3(number.Value);

    /// <summary>This specific weight in N/m^3.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction NPerM3() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificWeightNPerM3 operator +(SpecificWeightNPerM3 a, SpecificWeightNPerM3 b) => NPerM3(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificWeightNPerM3 operator -(SpecificWeightNPerM3 a, SpecificWeightNPerM3 b) => NPerM3(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificWeightNPerM3 operator *(SpecificWeightNPerM3 a, Fraction factor) => NPerM3(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificWeightNPerM3 operator *(Fraction factor, SpecificWeightNPerM3 a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificWeightNPerM3 operator /(SpecificWeightNPerM3 a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide specific weight by zero.");
        return NPerM3(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(SpecificWeightNPerM3 a, SpecificWeightNPerM3 b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero specific weight.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Specific weight ratio must be finite."));
    }

    public static SpecificWeightNPerM3 Min(SpecificWeightNPerM3 a, SpecificWeightNPerM3 b) => a.Value <= b.Value ? a : b;
    public static SpecificWeightNPerM3 Max(SpecificWeightNPerM3 a, SpecificWeightNPerM3 b) => a.Value >= b.Value ? a : b;
    public SpecificWeightNPerM3 LimitTo(SpecificWeightNPerM3 low, SpecificWeightNPerM3 high) => Min(high, Max(low, this));

    public static bool operator ==(SpecificWeightNPerM3 a, SpecificWeightNPerM3 b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(SpecificWeightNPerM3 a, SpecificWeightNPerM3 b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(SpecificWeightNPerM3 a, SpecificWeightNPerM3 b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(SpecificWeightNPerM3 a, SpecificWeightNPerM3 b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(SpecificWeightNPerM3 a, SpecificWeightNPerM3 b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(SpecificWeightNPerM3 a, SpecificWeightNPerM3 b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(SpecificWeightNPerM3 other) => this == other;
    public override bool Equals(object? obj) => obj is SpecificWeightNPerM3 w && this == w;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(SpecificWeightNPerM3 other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} N/m^3");
}

/// <summary>Signed terrain surface curvature (Laplacian) in inverse meters (m^-1).</summary>
[Unit]
public readonly struct CurvaturePerMeter : IEquatable<CurvaturePerMeter>, IComparable<CurvaturePerMeter>, IFormattable
{
    internal double Value { get; }
    private CurvaturePerMeter(double value) => Value = value;

    public static CurvaturePerMeter Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurvaturePerMeter PerMeter(double perMeter)
        => new(UnitMath.RequireFinite(perMeter, nameof(perMeter), "Curvature must be finite."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurvaturePerMeter PerMeter(Fraction number) => PerMeter(number.Value);

    /// <summary>This signed curvature in m^-1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction PerMeter() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CurvaturePerMeter Abs() => new(Math.Abs(Value));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurvaturePerMeter operator +(CurvaturePerMeter a, CurvaturePerMeter b) => PerMeter(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurvaturePerMeter operator -(CurvaturePerMeter a, CurvaturePerMeter b) => PerMeter(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurvaturePerMeter operator -(CurvaturePerMeter a) => new(-UnitMath.RequireFinite(a.Value, nameof(a), "Curvature must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurvaturePerMeter operator *(CurvaturePerMeter a, Fraction factor) => PerMeter(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurvaturePerMeter operator *(Fraction factor, CurvaturePerMeter a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CurvaturePerMeter operator /(CurvaturePerMeter a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide curvature by zero.");
        return PerMeter(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(CurvaturePerMeter a, CurvaturePerMeter b)
    {
        UnitMath.RequireNonZeroDivisor(b.Value, "Cannot divide by zero curvature.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Curvature ratio must be finite."));
    }

    public static CurvaturePerMeter Min(CurvaturePerMeter a, CurvaturePerMeter b) => a.Value <= b.Value ? a : b;
    public static CurvaturePerMeter Max(CurvaturePerMeter a, CurvaturePerMeter b) => a.Value >= b.Value ? a : b;
    public CurvaturePerMeter LimitTo(CurvaturePerMeter low, CurvaturePerMeter high) => Min(high, Max(low, this));

    public static bool operator ==(CurvaturePerMeter a, CurvaturePerMeter b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(CurvaturePerMeter a, CurvaturePerMeter b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(CurvaturePerMeter a, CurvaturePerMeter b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(CurvaturePerMeter a, CurvaturePerMeter b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(CurvaturePerMeter a, CurvaturePerMeter b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(CurvaturePerMeter a, CurvaturePerMeter b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(CurvaturePerMeter other) => this == other;
    public override bool Equals(object? obj) => obj is CurvaturePerMeter c && this == c;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(CurvaturePerMeter other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#####} /m");
}

// =============================================================================
// 9. Ecohydrology and Vegetation Units
// =============================================================================

/// <summary>Projected one-sided leaf area per unit ground area (m^2_leaf / m^2_ground).</summary>
[Unit]
public readonly struct LeafAreaIndex : IEquatable<LeafAreaIndex>, IComparable<LeafAreaIndex>, IFormattable
{
    internal double Value { get; }
    private LeafAreaIndex(double value) => Value = value;

    public static LeafAreaIndex Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex Of(double lai)
        => new(UnitMath.RequireNonNegative(lai, nameof(lai), "Leaf area index must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex Of(Fraction number) => Of(number.Value);

    /// <summary>Constructs LAI = leafArea / groundArea without altering <c>AreaM2 / AreaM2 -&gt; Fraction</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex FromCanopyArea(AreaM2 leafArea, AreaM2 groundArea)
    {
        double leaf = UnitMath.RequireNonNegative(leafArea.Value, nameof(leafArea), "Leaf area must be finite and non-negative.");
        double ground = UnitMath.RequirePositive(groundArea.Value, nameof(groundArea), "Ground area must be finite and strictly positive.");
        return Of(leaf / ground);
    }

    /// <summary>This leaf area index as a dimensionless number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Index() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator +(LeafAreaIndex a, LeafAreaIndex b) => Of(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator -(LeafAreaIndex a, LeafAreaIndex b) => Of(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator *(LeafAreaIndex a, Fraction factor) => Of(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator *(Fraction factor, LeafAreaIndex a) => Of(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator /(LeafAreaIndex a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide leaf area index by zero.");
        return Of(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator *(LeafAreaIndex lai, AreaM2 groundArea) => AreaM2.SquareMeters(lai.Value * groundArea.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AreaM2 operator *(AreaM2 groundArea, LeafAreaIndex lai) => AreaM2.SquareMeters(lai.Value * groundArea.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(LeafAreaIndex a, LeafAreaIndex b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero leaf area index.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Leaf area index ratio must be finite."));
    }

    public static LeafAreaIndex Min(LeafAreaIndex a, LeafAreaIndex b) => a.Value <= b.Value ? a : b;
    public static LeafAreaIndex Max(LeafAreaIndex a, LeafAreaIndex b) => a.Value >= b.Value ? a : b;
    public LeafAreaIndex LimitTo(LeafAreaIndex low, LeafAreaIndex high) => Min(high, Max(low, this));

    public static bool operator ==(LeafAreaIndex a, LeafAreaIndex b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(LeafAreaIndex a, LeafAreaIndex b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(LeafAreaIndex a, LeafAreaIndex b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(LeafAreaIndex a, LeafAreaIndex b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(LeafAreaIndex a, LeafAreaIndex b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(LeafAreaIndex a, LeafAreaIndex b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(LeafAreaIndex other) => this == other;
    public override bool Equals(object? obj) => obj is LeafAreaIndex l && this == l;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(LeafAreaIndex other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} LAI");
}

/// <summary>Dry plant biomass areal density in kilograms per square meter (kg/m^2).</summary>
[Unit]
public readonly struct BiomassKgPerM2 : IEquatable<BiomassKgPerM2>, IComparable<BiomassKgPerM2>, IFormattable
{
    internal double Value { get; }
    private BiomassKgPerM2(double value) => Value = value;

    public static BiomassKgPerM2 Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 KgPerM2(double kgPerM2)
        => new(UnitMath.RequireNonNegative(kgPerM2, nameof(kgPerM2), "Biomass areal density must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 KgPerM2(Fraction number) => KgPerM2(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 FromArealMass(MassKg mass, AreaM2 area)
    {
        double m = UnitMath.RequireNonNegative(mass.Value, nameof(mass), "Biomass must be finite and non-negative.");
        double a = UnitMath.RequirePositive(area.Value, nameof(area), "Area must be finite and strictly positive.");
        return KgPerM2(m / a);
    }

    /// <summary>This dry plant biomass areal density in kg/m^2.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction KgPerM2() => Fraction.Of(Value);

    /// <summary>Non-throwing saturating subtraction clamped at <see cref="Zero"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public BiomassKgPerM2 SubtractClamped(BiomassKgPerM2 other) => KgPerM2(Math.Max(0.0, Value - other.Value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator +(BiomassKgPerM2 a, BiomassKgPerM2 b) => KgPerM2(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator -(BiomassKgPerM2 a, BiomassKgPerM2 b) => KgPerM2(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator *(BiomassKgPerM2 a, Fraction factor) => KgPerM2(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator *(Fraction factor, BiomassKgPerM2 a) => KgPerM2(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassKgPerM2 operator /(BiomassKgPerM2 a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide biomass density by zero.");
        return KgPerM2(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MassKg operator *(BiomassKgPerM2 biomass, AreaM2 area)
        => MassKg.FromRaw(UnitMath.RequireFinite(biomass.Value * area.Value, nameof(area), "Dry plant biomass must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MassKg operator *(AreaM2 area, BiomassKgPerM2 biomass) => biomass * area;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator *(BiomassKgPerM2 biomass, SpecificLeafAreaM2PerKg sla)
        => LeafAreaIndex.Of(biomass.Value * sla.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static LeafAreaIndex operator *(SpecificLeafAreaM2PerKg sla, BiomassKgPerM2 biomass)
        => LeafAreaIndex.Of(biomass.Value * sla.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(BiomassKgPerM2 a, BiomassKgPerM2 b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero biomass density.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Biomass density ratio must be finite."));
    }

    public static BiomassKgPerM2 Min(BiomassKgPerM2 a, BiomassKgPerM2 b) => a.Value <= b.Value ? a : b;
    public static BiomassKgPerM2 Max(BiomassKgPerM2 a, BiomassKgPerM2 b) => a.Value >= b.Value ? a : b;
    public BiomassKgPerM2 LimitTo(BiomassKgPerM2 low, BiomassKgPerM2 high) => Min(high, Max(low, this));

    public static bool operator ==(BiomassKgPerM2 a, BiomassKgPerM2 b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(BiomassKgPerM2 a, BiomassKgPerM2 b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(BiomassKgPerM2 a, BiomassKgPerM2 b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(BiomassKgPerM2 a, BiomassKgPerM2 b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(BiomassKgPerM2 a, BiomassKgPerM2 b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(BiomassKgPerM2 a, BiomassKgPerM2 b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(BiomassKgPerM2 other) => this == other;
    public override bool Equals(object? obj) => obj is BiomassKgPerM2 b && this == b;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(BiomassKgPerM2 other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.###} kg/m^2");
}

/// <summary>Specific leaf area (SLA) in square meters of projected leaf area per kilogram dry foliage mass (m^2/kg).</summary>
[Unit]
public readonly struct SpecificLeafAreaM2PerKg : IEquatable<SpecificLeafAreaM2PerKg>, IComparable<SpecificLeafAreaM2PerKg>, IFormattable
{
    internal double Value { get; }
    private SpecificLeafAreaM2PerKg(double value) => Value = value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg M2PerKg(double m2PerKg)
        => new(UnitMath.RequirePositive(m2PerKg, nameof(m2PerKg), "Specific leaf area must be finite and strictly positive."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg M2PerKg(Fraction number) => M2PerKg(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg FromRatio(AreaM2 leafArea, MassKg dryMass)
    {
        double area = UnitMath.RequirePositive(leafArea.Value, nameof(leafArea), "Leaf area must be finite and strictly positive.");
        double mass = UnitMath.RequirePositive(dryMass.Value, nameof(dryMass), "Dry mass must be finite and strictly positive.");
        return M2PerKg(area / mass);
    }

    /// <summary>This specific leaf area in m^2/kg.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction M2PerKg() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg operator *(SpecificLeafAreaM2PerKg a, Fraction factor) => M2PerKg(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg operator *(Fraction factor, SpecificLeafAreaM2PerKg a) => M2PerKg(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpecificLeafAreaM2PerKg operator /(SpecificLeafAreaM2PerKg a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide specific leaf area by zero.");
        return M2PerKg(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by non-positive specific leaf area.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Specific leaf area ratio must be finite."));
    }

    public static SpecificLeafAreaM2PerKg Min(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => a.Value <= b.Value ? a : b;
    public static SpecificLeafAreaM2PerKg Max(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => a.Value >= b.Value ? a : b;
    public SpecificLeafAreaM2PerKg LimitTo(SpecificLeafAreaM2PerKg low, SpecificLeafAreaM2PerKg high) => Min(high, Max(low, this));

    public static bool operator ==(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(SpecificLeafAreaM2PerKg a, SpecificLeafAreaM2PerKg b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(SpecificLeafAreaM2PerKg other) => this == other;
    public override bool Equals(object? obj) => obj is SpecificLeafAreaM2PerKg s && this == s;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(SpecificLeafAreaM2PerKg other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.##} m^2/kg");
}

/// <summary>Stomatal, canopy, or aerodynamic vapor conductance in meters per second (m/s).</summary>
[Unit]
public readonly struct ConductanceMps : IEquatable<ConductanceMps>, IComparable<ConductanceMps>, IFormattable
{
    internal double Value { get; }
    private ConductanceMps(double value) => Value = value;

    public static ConductanceMps Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps Mps(double metersPerSec)
        => new(UnitMath.RequireNonNegative(metersPerSec, nameof(metersPerSec), "Conductance must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps Mps(Fraction number) => Mps(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps FromSpeed(SpeedMps speed) => Mps(speed.Value);

    /// <summary>This conductance in m/s.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction Mps() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps operator +(ConductanceMps a, ConductanceMps b) => Mps(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps operator -(ConductanceMps a, ConductanceMps b) => Mps(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps operator *(ConductanceMps a, Fraction factor) => Mps(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps operator *(Fraction factor, ConductanceMps a) => Mps(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ConductanceMps operator /(ConductanceMps a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide conductance by zero.");
        return Mps(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(ConductanceMps a, ConductanceMps b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero conductance.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Conductance ratio must be finite."));
    }

    public static ConductanceMps Min(ConductanceMps a, ConductanceMps b) => a.Value <= b.Value ? a : b;
    public static ConductanceMps Max(ConductanceMps a, ConductanceMps b) => a.Value >= b.Value ? a : b;
    public ConductanceMps LimitTo(ConductanceMps low, ConductanceMps high) => Min(high, Max(low, this));

    public static bool operator ==(ConductanceMps a, ConductanceMps b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(ConductanceMps a, ConductanceMps b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(ConductanceMps a, ConductanceMps b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(ConductanceMps a, ConductanceMps b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(ConductanceMps a, ConductanceMps b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(ConductanceMps a, ConductanceMps b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(ConductanceMps other) => this == other;
    public override bool Equals(object? obj) => obj is ConductanceMps g && this == g;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(ConductanceMps other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#####} m/s");
}

/// <summary>Saturation vapor-pressure slope (Delta = de_s/dT) or psychrometric constant (gamma) in kPa/C.</summary>
[Unit]
public readonly struct VaporPressureSlopeKpaPerC : IEquatable<VaporPressureSlopeKpaPerC>, IComparable<VaporPressureSlopeKpaPerC>, IFormattable
{
    internal double Value { get; }
    private VaporPressureSlopeKpaPerC(double value) => Value = value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VaporPressureSlopeKpaPerC KpaPerC(double kpaPerC)
        => new(UnitMath.RequirePositive(kpaPerC, nameof(kpaPerC), "Vapor-pressure slope must be finite and strictly positive."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static VaporPressureSlopeKpaPerC KpaPerC(Fraction number) => KpaPerC(number.Value);

    /// <summary>This slope in kPa/C.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction KpaPerC() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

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
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide vapor-pressure slope by zero.");
        return KpaPerC(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by non-positive vapor-pressure slope.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Vapor-pressure slope ratio must be finite."));
    }

    /// <summary>Equivalent temperature delta (deg C) from vapor pressure divided by slope (kPa / (kPa/C)).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(PressureKpa pressure, VaporPressureSlopeKpaPerC slope)
    {
        UnitMath.RequirePositiveDivisor(slope.Value, "Cannot divide pressure by non-positive vapor-pressure slope.");
        return Fraction.Of(UnitMath.RequireFinite(pressure.Value / slope.Value, nameof(slope), "Temperature delta must be finite."));
    }

    public static VaporPressureSlopeKpaPerC Min(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => a.Value <= b.Value ? a : b;
    public static VaporPressureSlopeKpaPerC Max(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => a.Value >= b.Value ? a : b;
    public VaporPressureSlopeKpaPerC LimitTo(VaporPressureSlopeKpaPerC low, VaporPressureSlopeKpaPerC high) => Min(high, Max(low, this));

    public static bool operator ==(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(VaporPressureSlopeKpaPerC a, VaporPressureSlopeKpaPerC b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(VaporPressureSlopeKpaPerC other) => this == other;
    public override bool Equals(object? obj) => obj is VaporPressureSlopeKpaPerC v && this == v;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(VaporPressureSlopeKpaPerC other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.####} kPa/°C");
}

/// <summary>Forest stand stem density in stems per hectare (ha^-1, where 1 ha = 10,000 m^2).</summary>
[Unit]
public readonly struct StemsPerHectare : IEquatable<StemsPerHectare>, IComparable<StemsPerHectare>, IFormattable
{
    private const double SquareMetersPerHectare = 10000.0;

    internal double Value { get; }
    private StemsPerHectare(double value) => Value = value;

    public static StemsPerHectare Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare PerHectare(double stemsPerHectare)
        => new(UnitMath.RequireNonNegative(stemsPerHectare, nameof(stemsPerHectare), "Stem density must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare PerHectare(Fraction number) => PerHectare(number.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare FromCountInArea(int stemCount, AreaM2 area)
    {
        if (stemCount < 0)
            throw new ArgumentOutOfRangeException(nameof(stemCount), stemCount, "Stem count must be non-negative.");
        double a = UnitMath.RequirePositive(area.Value, nameof(area), "Area must be finite and strictly positive.");
        return PerHectare(stemCount * (SquareMetersPerHectare / a));
    }

    /// <summary>This stand density in stems per hectare.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction PerHectare() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare operator +(StemsPerHectare a, StemsPerHectare b) => PerHectare(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare operator -(StemsPerHectare a, StemsPerHectare b) => PerHectare(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare operator *(StemsPerHectare a, Fraction factor) => PerHectare(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare operator *(Fraction factor, StemsPerHectare a) => PerHectare(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StemsPerHectare operator /(StemsPerHectare a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide stem density by zero.");
        return PerHectare(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(StemsPerHectare density, AreaM2 area)
        => Fraction.Of(UnitMath.RequireFinite(density.Value * (area.Value / SquareMetersPerHectare), nameof(area), "Stem count must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator *(AreaM2 area, StemsPerHectare density) => density * area;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(StemsPerHectare a, StemsPerHectare b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero stem density.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Stem density ratio must be finite."));
    }

    public static StemsPerHectare Min(StemsPerHectare a, StemsPerHectare b) => a.Value <= b.Value ? a : b;
    public static StemsPerHectare Max(StemsPerHectare a, StemsPerHectare b) => a.Value >= b.Value ? a : b;
    public StemsPerHectare LimitTo(StemsPerHectare low, StemsPerHectare high) => Min(high, Max(low, this));

    public static bool operator ==(StemsPerHectare a, StemsPerHectare b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(StemsPerHectare a, StemsPerHectare b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(StemsPerHectare a, StemsPerHectare b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(StemsPerHectare a, StemsPerHectare b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(StemsPerHectare a, StemsPerHectare b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(StemsPerHectare a, StemsPerHectare b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(StemsPerHectare other) => this == other;
    public override bool Equals(object? obj) => obj is StemsPerHectare s && this == s;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(StemsPerHectare other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} stems/ha");
}

/// <summary>Accumulated thermal growing degree-days in degree-Celsius-days (C*d).</summary>
[Unit]
public readonly struct DegreeDaysC : IEquatable<DegreeDaysC>, IComparable<DegreeDaysC>, IFormattable
{
    internal double Value { get; }
    private DegreeDaysC(double value) => Value = value;

    public static DegreeDaysC Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC DegreeDays(double degreeDaysC)
        => new(UnitMath.RequireNonNegative(degreeDaysC, nameof(degreeDaysC), "Degree-days must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC DegreeDays(Fraction number) => DegreeDays(number.Value);

    /// <summary>Thermal degree-days <c>max(0, airTempC - baseTempC) * days</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC FromDailyExcess(TempC airTempC, TempC baseTempC, Fraction days)
    {
        double air = UnitMath.RequireFinite(airTempC.Value, nameof(airTempC), "Air temperature must be finite.");
        double baseline = UnitMath.RequireFinite(baseTempC.Value, nameof(baseTempC), "Base temperature must be finite.");
        double d = UnitMath.RequireNonNegative(days.Value, nameof(days), "Day count must be finite and non-negative.");
        return DegreeDays(Math.Max(0.0, air - baseline) * d);
    }

    /// <summary>This thermal sum in degree-Celsius-days.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction DegreeDays() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC operator +(DegreeDaysC a, DegreeDaysC b) => DegreeDays(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC operator -(DegreeDaysC a, DegreeDaysC b) => DegreeDays(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC operator *(DegreeDaysC a, Fraction factor) => DegreeDays(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC operator *(Fraction factor, DegreeDaysC a) => DegreeDays(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DegreeDaysC operator /(DegreeDaysC a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide degree-days by zero.");
        return DegreeDays(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(DegreeDaysC a, DegreeDaysC b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero degree-days.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Degree-days ratio must be finite."));
    }

    public static DegreeDaysC Min(DegreeDaysC a, DegreeDaysC b) => a.Value <= b.Value ? a : b;
    public static DegreeDaysC Max(DegreeDaysC a, DegreeDaysC b) => a.Value >= b.Value ? a : b;
    public DegreeDaysC LimitTo(DegreeDaysC low, DegreeDaysC high) => Min(high, Max(low, this));

    public static bool operator ==(DegreeDaysC a, DegreeDaysC b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(DegreeDaysC a, DegreeDaysC b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(DegreeDaysC a, DegreeDaysC b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(DegreeDaysC a, DegreeDaysC b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(DegreeDaysC a, DegreeDaysC b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(DegreeDaysC a, DegreeDaysC b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(DegreeDaysC other) => this == other;
    public override bool Equals(object? obj) => obj is DegreeDaysC d && this == d;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(DegreeDaysC other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.#} °C·d");
}

/// <summary>Dry plant biomass production, respiration, or turnover rate in kg/(m^2*day).</summary>
[Unit]
public readonly struct BiomassRateKgPerM2PerDay : IEquatable<BiomassRateKgPerM2PerDay>, IComparable<BiomassRateKgPerM2PerDay>, IFormattable
{
    private const double SecondsPerDay = 86400.0;
    private const double HoursPerDay = 24.0;

    internal double Value { get; }
    private BiomassRateKgPerM2PerDay(double value) => Value = value;

    public static BiomassRateKgPerM2PerDay Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassRateKgPerM2PerDay KgPerM2PerDay(double kgPerM2PerDay)
        => new(UnitMath.RequireNonNegative(kgPerM2PerDay, nameof(kgPerM2PerDay), "Biomass rate must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BiomassRateKgPerM2PerDay KgPerM2PerDay(Fraction number) => KgPerM2PerDay(number.Value);

    /// <summary>This dry plant biomass rate in kg/(m^2*day).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction KgPerM2PerDay() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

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
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide biomass rate by zero.");
        return KgPerM2PerDay(a.Value / divisor.Value);
    }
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
    public static Fraction operator /(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero biomass rate.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Biomass rate ratio must be finite."));
    }

    public static BiomassRateKgPerM2PerDay Min(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => a.Value <= b.Value ? a : b;
    public static BiomassRateKgPerM2PerDay Max(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => a.Value >= b.Value ? a : b;
    public BiomassRateKgPerM2PerDay LimitTo(BiomassRateKgPerM2PerDay low, BiomassRateKgPerM2PerDay high) => Min(high, Max(low, this));

    public static bool operator ==(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(BiomassRateKgPerM2PerDay a, BiomassRateKgPerM2PerDay b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(BiomassRateKgPerM2PerDay other) => this == other;
    public override bool Equals(object? obj) => obj is BiomassRateKgPerM2PerDay r && this == r;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(BiomassRateKgPerM2PerDay other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.####} kg/m^2/d");
}

/// <summary>Plant height or radial growth rate in meters per year (m/yr).</summary>
[Unit]
public readonly struct GrowthRateMetersPerYear : IEquatable<GrowthRateMetersPerYear>, IComparable<GrowthRateMetersPerYear>, IFormattable
{
    internal double Value { get; }
    private GrowthRateMetersPerYear(double value) => Value = value;

    public static GrowthRateMetersPerYear Zero { get; } = new(0.0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GrowthRateMetersPerYear MetersPerYear(double metersPerYear)
        => new(UnitMath.RequireNonNegative(metersPerYear, nameof(metersPerYear), "Growth rate must be finite and non-negative."));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GrowthRateMetersPerYear MetersPerYear(Fraction number) => MetersPerYear(number.Value);

    /// <summary>This growth rate in meters per year.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fraction MetersPerYear() => Fraction.Of(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsFinite() => double.IsFinite(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GrowthRateMetersPerYear operator +(GrowthRateMetersPerYear a, GrowthRateMetersPerYear b) => MetersPerYear(a.Value + b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GrowthRateMetersPerYear operator -(GrowthRateMetersPerYear a, GrowthRateMetersPerYear b) => MetersPerYear(a.Value - b.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GrowthRateMetersPerYear operator *(GrowthRateMetersPerYear a, Fraction factor) => MetersPerYear(a.Value * factor.Value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GrowthRateMetersPerYear operator *(Fraction factor, GrowthRateMetersPerYear a) => a * factor;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GrowthRateMetersPerYear operator /(GrowthRateMetersPerYear a, Fraction divisor)
    {
        UnitMath.RequireNonZeroDivisor(divisor.Value, "Cannot divide growth rate by zero.");
        return MetersPerYear(a.Value / divisor.Value);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Fraction operator /(GrowthRateMetersPerYear a, GrowthRateMetersPerYear b)
    {
        UnitMath.RequirePositiveDivisor(b.Value, "Cannot divide by zero growth rate.");
        return Fraction.Of(UnitMath.RequireFinite(a.Value / b.Value, nameof(b), "Growth rate ratio must be finite."));
    }
    /// <summary>Linear growth increment in meters over a span of years.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator *(GrowthRateMetersPerYear rate, WorldYears dt)
        => Meter.FromRaw(UnitMath.RequireFinite(rate.Value * dt.Value, nameof(dt), "Growth increment must be finite."));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Meter operator *(WorldYears dt, GrowthRateMetersPerYear rate) => rate * dt;

    public static GrowthRateMetersPerYear Min(GrowthRateMetersPerYear a, GrowthRateMetersPerYear b) => a.Value <= b.Value ? a : b;
    public static GrowthRateMetersPerYear Max(GrowthRateMetersPerYear a, GrowthRateMetersPerYear b) => a.Value >= b.Value ? a : b;
    public GrowthRateMetersPerYear LimitTo(GrowthRateMetersPerYear low, GrowthRateMetersPerYear high) => Min(high, Max(low, this));

    public static bool operator ==(GrowthRateMetersPerYear a, GrowthRateMetersPerYear b) => UnitMath.Eq9(a.Value, b.Value);
    public static bool operator !=(GrowthRateMetersPerYear a, GrowthRateMetersPerYear b) => !UnitMath.Eq9(a.Value, b.Value);
    public static bool operator <(GrowthRateMetersPerYear a, GrowthRateMetersPerYear b) => UnitMath.Lt9(a.Value, b.Value);
    public static bool operator >(GrowthRateMetersPerYear a, GrowthRateMetersPerYear b) => UnitMath.Gt9(a.Value, b.Value);
    public static bool operator <=(GrowthRateMetersPerYear a, GrowthRateMetersPerYear b) => UnitMath.Le9(a.Value, b.Value);
    public static bool operator >=(GrowthRateMetersPerYear a, GrowthRateMetersPerYear b) => UnitMath.Ge9(a.Value, b.Value);
    public bool Equals(GrowthRateMetersPerYear other) => this == other;
    public override bool Equals(object? obj) => obj is GrowthRateMetersPerYear g && this == g;
    public override int GetHashCode() => UnitMath.Hash9(Value);
    public int CompareTo(GrowthRateMetersPerYear other) => UnitMath.Compare9(Value, other.Value);
    public string ToString(string? format, IFormatProvider? formatProvider)
        => Value.ToString(format, formatProvider);

    public override string ToString() => FormattableString.Invariant($"{Value:0.####} m/yr");
}
