namespace MikeSurvival.Model;

/// <summary>
/// The energy system — pure model, no engine or I/O dependencies.
///
/// Port of the validated two-compartment stamina model:
///   source: E:\dev\scum-mod\mods\realism\scripts\model.lua
///   spec:   E:\dev\scum-mod\mods\realism\docs\stamina-model-v2.md
///
/// Prime directive: physiological accuracy. Where a game-feel target
/// conflicts with what the kinetics predict, the kinetics win. Constants
/// carry their source tags from the spec: [V] primary source verified,
/// [T] from memory — verify against a primary source before trusting,
/// [D] design knob, science-silent.
///
/// State and function names follow design/energy-system-design.md.
///
/// Port decisions:
/// - Thirst and starvation do not slow the refill of the reserve. In the
///   SCUM mod they only moved the stamina bar's smoothing; the pool decay
///   rates below are the physiology.
/// - Surfaces are keyed by name rather than by the source engine's surface
///   index.
/// - Maximum reserve capacity is passed in (default 87, the fed ceiling).
///   How this game derives it from body state is an undecided design point.
/// </summary>
public static class Energy
{
    // --- reserves and limits (spec §5)
    /// <summary>[T] fed, fresh ceiling anchor (spec A_RATIO 0.87).
    /// Placeholder — real derivation undecided.</summary>
    public const double MaxCapacityFedPct = 87.0;
    /// <summary>[D] glycogen store bonk floor (hard floor).</summary>
    public const double BonkFloorPct = 20.0;
    /// <summary>[D] reserve exhaustion threshold (latched).</summary>
    public const double ExhaustionEntryPct = 2.0;
    /// <summary>[D] latch release threshold.</summary>
    public const double ExhaustionReleasePct = 10.0;
    /// <summary>[D] bonk speed fraction.</summary>
    public const double ShuffleFrac = 0.35;

    // --- reserve refill (spec §5.1)
    // Biphasic fit to Ferguson 2010's measured recovery points (37/65/86%
    // at 2/6/15 min). The paper reports a single curvilinear recovery
    // (t½ 234±32 s) with no biphasic fit; τ2 550 s falls between the
    // published two-component estimates, 256 s trained [Caen 2021] and
    // 862 s at full rest [Skiba 2012].
    public const double ReserveRefillFastTauSec = 45.0;   // phosphocreatine-scale
    public const double ReserveRefillSlowTauSec = 550.0;  // metabolite clearance
    public const double ReserveRefillFastSharePct = 0.30;
    public const double ReserveRefillSlowSharePct = 0.70;
    /// <summary>[D] whole-body W'. The 10-30 kJ span is the published
    /// range for whole-body values; single-limb measurements give arm
    /// cranking 9.2 ± 2.8 kJ and leg cycling 11.0 ± 4.0 kJ.
    /// Drain: %/s = surplus watts / 20000 * 100.</summary>
    public const double WholeBodyReserveJ = 20000.0;
    /// <summary>[D] fuel ratio below which glycogen refuel = 0.</summary>
    public const double FuelMinFrac = 0.05;
    /// <summary>[D] starved reserve refill factor. Inert at the model
    /// level (spec §9: a starved character refills at the fed rate); the
    /// SCUM mod applied it to the stamina bar only, so it is kept to match
    /// the mod's constant table and nothing reads it.</summary>
    public const double StarvedRefillFrac = 0.5;
    /// <summary>[D] thirst factor bounds on reserve refill — inert at
    /// the model level, same as StarvedRefillFrac.</summary>
    public const double ThirstMinFrac = 0.5;
    public const double ThirstMaxFrac = 1.0;

