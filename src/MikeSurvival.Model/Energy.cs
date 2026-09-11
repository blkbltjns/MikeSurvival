namespace MikeSurvival.Model;

/// <summary>The three muscle groups. Each carries its own reserve tank, its own
/// refill pools and its own strength; a tank drains only from its own group's
/// work.</summary>
public enum MuscleGroup
{
    Legs = 0,
    Arms = 1,
    Trunk = 2,
}

/// <summary>What kind of act is being billed. The class decides how an act's
/// metabolic watts are split across the three groups.</summary>
public enum ActClass
{
    Locomotion,
    Hauling,
    HandCarry,
    Combat,
}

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
/// - Thirst and starvation do not slow the refill of a reserve. In the
///   SCUM mod they only moved the stamina bar's smoothing; the pool decay
///   rates below are the physiology.
/// - Surfaces are keyed by name rather than by the source engine's surface
///   index.
/// - Maximum reserve capacity is passed in (default 87, the fed ceiling).
///   How this game derives it from body state is an undecided design point.
/// </summary>
public static class Energy
{
    // --- body reference (spec §6)
    /// <summary>Reference body mass (kg) — a chosen reference, not a
    /// measured population value.</summary>
    public const double MassKg = 80.0;
    /// <summary>[D] reference VO2max (ml/kg/min). 42 sits around the 35th
    /// percentile of published norms for men aged 20-29 (median 45.4), so
    /// it is a low-average adult rather than an untrained one.</summary>
    public const double Vo2maxMlPerKgMin = 42.0;

    // --- reserves and limits (spec §5)
    /// <summary>[T] fed, fresh ceiling anchor (spec A_RATIO 0.87).
    /// Placeholder — real derivation undecided.</summary>
    public const double MaxCapacityFedPct = 87.0;
    /// <summary>[D] glycogen store bonk floor (hard floor).</summary>
    public const double BonkFloorPct = 20.0;
    /// <summary>[D] tank exhaustion threshold (latched).</summary>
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

    /// <summary>[D] Tank sizes. W' is measured per limb, not partitioned by
    /// muscle group, so this split is the model's: single-limb measurements
    /// run 9.2 ± 2.8 kJ for arm cranking and 11.0 ± 4.0 kJ for leg cycling
    /// against a whole-body span of 10-30 kJ. Tank fulls: legs 13 kJ,
    /// arms 5 kJ, trunk 2 kJ. A tank is stored as a percent of its own full,
    /// so every group's scale runs 0 to 100 whatever its size in joules.</summary>
    public static readonly System.Collections.Generic.Dictionary<MuscleGroup, double> TankJ = new()
    {
        [MuscleGroup.Legs] = 13000.0,
        [MuscleGroup.Arms] = 5000.0,
        [MuscleGroup.Trunk] = 2000.0,
    };

    /// <summary>[D] The whole-body W' the three tanks divide. Kept because
    /// the SUM of the tanks is the published whole-body scale.</summary>
    public const double WholeBodyReserveJ = 20000.0;

    /// <summary>[D] Each group's sustainable line: effort above it drains that
    /// group's tank, effort below it lets the tank refill even while moving.
    /// Legs carry the whole-body sustainable rate, because that rate comes
    /// from leg-dominant work. Arms take measured arm-crank critical power,
    /// which runs 90-105 W in recreationally active men. Trunk is a design
    /// constant for the postural stabilizers.</summary>
    public static readonly System.Collections.Generic.Dictionary<MuscleGroup, double> GroupLineWatts = new()
    {
        [MuscleGroup.Legs] = 0.70 * MassKg * Vo2maxMlPerKgMin * 0.001 * 20.9
            * (1000.0 / 60.0),
        [MuscleGroup.Arms] = 100.0,
        [MuscleGroup.Trunk] = 210.0,
    };

    /// <summary>[D] How an act's metabolic watts split across the groups, by
    /// activity type: locomotion (walking, running, climbing, stairs)
    /// 85/5/10; hauling and pulling 45/30/25; carrying in the hands 55/20/25;
    /// combat 40/35/25. The three always add back to the whole effort.</summary>
    public static readonly System.Collections.Generic.Dictionary<
        ActClass, (double Legs, double Arms, double Trunk)> AllocationFrac = new()
    {
        [ActClass.Locomotion] = (0.85, 0.05, 0.10),
        [ActClass.Hauling] = (0.45, 0.30, 0.25),
        [ActClass.HandCarry] = (0.55, 0.20, 0.25),
        [ActClass.Combat] = (0.40, 0.35, 0.25),
    };

    /// <summary>[D] How much of the penalty one drained group applies to the
    /// others, before its mass scaling: the −38% measured when the first leg
    /// is fatigued by electrical stimulation with no central drive involved
    /// (Laginestra 2021).</summary>
    public const double CouplingPenaltyFrac = 0.38;

