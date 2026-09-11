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
    public const double PctMaxCapacityFed = 87.0;
    /// <summary>[D] glycogen store bonk floor (hard floor).</summary>
    public const double PctBonkFloor = 20.0;
    /// <summary>[D] reserve exhaustion threshold (latched).</summary>
    public const double PctExhaustionEntry = 2.0;
    /// <summary>[D] latch release threshold.</summary>
    public const double PctExhaustionRelease = 10.0;
    /// <summary>[D] bonk speed fraction.</summary>
    public const double FracShuffle = 0.35;

    // --- reserve refill (spec §5.1)
    // Biphasic fit to Ferguson 2010's measured recovery points (37/65/86%
    // at 2/6/15 min). The paper reports a single curvilinear recovery
    // (t½ 234±32 s) with no biphasic fit; τ2 550 s falls between the
    // published two-component estimates, 256 s trained [Caen 2021] and
    // 862 s at full rest [Skiba 2012].
    public const double SecReserveRefillFastTau = 45.0;   // phosphocreatine-scale
    public const double SecReserveRefillSlowTau = 550.0;  // metabolite clearance
    public const double PctReserveRefillFastShare = 0.30;
    public const double PctReserveRefillSlowShare = 0.70;
    /// <summary>[D] whole-body W'. The 10-30 kJ span is the published
    /// range for whole-body values; single-limb measurements give arm
    /// cranking 9.2 ± 2.8 kJ and leg cycling 11.0 ± 4.0 kJ.
    /// Drain: %/s = surplus watts / 20000 * 100.</summary>
    public const double JWholeBodyReserve = 20000.0;
    /// <summary>[D] fuel ratio below which glycogen refuel = 0.</summary>
    public const double FracFuelMin = 0.05;
    /// <summary>[D] starved reserve refill factor. Inert at the model
    /// level (spec §9: a starved character refills at the fed rate); the
    /// SCUM mod applied it to the stamina bar only, so it is kept to match
    /// the mod's constant table and nothing reads it.</summary>
    public const double FracStarvedRefill = 0.5;
    /// <summary>[D] thirst factor bounds on reserve refill — inert at
    /// the model level, same as FracStarvedRefill.</summary>
    public const double FracThirstMin = 0.5;
    public const double FracThirstMax = 1.0;

    // --- glycogen store (spec §5.2)
    /// <summary>[D] working-muscle glycogen store (g). Total muscle
    /// glycogen runs 300-500 g in reference reviews; this is the working
    /// store the model tracks.</summary>
    public const double GGlycogenStore = 200.0;
    /// <summary>[V] carbohydrate energy density (kcal/g), the Atwater
    /// factor.</summary>
    public const double KcalPerGCho = 4.0;
    /// <summary>[T] energy-from-carbohydrate fraction vs relative intensity,
    /// clamped (the crossover).</summary>
    public static readonly double[] CrossoverFrac =
        { 0.25, 0.15, 0.50, 0.50, 0.70, 0.80, 1.00, 0.95 };
    /// <summary>[T] muscle-glycogen share of carbohydrate oxidation vs
    /// relative intensity.</summary>
    public static readonly double[] MuscleShareFrac =
        { 0.25, 0.10, 0.50, 0.50, 0.70, 0.70, 1.00, 0.85 };
    /// <summary>[D] %/h awake eating refuel.</summary>
    public const double PctPerHourAwakeGlycogen = 1.8;
    /// <summary>[V] %/h sleep refuel (Jentjens 2003, 5-8 mmol/kg/h).</summary>
    public const double PctPerHourSleepGlycogen = 7.0;

    // --- muscle damage (spec §5.2)
    /// <summary>[V] decay tau, game hours (95% healed at 4 days).</summary>
    public const double HoursEimdTau = 32.0;
    /// <summary>[D calibrated] downhill accrual rate.</summary>
    public const double FracEccRate = 0.45;
    /// <summary>[D] downhill grade threshold (percent): no damage accrues at
    /// or above it.</summary>
    public const double PctEimdAccrualGrade = -6.0;

    // --- intensity / critical power (spec §6)
    /// <summary>Reference body mass (kg) — a chosen reference, not a
    /// measured population value.</summary>
    public const double KgMass = 80.0;
    /// <summary>[D] reference VO2max (ml/kg/min). 42 sits around the 35th
    /// percentile of published norms for men aged 20-29 (median 45.4), so
    /// it is a low-average adult rather than an untrained one.</summary>
    public const double MlPerKgMinVo2max = 42.0;
    /// <summary>[V endpoint Clark 2019 / Norte 2026; quadratic shape [D]]
    /// critical-power loss at full glycogen depletion.</summary>
    public const double FracCpChoLoss = 0.15;
    /// <summary>[D] circadian amplitude. The measurement review reports
    /// 4-13% morning-to-evening strength change across muscles and 5-6% for
    /// grip; ±5% is this model's single figure for all of them.</summary>
    public const double FracCircadianAmplitude = 0.05;
    /// <summary>[D] performance peak hour. Measured strength peaks between
    /// 16:00 and 20:00 (Douglas, Hesketh &amp; Esser 2020); 17:00 is the
    /// model's chosen centre of that window.</summary>
    public const double HoursCircadianPeak = 17.0;
    /// <summary>[T] combat burst intensity (fraction of VO2max).</summary>
    public const double FracCombatIntensity = 0.75;
    /// <summary>[D from V band] damaged-legs oxygen penalty slope on the run
    /// curve, proportional to eimd: +4.9% at the typical post-hike E≈38,
    /// inside the published running-economy band. The penalty saturates at
    /// FracEimdCostMax so extreme damage never exceeds the published 3-7% band
    /// (Assumpção 2013 review).</summary>
    public const double FracEimdCost = 0.13;
    /// <summary>[V] published ceiling of running-economy impairment from
    /// muscle damage (3-7% band, Assumpção 2013).</summary>
    public const double FracEimdCostMax = 0.07;
    /// <summary>Active-rest cost floor, fraction of VO2max.</summary>
    public const double FracRestIntensity = 0.10;
    /// <summary>[V] Compendium of Physical Activities 2024, code 17130:
    /// climbing a ladder.</summary>
    public const double FracLadderMet = 8.0;
    /// <summary>[D] reserve cost of a jump (percent).</summary>
    public const double PctJumpDrain = 5.0;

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
    public static readonly System.Collections.Generic.Dictionary<string, (double FracTerrain, double MpsMaxSpeed)>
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
    public static double WattsFromVo2(double mlPerKgMin, double kgMass)
        => kgMass * mlPerKgMin * 0.001 * 20.9 * (1000.0 / 60.0);

    // Multiplication order matches the source (bit-for-bit intent).
    public static readonly double WattsVo2max =
        WattsFromVo2(MlPerKgMinVo2max, KgMass);
    public static readonly double WattsCriticalPowerFresh =
        0.70 * KgMass * MlPerKgMinVo2max * 0.001 * 20.9 * (1000.0 / 60.0);
    public static readonly double WattsRest = FracRestIntensity * WattsVo2max;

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
    public static double PandolfW(double kgMass, double kgLoad, double mpsSpeed,
        double pctGrade, double fracTerrain = 1.0)
    {
        double wattsLoadTerm = 2.0 * (kgMass + kgLoad)
            * (kgLoad / kgMass) * (kgLoad / kgMass);
        double wattsMoveTerm = (kgMass + kgLoad)
            * (1.5 * mpsSpeed * mpsSpeed + 0.35 * mpsSpeed * pctGrade);
        double wattsMetabolic = 1.5 * kgMass + wattsLoadTerm
            + fracTerrain * wattsMoveTerm;
        double wattsStanding = 1.5 * kgMass;
        return wattsMetabolic < wattsStanding ? wattsStanding : wattsMetabolic;
    }

    /// <summary>Minetti 2002 cost of running (J/kg/m) — the paper's
    /// 5th-order polynomial, clamped to the measured ±0.45 grade domain. [V]</summary>
    public static double MinettiCost(double fracGrade)
    {
        double i = fracGrade;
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
    public static double RunW(double kgMass, double kgLoad, double mpsSpeed,
        double pctGrade, double fracEcon = 1.0, double pctEimd = 0.0,
        double fracTerrain = 1.0)
    {
        double fracPenalty = FracEimdCost * pctEimd / 100.0;
        if (fracPenalty > FracEimdCostMax) fracPenalty = FracEimdCostMax;
        double jPerKgPerMetre = MinettiCost(pctGrade / 100.0) * fracEcon
                    * (1.0 + fracPenalty);
        return 1.5 * kgMass
             + 2.0 * (kgMass + kgLoad) * (kgLoad / kgMass) * (kgLoad / kgMass)
             + fracTerrain * jPerKgPerMetre * (kgMass + kgLoad) * mpsSpeed;
    }

    /// <summary>Cheaper of the walk and run curves. The walk/run transition
    /// is this minimum, chosen at each speed.</summary>
    public static double LocomotionWatts(double kgMass, double kgLoad,
        double mpsSpeed, double pctGrade, double fracEcon = 1.0,
        double pctEimd = 0.0, double fracTerrain = 1.0)
    {
        double wattsWalk = PandolfW(kgMass, kgLoad, mpsSpeed, pctGrade,
            fracTerrain);
        double wattsRun = RunW(kgMass, kgLoad, mpsSpeed, pctGrade, fracEcon,
            pctEimd, fracTerrain);
        return wattsRun < wattsWalk ? wattsRun : wattsWalk;
    }

    /// <summary>Vertical work at the published 8.0-MET ladder rate. The
    /// carried load rides at the same rate, applied to total mass.
    /// [V rate, D load scaling]</summary>
    public static double LadderW(double kgMass, double kgLoad)
        => FracLadderMet * 3.5 * kgMass * 0.001 * 20.9 * (1000.0 / 60.0)
           * ((kgMass + kgLoad) / kgMass);

    /// <summary>Locomotion watts used at speed v, floored at rest.</summary>
    public static double UsedW(double kgLoad, double mpsSpeed,
        double pctGrade, double pctEimd, double fracTerrain)
    {
        double wattsMetabolic = LocomotionWatts(KgMass, kgLoad, mpsSpeed,
            pctGrade, 1.0, pctEimd, fracTerrain);
        return wattsMetabolic < WattsRest ? WattsRest : wattsMetabolic;
    }

    /// <summary>Fastest speed whose used watts stay at or under the
    /// critical power target — critical power applied as a movement cap
    /// (exhaustion). 40-iteration bisection, as in the SCUM mod.</summary>
    public static double MpsSpeedSustainable(double kgLoad, double pctGrade,
        double pctEimd, double fracTerrain, double wattsTarget)
    {
        double mpsHigh = 6.0; // above any in-game pace (max sprint 4.5 m/s)
        if (UsedW(kgLoad, mpsHigh, pctGrade, pctEimd, fracTerrain) <= wattsTarget)
            return mpsHigh;
        double mpsLow = 0.0;
        for (int i = 0; i < 40; i++)
        {
            double mpsMid = (mpsLow + mpsHigh) / 2.0;
            if (UsedW(kgLoad, mpsMid, pctGrade, pctEimd, fracTerrain) <= wattsTarget)
                mpsLow = mpsMid;
            else
                mpsHigh = mpsMid;
        }
        return mpsLow;
    }

    /// <summary>The metabolic rate IS the effort. Ladder climbing
    /// uses the published ladder rate (terrain does not apply to a fixed
    /// structure); no displacement uses the rest floor.</summary>
    public static double EffortW(double kgMass, double kgLoad, double mpsSpeed,
        double pctGrade, double fracTerrain, double pctEimd,
        double mpsSpeedVertical = 0.0)
    {
        if (mpsSpeedVertical > 0.05)
        {
            double wattsLadder = LadderW(kgMass, kgLoad);
            return wattsLadder < WattsRest ? WattsRest : wattsLadder;
        }
        if (mpsSpeed <= 1e-6)
            return WattsRest;
        double wattsUsed = LocomotionWatts(kgMass, kgLoad, mpsSpeed, pctGrade,
            1.0, pctEimd, fracTerrain);
        return wattsUsed < WattsRest ? WattsRest : wattsUsed;
    }

    /// <summary>Performance rhythm: symmetric cosine about the 17:00 peak,
    /// ±5%. [D]</summary>
    public static double Circadian(double hoursOfDay)
    {
        double radiansPhase = 2.0 * System.Math.PI
            * ((hoursOfDay % 24.0) - HoursCircadianPeak) / 24.0;
        return 1.0 + FracCircadianAmplitude * System.Math.Cos(radiansPhase);
    }

    /// <summary>Dynamic maximum: C = max(BONK_FLOOR, min(max_capacity,
    /// glycogen_store x damage_multiplier)). Refills never
    /// exceed it; when the ceiling falls, the reserve eases down to it.</summary>
    public static double PctCeiling(BodyState state, double pctMaxCapacity)
    {
        double fracDamageMultiplier = 1.0 - 0.5 * state.PctEimd / 100.0;
        double pctCeiling = state.PctGlycogenStore * fracDamageMultiplier;
        if (pctCeiling > pctMaxCapacity) pctCeiling = pctMaxCapacity;
        if (pctCeiling < PctBonkFloor) pctCeiling = PctBonkFloor;
        return pctCeiling;
    }

    /// <summary>Effective critical power in watts: the fresh anchor modulated
    /// by glycogen (quadratic, endpoint -15% [V]), muscle damage (-0.4 per
    /// point of eimd [D]), and the circadian rhythm [D].</summary>
    public static double WattsCriticalPower(BodyState state, double hoursTod)
    {
        double fracCho = 1.0 - FracCpChoLoss
            * (1.0 - state.PctGlycogenStore / 100.0)
            * (1.0 - state.PctGlycogenStore / 100.0);
        double fracEimd = 1.0 - 0.4 * state.PctEimd / 100.0;
        return WattsCriticalPowerFresh * fracCho * fracEimd * Circadian(hoursTod);
    }

    /// <summary>Binary fuel supply: glycogen refuel needs dietary
    /// carbohydrate.</summary>
    public static double FuelFactor(double fracFuel)
        => fracFuel > FracFuelMin ? 1.0 : 0.0;

    /// <summary>Hydration scales reserve refill between 0.5 and 1.0. [D]</summary>
    public static double ThirstFactor(double fracThirst)
        => FracThirstMin + (FracThirstMax - FracThirstMin) * fracThirst;
}