    // --- glycogen store (spec §5.2)
    /// <summary>[D] working-muscle glycogen store (g). Total muscle
    /// glycogen runs 300-500 g in reference reviews; this is the working
    /// store the model tracks.</summary>
    public const double GlycogenStoreG = 200.0;
    /// <summary>[V] carbohydrate energy density (kcal/g), the Atwater
    /// factor.</summary>
    public const double ChoKcalPerG = 4.0;
    /// <summary>[T] energy-from-carbohydrate fraction vs relative intensity,
    /// clamped (the crossover).</summary>
    public static readonly double[] CrossoverFrac =
        { 0.25, 0.15, 0.50, 0.50, 0.70, 0.80, 1.00, 0.95 };
    /// <summary>[T] muscle-glycogen share of carbohydrate oxidation vs
    /// relative intensity.</summary>
    public static readonly double[] MuscleShareFrac =
        { 0.25, 0.10, 0.50, 0.50, 0.70, 0.70, 1.00, 0.85 };
    /// <summary>[D] %/h awake eating refuel.</summary>
    public const double AwakeGlycogenPctPerHour = 1.8;
    /// <summary>[V] %/h sleep refuel (Jentjens 2003, 5-8 mmol/kg/h).</summary>
    public const double SleepGlycogenPctPerHour = 7.0;

    // --- muscle damage (spec §5.2)
    /// <summary>[V] decay tau, game hours (95% healed at 4 days).</summary>
    public const double EimdTauHours = 32.0;
    /// <summary>[D calibrated] downhill accrual rate.</summary>
    public const double EccRateFrac = 0.45;
    /// <summary>[D] downhill grade threshold (percent): no damage accrues at
    /// or above it.</summary>
    public const double EimdAccrualGradePct = -6.0;

    // --- intensity / critical power (spec §6)
    /// <summary>Reference body mass (kg) — a chosen reference, not a
    /// measured population value.</summary>
    public const double MassKg = 80.0;
    /// <summary>[D] reference VO2max (ml/kg/min). 42 sits around the 35th
    /// percentile of published norms for men aged 20-29 (median 45.4), so
    /// it is a low-average adult rather than an untrained one.</summary>
    public const double Vo2maxMlPerKgMin = 42.0;
    /// <summary>[V endpoint Clark 2019 / Norte 2026; quadratic shape [D]]
    /// critical-power loss at full glycogen depletion.</summary>
    public const double CpChoLossFrac = 0.15;
    /// <summary>[D] circadian amplitude. The measurement review reports
    /// 4-13% morning-to-evening strength change across muscles and 5-6% for
    /// grip; ±5% is this model's single figure for all of them.</summary>
    public const double CircadianAmplitudeFrac = 0.05;
    /// <summary>[D] performance peak hour. Measured strength peaks between
    /// 16:00 and 20:00 (Douglas, Hesketh &amp; Esser 2020); 17:00 is the
    /// model's chosen centre of that window.</summary>
    public const double CircadianPeakHours = 17.0;
    /// <summary>[T] combat burst intensity (fraction of VO2max).</summary>
    public const double CombatIntensityFrac = 0.75;
    /// <summary>[D from V band] damaged-legs oxygen penalty slope on the run
    /// curve, proportional to eimd: +4.9% at the typical post-hike E≈38,
    /// inside the published running-economy band. The penalty saturates at
    /// EimdCostMaxFrac so extreme damage never exceeds the published 3-7% band
    /// (Assumpção 2013 review).</summary>
    public const double EimdCostFrac = 0.13;
    /// <summary>[V] published ceiling of running-economy impairment from
    /// muscle damage (3-7% band, Assumpção 2013).</summary>
    public const double EimdCostMaxFrac = 0.07;
    /// <summary>Active-rest cost floor, fraction of VO2max.</summary>
    public const double RestIntensityFrac = 0.10;
    /// <summary>[V] Compendium of Physical Activities 2024, code 17130:
    /// climbing a ladder.</summary>
    public const double LadderMetFrac = 8.0;
    /// <summary>[D] reserve cost of a jump (percent).</summary>
    public const double JumpDrainPct = 5.0;