    /// <summary>[D] The mass scaling on that penalty — legs 1.0, trunk 0.6,
    /// arms 0.4 — so handgrip-scale fatigue transfers almost nothing.</summary>
    public static readonly System.Collections.Generic.Dictionary<MuscleGroup, double> CouplingMassFrac = new()
    {
        [MuscleGroup.Legs] = 1.0,
        [MuscleGroup.Arms] = 0.4,
        [MuscleGroup.Trunk] = 0.6,
    };

    /// <summary>[D] Countdown from the last trigger, in minutes.</summary>
    public const double CouplingDecayMin = 15.0;
    /// <summary>[D] A further drained group adds half its own penalty.</summary>
    public const double CouplingAdditionalFrac = 0.5;
    /// <summary>[D] Ceiling on the total penalty.</summary>
    public const double CouplingPenaltyMaxFrac = 0.60;
    /// <summary>[D] A group triggers the penalty at this tank level.</summary>
    public const double CouplingTriggerTankPct = 2.0;
    /// <summary>[D] Or at this strength.</summary>
    public const double CouplingTriggerStrengthPct = 10.0;
    /// <summary>[D] Groups start fresh.</summary>
    public const double StrengthFreshPct = 100.0;

    /// <summary>[D] fuel ratio below which glycogen refuel = 0.</summary>
    public const double FuelMinFrac = 0.05;
    /// <summary>[D] starved refill factor. Inert at the model
    /// level (spec §9: a starved character refills at the fed rate); the
    /// SCUM mod applied it to the stamina bar only, so it is kept to match
    /// the mod's constant table and nothing reads it.</summary>
    public const double StarvedRefillFrac = 0.5;
    /// <summary>[D] thirst factor bounds on refill — inert at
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
    /// <summary>[D] the legs' tank cost of a jump (percent).</summary>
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