/// <summary>Persisted per character, integrating on the world clock.
/// Restores exactly at load (world-frozen persistence).</summary>
public sealed class BodyState
{
    public double PctReserve { get; set; } = 100.0;
    public double PctGlycogenStore { get; set; } = 100.0;
    public double PctEimd { get; set; } = 0.0;
    public double PctReserveRefillFast { get; set; } = 0.0;
    public double PctReserveRefillSlow { get; set; } = 0.0;
    public bool Exhausted { get; set; } = false;

    public BodyState Clone() => new()
    {
        PctReserve = PctReserve,
        PctGlycogenStore = PctGlycogenStore,
        PctEimd = PctEimd,
        PctReserveRefillFast = PctReserveRefillFast,
        PctReserveRefillSlow = PctReserveRefillSlow,
        Exhausted = Exhausted,
    };

    /// <summary>World-frozen persistence: the exact state values.</summary>
    public System.Collections.Generic.Dictionary<string, object> ToDictionary() => new()
    {
        ["PctReserve"] = PctReserve,
        ["PctGlycogenStore"] = PctGlycogenStore,
        ["PctEimd"] = PctEimd,
        ["PctReserveRefillFast"] = PctReserveRefillFast,
        ["PctReserveRefillSlow"] = PctReserveRefillSlow,
        ["Exhausted"] = Exhausted,
    };