    /// <summary>Terrain: metabolic multiplier and speed cap (m/s) by surface
    /// name. Sources, all rebased onto grass (the game's walking baseline,
    /// set to 1.00; the published tables are relative to blacktop):
    /// dirt and grass are the same published coefficient, 1.1 on blacktop
    /// (Soule &amp; Goldman 1972 via Herzog 2014); light brush 1.2 and bog 1.8
    /// [V] (Soule &amp; Goldman 1972); heavy brush 1.5 [V] (same); sand 1.91
    /// rebases Lejeune 1998's measured 2.1-2.7x the hard-surface cost [V];
    /// snow 2.50 at 15 cm depression [V] (Pandolf, Haisman &amp; Goldman 1976,
    /// published soft-snow factors 15/25/35 cm = 2.5/3.3/4.1); gravel 1.06
    /// [V] (Kowalsky 2021, measured 1.16-1.17x sidewalk); forest 1.22 [D]
    /// between the published light and heavy brush values. No published
    /// coefficient exists for rock, stone or mud; for ice the published
    /// evidence points the other way from a discount — low friction raises
    /// knee and hip work for stabilisation (Whitmore 2016) and needs
    /// coactivation above the minimum-energy level (Koo 2023) — so ice is
    /// a [D] penalty, never cheaper than grass. Speed caps are [D].</summary>
    public static readonly System.Collections.Generic.Dictionary<string, (double TerrainFrac, double MaxSpeedMps)>
        Surfaces = new()
        {
            ["grass"] = (1.00, 5.6),
            ["dirt"] = (1.00, 5.6),
            ["rock"] = (1.10, 5.8),
            ["stone"] = (1.10, 5.8),
            ["gravel"] = (1.06, 5.4),
            ["forest"] = (1.22, 4.5),
            ["snow"] = (2.50, 5.3),
            ["ice"] = (1.20, 5.8),
            ["sand"] = (1.91, 5.2),
            ["mud"] = (1.64, 4.8),
        };

    /// <summary>Gross watts from VO2: L/min O2 x 20.9 kJ/L, in watts.</summary>
    public static double WattsFromVo2(double Vo2maxValue, double MassKgBody)
        => MassKgBody * Vo2maxValue * 0.001 * 20.9 * (1000.0 / 60.0);

    // Multiplication order matches the source (bit-for-bit intent).
    public static readonly double WattsVo2max =
        WattsFromVo2(Vo2maxMlPerKgMin, MassKg);
    public static readonly double WattsCriticalPowerFresh =
        0.70 * MassKg * Vo2maxMlPerKgMin * 0.001 * 20.9 * (1000.0 / 60.0);
    public static readonly double WattsRest = RestIntensityFrac * WattsVo2max;

    /// <summary>Clamped piecewise-linear lookup over (x0, y0, x1, y1, ...).</summary>
    public static double PiecewiseLinear(double[] table, double xInput)
    {
        double x0 = table[0], y0 = table[1];
        double xn = table[table.Length - 2], yn = table[table.Length - 1];
        if (xInput <= x0) return y0;
        if (xInput >= xn) return yn;
        for (int i = 0; i <= table.Length - 4; i += 2)
        {
            double a = table[i], ya = table[i + 1];
            double b = table[i + 2], yb = table[i + 3];
            if (xInput <= b) return ya + (yb - ya) * (xInput - a) / (b - a);
        }
        return yn;
    }

    /// <summary>Pandolf 1977 walking cost (W), floored at standing
    /// metabolism: M = 1.5W + 2(W+L)(L/W)^2 + n(W+L)(1.5V^2 + 0.35 V G),
    /// with the terrain factor n on the movement term only. The floor keeps
    /// downhill grades from going negative. Verified against the paper's
    /// abstract. The paper measured level walking at 0.2-1.0 m/s with
    /// 32-50 kg loads; the grade term comes from Givoni &amp; Goldman 1971
    /// and is untested there.</summary>
    public static double PandolfW(double MassKg, double LoadKg, double SpeedMps,
        double GradePct, double TerrainFrac = 1.0)
    {
        double LoadTermWatts = 2.0 * (MassKg + LoadKg)
            * (LoadKg / MassKg) * (LoadKg / MassKg);
        double MoveTermWatts = (MassKg + LoadKg)
            * (1.5 * SpeedMps * SpeedMps + 0.35 * SpeedMps * GradePct);
        double MetabolicWatts = 1.5 * MassKg + LoadTermWatts
            + TerrainFrac * MoveTermWatts;
        double StandingWatts = 1.5 * MassKg;
        return MetabolicWatts < StandingWatts ? StandingWatts : MetabolicWatts;
    }