    /// <summary>An act's metabolic watts split across the three groups by its
    /// activity type. The shares always add back to the whole effort.</summary>
    public static double[] WattsPerGroup(double WattsTotal, ActClass ActClass)
    {
        var (LegsFrac, ArmsFrac, TrunkFrac) = AllocationFrac[ActClass];
        return new[]
        {
            WattsTotal * LegsFrac,
            WattsTotal * ArmsFrac,
            WattsTotal * TrunkFrac,
        };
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
    /// mass; applying the same rate per kilogram to the pack is the model's
    /// choice, not a measurement. [V rate, D load scaling]</summary>
    public static double LadderW(double MassKg, double LoadKg)
        => LadderMetFrac * 3.5 * MassKg * 0.001 * 20.9 * (1000.0 / 60.0)
           * ((MassKg + LoadKg) / MassKg);

    /// <summary>Locomotion watts used at a speed, floored at rest.</summary>
    public static double UsedW(double LoadKg, double SpeedMps,
        double GradePct, double EimdPct, double TerrainFrac)
    {
        double MetabolicWatts = LocomotionWatts(Energy.MassKg, LoadKg, SpeedMps,
            GradePct, 1.0, EimdPct, TerrainFrac);
        return MetabolicWatts < WattsRest ? WattsRest : MetabolicWatts;
    }

    /// <summary>Watts the whole body can move at before the given group's own
    /// sustainable line is reached, for locomotion. The group's share of the
    /// effort is compared against its line, so the pace a drained group
    /// supports is the pace at which its share stops rising.</summary>
    public static double WattsForGroupAtLine(MuscleGroup Group, double TargetWatts)
    {
        var (LegsFrac, ArmsFrac, TrunkFrac) = AllocationFrac[ActClass.Locomotion];
        double ShareFrac = Group switch
        {
            MuscleGroup.Legs => LegsFrac,
            MuscleGroup.Arms => ArmsFrac,
            _ => TrunkFrac,
        };
        return TargetWatts / ShareFrac;
    }

    /// <summary>Fastest speed whose used watts stay at or under the
    /// critical power target — critical power applied as a movement cap
    /// (exhaustion), solved against the named group's line. 40-iteration
    /// bisection, as in the SCUM mod.</summary>
    public static double SpeedSustainableMps(double LoadKg, double GradePct,
        double EimdPct, double TerrainFrac, double TargetWatts,
        MuscleGroup Group = MuscleGroup.Legs)
    {
        double WattsAtLine = WattsForGroupAtLine(Group, TargetWatts);
        double HighMps = 6.0; // above any in-game pace (max sprint 4.5 m/s)
        if (UsedW(LoadKg, HighMps, GradePct, EimdPct, TerrainFrac) <= WattsAtLine)
            return HighMps;
        double LowMps = 0.0;
        for (int i = 0; i < 40; i++)
        {
            double MidMps = (LowMps + HighMps) / 2.0;
            if (UsedW(LoadKg, MidMps, GradePct, EimdPct, TerrainFrac) <= WattsAtLine)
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
        double PhaseRadians = 2.0 * System.Math.PI
            * ((DayHour % 24.0) - CircadianPeakHours) / 24.0;
        return 1.0 + CircadianAmplitudeFrac * System.Math.Cos(PhaseRadians);
    }

    /// <summary>How full one group's tank can be. The legs' ceiling carries
    /// the damage multiplier; arms and trunk do not — the damage is a legs
    /// condition.</summary>
    public static double CeilingPctFor(BodyState State, MuscleGroup Group)
    {
        double DamageMultiplierFrac = Group == MuscleGroup.Legs
            ? 1.0 - 0.5 * State.EimdPct / 100.0
            : 1.0;
        double CeilingNowPct = State.GlycogenStorePct * DamageMultiplierFrac;
        if (CeilingNowPct > MaxCapacityFedPct) CeilingNowPct = MaxCapacityFedPct;
        if (CeilingNowPct < BonkFloorPct) CeilingNowPct = BonkFloorPct;
        return CeilingNowPct;
    }

    /// <summary>Effective critical power in watts for the whole body: the
    /// fresh anchor modulated by glycogen (quadratic, endpoint -15% [V]),
    /// muscle damage (-0.4 per point of eimd [D]), and the circadian rhythm
    /// [D]. This is the legs' line, since the whole-body rate comes from
    /// leg-dominant work.</summary>
    public static double WattsCriticalPower(BodyState State, double TodHours)
    {
        double ChoFrac = 1.0 - CpChoLossFrac
            * (1.0 - State.GlycogenStorePct / 100.0)
            * (1.0 - State.GlycogenStorePct / 100.0);
        double EimdFrac = 1.0 - 0.4 * State.EimdPct / 100.0;
        return WattsCriticalPowerFresh * ChoFrac * EimdFrac * Circadian(TodHours);
    }

    /// <summary>The line one group drains against right now: its published
    /// rate, modulated by glycogen and the circadian rhythm, and scaled by
    /// the group's strength. Only the legs' line carries the damage factor.</summary>
    public static double GroupLineWattsNow(BodyState State, MuscleGroup Group,
        double TodHours)
    {
        double BaseWatts = Group == MuscleGroup.Legs
            ? WattsCriticalPower(State, TodHours)
            : GroupLineWatts[Group]
                * Circadian(TodHours)
                * (1.0 - CpChoLossFrac
                    * (1.0 - State.GlycogenStorePct / 100.0)
                    * (1.0 - State.GlycogenStorePct / 100.0));
        return BaseWatts * State.StrengthPctOf(Group) / StrengthFreshPct;
    }

    /// <summary>The rate a group can still be asked for, given what its tank
    /// has in it. Coupling does not move the group's line — the critical power
    /// is unchanged — but it does cut how much of that line the group can
    /// reach, because the body withdraws drive earlier. This is the figure the
    /// pace cap and act refusal are solved against.</summary>
    public static double WattsAtReserve(BodyState State, MuscleGroup Group,
        double TodHours)
        => GroupLineWattsNow(State, Group, TodHours)
            * State.UsableReservePct(Group) / 100.0;

    /// <summary>Binary fuel supply: glycogen refuel needs dietary
    /// carbohydrate.</summary>
    public static double FuelFactor(double FuelFrac)
        => FuelFrac > FuelMinFrac ? 1.0 : 0.0;

    /// <summary>Hydration scales refill between 0.5 and 1.0. [D]</summary>
    public static double ThirstFactor(double ThirstFrac)
        => ThirstMinFrac + (ThirstMaxFrac - ThirstMinFrac) * ThirstFrac;
}

/// <summary>Persisted per character, integrating on the world clock.
/// Restores exactly at load (world-frozen persistence). One tank, one pair of
/// refill pools and one strength per muscle group.</summary>
public sealed class BodyState
{
    private const int GroupCount = 3;

    private readonly double[] _ReservePct = new double[GroupCount];
    private readonly double[] _ReserveRefillFastPct = new double[GroupCount];
    private readonly double[] _ReserveRefillSlowPct = new double[GroupCount];
    private readonly double[] _StrengthPct = new double[GroupCount];
    private readonly bool[] _Exhausted = new bool[GroupCount];
    private readonly bool[] _CouplingLatched = new bool[GroupCount];
    private readonly double[] _CouplingTimerMin = new double[GroupCount];

    public BodyState()
    {
        for (int i = 0; i < GroupCount; i++)
        {
            _ReservePct[i] = Energy.MaxCapacityFedPct;
            _StrengthPct[i] = Energy.StrengthFreshPct;
        }
    }

    private static int Index(MuscleGroup Group) => (int)Group;

    // --- per-group reserves, as a percent of that group's own full

    public double ReservePctOf(MuscleGroup Group) => _ReservePct[Index(Group)];
    public void ReservePctOf(MuscleGroup Group, double ValuePct)
        => _ReservePct[Index(Group)] = ValuePct;
    public double ReserveRefillFastPctOf(MuscleGroup Group)
        => _ReserveRefillFastPct[Index(Group)];
    public void ReserveRefillFastPctOf(MuscleGroup Group, double ValuePct)
        => _ReserveRefillFastPct[Index(Group)] = ValuePct;
    public double ReserveRefillSlowPctOf(MuscleGroup Group)
        => _ReserveRefillSlowPct[Index(Group)];
    public void ReserveRefillSlowPctOf(MuscleGroup Group, double ValuePct)
        => _ReserveRefillSlowPct[Index(Group)] = ValuePct;

    public double ReserveLegsPct
    {
        get => ReservePctOf(MuscleGroup.Legs);
        set => ReservePctOf(MuscleGroup.Legs, value);
    }
    public double ReserveArmsPct
    {
        get => ReservePctOf(MuscleGroup.Arms);
        set => ReservePctOf(MuscleGroup.Arms, value);
    }
    public double ReserveTrunkPct
    {
        get => ReservePctOf(MuscleGroup.Trunk);
        set => ReservePctOf(MuscleGroup.Trunk, value);
    }

    public double ReserveRefillFastLegsPct
    {
        get => ReserveRefillFastPctOf(MuscleGroup.Legs);
        set => ReserveRefillFastPctOf(MuscleGroup.Legs, value);
    }
    public double ReserveRefillSlowLegsPct
    {
        get => ReserveRefillSlowPctOf(MuscleGroup.Legs);
        set => ReserveRefillSlowPctOf(MuscleGroup.Legs, value);
    }
    public double ReserveRefillFastArmsPct
    {
        get => ReserveRefillFastPctOf(MuscleGroup.Arms);
        set => ReserveRefillFastPctOf(MuscleGroup.Arms, value);
    }
    public double ReserveRefillSlowArmsPct
    {
        get => ReserveRefillSlowPctOf(MuscleGroup.Arms);
        set => ReserveRefillSlowPctOf(MuscleGroup.Arms, value);
    }
    public double ReserveRefillFastTrunkPct
    {
        get => ReserveRefillFastPctOf(MuscleGroup.Trunk);
        set => ReserveRefillFastPctOf(MuscleGroup.Trunk, value);
    }
    public double ReserveRefillSlowTrunkPct
    {
        get => ReserveRefillSlowPctOf(MuscleGroup.Trunk);
        set => ReserveRefillSlowPctOf(MuscleGroup.Trunk, value);
    }

    /// <summary>The three tanks as one figure: their mean. Writing it sets all
    /// three, which is what a caller that thinks in one reserve wants.</summary>
    public double ReservePct
    {
        get => (_ReservePct[0] + _ReservePct[1] + _ReservePct[2]) / GroupCount;
        set
        {
            for (int i = 0; i < GroupCount; i++) _ReservePct[i] = value;
        }
    }

    // --- per-group exhaustion latches

    public bool ExhaustedOf(MuscleGroup Group) => _Exhausted[Index(Group)];
    public void SetExhausted(MuscleGroup Group, bool Value)
        => _Exhausted[Index(Group)] = Value;

    public bool ExhaustedLegs
    {
        get => ExhaustedOf(MuscleGroup.Legs);
        set => SetExhausted(MuscleGroup.Legs, value);
    }
    public bool ExhaustedArms
    {
        get => ExhaustedOf(MuscleGroup.Arms);
        set => SetExhausted(MuscleGroup.Arms, value);
    }
    public bool ExhaustedTrunk
    {
        get => ExhaustedOf(MuscleGroup.Trunk);
        set => SetExhausted(MuscleGroup.Trunk, value);
    }
    public bool Exhausted
    {
        get => _Exhausted[0] || _Exhausted[1] || _Exhausted[2];
        set
        {
            for (int i = 0; i < GroupCount; i++) _Exhausted[i] = value;
        }
    }

    // --- strength, per group. The pools and the loss law are not built yet;
    // what is here is what the coupling trigger reads.

    public double StrengthPctOf(MuscleGroup Group) => _StrengthPct[Index(Group)];
    public void StrengthPctOf(MuscleGroup Group, double ValuePct)
        => _StrengthPct[Index(Group)] = ValuePct;

    public double StrengthLegsPct
    {
        get => StrengthPctOf(MuscleGroup.Legs);
        set => StrengthPctOf(MuscleGroup.Legs, value);
    }
    public double StrengthArmsPct
    {
        get => StrengthPctOf(MuscleGroup.Arms);
        set => StrengthPctOf(MuscleGroup.Arms, value);
    }
    public double StrengthTrunkPct
    {
        get => StrengthPctOf(MuscleGroup.Trunk);
        set => StrengthPctOf(MuscleGroup.Trunk, value);
    }

    // --- cross-group coupling

    public bool CouplingLatchedOf(MuscleGroup Group) => _CouplingLatched[Index(Group)];
    public double CouplingTimerMinOf(MuscleGroup Group)
        => _CouplingTimerMin[Index(Group)];

    public bool IsDrainedSource(MuscleGroup Group) =>
        _ReservePct[Index(Group)] <= Energy.CouplingTriggerTankPct
        || _StrengthPct[Index(Group)] <= Energy.CouplingTriggerStrengthPct;

    /// <summary>How much this group's usable reserve is cut by the others being
    /// drained: 38% for the first, scaled by the drained group's mass, half
    /// again for each further drained group, capped at 60%. The group's own
    /// drain does not penalise itself.</summary>
    public double CouplingPenaltyFrac(MuscleGroup Group)
    {
        double PenaltyFrac = 0.0;
        bool First = true;
        foreach (MuscleGroup Other in BodyState.AllGroups)
        {
            if (Other == Group) continue;
            bool Active = IsDrainedSource(Other)
                || (_CouplingLatched[Index(Other)]
                    && _CouplingTimerMin[Index(Other)] > 0.0);
            if (!Active) continue;
            double ThisPenaltyFrac = Energy.CouplingPenaltyFrac
                * Energy.CouplingMassFrac[Other];
            PenaltyFrac += First ? ThisPenaltyFrac
                : Energy.CouplingAdditionalFrac * ThisPenaltyFrac;
            First = false;
        }
        return PenaltyFrac > Energy.CouplingPenaltyMaxFrac
            ? Energy.CouplingPenaltyMaxFrac : PenaltyFrac;
    }
    public void SetCoupling(MuscleGroup Group, bool Latched, double RemainingMin)
    {
        _CouplingLatched[Index(Group)] = Latched;
        _CouplingTimerMin[Index(Group)] = RemainingMin;
    }

    /// <summary>What the group's tank can actually be used for right now: the
    /// tank less the coupling penalty. The tank itself is not touched.</summary>
    public double UsableReservePct(MuscleGroup Group)
        => _ReservePct[Index(Group)] * (1.0 - CouplingPenaltyFrac(Group));

    // --- persistence and copying

    public BodyState Clone()
    {
        var Copy = new BodyState();
        for (int i = 0; i < GroupCount; i++)
        {
            Copy._ReservePct[i] = _ReservePct[i];
            Copy._ReserveRefillFastPct[i] = _ReserveRefillFastPct[i];
            Copy._ReserveRefillSlowPct[i] = _ReserveRefillSlowPct[i];
            Copy._StrengthPct[i] = _StrengthPct[i];
            Copy._Exhausted[i] = _Exhausted[i];
            Copy._CouplingLatched[i] = _CouplingLatched[i];
            Copy._CouplingTimerMin[i] = _CouplingTimerMin[i];
        }
        Copy.GlycogenStorePct = GlycogenStorePct;
        Copy.EimdPct = EimdPct;
        return Copy;
    }

    public double PctGlycogenStore { get; set; } = 100.0;
    public double PctEimd { get; set; } = 0.0;

    /// <summary><see cref="PctGlycogenStore"/> under its older name.</summary>
    public double GlycogenStorePct
    {
        get => PctGlycogenStore;
        set => PctGlycogenStore = value;
    }

    /// <summary><see cref="PctEimd"/> under its older name.</summary>
    public double EimdPct
    {
        get => PctEimd;
        set => PctEimd = value;
    }

    /// <summary>The three groups, for iteration. Enum.GetValues has no
    /// generic overload on the netstandard2.1 surface.</summary>
    public static readonly MuscleGroup[] AllGroups =
    {
        MuscleGroup.Legs,
        MuscleGroup.Arms,
        MuscleGroup.Trunk,
    };

    /// <summary>World-frozen persistence: the exact state values.</summary>
    public System.Collections.Generic.Dictionary<string, object> ToDictionary()
    {
        var Saved = new System.Collections.Generic.Dictionary<string, object>
        {
            ["GlycogenStorePct"] = PctGlycogenStore,
            ["EimdPct"] = PctEimd,
        };
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            Saved["Reserve" + Group + "Pct"] = ReservePctOf(Group);
            Saved["ReserveRefillFast" + Group + "Pct"] = ReserveRefillFastPctOf(Group);
            Saved["ReserveRefillSlow" + Group + "Pct"] = ReserveRefillSlowPctOf(Group);
            Saved["Strength" + Group + "Pct"] = StrengthPctOf(Group);
            Saved["Exhausted" + Group] = ExhaustedOf(Group);
        }
        return Saved;
    }

    /// <summary>Restore exactly what was saved — nothing recovers.</summary>
    public static BodyState FromDictionary(
        System.Collections.Generic.Dictionary<string, object> d)
    {
        var Restored = new BodyState
        {
            PctGlycogenStore = System.Convert.ToDouble(d["GlycogenStorePct"]),
            PctEimd = System.Convert.ToDouble(d["EimdPct"]),
        };
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            Restored.ReservePctOf(Group,
                System.Convert.ToDouble(d["Reserve" + Group + "Pct"]));
            Restored.ReserveRefillFastPctOf(Group,
                System.Convert.ToDouble(d["ReserveRefillFast" + Group + "Pct"]));
            Restored.ReserveRefillSlowPctOf(Group,
                System.Convert.ToDouble(d["ReserveRefillSlow" + Group + "Pct"]));
            Restored.StrengthPctOf(Group,
                System.Convert.ToDouble(d["Strength" + Group + "Pct"]));
            Restored.SetExhausted(Group,
                System.Convert.ToBoolean(d["Exhausted" + Group]));
        }
        return Restored;
    }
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
    /// <summary>The three tanks as one figure: their mean.</summary>
    public double ReservePct { get; init; }
    public double GlycogenStorePct { get; init; }
    public double EimdPct { get; init; }
    public double CeilingPct { get; init; }
    public double WattsEffort { get; init; }
    public double WattsCriticalPower { get; init; }
    /// <summary>The effective speed after pace caps (m/s); 0 at rest.</summary>
    public double SpeedMps { get; init; }
    /// <summary>Whether any tank was drawing on its reserve this tick.</summary>
    public bool Drained { get; init; }
    /// <summary>Per group: 1 where that group's tank paid for the effort,
    /// 0 where it did not.</summary>
    public double[] DrainedByArray { get; init; } = new double[3];
    /// <summary>The same figure, keyed by group.</summary>
    public System.Collections.Generic.Dictionary<MuscleGroup, double> DrainedBy
    {
        get
        {
            var ByGroup = new System.Collections.Generic.Dictionary<MuscleGroup, double>();
            foreach (MuscleGroup Group in BodyState.AllGroups)
                ByGroup[Group] = DrainedByArray[(int)Group];
            return ByGroup;
        }
    }
    public bool Exhausted { get; init; }
    public double[] ReservePerGroupPct { get; init; } = new double[3];
}

