namespace MikeSurvival.Model;

/// <summary>The body's shared fuel store: one whole-body stock of working-
/// muscle glycogen, liver and bloodstream making fuel a single supply. It
/// owns the store percent, the burn at effort, the gated refuel at rest, and
/// the out-of-fuel read at or below the out-of-fuel floor. The store is
/// whole-body, not per muscle group. Internal to the model assembly; read
/// outside only through the body's own answers. The cited constants the
/// transitions read sit on the Energy surface.</summary>
internal sealed class GlycogenStore
{
    /// <summary>The store, as a percent of its full 200 g.</summary>
    public GlycogenPct StorePct { get; internal set; } = GlycogenPct.Pct(100.0);

    /// <summary>Whether the store sits at or below the out-of-fuel floor:
    /// the whole-body state that shuffles the pace and stops the tanks
    /// draining further.</summary>
    public bool OutOfFuel => StorePct <= Energy.OutOfFuelFloorPct;

    /// <summary>Clamped piecewise-linear lookup over (x0, y0, x1, y1, ...).</summary>
    internal static Fraction Interpolate(double[] Table, Fraction X)
    {
        Fraction x0 = Fraction.Of(Table[0]), y0 = Fraction.Of(Table[1]);
        Fraction xn = Fraction.Of(Table[Table.Length - 2]), yn = Fraction.Of(Table[Table.Length - 1]);
        if (X <= x0) return y0;
        if (X >= xn) return yn;
        for (int i = 0; i <= Table.Length - 4; i += 2)
        {
            Fraction a = Fraction.Of(Table[i]), ya = Fraction.Of(Table[i + 1]);
            Fraction b = Fraction.Of(Table[i + 2]), yb = Fraction.Of(Table[i + 3]);
            if (X <= b) return ya + (yb - ya) * (X - a) / (b - a);
        }
        return yn;
    }

    /// <summary>One tick's burn: watts to carbohydrate grams to a percent of
    /// store, with the muscle share and crossover read from the intensity
    /// tables. Oxidation caps at VO2max; demand above it is reserve drain,
    /// never a faster burn. <see cref="BurnPerHour"/> is the same law read
    /// as a rate.</summary>
    public void Burn(PowerW EffortWatts, WorldHours ElapsedWorldHours)
    {
        PowerW BurnWatts = EffortWatts;
        if (BurnWatts > Energy.Vo2maxWatts) BurnWatts = Energy.Vo2maxWatts;
        Fraction KcalMin = BurnWatts.W() * Fraction.Of(60.0) / Fraction.Of(4184.0);
        Fraction IntensityFrac = EffortWatts.W() / Energy.Vo2maxWatts.W();
        Fraction ChoG = KcalMin
            * Interpolate(Energy.CrossoverFrac, IntensityFrac)
            / Fraction.Of(Energy.ChoKcalPerG);
        Fraction MuscleChoG = ChoG
            * Interpolate(Energy.MuscleShareFrac, IntensityFrac);
        StorePct = GlycogenPct.FromArithmetic(StorePct.Percent()
            - MuscleChoG / Fraction.Of(Energy.GlycogenStoreG)
            * Fraction.Of(100.0) * ElapsedWorldHours.Hours() * Fraction.Of(60.0));
        if (StorePct < GlycogenPct.Zero) StorePct = GlycogenPct.Zero;
    }

    /// <summary>The store's burn rate in percent per world hour.</summary>
    internal PctPerHour BurnPerHour(PowerW EffortWatts)
    {
        PowerW BurnWatts = EffortWatts;
        if (BurnWatts > Energy.Vo2maxWatts) BurnWatts = Energy.Vo2maxWatts;
        Fraction KcalMin = BurnWatts.W() * Fraction.Of(60.0) / Fraction.Of(4184.0);
        Fraction IntensityFrac = EffortWatts.W() / Energy.Vo2maxWatts.W();
        Fraction ChoG = KcalMin
            * Interpolate(Energy.CrossoverFrac, IntensityFrac)
            / Fraction.Of(Energy.ChoKcalPerG);
        Fraction MuscleChoG = ChoG
            * Interpolate(Energy.MuscleShareFrac, IntensityFrac);
        return PctPerHour.PerHour(MuscleChoG / Fraction.Of(Energy.GlycogenStoreG)
            * Fraction.Of(100.0) * Fraction.Of(60.0));
    }

    /// <summary>One tick's refuel: the sleep rate asleep, the food rate awake
    /// at rest, and only at rest. Scales with fuel availability and
    /// saturates toward full.</summary>
    public void Refuel(bool Sleeping, bool AtRest, RefuelRateFraction fuelFraction,
        WorldHours ElapsedWorldHours)
    {
        if (!Sleeping && !AtRest) return;
        PctPerHour RefillPctPerHour = Sleeping
            ? PctPerHour.PerHour(Fraction.Of(Energy.SleepGlycogenPctPerHour))
            : PctPerHour.PerHour(Fraction.Of(Energy.AwakeGlycogenPctPerHour));
        StorePct = GlycogenPct.FromArithmetic(StorePct.Percent()
            + RefillPctPerHour.PerHour() * fuelFraction.Fraction()
            * (Fraction.One - StorePct.Fraction()) * ElapsedWorldHours.Hours());
        if (StorePct > GlycogenPct.Pct(100.0)) StorePct = GlycogenPct.Pct(100.0);
    }
}