    /// <summary>Minetti 2002 cost of running (J/kg/m) — the paper's
    /// 5th-order polynomial, clamped to the measured ±0.45 grade domain. [V]</summary>
    public static double MinettiCost(double GradeRatio)
    {
        double i = GradeRatio;
        if (i < -0.45) i = -0.45;
        if (i > 0.45) i = 0.45;
        return 155.4 * i * i * i * i * i
             - 30.4 * i * i * i * i
             - 43.3 * i * i * i
             + 46.3 * i * i
             + 19.5 * i
             + 3.6;
    }

    /// <summary>Running gross watts: standing terms + Minetti cost per meter
    /// x total mass x speed, with the terrain factor on the movement term
    /// only. Running economy scales the Minetti term; muscle damage adds an
    /// oxygen penalty on the run curve only, up to the published +7%
    /// ceiling.</summary>
    public static double RunW(double MassKg, double LoadKg, double SpeedMps,
        double GradePct, double EconFrac = 1.0, double EimdPct = 0.0,
        double TerrainFrac = 1.0)
    {
        double PenaltyFrac = EimdCostFrac * EimdPct / 100.0;
        if (PenaltyFrac > EimdCostMaxFrac) PenaltyFrac = EimdCostMaxFrac;
        double JPerKgPerMetre = MinettiCost(GradePct / 100.0) * EconFrac
                    * (1.0 + PenaltyFrac);
        return 1.5 * MassKg
             + 2.0 * (MassKg + LoadKg) * (LoadKg / MassKg) * (LoadKg / MassKg)
             + TerrainFrac * JPerKgPerMetre * (MassKg + LoadKg) * SpeedMps;
    }

    /// <summary>Cheaper of the walk and run curves. The walk/run transition
    /// is this minimum, chosen at each speed.</summary>
    public static double LocomotionWatts(double MassKg, double LoadKg,
        double SpeedMps, double GradePct, double EconFrac = 1.0,
        double EimdPct = 0.0, double TerrainFrac = 1.0)
    {
        double WalkWatts = PandolfW(MassKg, LoadKg, SpeedMps, GradePct,
            TerrainFrac);
        double RunWatts = RunW(MassKg, LoadKg, SpeedMps, GradePct, EconFrac,
            EimdPct, TerrainFrac);
        return RunWatts < WalkWatts ? RunWatts : WalkWatts;
    }

    /// <summary>Vertical work at the published 8.0-MET ladder rate, applied
    /// to body mass plus carried load. The 8.0-MET rate is published for body
    /// mass; charging the pack at the same rate per kilogram is the model's
    /// choice, not a measurement. [V rate, D load scaling]</summary>
    public static double LadderW(double MassKg, double LoadKg)
        => LadderMetFrac * 3.5 * MassKg * 0.001 * 20.9 * (1000.0 / 60.0)
           * ((MassKg + LoadKg) / MassKg);

    /// <summary>Locomotion watts used at speed v, floored at rest.</summary>
    public static double UsedW(double LoadKg, double SpeedMps,
        double GradePct, double EimdPct, double TerrainFrac)
    {
        double MetabolicWatts = LocomotionWatts(MassKg, LoadKg, SpeedMps,
            GradePct, 1.0, EimdPct, TerrainFrac);
        return MetabolicWatts < WattsRest ? WattsRest : MetabolicWatts;
    }

    /// <summary>Fastest speed whose used watts stay at or under the
    /// critical power target — critical power applied as a movement cap
    /// (exhaustion). 40-iteration bisection, as in the SCUM mod.</summary>
    public static double SpeedSustainableMps(double LoadKg, double GradePct,
        double EimdPct, double TerrainFrac, double TargetWatts)
    {
        double HighMps = 6.0; // above any in-game pace (max sprint 4.5 m/s)
        if (UsedW(LoadKg, HighMps, GradePct, EimdPct, TerrainFrac) <= TargetWatts)
            return HighMps;
        double LowMps = 0.0;
        for (int i = 0; i < 40; i++)
        {
            double MidMps = (LowMps + HighMps) / 2.0;
            if (UsedW(LoadKg, MidMps, GradePct, EimdPct, TerrainFrac) <= TargetWatts)
                LowMps = MidMps;
            else
                HighMps = MidMps;
        }
        return LowMps;
    }