public static class EnergyStepExtensions
{
    /// <summary>
    /// One tick. ElapsedGameHours = game hours elapsed this tick (from the
    /// world clock). Integrates in the source's exact order; all clocks are
    /// the world clock. The effort's watts are split across the three groups
    /// by the act's class, and each group's tank pays only for its own share.
    /// </summary>
    public static Snapshot Step(this BodyState State, SimInputs Inp,
        double ElapsedGameHours)
    {
        // Exhaustion latches, maintained unconditionally: engaged at the
        // entry threshold, released at the release threshold, and surviving
        // reload because they re-derive from the persisted reserves.
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            double TankPct = State.ReservePctOf(Group);
            if (TankPct <= Energy.ExhaustionEntryPct)
                State.SetExhausted(Group, true);
            else if (State.ExhaustedOf(Group)
                && TankPct >= Energy.ExhaustionReleasePct)
                State.SetExhausted(Group, false);
        }

        double FuelFrac = Energy.FuelFactor(Inp.EnergyFrac);
        double EffortWatts = 0.0;
        double WattsCriticalPowerNow = 0.0;
        double SpeedMps = 0.0;
        bool OnLadder = Inp.SpeedVerticalMps > 0.05;
        // Unknown surface: neutral terrain factor (1.0) and uncapped pace —
        // the SCUM mod's own fallback for a surface it has no index for.
        (double TerrainFrac, double MaxSpeedMps) =
            Energy.Surfaces.TryGetValue(Inp.Surface, out var Surface)
                ? Surface : (1.0, 6.0);