    /// <summary>Restore exactly what was saved — nothing recovers.</summary>
    public static BodyState FromDictionary(System.Collections.Generic.Dictionary<string, object> d)
        => new()
        {
            PctReserve = System.Convert.ToDouble(d["PctReserve"]),
            PctGlycogenStore = System.Convert.ToDouble(d["PctGlycogenStore"]),
            PctEimd = System.Convert.ToDouble(d["PctEimd"]),
            PctReserveRefillFast = System.Convert.ToDouble(d["PctReserveRefillFast"]),
            PctReserveRefillSlow = System.Convert.ToDouble(d["PctReserveRefillSlow"]),
            Exhausted = System.Convert.ToBoolean(d["Exhausted"]),
        };
}

/// <summary>One tick's inputs to the energy system.</summary>
public sealed class SimInputs
{
    public double MpsSpeed { get; set; } = 0.0;
    public double PctGrade { get; set; } = 0.0;
    public double KgLoad { get; set; } = 0.0;
    public double FracEnergy { get; set; } = 1.0;
    public double FracThirst { get; set; } = 1.0;
    public bool Sleeping { get; set; } = false;
    public bool Combat { get; set; } = false;
    public string Surface { get; set; } = "grass";
    public double MpsSpeedVertical { get; set; } = 0.0;
    /// <summary>The in-world hour (circadian phase). The harness stamps the
    /// world clock's hour after advancing; Null -> 11.0, the circadian-
    /// neutral hour (factor exactly 1.0, no bias on critical power).</summary>
    public double? HoursTod { get; set; } = null;
    /// <summary>Null -> Energy.PctMaxCapacityFed.</summary>
    public double? PctMaxCapacity { get; set; } = null;
}