    /// <summary>The metabolic rate IS the effort. Ladder climbing
    /// uses the published ladder rate (terrain does not apply to a fixed
    /// structure); no displacement uses the rest floor.</summary>
    public static double EffortW(double MassKg, double LoadKg, double SpeedMps,
        double GradePct, double TerrainFrac, double EimdPct,
        double SpeedVerticalMps = 0.0)
    {
        if (SpeedVerticalMps > 0.05)
        {
            double LadderWatts = LadderW(MassKg, LoadKg);
            return LadderWatts < WattsRest ? WattsRest : LadderWatts;
        }
        if (SpeedMps <= 1e-6)
            return WattsRest;
        double UsedWatts = LocomotionWatts(MassKg, LoadKg, SpeedMps, GradePct,
            1.0, EimdPct, TerrainFrac);
        return UsedWatts < WattsRest ? WattsRest : UsedWatts;
    }

    /// <summary>Performance rhythm: symmetric cosine about the 17:00 peak,
    /// ±5%. [D]</summary>
    public static double Circadian(double DayHour)
    {
        double radiansPhase = 2.0 * System.Math.PI
            * ((DayHour % 24.0) - CircadianPeakHours) / 24.0;
        return 1.0 + CircadianAmplitudeFrac * System.Math.Cos(radiansPhase);
    }

    /// <summary>Dynamic maximum: C = max(BONK_FLOOR, min(max_capacity,
    /// glycogen_store x damage_multiplier)). Refills never
    /// exceed it; when the ceiling falls, the reserve eases down to it.</summary>
    public static double CeilingPct(BodyState state, double CapacityPct)
    {
        double DamageMultiplierFrac = 1.0 - 0.5 * state.EimdPct / 100.0;
        double CeilingNowPct = state.GlycogenStorePct * DamageMultiplierFrac;
        if (CeilingNowPct > CapacityPct) CeilingNowPct = CapacityPct;
        if (CeilingNowPct < BonkFloorPct) CeilingNowPct = BonkFloorPct;
        return CeilingNowPct;
    }

    /// <summary>Effective critical power in watts: the fresh anchor modulated
    /// by glycogen (quadratic, endpoint -15% [V]), muscle damage (-0.4 per
    /// point of eimd [D]), and the circadian rhythm [D].</summary>
    public static double WattsCriticalPower(BodyState state, double TodHours)
    {
        double ChoFrac = 1.0 - CpChoLossFrac
            * (1.0 - state.GlycogenStorePct / 100.0)
            * (1.0 - state.GlycogenStorePct / 100.0);
        double EimdFrac = 1.0 - 0.4 * state.EimdPct / 100.0;
        return WattsCriticalPowerFresh * ChoFrac * EimdFrac * Circadian(TodHours);
    }

    /// <summary>Binary fuel supply: glycogen refuel needs dietary
    /// carbohydrate.</summary>
    public static double FuelFactor(double FuelFrac)
        => FuelFrac > FuelMinFrac ? 1.0 : 0.0;

    /// <summary>Hydration scales reserve refill between 0.5 and 1.0. [D]</summary>
    public static double ThirstFactor(double ThirstFrac)
        => ThirstMinFrac + (ThirstMaxFrac - ThirstMinFrac) * ThirstFrac;
}

/// <summary>Persisted per character, integrating on the world clock.
/// Restores exactly at load (world-frozen persistence).</summary>
public sealed class BodyState
{
    public double ReservePct { get; set; } = 100.0;
    public double GlycogenStorePct { get; set; } = 100.0;
    public double EimdPct { get; set; } = 0.0;
    public double ReserveRefillFastPct { get; set; } = 0.0;
    public double ReserveRefillSlowPct { get; set; } = 0.0;
    public bool Exhausted { get; set; } = false;

    public BodyState Clone() => new()
    {
        ReservePct = ReservePct,
        GlycogenStorePct = GlycogenStorePct,
        EimdPct = EimdPct,
        ReserveRefillFastPct = ReserveRefillFastPct,
        ReserveRefillSlowPct = ReserveRefillSlowPct,
        Exhausted = Exhausted,
    };

    /// <summary>World-frozen persistence: the exact state values.</summary>
    public System.Collections.Generic.Dictionary<string, object> ToDictionary() => new()
    {
        ["ReservePct"] = ReservePct,
        ["GlycogenStorePct"] = GlycogenStorePct,
        ["EimdPct"] = EimdPct,
        ["ReserveRefillFastPct"] = ReserveRefillFastPct,
        ["ReserveRefillSlowPct"] = ReserveRefillSlowPct,
        ["Exhausted"] = Exhausted,
    };