        var DrainedBy = new double[3];
        ActClass ActClassUsed = Inp.Combat
            ? ActClass.Combat : ActClass.Locomotion;

        if (!Inp.Sleeping && (Inp.SpeedMps > 1e-6 || OnLadder || Inp.Combat))
        {
            // Pace caps: terrain speed cap; bonk shuffles; a drained group's
            // latch caps at the fastest pace that group's own line supports.
            double PaceMps = Inp.SpeedMps;
            double PaceVerticalMps = Inp.SpeedVerticalMps;
            if (PaceMps > MaxSpeedMps) PaceMps = MaxSpeedMps;
            if (State.PctGlycogenStore <= Energy.BonkFloorPct)
            {
                PaceMps *= Energy.ShuffleFrac;
                PaceVerticalMps *= Energy.ShuffleFrac; // a bonked climb is slower [D]
            }
            else if (!OnLadder && PaceMps > 1e-6)
            {
                MuscleGroup CapGroup = State.ExhaustedLegs ? MuscleGroup.Legs
                    : State.ExhaustedArms ? MuscleGroup.Arms
                    : State.ExhaustedTrunk ? MuscleGroup.Trunk
                    : MuscleGroup.Legs;
                if (State.ExhaustedOf(CapGroup))
                {
                    // Solved against what the drained group can still be asked
                    // for: its line cut by coupling, so a drained partner costs
                    // pace as well as the group's own emptiness.
                    double SustainableMps = Energy.SpeedSustainableMps(
                        Inp.LoadKg, Inp.GradePct, State.PctEimd, TerrainFrac,
                        Energy.WattsAtReserve(State, CapGroup,
                            Inp.TodHours ?? 11.0),
                        CapGroup);
                    if (PaceMps > SustainableMps) PaceMps = SustainableMps;
                }
            }
            if (PaceVerticalMps > 0.05)
                PaceMps = 0.0; // climbing: the horizontal gait is not used
            SpeedMps = PaceMps;

            // Effort in watts.
            if (Inp.Combat)
                EffortWatts = Energy.WattsVo2max * Energy.CombatIntensityFrac;
            else if (OnLadder)
                EffortWatts = Energy.LadderW(Energy.MassKg, Inp.LoadKg);
            else
                EffortWatts = Energy.LocomotionWatts(Energy.MassKg, Inp.LoadKg,
                    PaceMps, Inp.GradePct, 1.0, State.PctEimd, TerrainFrac);
            if (EffortWatts < Energy.WattsRest)
                EffortWatts = Energy.WattsRest;

            WattsCriticalPowerNow = Energy.WattsCriticalPower(State,
                Inp.TodHours ?? 11.0);
            double[] WattsPerGroup = Energy.WattsPerGroup(EffortWatts, ActClassUsed);

            // Each tank pays for its own group's share of the effort, against
            // that group's own line. Nothing is moved for a group whose share
            // is at or below its line.
            foreach (MuscleGroup Group in BodyState.AllGroups)
            {
                double GroupWatts = WattsPerGroup[(int)Group];
                double GroupLineWatts = Energy.GroupLineWattsNow(State, Group,
                    Inp.TodHours ?? 11.0);
                // Bonked: no tank drains further.
                double SurplusWatts = State.PctGlycogenStore <= Energy.BonkFloorPct
                    ? 0.0
                    : GroupWatts - GroupLineWatts;
                if (SurplusWatts <= 0.0) continue;
                double TankJ = Energy.TankJ[Group];
                State.ReservePctOf(Group, State.ReservePctOf(Group)
                    - 100.0 * SurplusWatts * ElapsedGameHours * 3600.0 / TankJ);
                // The tank cannot be drawn below its exhaustion floor by
                // movement: past that point the pace cap has already taken over,
                // so a surplus can no longer be run up.
                if (State.ReservePctOf(Group) < Energy.ExhaustionEntryPct)
                    State.ReservePctOf(Group, Energy.ExhaustionEntryPct);
                State.ReserveRefillFastPctOf(Group, 0.0);
                State.ReserveRefillSlowPctOf(Group, 0.0);
                DrainedBy[(int)Group] = 1.0;
            }

            // Glycogen burn: watts -> kcal/min -> carbohydrate
            // g/min (crossover at fraction of VO2max) -> muscle-glycogen
            // share -> percent of store. Oxidation caps at VO2max; demand
            // above it is reserve drain, never a faster burn.
            double BurnWatts = EffortWatts;
            if (BurnWatts > Energy.WattsVo2max) BurnWatts = Energy.WattsVo2max;
            double KcalMin = BurnWatts * 60.0 / 4184.0;
            double IntensityFrac = EffortWatts / Energy.WattsVo2max;
            double ChoG = KcalMin
                * Energy.PiecewiseLinear(Energy.CrossoverFrac, IntensityFrac)
                / Energy.ChoKcalPerG;
            double MuscleChoG = ChoG
                * Energy.PiecewiseLinear(Energy.MuscleShareFrac, IntensityFrac);
            State.PctGlycogenStore -= MuscleChoG / Energy.GlycogenStoreG
                * 100.0 * ElapsedGameHours * 60.0;
            if (State.PctGlycogenStore < 0) State.PctGlycogenStore = 0.0;

            // Muscle damage: downhill-only accrual, load term [D],
            // repeated-bout damp (prior damage reduces further damage).
            if (Inp.GradePct < Energy.EimdAccrualGradePct)
            {
                double DeltaEimdPct = Energy.EccRateFrac
                    * (1.0 + 0.5 * Inp.LoadKg / Energy.MassKg)
                    * PaceMps * System.Math.Abs(Inp.GradePct) * ElapsedGameHours
                    * (1.0 - State.PctEimd / 200.0);
                State.PctEimd += DeltaEimdPct;
                if (State.PctEimd > 100.0) State.PctEimd = 100.0;
            }
        }

