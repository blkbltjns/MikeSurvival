namespace EventField;

// Typed units, in their own assembly: the raw number inside every type is
// internal, and C#'s smallest friend unit is the assembly — so no law, no
// world read, no test can touch a raw value. Raw numbers enter only through
// base-unit Create and the named scenario-constant factories, and units
// compose with each other only through operators. Two policies live in
// this file:
//
// - Comparisons round before they decide: distances to the micrometer,
//   times and percents to nine decimals. Stored values keep full
//   precision; only the yes/no answers absorb arithmetic dust.
// - Dimensionless escapes are named, one per concept — Fraction() on a
//   percent, a ratio from dividing one quantity by another — so a law
//   that feeds Math.Exp states which dimensionless number it means.

// --- dimensionless

/// <summary>A unitless number: a fraction of a store, a slope factor, a
/// ratio, an exponent. Arithmetic on dimensionless quantities stays typed —
/// a Fraction cannot multiply a Meter and claim meters — and the
/// transcendentals live here, where the raw value already is.</summary>
public readonly struct Fraction :
    IEquatable<Fraction>, IFormattable
{
    internal readonly double _value;
    internal Fraction(double value) => _value = value;

    /// <summary>A stated constant: the one sanctioned way a bare number
    /// becomes dimensionless.</summary>
    public static Fraction Of(double raw) => new(raw);
    public static Fraction One { get; } = new(1.0);
    public static Fraction Zero { get; } = new(0.0);

    public Fraction Abs() => new(Math.Abs(_value));
    public Fraction Exp() => new(Math.Exp(_value));
    public static Fraction Log(Fraction a) => new(Math.Log(a._value));

    /// <summary>A rendering door: how many of n cells a bar shows for this
    /// fraction. Returns an integer count clamped to 0..n — display only,
    /// nothing downstream multiplies it back into a quantity.</summary>
    public int Cells(int total) =>
        Math.Clamp((int)Math.Round(_value * total), 0, total);

    /// <summary>A rendering door: this fraction in screen units — percent
    /// along a chart's axis, pixels of a bar. Display only.</summary>
    public double Pixels(double scale) => _value * scale;

    public static Fraction operator +(Fraction a, Fraction b) => new(a._value + b._value);
    public static Fraction operator -(Fraction a, Fraction b) => new(a._value - b._value);
    public static Fraction operator -(Fraction a) => new(-a._value);
    public static Fraction operator *(Fraction a, Fraction b) => new(a._value * b._value);
    public static Fraction operator /(Fraction a, Fraction b) => new(a._value / b._value);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(Fraction a, Fraction b) => R(a._value) == R(b._value);
    public static bool operator !=(Fraction a, Fraction b) => R(a._value) != R(b._value);
    public static bool operator <(Fraction a, Fraction b) => R(a._value) < R(b._value);
    public static bool operator >(Fraction a, Fraction b) => R(a._value) > R(b._value);
    public bool Equals(Fraction other) => this == other;
    public override bool Equals(object? other) => other is Fraction f && this == f;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.###");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

// --- base units

public readonly struct Meter :
    IEquatable<Meter>, IFormattable
{
    internal readonly double _value;
    internal Meter(double value) => _value = value;
    public static Meter Create(double raw) =>
        Math.Round(raw, 6) < 0
            ? throw new ArgumentOutOfRangeException(nameof(raw))
            : new Meter(raw);
    public static Meter Zero { get; } = new(0.0);
    public bool IsFinite => double.IsFinite(_value);
    public static Meter Max(Meter a, Meter b) => a >= b ? a : b;

    public static Meter operator +(Meter a, Meter b) => new(a._value + b._value);
    public static Meter operator -(Meter a, Meter b) => new(a._value - b._value);
    public static Meter operator -(Meter a) => new(-a._value);
    public Meter Abs() => new(Math.Abs(_value));
    public static Meter operator *(Meter a, Fraction b) => new(a._value * b._value);
    public static DurationHours operator /(Meter distance, MetersPerHour speed) =>
        DurationHours.FromRaw(distance._value / speed._value);

    /// <summary>A rendering door: which strip cell this position falls in
    /// when each cell spans the given width. The camera draws cell indices,
    /// never raw meters.</summary>
    public int Cell(double metersPerCell) =>
        Math.Max(0, (int)Math.Round(_value / metersPerCell));

    /// <summary>A rendering door: the screen coordinate for this position
    /// at the given pixels per meter. The camera draws pixels; it never
    /// does meter math.</summary>
    public float Pixels(double pixelsPerMeter) => (float)(_value * pixelsPerMeter);

    private static double R(double v) => Math.Round(v, 6); // micrometers
    public static bool operator ==(Meter a, Meter b) => R(a._value) == R(b._value);
    public static bool operator !=(Meter a, Meter b) => R(a._value) != R(b._value);
    public static bool operator <(Meter a, Meter b) => R(a._value) < R(b._value);
    public static bool operator >(Meter a, Meter b) => R(a._value) > R(b._value);
    public static bool operator <=(Meter a, Meter b) => R(a._value) <= R(b._value);
    public static bool operator >=(Meter a, Meter b) => R(a._value) >= R(b._value);
    public bool Equals(Meter other) => this == other;
    public override bool Equals(object? other) => other is Meter m && this == m;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.###");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

public readonly struct Hour :
    IEquatable<Hour>, IFormattable
{
    internal readonly double _value;
    internal Hour(double value) => _value = value;
    public static Hour Create(double raw) =>
        Math.Round(raw, 9) is < 0 or > 24
            ? throw new ArgumentOutOfRangeException(nameof(raw))
            : new Hour(raw);
    public static Hour operator +(Hour clock, DurationHours elapsed) =>
        new(clock._value + elapsed._value);
    public static DurationHours operator -(Hour a, Hour b) =>
        DurationHours.FromRaw(a._value - b._value);
    public TimeSpan ToTimeSpan() => TimeSpan.FromHours(_value);

    private static double R(double v) => Math.Round(v, 9); // ≈ 4 µs of clock
    public static bool operator ==(Hour a, Hour b) => R(a._value) == R(b._value);
    public static bool operator !=(Hour a, Hour b) => R(a._value) != R(b._value);
    public static bool operator <(Hour a, Hour b) => R(a._value) < R(b._value);
    public static bool operator >(Hour a, Hour b) => R(a._value) > R(b._value);
    public static bool operator <=(Hour a, Hour b) => R(a._value) <= R(b._value);
    public static bool operator >=(Hour a, Hour b) => R(a._value) >= R(b._value);
    public bool Equals(Hour other) => this == other;
    public override bool Equals(object? other) => other is Hour h && this == h;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.###");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

// --- time

public readonly struct DurationHours :
    IEquatable<DurationHours>, IFormattable
{
    internal readonly double _value;
    internal DurationHours(double value) => _value = value;
    internal static DurationHours FromRaw(double value) => new(value);
    public static DurationHours Hours(double raw) =>
        Math.Round(raw, 9) < 0
            ? throw new ArgumentOutOfRangeException(nameof(raw))
            : new DurationHours(raw);
    public static DurationHours Zero { get; } = new(0.0);
    public bool IsFinite => double.IsFinite(_value);

    public static DurationHours operator +(DurationHours a, DurationHours b) => new(a._value + b._value);
    public static DurationHours operator -(DurationHours a, DurationHours b) => new(a._value - b._value);

    /// <summary>A dimensionless ratio: how many of b fit in a.</summary>
    public static Fraction operator /(DurationHours a, DurationHours b) => new(a._value / b._value);
    public static DurationHours operator *(DurationHours a, Fraction b) => new(a._value * b._value);

    /// <summary>A rendering door: this duration as a standard time span, for
    /// clocks and countdowns.</summary>
    public TimeSpan ToTimeSpan() => TimeSpan.FromHours(_value);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(DurationHours a, DurationHours b) => R(a._value) == R(b._value);
    public static bool operator !=(DurationHours a, DurationHours b) => R(a._value) != R(b._value);
    public static bool operator <(DurationHours a, DurationHours b) => R(a._value) < R(b._value);
    public static bool operator >(DurationHours a, DurationHours b) => R(a._value) > R(b._value);
    public static bool operator <=(DurationHours a, DurationHours b) => R(a._value) <= R(b._value);
    public static bool operator >=(DurationHours a, DurationHours b) => R(a._value) >= R(b._value);
    public bool Equals(DurationHours other) => this == other;
    public override bool Equals(object? other) => other is DurationHours d && this == d;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.###");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

// --- speed, distance rate

public readonly struct SpeedMps :
    IEquatable<SpeedMps>, IFormattable
{
    internal readonly double _value;
    internal SpeedMps(double value) => _value = value;
    public static SpeedMps Mps(double raw) =>
        Math.Round(raw, 9) < 0
            ? throw new ArgumentOutOfRangeException(nameof(raw))
            : new SpeedMps(raw);

    /// <summary>A dimensionless ratio: how many of b fit in a.</summary>
    public static Fraction operator /(SpeedMps a, SpeedMps b) => new(a._value / b._value);
    public static SpeedMps operator *(SpeedMps a, Fraction b) => new(a._value * b._value);
    /// <summary>A named entrance: the raw number is kilometers per hour.</summary>
    public static SpeedMps FromKmh(double kmh) => Mps(kmh / 3.6);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(SpeedMps a, SpeedMps b) => R(a._value) == R(b._value);
    public static bool operator !=(SpeedMps a, SpeedMps b) => R(a._value) != R(b._value);
    public static bool operator <(SpeedMps a, SpeedMps b) => R(a._value) < R(b._value);
    public static bool operator >(SpeedMps a, SpeedMps b) => R(a._value) > R(b._value);
    public bool Equals(SpeedMps other) => this == other;
    public override bool Equals(object? other) => other is SpeedMps s && this == s;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.###");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

public readonly struct MetersPerHour :
    IEquatable<MetersPerHour>, IFormattable
{
    internal readonly double _value;
    internal MetersPerHour(double value) => _value = value;
    internal static MetersPerHour FromRaw(double value) => new(value);
    public static MetersPerHour From(SpeedMps speed) => new(speed._value * 3_600.0);
    public static MetersPerHour Zero { get; } = new(0.0);

    public static MetersPerHour operator +(MetersPerHour a, MetersPerHour b) => new(a._value + b._value);
    public static MetersPerHour operator -(MetersPerHour a, MetersPerHour b) => new(a._value - b._value);
    public static Meter operator *(MetersPerHour speed, DurationHours hours) =>
        Meter.Create(speed._value * hours._value);

    private static double R(double v) => Math.Round(v, 6);
    public static bool operator ==(MetersPerHour a, MetersPerHour b) => R(a._value) == R(b._value);
    public static bool operator !=(MetersPerHour a, MetersPerHour b) => R(a._value) != R(b._value);
    public static bool operator <(MetersPerHour a, MetersPerHour b) => R(a._value) < R(b._value);
    public static bool operator >(MetersPerHour a, MetersPerHour b) => R(a._value) > R(b._value);
    public bool Equals(MetersPerHour other) => this == other;
    public override bool Equals(object? other) => other is MetersPerHour m && this == m;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.#");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

// --- ratings and percentages

public readonly struct SlopePct :
    IEquatable<SlopePct>, IFormattable
{
    internal readonly double _value;
    internal SlopePct(double value) => _value = value;
    public static SlopePct Pct(double raw) => new(raw);

    /// <summary>The dimensionless grade: 12% becomes 0.12.</summary>
    public Fraction Fraction() => new(_value / 100.0);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(SlopePct a, SlopePct b) => R(a._value) == R(b._value);
    public static bool operator !=(SlopePct a, SlopePct b) => R(a._value) != R(b._value);
    public bool Equals(SlopePct other) => this == other;
    public override bool Equals(object? other) => other is SlopePct s && this == s;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.#");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

public readonly struct FuelPct :
    IEquatable<FuelPct>, IFormattable
{
    internal readonly double _value;
    internal FuelPct(double value) => _value = value;
    public static FuelPct Pct(double raw) => Bounded(raw);
    public static FuelPct FromFraction(Fraction fraction) => Bounded(fraction._value * 100.0);
    private static FuelPct Bounded(double raw) =>
        Math.Round(raw, 9) is < 0 or > 100
            ? throw new ArgumentOutOfRangeException(nameof(raw))
            : new FuelPct(raw);

    /// <summary>The dimensionless fraction: 87% becomes 0.87.</summary>
    public Fraction Fraction() => new(_value / 100.0);
    public static FuelPct operator +(FuelPct a, FuelPct b) => new(a._value + b._value);
    public static FuelPct operator -(FuelPct a, FuelPct b) => new(a._value - b._value);
    public static DurationHours operator /(FuelPct fuel, FuelPctPerHour rate) =>
        DurationHours.FromRaw(fuel._value / rate._value);
    /// <summary>A dimensionless ratio: how many of b fit in a.</summary>
    public static Fraction operator /(FuelPct a, FuelPct b) => new(a._value / b._value);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(FuelPct a, FuelPct b) => R(a._value) == R(b._value);
    public static bool operator !=(FuelPct a, FuelPct b) => R(a._value) != R(b._value);
    public static bool operator <(FuelPct a, FuelPct b) => R(a._value) < R(b._value);
    public static bool operator >(FuelPct a, FuelPct b) => R(a._value) > R(b._value);
    public bool Equals(FuelPct other) => this == other;
    public override bool Equals(object? other) => other is FuelPct f && this == f;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.#");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

public readonly struct FatiguePct :
    IEquatable<FatiguePct>, IFormattable
{
    internal readonly double _value;
    internal FatiguePct(double value) => _value = value;
    public static FatiguePct Pct(double raw) =>
        Math.Round(raw, 9) is < 0 or > 100
            ? throw new ArgumentOutOfRangeException(nameof(raw))
            : new FatiguePct(raw);

    /// <summary>The dimensionless fraction: 40% becomes 0.40.</summary>
    public Fraction Fraction() => new(_value / 100.0);
    public static FatiguePct operator +(FatiguePct a, FatiguePct b) => new(a._value + b._value);
    public static FatiguePct operator *(FatiguePct a, Fraction b) => new(a._value * b._value);

    /// <summary>A dimensionless ratio: how many of b fit in a.</summary>
    public static Fraction operator /(FatiguePct a, FatiguePct b) => new(a._value / b._value);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(FatiguePct a, FatiguePct b) => R(a._value) == R(b._value);
    public static bool operator !=(FatiguePct a, FatiguePct b) => R(a._value) != R(b._value);
    public static bool operator <(FatiguePct a, FatiguePct b) => R(a._value) < R(b._value);
    public static bool operator >(FatiguePct a, FatiguePct b) => R(a._value) > R(b._value);
    public bool Equals(FatiguePct other) => this == other;
    public override bool Equals(object? other) => other is FatiguePct f && this == f;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.#");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

/// <summary>Hunger, a 0–10 rating with no unit.</summary>
public readonly struct HungerRating :
    IEquatable<HungerRating>, IFormattable
{
    internal readonly double _value;
    internal HungerRating(double value) => _value = value;
    public static HungerRating Rating(double raw) =>
        Math.Round(raw, 9) is < 0 or > 10
            ? throw new ArgumentOutOfRangeException(nameof(raw))
            : new HungerRating(raw);
    public static HungerRating operator +(HungerRating a, HungerRating b) => new(a._value + b._value);
    public static HungerRating operator -(HungerRating a, HungerRating b) => new(a._value - b._value);
    public static DurationHours operator /(HungerRating gap, HungerPerHour rate) =>
        DurationHours.FromRaw(gap._value / rate._value);
    /// <summary>A dimensionless ratio: how many of b fit in a.</summary>
    public static Fraction operator /(HungerRating a, HungerRating b) => new(a._value / b._value);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(HungerRating a, HungerRating b) => R(a._value) == R(b._value);
    public static bool operator !=(HungerRating a, HungerRating b) => R(a._value) != R(b._value);
    public static bool operator <(HungerRating a, HungerRating b) => R(a._value) < R(b._value);
    public static bool operator >(HungerRating a, HungerRating b) => R(a._value) > R(b._value);
    public bool Equals(HungerRating other) => this == other;
    public override bool Equals(object? other) => other is HungerRating h && this == h;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.#");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

public readonly struct HungerPerHour :
    IEquatable<HungerPerHour>, IFormattable
{
    internal readonly double _value;
    internal HungerPerHour(double value) => _value = value;
    public static HungerPerHour PerHour(double raw) =>
        Math.Round(raw, 9) < 0
            ? throw new ArgumentOutOfRangeException(nameof(raw))
            : new HungerPerHour(raw);
    public static HungerRating operator *(HungerPerHour rate, DurationHours hours) =>
        HungerRating.Rating(rate._value * hours._value);
    public static HungerPerHour operator *(HungerPerHour rate, Fraction b) =>
        HungerPerHour.PerHour(rate._value * b._value);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(HungerPerHour a, HungerPerHour b) => R(a._value) == R(b._value);
    public static bool operator !=(HungerPerHour a, HungerPerHour b) => R(a._value) != R(b._value);
    public bool Equals(HungerPerHour other) => this == other;
    public override bool Equals(object? other) => other is HungerPerHour h && this == h;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.##");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

public readonly struct FuelPctPerHour :
    IEquatable<FuelPctPerHour>, IFormattable
{
    internal readonly double _value;
    internal FuelPctPerHour(double value) => _value = value;
    public static FuelPctPerHour PerHour(double raw) => new(raw);
    public static FuelPct operator *(FuelPctPerHour rate, DurationHours hours) =>
        FuelPct.Pct(rate._value * hours._value);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(FuelPctPerHour a, FuelPctPerHour b) => R(a._value) == R(b._value);
    public static bool operator !=(FuelPctPerHour a, FuelPctPerHour b) => R(a._value) != R(b._value);
    public bool Equals(FuelPctPerHour other) => this == other;
    public override bool Equals(object? other) => other is FuelPctPerHour f && this == f;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.##");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

public readonly struct FatiguePctPerHour :
    IEquatable<FatiguePctPerHour>, IFormattable
{
    internal readonly double _value;
    internal FatiguePctPerHour(double value) => _value = value;
    public static FatiguePctPerHour PerHour(double raw) =>
        Math.Round(raw, 9) < 0
            ? throw new ArgumentOutOfRangeException(nameof(raw))
            : new FatiguePctPerHour(raw);
    /// <summary>Walking fatigue saturates: exhaustion is 100%, not beyond.
    /// The factory's domain check would throw on overshoot, so the law
    /// clamps here.</summary>
    public static FatiguePct operator *(FatiguePctPerHour rate, DurationHours hours) =>
        FatiguePct.Pct(Math.Min(100.0, rate._value * hours._value));
    public static FatiguePctPerHour operator *(FatiguePctPerHour rate, Fraction b) =>
        FatiguePctPerHour.PerHour(rate._value * b._value);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(FatiguePctPerHour a, FatiguePctPerHour b) => R(a._value) == R(b._value);
    public static bool operator !=(FatiguePctPerHour a, FatiguePctPerHour b) => R(a._value) != R(b._value);
    public bool Equals(FatiguePctPerHour other) => this == other;
    public override bool Equals(object? other) => other is FatiguePctPerHour f && this == f;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.##");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

// --- energy

public readonly struct EnergyKcal :
    IEquatable<EnergyKcal>, IFormattable
{
    internal readonly double _value;
    internal EnergyKcal(double value) => _value = value;
    public static EnergyKcal Kcal(double raw) =>
        Math.Round(raw, 9) < 0
            ? throw new ArgumentOutOfRangeException(nameof(raw))
            : new EnergyKcal(raw);

    public static EnergyKcal operator -(EnergyKcal a, EnergyKcal b) => new(a._value - b._value);

    /// <summary>A dimensionless ratio: how many of b fit in a.</summary>
    public static Fraction operator /(EnergyKcal a, EnergyKcal b) => new(a._value / b._value);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(EnergyKcal a, EnergyKcal b) => R(a._value) == R(b._value);
    public static bool operator !=(EnergyKcal a, EnergyKcal b) => R(a._value) != R(b._value);
    public bool Equals(EnergyKcal other) => this == other;
    public override bool Equals(object? other) => other is EnergyKcal e && this == e;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.#");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

public readonly struct KcalPerHour :
    IEquatable<KcalPerHour>, IFormattable
{
    internal readonly double _value;
    internal KcalPerHour(double value) => _value = value;
    public static KcalPerHour PerHour(double raw) =>
        Math.Round(raw, 9) < 0
            ? throw new ArgumentOutOfRangeException(nameof(raw))
            : new KcalPerHour(raw);
    public static KcalPerHour operator +(KcalPerHour a, KcalPerHour b) => new(a._value + b._value);
    public static EnergyKcal operator *(KcalPerHour rate, DurationHours hours) =>
        EnergyKcal.Kcal(rate._value * hours._value);
    public FuelPctPerHour ToFuelPctPerHour(EnergyKcal store) =>
        FuelPctPerHour.PerHour(_value / store._value * 100.0);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(KcalPerHour a, KcalPerHour b) => R(a._value) == R(b._value);
    public static bool operator !=(KcalPerHour a, KcalPerHour b) => R(a._value) != R(b._value);
    public bool Equals(KcalPerHour other) => this == other;
    public override bool Equals(object? other) => other is KcalPerHour k && this == k;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.#");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}

/// <summary>Energy cost of transport: kcal per kilometer walked. Bridges
/// to a burn rate through the sim's speed unit — the km→m conversion lives
/// here, inside the type system.</summary>
public readonly struct KcalPerKilometer :
    IEquatable<KcalPerKilometer>, IFormattable
{
    internal readonly double _value;
    internal KcalPerKilometer(double value) => _value = value;
    public static KcalPerKilometer Kcal(double raw) => new(raw);
    public static KcalPerKilometer operator *(KcalPerKilometer a, Fraction b) => new(a._value * b._value);
    public static KcalPerHour operator *(KcalPerKilometer cost, MetersPerHour speed) =>
        KcalPerHour.PerHour(cost._value * speed._value / 1_000.0);

    private static double R(double v) => Math.Round(v, 9);
    public static bool operator ==(KcalPerKilometer a, KcalPerKilometer b) => R(a._value) == R(b._value);
    public static bool operator !=(KcalPerKilometer a, KcalPerKilometer b) => R(a._value) != R(b._value);
    public bool Equals(KcalPerKilometer other) => this == other;
    public override bool Equals(object? other) => other is KcalPerKilometer k && this == k;
    public override int GetHashCode() => R(_value).GetHashCode();

    public override string ToString() => _value.ToString("0.#");
    public string ToString(string? format, IFormatProvider? formatProvider) =>
        _value.ToString(format, formatProvider);
}