    /// <summary>Restore exactly what was saved — nothing recovers.</summary>
    public static BodyState FromDictionary(System.Collections.Generic.Dictionary<string, object> d)
        => new()
        {
            ReservePct = System.Convert.ToDouble(d["ReservePct"]),
            GlycogenStorePct = System.Convert.ToDouble(d["GlycogenStorePct"]),
            EimdPct = System.Convert.ToDouble(d["EimdPct"]),
            ReserveRefillFastPct = System.Convert.ToDouble(d["ReserveRefillFastPct"]),
            ReserveRefillSlowPct = System.Convert.ToDouble(d["ReserveRefillSlowPct"]),
            Exhausted = System.Convert.ToBoolean(d["Exhausted"]),
        };
}

/// <summary>One tick's inputs to the energy system.</summary>
public sealed class SimInputs
{
    public double SpeedMps { get; set; } = 0.0;
    public double GradePct { get; set; } = 0.0;
    public double LoadKg { get; set; } = 0.0;
    public double EnergyFrac { get; set; } = 1.0;
    public double ThirstFrac { get; set; } = 1.0;
    public bool Sleeping { get; set; } = false;
    public bool Combat { get; set; } = false;
    public string Surface { get; set; } = "grass";
    public double SpeedVerticalMps { get; set; } = 0.0;
    /// <summary>The in-world hour (circadian phase). The harness stamps the
    /// world clock's hour after advancing; Null -> 11.0, the circadian-
    /// neutral hour (factor exactly 1.0, no bias on critical power).</summary>
    public double? TodHours { get; set; } = null;
    /// <summary>Null -> Energy.MaxCapacityFedPct.</summary>
    public double? MaxCapacityPct { get; set; } = null;
}

/// <summary>What one tick produced, for inspection and recording.</summary>
public sealed class Snapshot
{
    public double ReservePct { get; init; }
    public double GlycogenStorePct { get; init; }
    public double EimdPct { get; init; }
    public double CeilingPct { get; init; }
    public double WattsEffort { get; init; }
    public double WattsCriticalPower { get; init; }
    /// <summary>The effective speed after pace caps (m/s); 0 at rest.</summary>
    public double SpeedMps { get; init; }
    public bool Drained { get; init; }
    public bool Exhausted { get; init; }
}