        // Glycogen refuel: sleep rate asleep, food rate awake, both requiring
        // fuel supply and saturating toward full.
        double RefillPctPerHour = Inp.Sleeping
            ? Energy.SleepGlycogenPctPerHour : Energy.AwakeGlycogenPctPerHour;
        State.PctGlycogenStore += RefillPctPerHour * FuelFrac
            * (1.0 - State.PctGlycogenStore / 100.0) * ElapsedGameHours;
        if (State.PctGlycogenStore > 100.0) State.PctGlycogenStore = 100.0;

        // Muscle damage decays on the world clock.
        State.PctEimd *= System.Math.Exp(-ElapsedGameHours / Energy.EimdTauHours);

        // Coupling: a group at its trigger level penalises the others' usable
        // reserve for fifteen minutes, re-triggered by further drain.
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            if (State.IsDrainedSource(Group))
            {
                State.SetCoupling(Group, true, Energy.CouplingDecayMin);
            }
            else if (State.CouplingLatchedOf(Group))
            {
                double RemainingMin = State.CouplingTimerMinOf(Group)
                    - ElapsedGameHours * 60.0;
                State.SetCoupling(Group, RemainingMin > 0.0,
                    RemainingMin > 0.0 ? RemainingMin : 0.0);
            }
        }

        // Each tank refills toward its own ceiling, or snaps to it in sleep.
        var ReservePerGroupPct = new double[3];
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            double CeilingNowPct = Energy.CeilingPctFor(State, Group);
            if (Inp.Sleeping)
            {
                // Sleep is the fully-rested window: 20x dilation makes
                // phosphocreatine kinetics in real seconds meaningless, so the
                // tanks snap to their ceilings on waking. [D]
                State.ReserveRefillFastPctOf(Group, 0.0);
                State.ReserveRefillSlowPctOf(Group, 0.0);
                State.ReservePctOf(Group, CeilingNowPct);
            }
            else
            {
                double DeficitPct = CeilingNowPct - State.ReservePctOf(Group);
                bool Paying = DrainedBy[(int)Group] > 0.0;
                if (DeficitPct > 0 && !Paying)
                {
                    if (State.ReserveRefillFastPctOf(Group) == 0.0
                        && State.ReserveRefillSlowPctOf(Group) == 0.0)
                    {
                        State.ReserveRefillFastPctOf(Group,
                            Energy.ReserveRefillFastSharePct * DeficitPct);
                        State.ReserveRefillSlowPctOf(Group,
                            Energy.ReserveRefillSlowSharePct * DeficitPct);
                    }
                    double ElapsedSec = ElapsedGameHours * 3600.0;
                    // Refill is oxidative and independent of food and water at
                    // the model level: the SCUM mod applied its thirst and
                    // starvation penalties to the stamina bar only (spec §9
                    // records a starved character refilling from empty at the
                    // fed rate, ~66.5 at 10 min). The starvation penalty falls
                    // on sprint work and glycogen instead.
                    State.ReserveRefillFastPctOf(Group,
                        State.ReserveRefillFastPctOf(Group) * System.Math.Exp(
                            -ElapsedSec / Energy.ReserveRefillFastTauSec));
                    State.ReserveRefillSlowPctOf(Group,
                        State.ReserveRefillSlowPctOf(Group) * System.Math.Exp(
                            -ElapsedSec / Energy.ReserveRefillSlowTauSec));
                    State.ReservePctOf(Group, CeilingNowPct
                        - State.ReserveRefillFastPctOf(Group)
                        - State.ReserveRefillSlowPctOf(Group));
                }
                else
                {
                    State.ReserveRefillFastPctOf(Group, 0.0);
                    State.ReserveRefillSlowPctOf(Group, 0.0);
                }
            }

            if (State.ReservePctOf(Group) > CeilingNowPct)
            {
                // Easing down: the tank follows a falling ceiling
                // (<= 0.1 %/game-second; hard floor at the ceiling).
                State.ReservePctOf(Group, State.ReservePctOf(Group)
                    - 0.1 * ElapsedGameHours * 3600.0);
                if (State.ReservePctOf(Group) < CeilingNowPct)
                    State.ReservePctOf(Group, CeilingNowPct);
            }
            if (State.ReservePctOf(Group) < 0.0)
                State.ReservePctOf(Group, 0.0);
            ReservePerGroupPct[(int)Group] = State.ReservePctOf(Group);
        }

        double ReserveMeanPct = (ReservePerGroupPct[0] + ReservePerGroupPct[1]
            + ReservePerGroupPct[2]) / 3.0;
        bool AnyDrained = DrainedBy[0] > 0.0 || DrainedBy[1] > 0.0
            || DrainedBy[2] > 0.0;

        return new Snapshot
        {
            ReservePct = ReserveMeanPct,
            GlycogenStorePct = State.PctGlycogenStore,
            EimdPct = State.PctEimd,
            CeilingPct = Energy.CeilingPctFor(State, MuscleGroup.Legs),
            WattsEffort = EffortWatts,
            WattsCriticalPower = WattsCriticalPowerNow,
            SpeedMps = SpeedMps,
            Drained = AnyDrained,
            DrainedByArray = DrainedBy,
            Exhausted = State.Exhausted,
            ReservePerGroupPct = ReservePerGroupPct,
        };
    }

    /// <summary>A jump is a supra-critical-power impulse on the legs'
    /// tank. Refused when the legs are exhausted, bonked, or when the drop
    /// would take the legs' usable reserve below the exhaustion threshold —
    /// usable, so a drained partner can take the jump away while the legs' own
    /// tank still looks full enough.</summary>
    public static bool Jump(this BodyState State)
    {
        if (State.ExhaustedOf(MuscleGroup.Legs)
            || State.PctGlycogenStore <= Energy.BonkFloorPct
            || State.UsableReservePct(MuscleGroup.Legs) - Energy.JumpDrainPct
                <= Energy.ExhaustionEntryPct)
            return false;
        State.ReserveLegsPct -= Energy.JumpDrainPct;
        if (State.ReserveLegsPct < 0.0) State.ReserveLegsPct = 0.0;
        State.ReserveRefillFastLegsPct = 0.0;
        State.ReserveRefillSlowLegsPct = 0.0;
        return true;
    }
}
