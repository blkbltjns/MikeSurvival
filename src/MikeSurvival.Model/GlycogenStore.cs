namespace MikeSurvival.Model;

/// <summary>The body's shared fuel store: one whole-body stock of working-
/// muscle glycogen, the liver and bloodstream making fuel a single supply.
/// It owns the store percent and the transitions over it — the burn at
/// effort and the gated refuel at rest — and the bonk read: at or below the
/// bonk floor the store is empty enough that the pace shuffles and no tank
/// drains further. The store is whole-body by nature, not per muscle group:
/// the bonk is a blood-sugar event, not a quadriceps event. The body calls
/// the transitions in the tick's fixed order; the cited constants the
/// transitions read stay on the Energy surface. The store is the body's
/// machinery: internal to the model assembly, read outside only through
/// the body's own answers (the store percent on the state, the bonk on
/// the body).
///
/// Formula bodies keep their arithmetic sequences verbatim, so results are
/// bit-identical to the inline form.</summary>
internal sealed class GlycogenStore
{
    /// <summary>The store, as a percent of its full 200 g.</summary>
    public GlycogenPct StorePct { get; internal set; } = GlycogenPct.Pct(100.0);

    /// <summary>Whether the store sits at or below the bonk floor: the
    /// whole-body out-of-fuel state that shuffles the pace and zeroes the
    /// tanks' surplus.</summary>
    public bool Bonked => StorePct.Value <= Energy.BonkFloorPct.Value;

    /// <summary>One tick's burn: watts → kcal/min → carbohydrate g/min
    /// (crossover at fraction of VO2max) → muscle-glycogen share → percent
    /// of store. Oxidation caps at VO2max; demand above it is reserve drain,
    /// never a faster burn.</summary>
    public void Burn(PowerW EffortWatts, WorldHours ElapsedWorldHours)
    {
        double BurnWatts = EffortWatts.Value;
        if (BurnWatts > Energy.Vo2maxWatts.Value) BurnWatts = Energy.Vo2maxWatts.Value;
        double KcalMin = BurnWatts * 60.0 / 4184.0;
        double IntensityFrac = EffortWatts.Value / Energy.Vo2maxWatts.Value;
        double ChoG = KcalMin
            * Energy.PiecewiseLinear(Energy.CrossoverFrac, IntensityFrac)
            / Energy.ChoKcalPerG;
        double MuscleChoG = ChoG
            * Energy.PiecewiseLinear(Energy.MuscleShareFrac, IntensityFrac);
        StorePct = GlycogenPct.FromRaw(StorePct.Value
            - MuscleChoG / Energy.GlycogenStoreG
            * 100.0 * ElapsedWorldHours.Value * 60.0);
        if (StorePct.Value < 0) StorePct = GlycogenPct.Pct(0.0);
    }

    /// <summary>One tick's refuel: the sleep rate asleep, the food rate awake
    /// at rest — and only at rest. Working muscle takes blood glucose for
    /// itself; the store resynthesizes when the body stops, not while it
    /// moves. Scales with fuel availability and saturates toward full.</summary>
    public void Refuel(bool Sleeping, bool AtRest, RefuelScaleFrac FuelFrac,
        WorldHours ElapsedWorldHours)
    {
        if (!Sleeping && !AtRest) return;
        double RefillPctPerHour = Sleeping
            ? Energy.SleepGlycogenPctPerHour : Energy.AwakeGlycogenPctPerHour;
        StorePct = GlycogenPct.FromRaw(StorePct.Value
            + RefillPctPerHour * FuelFrac.Value
            * (1.0 - StorePct.Value / 100.0) * ElapsedWorldHours.Value);
        if (StorePct.Value > 100.0) StorePct = GlycogenPct.Pct(100.0);
    }
}