public static class EnergyStepExtensions
{
    /// <summary>
    /// One tick. ElapsedSec = game hours elapsed this tick (from the world
    /// clock). Integrates in the source's exact order; all clocks are the
    /// world clock.
    /// </summary>
    public static Snapshot Step(this BodyState state, SimInputs inp,
        double ElapsedGameHours)
    {
        // Exhaustion latch, maintained unconditionally: engages at the
        // entry threshold, releases at the release threshold, survives
        // reload (it re-derives from the persisted reserve).
        if (state.ReservePct <= Energy.ExhaustionEntryPct)
            state.Exhausted = true;
        else if (state.Exhausted && state.ReservePct >= Energy.ExhaustionReleasePct)
            state.Exhausted = false;

        double FuelFrac = Energy.FuelFactor(inp.EnergyFrac);
        double EffortWatts = 0.0;
        double wattsCriticalPower = 0.0;
        double SpeedMps = 0.0;
        bool drained = false;
        bool onLadder = inp.SpeedVerticalMps > 0.05;
        // Unknown surface: neutral terrain factor (1.0) and uncapped pace —
        // the SCUM mod's own fallback for a surface it has no index for.
        (double TerrainFrac, double MaxSpeedMps) =
            Energy.Surfaces.TryGetValue(inp.Surface, out var surface)
                ? surface : (1.0, 6.0);

        if (!inp.Sleeping && (inp.SpeedMps > 1e-6 || onLadder))
        {
            // Pace caps: terrain speed cap; bonk shuffles; exhaustion caps
            // at the fastest sub-CP pace — above CP the reserve cannot
            // sustain the pace, below it the reserve reconstitutes even
            // while moving, so refill runs while shuffling.
            double PaceMps = inp.SpeedMps;
            double PaceVerticalMps = inp.SpeedVerticalMps;
            if (PaceMps > MaxSpeedMps) PaceMps = MaxSpeedMps;
            if (state.GlycogenStorePct <= Energy.BonkFloorPct)
            {
                PaceMps *= Energy.ShuffleFrac;
                PaceVerticalMps *= Energy.ShuffleFrac; // a bonked climb is slower [D]
            }
            else if (state.Exhausted && PaceMps > 1e-6 && !onLadder)
            {
                double SustainableMps = Energy.SpeedSustainableMps(inp.LoadKg,
                    inp.GradePct, state.EimdPct, TerrainFrac,
                    Energy.WattsCriticalPower(state, inp.TodHours ?? 11.0));
                if (PaceMps > SustainableMps) PaceMps = SustainableMps;
            }
            if (PaceVerticalMps > 0.05)
                PaceMps = 0.0; // climbing: the horizontal gait is not used
            SpeedMps = PaceMps;

            // Effort in watts.
            if (inp.Combat)
                EffortWatts = Energy.WattsVo2max * Energy.CombatIntensityFrac;
            else if (onLadder)
                EffortWatts = Energy.LadderW(Energy.MassKg, inp.LoadKg);
            else
                EffortWatts = Energy.LocomotionWatts(Energy.MassKg, inp.LoadKg,
                    PaceMps, inp.GradePct, 1.0, state.EimdPct, TerrainFrac);
            if (EffortWatts < Energy.WattsRest)
                EffortWatts = Energy.WattsRest;

            wattsCriticalPower = Energy.WattsCriticalPower(state,
                inp.TodHours ?? 11.0);
            double SurplusWatts = EffortWatts - wattsCriticalPower;
            if (SurplusWatts < 0) SurplusWatts = 0.0;
            if (state.GlycogenStorePct <= Energy.BonkFloorPct)
                SurplusWatts = 0.0; // bonked: never drain the reserve further
            if (SurplusWatts > 0.0)
            {
                // Surplus watts cost the reserve: %/s = surplus / W' * 100.
                state.ReservePct -= 100.0 * SurplusWatts * ElapsedGameHours * 3600.0
                    / Energy.WholeBodyReserveJ;
                if (state.ReservePct < 0) state.ReservePct = 0.0;
                state.ReserveRefillFastPct = 0.0;
                state.ReserveRefillSlowPct = 0.0;
                drained = true;
            }

            // Glycogen burn: watts -> kcal/min -> carbohydrate
            // g/min (crossover at fraction of VO2max) -> muscle-glycogen
            // share -> percent of store. Oxidation caps at VO2max; demand
            // above it is reserve drain, never a faster burn.
            double BurnWatts = EffortWatts;
            if (BurnWatts > Energy.WattsVo2max) BurnWatts = Energy.WattsVo2max;
            double KcalMin = BurnWatts * 60.0 / 4184.0;
            double IntensityFrac = EffortWatts / Energy.WattsVo2max;
            double choG = KcalMin
                * Energy.PiecewiseLinear(Energy.CrossoverFrac, IntensityFrac)
                / Energy.ChoKcalPerG;
            double MuscleChoG = choG
                * Energy.PiecewiseLinear(Energy.MuscleShareFrac, IntensityFrac);
            state.GlycogenStorePct -= MuscleChoG / Energy.GlycogenStoreG
                * 100.0 * ElapsedGameHours * 60.0;
            if (state.GlycogenStorePct < 0) state.GlycogenStorePct = 0.0;

            // Muscle damage: downhill-only accrual, load term [D],
            // repeated-bout damp (prior damage reduces further damage).
            if (inp.GradePct < Energy.EimdAccrualGradePct)
            {
                double DeltaEimdPct = Energy.EccRateFrac
                    * (1.0 + 0.5 * inp.LoadKg / Energy.MassKg)
                    * PaceMps * System.Math.Abs(inp.GradePct) * ElapsedGameHours
                    * (1.0 - state.EimdPct / 200.0);
                state.EimdPct += DeltaEimdPct;
                if (state.EimdPct > 100.0) state.EimdPct = 100.0;
            }
        }

        // Glycogen refuel: sleep rate asleep, food rate awake, both requiring
        // fuel supply and saturating toward full.
        double RefillPctPerHour = inp.Sleeping
            ? Energy.SleepGlycogenPctPerHour : Energy.AwakeGlycogenPctPerHour;
        state.GlycogenStorePct += RefillPctPerHour * FuelFrac
            * (1.0 - state.GlycogenStorePct / 100.0) * ElapsedGameHours;
        if (state.GlycogenStorePct > 100.0) state.GlycogenStorePct = 100.0;

        // Muscle damage decays on the world clock.
        state.EimdPct *= System.Math.Exp(-ElapsedGameHours / Energy.EimdTauHours);

        double CapacityPct = inp.MaxCapacityPct ?? Energy.MaxCapacityFedPct;
        double CeilingNowPct = Energy.CeilingPct(state, CapacityPct);

        if (inp.Sleeping)
        {
            // Sleep is the fully-rested window: 20x dilation makes
            // phosphocreatine kinetics in real seconds meaningless, so the
            // reserve snaps to the ceiling on waking. [D]
            state.ReserveRefillFastPct = 0.0;
            state.ReserveRefillSlowPct = 0.0;
            state.ReservePct = CeilingNowPct;
        }
        else
        {
            double DeficitPct = CeilingNowPct - state.ReservePct;
            if (DeficitPct > 0 && !drained)
            {
                if (state.ReserveRefillFastPct == 0.0
                    && state.ReserveRefillSlowPct == 0.0)
                {
                    state.ReserveRefillFastPct =
                        Energy.ReserveRefillFastSharePct * DeficitPct;
                    state.ReserveRefillSlowPct =
                        Energy.ReserveRefillSlowSharePct * DeficitPct;
                }
                double ElapsedSec = ElapsedGameHours * 3600.0;
                // Refill is oxidative and independent of food and water at
                // the model level: the SCUM mod applied its thirst and
                // starvation penalties to the stamina bar only (spec §9
                // records a starved character refilling from empty at the
                // fed rate, ~66.5 at 10 min). The starvation penalty falls
                // on sprint work and glycogen instead.
                state.ReserveRefillFastPct *= System.Math.Exp(
                    -ElapsedSec / Energy.ReserveRefillFastTauSec);
                state.ReserveRefillSlowPct *= System.Math.Exp(
                    -ElapsedSec / Energy.ReserveRefillSlowTauSec);
                state.ReservePct = CeilingNowPct - state.ReserveRefillFastPct
                    - state.ReserveRefillSlowPct;
            }
            else
            {
                state.ReserveRefillFastPct = 0.0;
                state.ReserveRefillSlowPct = 0.0;
            }
        }

        if (state.ReservePct > CeilingNowPct)
        {
            // Press-down: the reserve eases toward the falling ceiling
            // (<= 0.1 %/game-second; hard floor at the ceiling).
            state.ReservePct -= 0.1 * ElapsedGameHours * 3600.0;
            if (state.ReservePct < CeilingNowPct) state.ReservePct = CeilingNowPct;
        }
        if (state.ReservePct < 0) state.ReservePct = 0.0;

        return new Snapshot
        {
            ReservePct = state.ReservePct,
            GlycogenStorePct = state.GlycogenStorePct,
            EimdPct = state.EimdPct,
            CeilingPct = CeilingNowPct,
            WattsEffort = EffortWatts,
            WattsCriticalPower = wattsCriticalPower,
            SpeedMps = SpeedMps,
            Drained = drained,
            Exhausted = state.Exhausted,
        };
    }

    /// <summary>A jump is a supra-critical-power impulse on the
    /// reserve. Refused when exhausted, bonked, or when the impulse would
    /// cross the exhaustion threshold — the reserve cannot pay what it
    /// does not hold.</summary>
    public static bool Jump(this BodyState state)
    {
        if (state.Exhausted
            || state.GlycogenStorePct <= Energy.BonkFloorPct
            || state.ReservePct - Energy.JumpDrainPct <= Energy.ExhaustionEntryPct)
            return false;
        state.ReservePct -= Energy.JumpDrainPct;
        if (state.ReservePct < 0) state.ReservePct = 0.0;
        state.ReserveRefillFastPct = 0.0;
        state.ReserveRefillSlowPct = 0.0;
        return true;
    }
}
