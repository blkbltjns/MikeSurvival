using System;

namespace MikeSurvival.Model;

/// <summary>Geometry at death, independent of active LAI and fuel.</summary>
public readonly record struct EcoStemAtDeath(
    WorldTimeSeconds DeathWorldTimeSeconds,
    Meter PreDeathHeightMeters)
{
    public bool Equals(EcoStemAtDeath other) =>
        DeathWorldTimeSeconds.Seconds() == other.DeathWorldTimeSeconds.Seconds() &&
        PreDeathHeightMeters.Meters() == other.PreDeathHeightMeters.Meters();

    public override int GetHashCode() =>
        HashCode.Combine(DeathWorldTimeSeconds.Seconds(), PreDeathHeightMeters.Meters());

    internal static byte CrownLoss(in EcoTree source) =>
        source.LeafAreaM2 > AreaM2.Zero ? source.DeadnessByte : byte.MaxValue;

    internal static EcoStemAtDeath Capture(in EcoTree source, WorldTimeSeconds time) =>
        source.IsDead ? source.StemAtDeath : new(time, source.HeightMeters);

    internal static EcoStemAtDeath Capture(in EcoSpinupWorkspace.LiveStem source, WorldTimeSeconds time) =>
        new(time, source.HeightMeters);
}

/// <summary>Dead crown provenance. Use the world clock for presentation between feature revisions.</summary>
public sealed record DeadCrown(
    EcoStemAtDeath Stem, byte DeadnessAtDeathByte,
    WorldTimeSeconds? FallWorldTimeSeconds, WorldTimeSeconds SampleWorldTimeSeconds)
{
    private static readonly WorldSeconds OneYearSeconds = WorldSeconds.Seconds(365 * 86400);

    public Meter PreDeathHeightMeters => Stem.PreDeathHeightMeters;
    public WorldTimeSeconds DeathWorldTimeSeconds => Stem.DeathWorldTimeSeconds;

    public WorldYears YearsSinceDeathAt(WorldTimeSeconds time) =>
        time > DeathWorldTimeSeconds ? WorldYears.Years((time - DeathWorldTimeSeconds) / OneYearSeconds) : WorldYears.Zero;

    public WorldYears? YearsSinceFallAt(WorldTimeSeconds time) =>
        FallWorldTimeSeconds is WorldTimeSeconds fall && time >= fall ? WorldYears.Years((time - fall) / OneYearSeconds) : null;

    public static DeadCrown? From(in EcoTree tree, WorldTimeSeconds now) =>
        tree.IsDead && tree.StemAtDeath.PreDeathHeightMeters > Meter.Zero
            ? new(tree.StemAtDeath, tree.DeadnessAtDeathByte, null,
                now >= tree.StemAtDeath.DeathWorldTimeSeconds ? now : tree.StemAtDeath.DeathWorldTimeSeconds) : null;

    public static DeadCrown? From(in EcoFallenLog log, WorldTimeSeconds now) =>
        log.StemAtDeath.PreDeathHeightMeters > Meter.Zero
            ? new(log.StemAtDeath, log.DeadnessAtDeathByte, log.FallWorldTimeSeconds,
                now >= log.FallWorldTimeSeconds ? now : log.FallWorldTimeSeconds) : null;

    internal Fraction RetainedPineFracAt(WorldTimeSeconds time, EcoFallenLogSource? cause)
    {
        if (time < DeathWorldTimeSeconds || DeadnessAtDeathByte == byte.MaxValue ||
            cause == EcoFallenLogSource.LightningStrike || (FallWorldTimeSeconds.HasValue && !cause.HasValue))
            return Fraction.Zero;
        Fraction age = YearsSinceDeathAt(time).Years();
        Fraction attached = Standing(age);
        if (FallWorldTimeSeconds is WorldTimeSeconds fall && time >= fall)
        {
            Fraction onGround = Fallen((time - fall) / OneYearSeconds);
            // Any post-death fall can only lose needles from the cohort still attached at collapse.
            attached = Fraction.Min(attached, Standing(YearsSinceDeathAt(fall).Years()) * onGround);
        }
        return attached * (Fraction.One - Fraction.Of(DeadnessAtDeathByte) / Fraction.Of(255));
    }

    // Reed et al. (2023) Fig. 3A, ponderosa means rounded to whole percentages.
    private static Fraction Standing(Fraction years)
    {
        if (years < Fraction.One) return Fraction.One - Fraction.Of(0.20) * years;
        if (years < Fraction.Of(2)) return Fraction.Of(0.80) - Fraction.Of(0.36) * (years - Fraction.One);
        if (years < Fraction.Of(3)) return Fraction.Of(0.44) - Fraction.Of(0.26) * (years - Fraction.Of(2));
        if (years < Fraction.Of(4)) return Fraction.Of(0.18) - Fraction.Of(0.15) * (years - Fraction.Of(3));
        return years < Fraction.Of(5) ? Fraction.Of(0.03) * (Fraction.Of(5) - years) : Fraction.Zero;
    }

    // Munger and Westveld (1931) p.9, Oregon pine slash. Interpolate to 20% at year 2 and zero at year 3.
    private static Fraction Fallen(Fraction years) =>
        years < Fraction.Of(2) ? Fraction.One - Fraction.Of(0.40) * years :
        years < Fraction.Of(3) ? Fraction.Of(0.20) * (Fraction.Of(3) - years) : Fraction.Zero;
}
