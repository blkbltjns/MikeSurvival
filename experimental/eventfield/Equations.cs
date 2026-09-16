namespace EventField;

/// <summary>The body's laws, as pure functions of the unit types. Quantities
/// compose through the types' operators, dimensionless factors through
/// <see cref="Fraction"/>, and bare numbers appear only as named constants
/// whose names carry their unit.</summary>
public static class Equations
{
    /// <summary>The hard ceiling: the fastest anyone strolls, preferred human
    /// walking speed.</summary>
    public static readonly SpeedMps WalkingCeiling = SpeedMps.Mps(1.4);

    public static readonly EnergyKcal FuelStore = EnergyKcal.Kcal(8_000.0);
    public static readonly KcalPerHour RestingMetabolism = KcalPerHour.PerHour(80.0);
    public static readonly DurationHours FatigueRecoveryTau = DurationHours.Hours(4.0);

    /// <summary>The energy cost of walking a kilometer on flat ground —
    /// roughly 0.75 kcal per kg of body weight per km at 80 kg.</summary>
    public static readonly KcalPerKilometer EffortKcalPerKilometer =
        KcalPerKilometer.Kcal(60.0);

    /// <summary>Fatigue rises 6% per hour of walking at the stroll ceiling,
    /// scaling linearly with how close the pace is to that ceiling.</summary>
    public static readonly FatiguePctPerHour WalkFatigueRate =
        FatiguePctPerHour.PerHour(6.0);

    /// <summary>Hunger rises 1.2 per hour when the store is empty and not at
    /// all when it is full, scaling linearly with emptiness.</summary>
    public static readonly HungerPerHour HungerRiseAtEmpty =
        HungerPerHour.PerHour(1.2);

    private static readonly Fraction Half = Fraction.Of(0.5);
    private static readonly Fraction ToblerSteepness = Fraction.Of(3.5);

    /// <summary>Tobler's hiking function (1993): the empirical walking speed
    /// is 6 km/h on the flat, falling exponentially with the grade.</summary>
    public static SpeedMps ToblerSpeedMps(SlopePct slopePercent) =>
        SpeedMps.FromKmh(6.0)
            * (-(ToblerSteepness * slopePercent.Fraction().Abs())).Exp();

    /// <summary>Derived dimension: Tobler's function capped at the stroll
    /// ceiling, scaled down by fatigue.</summary>
    public static SpeedMps WalkingSpeedMps(SlopePct slopePercent, FatiguePct fatiguePercent)
    {
        SpeedMps slopeCap = ToblerSpeedMps(slopePercent);
        SpeedMps capped = slopeCap < WalkingCeiling ? slopeCap : WalkingCeiling;
        return capped * (Fraction.One - Half * fatiguePercent.Fraction());
    }

    public static KcalPerHour FuelDrainPerHour(SpeedMps speedMps, SlopePct slopePercent) =>
        RestingMetabolism
        + EffortKcalPerKilometer
          * (Fraction.One + slopePercent.Fraction())
          * MetersPerHour.From(speedMps);

    public static FuelPct FuelPercentAfter(
        FuelPct fuelPercent, KcalPerHour drain, DurationHours hours) =>
        fuelPercent - FuelPct.FromFraction((drain * hours) / FuelStore);

    public static HungerPerHour HungerRatePerHour(FuelPct fuelPercent) =>
        HungerRiseAtEmpty * (Fraction.One - fuelPercent.Fraction());

    public static HungerRating HungerAfter(
        HungerRating hungerLevel, HungerPerHour rate, DurationHours hours) =>
        hungerLevel + rate * hours;

    public static FatiguePct FatigueAfterWalking(
        FatiguePct fatiguePercent, SpeedMps speedMps, DurationHours hours) =>
        fatiguePercent + WalkFatigueRate * (speedMps / WalkingCeiling) * hours;

    /// <summary>Exponential recovery: the one tau law in the experiment.</summary>
    public static FatiguePct FatigueAfterResting(FatiguePct fatiguePercent, DurationHours hours) =>
        fatiguePercent * (-(hours / FatigueRecoveryTau)).Exp();
}