/// <summary>What one tick produced, for inspection and recording.</summary>
public sealed class Snapshot
{
    public double PctReserve { get; init; }
    public double PctGlycogenStore { get; init; }
    public double PctEimd { get; init; }
    public double PctCeiling { get; init; }
    public double WattsEffort { get; init; }
    public double WattsCriticalPower { get; init; }
    /// <summary>The effective speed after pace caps (m/s); 0 at rest.</summary>
    public double MpsSpeed { get; init; }
    public bool Drained { get; init; }
    public bool Exhausted { get; init; }
}

public static class EnergyStepExtensions
{
    /// <summary>
    /// One tick. SecElapsed = game hours elapsed this tick (from the world
    /// clock). Integrates in the source's exact order; all clocks are the
    /// world clock.
    /// </summary>
    public static Snapshot Step(this BodyState state, SimInputs inp,
        double gameHoursElapsed)
    {
        // Exhaustion latch, maintained unconditionally: engages at the
        // entry threshold, releases at the release threshold, survives
        // reload (it re-derives from the persisted reserve).
        if (state.PctReserve <= Energy.PctExhaustionEntry)
            state.Exhausted = true;
        else if (state.Exhausted && state.PctReserve >= Energy.PctExhaustionRelease)
            state.Exhausted = false;

        double fracFuel = Energy.FuelFactor(inp.FracEnergy);
        double wattsEffort = 0.0;
        double wattsCriticalPower = 0.0;
        double mpsSpeed = 0.0;
        bool drained = false;
        bool onLadder = inp.MpsSpeedVertical > 0.05;
        // Unknown surface: neutral terrain factor (1.0) and uncapped pace —
        // the SCUM mod's own fallback for a surface it has no index for.
        (double fracTerrain, double mpsMaxSpeed) =
            Energy.Surfaces.TryGetValue(inp.Surface, out var surface)
                ? surface : (1.0, 6.0);

        if (!inp.Sleeping && (inp.MpsSpeed > 1e-6 || onLadder))
        {
            // Pace caps: terrain speed cap; bonk shuffles; exhaustion caps
            // at the fastest sub-CP pace — above CP the reserve cannot
            // sustain the pace, below it the reserve reconstitutes even
            // while moving, so refill runs while shuffling.
            double mpsPace = inp.MpsSpeed;
            double mpsPaceVertical = inp.MpsSpeedVertical;
            if (mpsPace > mpsMaxSpeed) mpsPace = mpsMaxSpeed;
            if (state.PctGlycogenStore <= Energy.PctBonkFloor)
            {
                mpsPace *= Energy.FracShuffle;
                mpsPaceVertical *= Energy.FracShuffle; // a bonked climb is slower [D]
            }
            else if (state.Exhausted && mpsPace > 1e-6 && !onLadder)
            {
                double mpsSustainable = Energy.MpsSpeedSustainable(inp.KgLoad,
                    inp.PctGrade, state.PctEimd, fracTerrain,
                    Energy.WattsCriticalPower(state, inp.HoursTod ?? 11.0));
                if (mpsPace > mpsSustainable) mpsPace = mpsSustainable;
            }
            if (mpsPaceVertical > 0.05)
                mpsPace = 0.0; // climbing: the horizontal gait is not used
            mpsSpeed = mpsPace;

            // Effort in watts.
            if (inp.Combat)
                wattsEffort = Energy.WattsVo2max * Energy.FracCombatIntensity;
            else if (onLadder)
                wattsEffort = Energy.LadderW(Energy.KgMass, inp.KgLoad);
            else
                wattsEffort = Energy.LocomotionWatts(Energy.KgMass, inp.KgLoad,
                    mpsPace, inp.PctGrade, 1.0, state.PctEimd, fracTerrain);
            if (wattsEffort < Energy.WattsRest)
                wattsEffort = Energy.WattsRest;

            wattsCriticalPower = Energy.WattsCriticalPower(state,
                inp.HoursTod ?? 11.0);
            double wattsSurplus = wattsEffort - wattsCriticalPower;
            if (wattsSurplus < 0) wattsSurplus = 0.0;
            if (state.PctGlycogenStore <= Energy.PctBonkFloor)
                wattsSurplus = 0.0; // bonked: never drain the reserve further
            if (wattsSurplus > 0.0)
            {
                // Surplus watts cost the reserve: %/s = surplus / W' * 100.
                state.PctReserve -= 100.0 * wattsSurplus * gameHoursElapsed * 3600.0
                    / Energy.JWholeBodyReserve;
                if (state.PctReserve < 0) state.PctReserve = 0.0;
                state.PctReserveRefillFast = 0.0;
                state.PctReserveRefillSlow = 0.0;
                drained = true;
            }

            // Glycogen burn: watts -> kcal/min -> carbohydrate
            // g/min (crossover at fraction of VO2max) -> muscle-glycogen
            // share -> percent of store. Oxidation caps at VO2max; demand
            // above it is reserve drain, never a faster burn.
            double wattsBurn = wattsEffort;
            if (wattsBurn > Energy.WattsVo2max) wattsBurn = Energy.WattsVo2max;
            double kcalPerMin = wattsBurn * 60.0 / 4184.0;
            double fracIntensity = wattsEffort / Energy.WattsVo2max;
            double gCho = kcalPerMin
                * Energy.PiecewiseLinear(Energy.CrossoverFrac, fracIntensity)
                / Energy.KcalPerGCho;
            double gMuscleCho = gCho
                * Energy.PiecewiseLinear(Energy.MuscleShareFrac, fracIntensity);
            state.PctGlycogenStore -= gMuscleCho / Energy.GGlycogenStore
                * 100.0 * gameHoursElapsed * 60.0;
            if (state.PctGlycogenStore < 0) state.PctGlycogenStore = 0.0;

            // Muscle damage: downhill-only accrual, load term [D],
            // repeated-bout damp (prior damage reduces further damage).
            if (inp.PctGrade < Energy.PctEimdAccrualGrade)
            {
                double pctDeltaEimd = Energy.FracEccRate
                    * (1.0 + 0.5 * inp.KgLoad / Energy.KgMass)
                    * mpsPace * System.Math.Abs(inp.PctGrade) * gameHoursElapsed
                    * (1.0 - state.PctEimd / 200.0);
                state.PctEimd += pctDeltaEimd;
                if (state.PctEimd > 100.0) state.PctEimd = 100.0;
            }
        }

        // Glycogen refuel: sleep rate asleep, food rate awake, both requiring
        // fuel supply and saturating toward full.
        double pctPerHourRefill = inp.Sleeping
            ? Energy.PctPerHourSleepGlycogen : Energy.PctPerHourAwakeGlycogen;
        state.PctGlycogenStore += pctPerHourRefill * fracFuel
            * (1.0 - state.PctGlycogenStore / 100.0) * gameHoursElapsed;
        if (state.PctGlycogenStore > 100.0) state.PctGlycogenStore = 100.0;

        // Muscle damage decays on the world clock.
        state.PctEimd *= System.Math.Exp(-gameHoursElapsed / Energy.HoursEimdTau);

        double pctMaxCapacity = inp.PctMaxCapacity ?? Energy.PctMaxCapacityFed;
        double pctCeiling = Energy.PctCeiling(state, pctMaxCapacity);

        if (inp.Sleeping)
        {
            // Sleep is the fully-rested window: 20x dilation makes
            // phosphocreatine kinetics in real seconds meaningless, so the
            // reserve snaps to the ceiling on waking. [D]
            state.PctReserveRefillFast = 0.0;
            state.PctReserveRefillSlow = 0.0;
            state.PctReserve = pctCeiling;
        }
        else
        {
            double pctDeficit = pctCeiling - state.PctReserve;
            if (pctDeficit > 0 && !drained)
            {
                if (state.PctReserveRefillFast == 0.0
                    && state.PctReserveRefillSlow == 0.0)
                {
                    state.PctReserveRefillFast =
                        Energy.PctReserveRefillFastShare * pctDeficit;
                    state.PctReserveRefillSlow =
                        Energy.PctReserveRefillSlowShare * pctDeficit;
                }
                double secElapsed = gameHoursElapsed * 3600.0;
                // Refill is oxidative and independent of food and water at
                // the model level: the SCUM mod applied its thirst and
                // starvation penalties to the stamina bar only (spec §9
                // records a starved character refilling from empty at the
                // fed rate, ~66.5 at 10 min). The starvation penalty falls
                // on sprint work and glycogen instead.
                state.PctReserveRefillFast *= System.Math.Exp(
                    -secElapsed / Energy.SecReserveRefillFastTau);
                state.PctReserveRefillSlow *= System.Math.Exp(
                    -secElapsed / Energy.SecReserveRefillSlowTau);
                state.PctReserve = pctCeiling - state.PctReserveRefillFast
                    - state.PctReserveRefillSlow;
            }
            else
            {
                state.PctReserveRefillFast = 0.0;
                state.PctReserveRefillSlow = 0.0;
            }
        }

        if (state.PctReserve > pctCeiling)
        {
            // Press-down: the reserve eases toward the falling ceiling
            // (<= 0.1 %/game-second; hard floor at the ceiling).
            state.PctReserve -= 0.1 * gameHoursElapsed * 3600.0;
            if (state.PctReserve < pctCeiling) state.PctReserve = pctCeiling;
        }
        if (state.PctReserve < 0) state.PctReserve = 0.0;

        return new Snapshot
        {
            PctReserve = state.PctReserve,
            PctGlycogenStore = state.PctGlycogenStore,
            PctEimd = state.PctEimd,
            PctCeiling = pctCeiling,
            WattsEffort = wattsEffort,
            WattsCriticalPower = wattsCriticalPower,
            MpsSpeed = mpsSpeed,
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
            || state.PctGlycogenStore <= Energy.PctBonkFloor
            || state.PctReserve - Energy.PctJumpDrain <= Energy.PctExhaustionEntry)
            return false;
        state.PctReserve -= Energy.PctJumpDrain;
        if (state.PctReserve < 0) state.PctReserve = 0.0;
        state.PctReserveRefillFast = 0.0;
        state.PctReserveRefillSlow = 0.0;
        return true;
    }
}
