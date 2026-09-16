namespace MikeSurvival.Model;

/// <summary>The body's shared fuel store: one whole-body stock of working-
/// muscle glycogen, the liver and bloodstream making fuel a single supply.
/// It owns the store percent and the transitions over it — the burn at
/// effort and the gated refuel at rest — and the out of fuel read: at or below the
/// out-of-fuel floor the store is empty enough that the pace shuffles and no tank
/// drains further. The store is whole-body by nature, not per muscle group:
/// the out of fuel is a blood-sugar event, not a quadriceps event. The body calls
/// the transitions in the tick's fixed order; the cited constants the
/// transitions read stay on the Energy surface. The store is the body's
/// machinery: internal to the model assembly, read outside only through
/// the body's own answers (the store percent on the state, the out of fuel on
/// the body).
///
/// Formula bodies compose through the types' operators and named doors and
/// keep their arithmetic sequences verbatim, so results are bit-identical
/// to the inline form.</summary>
internal sealed class GlycogenStore
{
    /// <summary>The store, as a percent of its full 200 g.</summary>
    public GlycogenPct StorePct { get; internal set; } = GlycogenPct.Pct(100.0);

    /// <summary>Whether the store sits at or below the out-of-fuel floor: the
    /// whole-body out-of-fuel state that shuffles the pace and zeroes the
    /// tanks' surplus.</summary>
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

    /// <summary>One tick's burn: watts → kcal/min → carbohydrate g/min
    /// (crossover at fraction of VO2max) → muscle-glycogen share → percent
    /// of store. Oxidation caps at VO2max; demand above it is reserve drain,
    /// never a faster burn. The arithmetic is verbatim so the tick stays
    /// bit-identical; <see cref="BurnPerHour"/> is the same law read as a
    /// rate, for the event that inverts it.</summary>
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

    /// <summary>The store's burn rate in percent per world hour — the burn
    /// above, read as a rate rather than applied over a tick.</summary>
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
    /// at rest — and only at rest. Working muscle takes blood glucose for
    /// itself; the store resynthesizes when the body stops, not while it
    /// moves. Scales with fuel availability and saturates toward full.</summary>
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
