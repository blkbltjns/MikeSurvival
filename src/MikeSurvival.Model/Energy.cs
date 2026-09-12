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

/// <summary>The named acts the design table gives force demands for.</summary>
public enum DemandKind
{
    LevelWalk,
    LoadedMarch25Kg,
    SteepGrade15Pct,
    StairsUp,
    StairsDown,
    LadderUp,
    PushCart23Kg,
    OneHandCarry20Kg,
    FarmersCarry25Kg,
    SuitcaseCarry25Kg,
    LoadedCarriage,
    SoccerMatch,
    MultiDayFieldWork,
    ChoppingAndDigging,
    CombatStrike,
    CombatStrikeArms,
    FightingGuard,
    FightingGuardTrunk,
    FightingGuardArms,
}

/// <summary>Strength's recovery pools. The fast pool clears in minutes, the mid
/// in the better part of an hour, the slow over days.</summary>
public enum StrengthPool
{
    Fast = 0,
    Mid = 1,
    Slow = 2,
}

/// <summary>The real acts the body performs, each wired to what it costs: the class
/// its metabolic watts split by, the force it demands from each group, and the
/// metabolic effort it bills.</summary>
public enum ActKind
{
    Walk,
    Run,
    LoadedMarch,
    StairsUp,
    StairsDown,
    LadderClimb,
    PushCart,
    OneHandCarry,
    FarmersCarry,
    SuitcaseCarry,
    LoadedCarriage,
    ChopAndDig,
    Strike,
    FightingGuard,
}

/// <summary>
/// The energy system — pure model, no engine or I/O dependencies.
///
/// A two-compartment stamina model: each muscle group holds a finite
/// reserve behind all-out effort, refilled on two timescales, under a
/// whole-body critical power and a shared glycogen store.
///
/// Prime directive: physiological accuracy. Where a feel target
/// conflicts with what the kinetics predict, the kinetics win. Constants
/// carry source tags: [V] verified against the cited primary source,
/// [T] from memory of the literature, unverified — verify against a
/// primary source before trusting, [D] design choice, science-silent,
/// [F] fitted to the cited measured points.
///
/// State and function names follow design/energy-system-design.md.
///
/// Integration decisions:
/// - Hydration and starvation do not slow the refill of a reserve — the
///   pool decay rates below are the physiology; starvation's cost falls
///   on sprint work and glycogen instead.
/// - Surfaces are keyed by name; an unknown name reads neutral (factor
///   1.0, uncapped pace).
/// - Maximum reserve capacity is passed in (default 87, the fed ceiling).
///   The running ceiling is derived from body state (CeilingPctFor): the
///   glycogen store times the legs' damage multiplier, clamped to this
///   ceiling and the bonk floor.
///
/// The constants surface carries typed members wherever a quantity type
/// exists (percents, masses, powers, energies, durations); the derivation
/// coefficients with no quantity type — exponents, METs, kcal per gram,
/// intensity fractions, the interpolation tables — stay raw, cited here.
/// Formula bodies read state through .Value and keep their arithmetic
/// sequences verbatim, so results are bit-identical to the untyped form.
/// </summary>
public static class Energy
{
    // --- body reference
    /// <summary>[D] Reference body mass (kg) — a chosen reference, not a
    /// measured population value.</summary>
    public static readonly MassKg MassKg = MikeSurvival.Model.MassKg.From(Kilogram.Create(80.0));
    /// <summary>[V] reference VO2max (ml/kg/min). Untrained-male norms run
    /// 35-48 ml/kg/min at ages 18-30 (Shvartz &amp; Reibold 1990, Aviat Space
    /// Environ Med 61(1):3-11, PMID 2405832); 42 is the model's mid-band
    /// reference.</summary>
    public const double Vo2maxMlPerKgMin = 42.0;

    // --- reserves and limits
    /// <summary>[T] fed, fresh ceiling anchor (0.87).
    /// Placeholder — real derivation undecided.</summary>
    public static readonly ReservePct MaxCapacityFedPct = ReservePct.Pct(87.0);
    /// <summary>[D] glycogen store bonk floor (hard floor). Depleted
    /// glycogen ending in collapse is the measured mechanism (Coyle, Coggan,
    /// Hemmert &amp; Ivy 1986, J Appl Physiol 61(1):165-72, PMID 3525502);
    /// the 20% threshold is an unsourced modeling assumption.</summary>
    public static readonly GlycogenPct BonkFloorPct = GlycogenPct.Pct(20.0);
    /// <summary>[D] tank exhaustion threshold.</summary>
    public static readonly ReservePct ExhaustionEntryPct = ReservePct.Pct(2.0);
    /// <summary>[D] exhaustion release threshold.</summary>
    public static readonly ReservePct ExhaustionReleasePct = ReservePct.Pct(10.0);
    /// <summary>[D] bonk speed fraction.</summary>
    public const double ShuffleFrac = 0.35;

    // --- reserve refill
    // Two-exponential refill from a full deficit: shares 0.30/0.70, taus
    // 45/550 s. Ferguson et al. 2010 measured W' reconstitution of
    // 37/65/86% at 2/6/15 min and report a curvilinear recovery with
    // t½ ≈ 234 s (J Appl Physiol 108(4):866-874, PMID 20093659); the
    // two-component pair and the split are fitted parameters reproducing
    // those measured points — the fit lands on the 6- and 15-min points
    // and overshoots the 2-min point, ~42% against 37.
    public static readonly WorldSeconds ReserveRefillFastTauSec = WorldSeconds.Seconds(45.0);   // [F] with the slow tau, reproduces the points above
    public static readonly WorldSeconds ReserveRefillSlowTauSec = WorldSeconds.Seconds(550.0);  // [F]
    public const double ReserveRefillFastShareFrac = 0.30; // [F]
    public const double ReserveRefillSlowShareFrac = 0.70; // [F]

    /// <summary>[D] Tank sizes. W' is measured per limb, not partitioned by
    /// muscle group, so this split is the model's. Whole-body W' clusters
    /// at 10-30 kJ, measured 16.0 ± 4.8 kJ (Burnley, Davison &amp; Baker
    /// 2011, Med Sci Sports Exerc 43(11):2171-9, PMID 21552161) — an
    /// absolute population value, not mass-scaled; do not derive per-kg.
    /// Tank fulls: legs 13 kJ, arms 5 kJ, trunk 2 kJ — a modelling split of
    /// the 20 kJ whole-body point. A tank is stored as a percent of its own
    /// full, so every group's scale runs 0 to 100 whatever its size in
    /// joules.</summary>
    public static readonly System.Collections.Generic.Dictionary<MuscleGroup, EnergyJ> TankJ = new()
    {
        [MuscleGroup.Legs] = EnergyJ.FromRaw(13000.0),
        [MuscleGroup.Arms] = EnergyJ.FromRaw(5000.0),
        [MuscleGroup.Trunk] = EnergyJ.FromRaw(2000.0),
    };

    /// <summary>[D] The whole-body W' the three tanks divide. The tanks sum
    /// to it by construction; 20 kJ is the chosen point inside the verified
    /// 10-30 kJ cluster (measured 16.0 ± 4.8 kJ, Burnley, Davison &amp;
    /// Baker 2011, PMID 21552161) — an absolute value, not mass-scaled; do
    /// not derive per-kg.</summary>
    public static readonly EnergyJ WholeBodyReserveJ = EnergyJ.FromRaw(20000.0);

    /// <summary>[D] Each group's sustainable line: effort above it drains that
    /// group's tank, effort below it lets the tank refill even while moving.
    /// Legs carry the whole-body sustainable rate, because that rate comes
    /// from leg-dominant work; their 0.70 fraction of aerobic max is the
    /// model's estimate inside the published 60-80% band, not a fraction
    /// from a paper — the verified concept behind the line is critical
    /// power itself, the heavy/severe boundary above which W' is spent
    /// (Poole et al. 2016, Med Sci Sports Exerc 48(11):2320-34, PMID
    /// 27031742; see CriticalPowerFreshWatts). Arms sit at 100 W — from
    /// memory, unverified, arm-crank critical power runs 90-105 W in
    /// recreationally active men, and 100 is the model's value inside that
    /// band. Trunk is a design constant for the postural stabilizers.</summary>
    public static readonly System.Collections.Generic.Dictionary<MuscleGroup, PowerW> GroupLineWatts = new()
    {
        [MuscleGroup.Legs] = PowerW.FromRaw(0.70 * MassKg.Value * Vo2maxMlPerKgMin * 0.001 * 20.9
            * (1000.0 / 60.0)),
        [MuscleGroup.Arms] = PowerW.FromRaw(100.0),
        [MuscleGroup.Trunk] = PowerW.FromRaw(210.0),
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

    // The class's own DemandPct table field shares the quantity type's name,
    // so the type's parse factory is reached through this shorthand; the
    // entries below are the same DemandPct.Pct calls the other tables spell
    // out.
    private static DemandPct Pct(double value) => MikeSurvival.Model.DemandPct.Pct(value);
    /// <summary>[D] The force demands the design table gives, per group, as a
    /// percent of fresh max. Physiology supplies the anchors these are tied to;
    /// the point values are the model's. The sources are not one instrument —
    /// Ericson, Son, Kao and Ellestad measured surface EMG as a percent of
    /// maximal activation, Hortobágyi and Kulmala measured joint moments
    /// against a maximal force, and Seo is a friction calculation — and the
    /// table mixes those scales deliberately, each row governed by whichever
    /// measurement is closest to the act's own demand.</summary>
    public static readonly System.Collections.Generic.Dictionary<
        DemandKind, (DemandPct Legs, DemandPct Arms, DemandPct Trunk)> DemandPct = new()
    {
        // Level walking: peak hip and knee activation of 5-15% of maximal
        // isometric EMG at heel-strike (Ericson 1986); 5 is the bottom of it.
        [DemandKind.LevelWalk] = (Pct(5.0), Pct(0.0), Pct(0.0)),
        // A 25 kg pack: from memory, unverified, Son 2013 measured vastus
        // medialis at 45.7% of maximal EMG under a 20%-bodyweight pack, and
        // its +36% per 20% bodyweight response carries that to about 55% at
        // this pack's 31%-bodyweight load. The row sets 20, the model's own
        // value on the force scale — the EMG reading is the anchor, not a
        // derivation.
        [DemandKind.LoadedMarch25Kg] = (Pct(20.0), Pct(0.0), Pct(0.0)),
        // Walking up 9 degrees, about a 15% grade: rectus femoris to 165% and
        // vastus medialis to 366% of their level-walking activation (Franz &
        // Kram 2012). At the level-walk anchor of 5 that spans 8-18; the table
        // sets 20, just above the vastus-medialis reading.
        [DemandKind.SteepGrade15Pct] = (Pct(20.0), Pct(0.0), Pct(0.0)),
        // Up stairs asks 54% of maximal knee effort, down 42% (Hortobágyi
        // 2003 via Kulmala 2020). The rows set 24 and 19, the model's values
        // anchored to those figures, not scaled from them. The descent's
        // braking bills muscle damage, not strength.
        [DemandKind.StairsUp] = (Pct(24.0), Pct(0.0), Pct(0.0)),
        [DemandKind.StairsDown] = (Pct(19.0), Pct(0.0), Pct(0.0)),
        // Ladder climbing has no strength measurement behind it; design values.
        [DemandKind.LadderUp] = (Pct(20.0), Pct(25.0), Pct(0.0)),
        // A 23 kg cart: finger flexor activation 57% and extensor digitorum
        // 63% of maximal voluntary EMG, pulling the harder direction of the
        // two (Kao 2015). The row sets 21 arms, the model's value anchored
        // to those readings, not scaled from them.
        [DemandKind.PushCart23Kg] = (Pct(0.0), Pct(21.0), Pct(0.0)),
        // Minimum grip is the load over twice the friction coefficient, held at
        // roughly double the minimum (Seo 2009).
        [DemandKind.OneHandCarry20Kg] = (Pct(0.0), Pct(45.0), Pct(0.0)),
        // Multifidus 14-16% and longissimus 14-16% (Ellestad 2024). The arms
        // carry the grip, which that study did not measure.
        [DemandKind.FarmersCarry25Kg] = (Pct(0.0), Pct(55.0), Pct(15.0)),
        // Contralateral longissimus 29% and multifidus 21% (Ellestad 2024).
        [DemandKind.SuitcaseCarry25Kg] = (Pct(0.0), Pct(0.0), Pct(25.0)),
        // The back extensors hold the pack upright every step. No measurement
        // covers hours of it; the value is the model's.
        [DemandKind.LoadedCarriage] = (Pct(0.0), Pct(0.0), Pct(16.0)),
        [DemandKind.SoccerMatch] = (Pct(21.0), Pct(0.0), Pct(0.0)),
        // Set against Grenier et al. 2012's measured knee-extensor MVC loss
        // of -10.2 ± 3.6% after a 21-h simulated military mission carrying
        // 27-43 kg loads (PLoS One 7(8):e43586, PMID 22927995): 21 h at
        // this demand costs about 10 points of strength, the measurement
        // the row reproduces.
        [DemandKind.MultiDayFieldWork] = (Pct(13.9), Pct(0.0), Pct(0.0)),
        // Hours of chopping and digging are unmeasured; a design value.
        [DemandKind.ChoppingAndDigging] = (Pct(0.0), Pct(23.0), Pct(0.0)),
        // A strike is a discrete near-maximal effort, set against measured
        // impact forces of 2-4 bodyweights (Xu 2025).
        [DemandKind.CombatStrike] = (Pct(50.0), Pct(0.0), Pct(50.0)),
        [DemandKind.CombatStrikeArms] = (Pct(0.0), Pct(60.0), Pct(0.0)),
        [DemandKind.FightingGuard] = (Pct(25.0), Pct(0.0), Pct(0.0)),
        [DemandKind.FightingGuardTrunk] = (Pct(0.0), Pct(0.0), Pct(30.0)),
        [DemandKind.FightingGuardArms] = (Pct(0.0), Pct(20.0), Pct(0.0)),
    };

    /// <summary>[D] Gait-class cycles bill a fraction of their per-cycle peak,
    /// because the demand over one movement cycle is a profile whose peaks sit
    /// well above its average: arithmetic stride averages run 22-34% of the peak
    /// at the reference paper's speeds (Grimmer 2023). The 0.40 sits above that
    /// measured band; it is a deliberate margin, not the measured average.
    /// Sustained holds bill their level directly and do not take this
    /// factor.</summary>
    public const double GaitCycleFrac = 0.40;

    /// <summary>The force demand of a named act on one group, as a percent of
    /// fresh max.</summary>
    public static DemandPct DemandPctFor(ActClass ActType, DemandKind Kind,
        MuscleGroup Group = MuscleGroup.Legs)
    {
        var (LegsPct, ArmsPct, TrunkPct) = DemandPct[Kind];
        return Group switch
        {
            MuscleGroup.Legs => LegsPct,
            MuscleGroup.Arms => ArmsPct,
            _ => TrunkPct,
        };
    }

    /// <summary>Whether an act's demand is a per-cycle peak, which bills at
    /// <see cref="GaitCycleFrac"/> of itself, or a sustained load, which bills
    /// its level outright. An act qualifies only when the table's figure is the
    /// peak of one cycle the act repeats: a carry is a step under load, so the
    /// step is what is billed. A march or a load carried on the back is the same
    /// load held for hours, not one cycle of it, and bills in full — otherwise
    /// four hours of marching with a pack would bill less than the floor and
    /// cost the legs and the trunk nothing at all.</summary>
    public static bool IsGaitClass(ActKind Act) => Act switch
    {
        ActKind.LoadedMarch => false,
        ActKind.LoadedCarriage => false,
        ActKind.Strike => false,
        ActKind.FightingGuard => false,
        ActKind.ChopAndDig => false,
        _ => true,
    };

    /// <summary>The demand the loss law actually bills for an act: the table's
    /// value for a sustained hold, and the cycle fraction of it for a
    /// gait-class cycle.</summary>
    public static DemandPct BilledDemandPct(ActKind Act, MuscleGroup Group,
        GradePct GradePct = default)
        => MikeSurvival.Model.DemandPct.FromRaw(DemandOf(Act, Group, GradePct).Value
            * (IsGaitClass(Act) ? GaitCycleFrac : 1.0));

    // --- the real acts, mapped

    /// <summary>[D] The gradient past which walking is billed as steep ground rather
    /// than flat. Below it a rise is the same work as the flat.</summary>
    public static readonly GradePct SteepGroundPct = GradePct.Pct(10.0);

    /// <summary>Which act class an act's metabolic watts split by.</summary>
    public static ActClass ActClassFor(ActKind Act) => Act switch
    {
        ActKind.Walk => ActClass.Locomotion,
        ActKind.Run => ActClass.Locomotion,
        ActKind.LoadedMarch => ActClass.Locomotion,
        ActKind.StairsUp => ActClass.Locomotion,
        ActKind.StairsDown => ActClass.Locomotion,
        ActKind.LadderClimb => ActClass.Locomotion,
        ActKind.PushCart => ActClass.Hauling,
        ActKind.ChopAndDig => ActClass.Hauling,
        ActKind.LoadedCarriage => ActClass.Hauling,
        ActKind.OneHandCarry => ActClass.HandCarry,
        ActKind.FarmersCarry => ActClass.HandCarry,
        ActKind.SuitcaseCarry => ActClass.Hauling,
        ActKind.Strike => ActClass.Combat,
        _ => ActClass.Combat,
    };

    /// <summary>The design's demand kind behind an act, per group. The strike is
    /// three rows in the design's table — legs 50, trunk 50, arms 60 — because a
    /// strike recruits the whole kinetic chain, so it is answered per group
    /// rather than by one row.</summary>
    public static DemandKind DemandKindFor(ActKind Act, MuscleGroup Group,
        bool SteepGround = false)
        => Act switch
        {
            ActKind.Walk => SteepGround
                ? DemandKind.SteepGrade15Pct : DemandKind.LevelWalk,
            ActKind.Run => DemandKind.SteepGrade15Pct,
            ActKind.LoadedMarch => DemandKind.LoadedMarch25Kg,
            ActKind.StairsUp => DemandKind.StairsUp,
            ActKind.StairsDown => DemandKind.StairsDown,
            ActKind.LadderClimb => Group == MuscleGroup.Arms
                ? DemandKind.LadderUp : DemandKind.LadderUp,
            ActKind.PushCart => DemandKind.PushCart23Kg,
            ActKind.OneHandCarry => DemandKind.OneHandCarry20Kg,
            ActKind.FarmersCarry => DemandKind.FarmersCarry25Kg,
            ActKind.SuitcaseCarry => DemandKind.SuitcaseCarry25Kg,
            ActKind.LoadedCarriage => DemandKind.LoadedCarriage,
            ActKind.ChopAndDig => DemandKind.ChoppingAndDigging,
            ActKind.Strike => Group switch
            {
                MuscleGroup.Arms => DemandKind.CombatStrikeArms,
                MuscleGroup.Trunk => DemandKind.CombatStrike,
                _ => DemandKind.CombatStrike,
            },
            _ => Group switch
            {
                MuscleGroup.Arms => DemandKind.FightingGuardArms,
                MuscleGroup.Trunk => DemandKind.FightingGuardTrunk,
                _ => DemandKind.FightingGuard,
            },
        };

    /// <summary>The force an act demands of one group. The gradient is an input
    /// because walking is one act whatever the ground under it, and climbing is
    /// not flat strolling: past <see cref="SteepGroundPct"/> a walk bills the
    /// steep-ground row instead of the level one, uphill or down.</summary>
    public static DemandPct DemandOf(ActKind Act, MuscleGroup Group,
        GradePct GradePct = default)
        => DemandPctFor(ActClassFor(Act),
            DemandKindFor(Act, Group,
                System.Math.Abs(GradePct.Value) >= SteepGroundPct.Value),
            Group);

    /// <summary>The group an act's demand is checked against: the one that
    /// carries it. A strike is checked on the arms, a cart on the arms, a
    /// carried load on the trunk, and everything moved on foot on the legs.</summary>
    public static MuscleGroup LeadGroupFor(ActKind Act) => Act switch
    {
        ActKind.PushCart => MuscleGroup.Arms,
        ActKind.OneHandCarry => MuscleGroup.Arms,
        ActKind.FarmersCarry => MuscleGroup.Arms,
        ActKind.ChopAndDig => MuscleGroup.Arms,
        ActKind.SuitcaseCarry => MuscleGroup.Trunk,
        ActKind.LoadedCarriage => MuscleGroup.Trunk,
        ActKind.Strike => MuscleGroup.Arms,
        ActKind.FightingGuard => MuscleGroup.Arms,
        _ => MuscleGroup.Legs,
    };

    /// <summary>The metabolic effort an act bills, from the inputs that drive
    /// it: the two-curve locomotion model for anything moved on foot, the
    /// published ladder rate for a climb, and the combat intensity for a
    /// fight.</summary>
    public static PowerW EffortWFor(ActKind Act, SimInputs Inp, BodyState State)
    {
        if (Act == ActKind.LadderClimb || Inp.SpeedVerticalMps.Value > 0.05)
            return LadderW(MassKg, Inp.LoadKg);
        if (Act == ActKind.Strike || Act == ActKind.FightingGuard
            || Inp.Combat)
            return PowerW.FromRaw(Vo2maxWatts.Value * CombatIntensityFrac);
        (double TerrainFrac, SpeedMps MaxSpeedMps) =
            Surfaces.TryGetValue(Inp.Surface, out var Surface)
                ? Surface : (1.0, SpeedMps.FromRaw(6.0));
        double SpeedNowMps = Inp.SpeedMps.Value;
        if (SpeedNowMps > MaxSpeedMps.Value) SpeedNowMps = MaxSpeedMps.Value;
        PowerW Watts = LocomotionWatts(MassKg, Inp.LoadKg, SpeedMps.FromRaw(SpeedNowMps),
            Inp.GradePct, 1.0, State.EimdPct, TerrainFrac);
        return Watts.Value < RestWatts.Value ? RestWatts : Watts;
    }

    /// <summary>Whether the group that carries an act can still produce the
    /// force it demands. A demand above current strength is refused, except for
    /// acts at or below the floor, which stay available at any strength. The
    /// comparison reads usable strength, so a drained partner can take an act
    /// away that the acting group's own state would still allow.</summary>
    public static bool CanPerformAct(BodyState State, ActKind Act)
    {
        MuscleGroup Group = LeadGroupFor(Act);
        DemandPct Demand = DemandOf(Act, Group);
        if (Demand.Value <= StrengthFloorPct.Value) return true;
        double UsableStrengthPct = State.StrengthPctOf(Group).Value
            * (1.0 - State.CouplingPenaltyFrac(Group).Value);
        return Demand.Value <= UsableStrengthPct;
    }

    /// <summary>The refusal read for the diary: an act is refused for force when
    /// it is above the floor and the acting group cannot pay it.</summary>
    public static bool IsRefusedForForce(BodyState State, ActKind Act)
        => !CanPerformAct(State, Act);

    /// <summary>The heaviest one-hand carry the arms can still hold: the
    /// reference carry costs 45% of fresh max at 20 kg, so the mass scales with
    /// what the arms have left.</summary>
    public static LoadKg HeaviestOneHandCarryKg(BodyState State)
        => LoadKg.FromRaw(State.StrengthPctOf(MuscleGroup.Arms).Value * 20.0
            / DemandPctFor(ActClass.HandCarry, DemandKind.OneHandCarry20Kg,
                MuscleGroup.Arms).Value);

    /// <summary>The body-part note for a group, for the diary: the group's
    /// felt band from the translation table, named with the part that owns it.
    /// This is a reading of strength, so it says nothing about reserve
    /// tiredness, which is a different state.</summary>
    public static string BodyNoteOf(BodyState State, MuscleGroup Group)
    {
        FeltBand Band = FeltBandOf(State.StrengthPctOf(Group));
        return Group switch
        {
            MuscleGroup.Arms => Band.Grip,
            MuscleGroup.Trunk => Band.Back,
            _ => Band.Legs,
        };
    }

    /// <summary>One band of the strength-to-feel translation table: the words
    /// the diary renders for a group at or above <see cref="MinStrengthPct"/>
    /// of fresh max and below the next band's floor. The legs' text is the
    /// graded self-report's band; the grip and back texts are the body-part
    /// notes' band.</summary>
    public sealed record FeltBand(StrengthPct MinStrengthPct, string Legs,
        string Grip, string Back);

    /// <summary>The strength-to-feel translation table — the one mapping every
    /// felt word in the diary comes from, day rows and sleep rows and
    /// self-reports alike. The bands are UI copy, not model constants: no
    /// literature is involved, and the thresholds are rendering choices. [D]
    /// They were recalibrated so the words track the number — the legs'
    /// self-report moved from fresh at 92+ / holding at 75+ / tired at 55+ /
    /// failing below 55 to fresh at 93+ / sore at 75+ / tired at 60+ /
    /// failing below 60, and the body-part notes moved from fine at 75+ /
    /// failing at 50+ / failing badly below 50 onto the same four bands —
    /// because a morning at 81.7% of leg strength rendered as "legs fine"
    /// while the number said the legs were a fifth gone. A strength value
    /// reads its band as [floor, next floor): 100→fresh, 93→fresh, 85→sore,
    /// 75→sore, 65→tired, 55→failing.</summary>
    public static readonly FeltBand[] FeltBands =
    {
        new(StrengthPct.Pct(93.0), "fresh — could run", "fresh grip", "fresh back"),
        new(StrengthPct.Pct(75.0), "sore — legs heavy", "sore grip", "sore back"),
        new(StrengthPct.Pct(60.0), "tired — legs heavy", "tired grip", "tired back"),
        new(StrengthPct.Pct(0.0), "failing — legs heavy and slow", "failing grip", "failing back"),
    };

    /// <summary>The band a strength value renders as: the first band whose
    /// floor the value meets.</summary>
    public static FeltBand FeltBandOf(StrengthPct StrengthPct)
    {
        foreach (FeltBand Band in FeltBands)
            if (StrengthPct >= Band.MinStrengthPct) return Band;
        return FeltBands[^1];
    }

    /// <summary>The acts whose availability is worth reporting to the diary, in
    /// the order they are named.</summary>
    public static readonly (ActKind Act, string Name)[] ReportedActs =
    {
        (ActKind.LoadedMarch, "loaded march"),
        (ActKind.OneHandCarry, "20 kg one-hand carry"),
        (ActKind.FarmersCarry, "farmer's carry"),
        (ActKind.PushCart, "cart push"),
        (ActKind.LadderClimb, "ladder climb"),
        (ActKind.Strike, "strike"),
    };

    /// <summary>The one-line capability report the diary carries: the heaviest
    /// thing the body can still carry, which named acts its strength refuses,
    /// and the body-part notes for the arms and the trunk when either is in the
    /// failing band. Every figure here is a reading of strength, so the line
    /// says nothing about reserve tiredness. The legs' own band is the Legs
    /// column's subject and is not repeated here, and the higher bands' grip
    /// and back words belong to the bench's per-group lines, not to this
    /// problem line.</summary>
    public static string CapabilityReport(BodyState State)
    {
        var Parts = new System.Collections.Generic.List<string>();
        Parts.Add($"heaviest one-hand carry "
            + $"{HeaviestOneHandCarryKg(State).Value:0} kg");

        var Refused = new System.Collections.Generic.List<string>();
        foreach (var (Act, Name) in ReportedActs)
        {
            if (IsRefusedForForce(State, Act)) Refused.Add(Name);
        }
        Parts.Add(Refused.Count == 0
            ? "every reported act available"
            : "refused for force: " + string.Join(", ", Refused));

        foreach (MuscleGroup Group in new[] { MuscleGroup.Arms, MuscleGroup.Trunk })
        {
            if (FeltBandOf(State.StrengthPctOf(Group)).MinStrengthPct <= StrengthPct.Pct(0.0))
                Parts.Add(BodyNoteOf(State, Group));
        }
        return string.Join("; ", Parts);
    }

    /// <summary>The slow yield of the loss law. At and above the floor it is the
    /// superlinear curve 1200 x ((demand - 12)/88)^2.12, which puts the march at
    /// demand 20 on about 7.7 points an hour and maximal effort on 1200. Below the
    /// floor that curve has nothing to say, because its own zero is at the floor,
    /// so the yield carries on down from the floor at a modest straight-line rate.
    /// Nothing is discarded anywhere: light work is cheap, never free, and a small
    /// cost always accumulates.
    ///
    /// An earlier version charged nothing at or below 12, which made four hours of
    /// marching with a pack cost the legs and the trunk nothing at all. The accrual
    /// premium is applied separately.</summary>
    public static double StrengthYieldPctPerHour(DemandPct DemandPct)
    {
        if (DemandPct.Value <= 0.0) return 0.0;
        if (DemandPct.Value < StrengthFloorPct.Value)
            return StrengthLightSlopePctPerHour * DemandPct.Value;
        double Ratio = (DemandPct.Value - StrengthFloorPct.Value)
            / (100.0 - StrengthFloorPct.Value);
        // The small rate at the floor keeps the join with the straight line below
        // it from stepping backwards, and is far too small to matter above it.
        return StrengthYieldFloorPctPerHour
            + StrengthYieldAtMax * System.Math.Pow(Ratio, StrengthYieldExponent);
    }

    /// <summary>The accrual premium: 1 + 2.5 x (demand/100)^2, which is 1.1 at
    /// the march and 3.5 at maximal effort.</summary>
    public static double StrengthAccrualFactor(DemandPct DemandPct)
        => 1.0 + StrengthPremiumScale
            * (DemandPct.Value / 100.0) * (DemandPct.Value / 100.0);

    /// <summary>The loss an hour of this demand costs, premium included. The
    /// design targets are stated in this figure: about 7.7 points an hour at
    /// the march (8.5 with the premium) and 1200 at maximal effort. Both
    /// targets are the model's, not measurements.</summary>
    public static double StrengthLossPctPerHour(BodyState State, MuscleGroup Group,
        DemandPct DemandPct, TodHours TodHours)
    {
        double Yield = StrengthYieldPctPerHour(DemandPct);
        double Factor = StrengthAccrualFactor(DemandPct);
        double Discrete = DemandPct.Value >= StrengthDiscreteDemandPct.Value
            ? StrengthDiscreteMultiplier : 1.0;
        return Yield * Factor * Discrete;
    }

    /// <summary>Seconds a held target lasts, from the endurance rule. The
    /// demand is a percent of current capacity. Below the floor the rule does
    /// not run and the hold has no limit.</summary>
    public static WorldSeconds EnduranceSec(RelativeDemandPct DemandPctOfCapacity)
    {
        double X = DemandPctOfCapacity.Value / 100.0;
        if (X <= EnduranceFloorFrac.Value) return WorldSeconds.FromRaw(double.PositiveInfinity);
        return WorldSeconds.FromRaw(EnduranceScaleSec.Value * System.Math.Pow(
            EnduranceSpan / (X - EnduranceFloorFrac.Value), EnduranceExponent));
    }

    /// <summary>The same rule read against what the group can do now: a demand
    /// of 50 on a group at half strength is a maximal hold.</summary>
    public static WorldSeconds EnduranceSecFor(BodyState State, MuscleGroup Group,
        DemandPct DemandPct)
    {
        double CurrentPct = State.StrengthPctOf(Group).Value;
        if (CurrentPct <= 0.0) return WorldSeconds.FromRaw(0.0);
        return EnduranceSec(RelativeDemandPct.FromRaw(100.0 * DemandPct.Value / CurrentPct));
    }

    /// <summary>Buys a deficit outright. The pools take it in the split the
    /// published recovery courses earn: a structural share interpolated
    /// between the Blacker and Khassetarash anchors
    /// (StrengthSlowShareAtLightDemand / StrengthSlowShareAtMaxDemand), fast
    /// and mid splitting the remainder 55/45 for the acute fatigue that rest
    /// and food clear.</summary>
    public static void ApplyStrengthDose(BodyState State, MuscleGroup Group,
        DosePct DeficitPct, DemandPct DemandPct)
    {
        double T = System.Math.Clamp((DemandPct.Value - 20.0) / 80.0, 0.0, 1.0);
        double SlowShare = StrengthSlowShareAtLightDemand.Value + T
            * (StrengthSlowShareAtMaxDemand.Value - StrengthSlowShareAtLightDemand.Value);
        double FastShare = 0.55 * (1.0 - SlowShare);
        double MidShare = 0.45 * (1.0 - SlowShare);

        State.StrengthPoolPctOf(Group, StrengthPool.Slow,
            DosePct.FromRaw(State.StrengthPoolPctOf(Group, StrengthPool.Slow).Value
            + DeficitPct.Value * SlowShare));
        State.StrengthPoolPctOf(Group, StrengthPool.Fast,
            DosePct.FromRaw(State.StrengthPoolPctOf(Group, StrengthPool.Fast).Value
            + DeficitPct.Value * FastShare));
        State.StrengthPoolPctOf(Group, StrengthPool.Mid,
            DosePct.FromRaw(State.StrengthPoolPctOf(Group, StrengthPool.Mid).Value
            + DeficitPct.Value * MidShare));
        ClampStrengthPools(State, Group);
    }

    /// <summary>The law's own route: an hour of this demand, applied over the
    /// time it was actually held.</summary>
    public static void ApplyStrengthLoss(BodyState State, MuscleGroup Group,
        DosePct DeficitPct)
        => ApplyStrengthDose(State, Group, DeficitPct,
            DemandPct: StrengthDiscreteDemandPct);

    /// <summary>One pass of strength over a tick: the loss the current demand
    /// earns, then the pools clearing. Every demand is charged, however light;
    /// nothing is discarded. Both run on the world clock, like every other process in
    /// the body, so a dilated night of sleep clears the fast and mid pools the
    /// way the same stretch of world time awake would. Pool recovery scales
    /// with fuel availability: rebuilding muscle in a deep deficit runs slower
    /// — the same exponential rates, throttled by the body's fuel state. [D]</summary>
    public static void StepStrength(BodyState State, MuscleGroup Group,
        DemandPct DemandPct, WorldHours ElapsedWorldHours, RefuelScaleFrac FuelFrac)
    {
        double LossPct = StrengthLossPctPerHour(State, Group, DemandPct,
            TodHours: TodHours.Hours(12.0)) * ElapsedWorldHours.Value;
        ApplyStrengthDose(State, Group, DosePct.FromRaw(LossPct), DemandPct);

        double ElapsedSec = ElapsedWorldHours.Value * 3600.0;
        State.StrengthPoolPctOf(Group, StrengthPool.Fast,
            DosePct.FromRaw(State.StrengthPoolPctOf(Group, StrengthPool.Fast).Value
            * System.Math.Exp(-ElapsedSec * FuelFrac.Value / StrengthFastTauSec.Value)));
        State.StrengthPoolPctOf(Group, StrengthPool.Mid,
            DosePct.FromRaw(State.StrengthPoolPctOf(Group, StrengthPool.Mid).Value
            * System.Math.Exp(-ElapsedSec * FuelFrac.Value / StrengthMidTauSec.Value)));
        State.StrengthPoolPctOf(Group, StrengthPool.Slow,
            DosePct.FromRaw(State.StrengthPoolPctOf(Group, StrengthPool.Slow).Value
            * System.Math.Exp(-ElapsedSec * FuelFrac.Value / StrengthSlowTauSec.Value)));
        ClampStrengthPools(State, Group);
    }

    /// <summary>The pools never go negative, and the total deficit never
    /// exceeds fresh max: strength never falls below zero.</summary>
    private static void ClampStrengthPools(BodyState State, MuscleGroup Group)
    {
        foreach (StrengthPool Pool in new[]
        {
            StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
        })
        {
            if (State.StrengthPoolPctOf(Group, Pool).Value < 0.0)
                State.StrengthPoolPctOf(Group, Pool, DosePct.Zero);
        }
        // Read the total straight from the pools rather than through the
        // strength accessor, so the clamp cannot be defeated by anything the
        // accessor does.
        double TotalDeficit = State.StrengthPoolPctOf(Group, StrengthPool.Fast).Value
            + State.StrengthPoolPctOf(Group, StrengthPool.Mid).Value
            + State.StrengthPoolPctOf(Group, StrengthPool.Slow).Value;
        double ExcessPct = TotalDeficit - StrengthFreshPct.Value;
        if (ExcessPct <= 0.0) return;
        foreach (StrengthPool Pool in new[]
        {
            StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
        })
        {
            double Removed = System.Math.Min(ExcessPct,
                State.StrengthPoolPctOf(Group, Pool).Value);
            State.StrengthPoolPctOf(Group, Pool,
                DosePct.FromRaw(State.StrengthPoolPctOf(Group, Pool).Value - Removed));
            ExcessPct -= Removed;
        }
    }

    /// <summary>[D] How much of the penalty one drained group applies to the
    /// others, before its mass scaling. 0.38 is the model's setting, not a
    /// verified measurement: from memory, an electrical-stimulation study
    /// found fatiguing one leg's quadriceps — no central drive involved —
    /// cut performance in the other leg by about this much (Laginestra
    /// 2021, unverified).</summary>
    public static readonly CapacityFrac CouplingPenaltyFrac = CapacityFrac.Frac(0.38);

    /// <summary>[D] The mass scaling on that penalty — legs 1.0, trunk 0.6,
    /// arms 0.4 — so handgrip-scale fatigue transfers almost nothing.</summary>
    public static readonly System.Collections.Generic.Dictionary<MuscleGroup, double> CouplingMassFrac = new()
    {
        [MuscleGroup.Legs] = 1.0,
        [MuscleGroup.Arms] = 0.4,
        [MuscleGroup.Trunk] = 0.6,
    };

    /// <summary>[D] Countdown from the last trigger, in minutes.</summary>
    public static readonly WorldMinutes CouplingDecayMin = WorldMinutes.FromRaw(15.0);
    /// <summary>[D] A further drained group adds half its own penalty.</summary>
    public const double CouplingAdditionalFrac = 0.5;
    /// <summary>[D] Ceiling on the total penalty.</summary>
    public static readonly CapacityFrac CouplingPenaltyMaxFrac = CapacityFrac.Frac(0.60);
    /// <summary>[D] A group triggers the penalty at this tank level.</summary>
    public static readonly ReservePct CouplingTriggerTankPct = ReservePct.Pct(2.0);
    /// <summary>[D] Or at this strength.</summary>
    public static readonly StrengthPct CouplingTriggerStrengthPct = StrengthPct.Pct(10.0);
    /// <summary>[D] Groups start fresh.</summary>
    public static readonly StrengthPct StrengthFreshPct = StrengthPct.Pct(100.0);

    // --- strength: the loss law and the recovery pools
    /// <summary>[D] The demand where the superlinear loss curve begins. Below
    /// it the loss does not stop: it falls to a small straight-line trickle,
    /// and acts at or below this demand stay available at any strength (the
    /// availability threshold in CanPerformAct). The measured basis for a
    /// floor is blood flow keeping pace below ~10% of max (Sjøgaard 1988),
    /// though low-force work does still cost force over time; the floor sits
    /// at the shallow end of the published asymptote band, 8-15% MVC
    /// (Rohmert 1960) and 6.1-9.4% per joint (Frey-Law 2012). The value is
    /// the model's choice, not a measured threshold.</summary>
    public static readonly DemandPct StrengthFloorPct = Pct(12.0);
    /// <summary>[D] Yield at maximal demand, the curve's own scale.</summary>
    public const double StrengthYieldAtMax = 1200.0;
    /// <summary>[D] Exponent on the slow yield, steeply superlinear.</summary>
    public const double StrengthYieldExponent = 2.12;
    /// <summary>[D] The rate light work costs, in points an hour per point of
    /// demand, for demand below the floor. Small on purpose: it is the trickle
    /// that accumulates over a long day rather than a cliff at the floor.</summary>
    public const double StrengthLightSlopePctPerHour = 0.02;
    /// <summary>[D] The rate the curve stands at when demand reaches the floor, so
    /// that light and heavy work meet without a step.</summary>
    public const double StrengthYieldFloorPctPerHour = 0.24;
    /// <summary>[D] The accrual premium: 1 + 2.5 x (demand/100)^2, which is
    /// 1.1 at the march and 3.5 at maximal effort.</summary>
    public const double StrengthPremiumScale = 2.5;
    /// <summary>[D] Multiplier on discrete near-maximal efforts — strikes,
    /// jumps, maximal lifts: intermittent maximal contractions reach the same
    /// force-time integral in half the contraction time a sustained effort
    /// needs (Skurvydas 2016), and 2.2 is this model's reading of that, not a
    /// figure the paper supplies.</summary>
    public const double StrengthDiscreteMultiplier = 2.2;
    /// <summary>[D] The demand at which the discrete multiplier applies.</summary>
    public static readonly DemandPct StrengthDiscreteDemandPct = Pct(85.0);
    /// <summary>[D] The structural share a dose sends to the slow pool,
    /// interpolated linearly between two published anchors: 0.91 at demand 20
    /// (Blacker 2010's loaded-march course, -13% acute and -10% at 24 h with
    /// a 24-h residual the 42-hour pool must carry) and 0.50 at demand 100
    /// (Khassetarash et al. 2022, J Sport Health Sci 11(3):319-329,
    /// PMC9189713: knee-extensor MVC -16.5% after a near-maximal eccentric
    /// bout, significantly reduced at 48 h and resolved by 72 h — with the
    /// slow pool at share f3, the residual is f3 x D x e^(-t/151200 s), so
    /// 0.319 x f3 x 16.5 at 48 h being a significant 2-4 points and 0.180 x
    /// f3 x 16.5 under ~2 by 72 h brackets f3 at 0.38-0.67; 0.50 is the
    /// mid-bracket stated choice. Bontemps et al. 2020, Sports Med
    /// 50(12):2083-2110, PMC7674385, puts full recovery at 4-5 days, which
    /// the 42-hour tau meets). The straight line through the two anchors is
    /// the minimal curve they jointly support: hard near-maximal work is the
    /// eccentric damage case, prolonged light work the low-frequency
    /// structural-creep case, and the moderate zone between them leans on
    /// the fast and mid pools that rest and food clear. The march at 62%
    /// demand derives 0.70.</summary>
    public static readonly SlowShareFrac StrengthSlowShareAtLightDemand = SlowShareFrac.Frac(0.91);
    public static readonly SlowShareFrac StrengthSlowShareAtMaxDemand = SlowShareFrac.Frac(0.50);
    /// <summary>[D] Pool time constants in seconds: fast ~9 min, mid 45 min,
    /// slow 42 h. Multi-timescale recovery is qualitatively supported; the
    /// specific values are calibrated, not measured.</summary>
    public static readonly WorldSeconds StrengthFastTauSec = WorldSeconds.Seconds(540.0);
    public static readonly WorldSeconds StrengthMidTauSec = WorldSeconds.Seconds(2700.0);
    public static readonly WorldSeconds StrengthSlowTauSec = WorldSeconds.Seconds(151200.0);
    /// <summary>[D] Endurance rule: T = c x (0.88 / (x - 0.12))^2.5, where x is
    /// the demand as a fraction of current capacity. The scale is set so the
    /// rule lands exactly on the design's 3 min at 52% demand, which also puts a
    /// maximal hold at 25 s and 22 min at 30%. It stands in for the published
    /// power law, which has no asymptote of its own.</summary>
    public static readonly WorldSeconds EnduranceScaleSec = WorldSeconds.Seconds(25.0745);
    public const double EnduranceSpan = 0.88;
    public const double EnduranceExponent = 2.5;
    /// <summary>[D] Endurance is not clocked at or below the floor.</summary>
    public static readonly CapacityFrac EnduranceFloorFrac = CapacityFrac.Frac(0.12);

    /// <summary>[D] fuel ratio below which glycogen refuel = 0.</summary>
    public static readonly EnergyFrac FuelMinFrac = EnergyFrac.Frac(0.05);
    /// <summary>[D] starved refill factor. Inert at the model
    /// level — a starved character refills at the fed rate — and nothing
    /// reads it.</summary>
    public const double StarvedRefillFrac = 0.5;
    /// <summary>[D] hydration factor bounds on refill — inert at
    /// the model level, same as StarvedRefillFrac.</summary>
    public static readonly HydrationFrac HydrationMinFrac = HydrationFrac.Frac(0.5);
    public static readonly HydrationFrac HydrationMaxFrac = HydrationFrac.Frac(1.0);

    // --- glycogen store
    /// <summary>[D] working-muscle glycogen store (g). Baseline
    /// concentration runs 75-102 mmol/kg wet weight — 312-424 mmol/kg dry
    /// mass ÷ 4.17, at 1 mmol/kg ww = 0.162 g/kg (Solem, Clauss &amp; Jensen
    /// 2025, Front Physiol 16:1620943, PMC12399638; the Bergström-era
    /// measurements sit inside that band). Over 12-15 kg of working muscle
    /// — an unsourced estimate — that is 156-240 g, and 200 g is the
    /// mid-range point the model tracks. Whole-body muscle glycogen runs
    /// higher, 300-500 g in reference reviews.</summary>
    public const double GlycogenStoreG = 200.0;
    /// <summary>[V] carbohydrate energy density (kcal/g), the Atwater
    /// factor: 17 kJ/g (4.0 kcal/g) for carbohydrate and protein, 37 kJ/g
    /// (9.0 kcal/g) for fat (FAO Food and Nutrition Paper 77, 2003,
    /// chapter 3).</summary>
    public const double ChoKcalPerG = 4.0;
    /// <summary>[D] Carbohydrate share of oxidation vs relative intensity,
    /// clamped (the crossover) — a stylized curve. The direction is
    /// verified, carbohydrate supply dominating as intensity rises (Romijn
    /// et al. 1993, Am J Physiol 265:E380-91, PMID 8214047; van Loon et al.
    /// 2001, J Physiol 536:295-304, PMID 11579177 — intensities %Wmax, not
    /// %VO2max); the specific points are not extracted data.</summary>
    public static readonly double[] CrossoverFrac =
        { 0.25, 0.15, 0.50, 0.50, 0.70, 0.80, 1.00, 0.95 };
    /// <summary>[D] Muscle-glycogen share of carbohydrate oxidation vs
    /// relative intensity — stylized on the same verified direction and
    /// unextracted points as the crossover.</summary>
    public static readonly double[] MuscleShareFrac =
        { 0.25, 0.10, 0.50, 0.50, 0.70, 0.70, 1.00, 0.85 };
    /// <summary>[D] %/h awake eating refuel.</summary>
    public const double AwakeGlycogenPctPerHour = 1.8;
    /// <summary>[D] %/h sleep refuel, a mid-band design choice. Measured
    /// fed-state post-exercise resynthesis runs 4.9-9.7%/h of a 200 g store
    /// (Ivy et al. 1988, PMID 3145274; Blom et al. 1987, PMID 3316904);
    /// without dietary carbohydrate about 0.5 mmol/kg/h, near 0.8%/h
    /// (Casey et al. 2000, PMID 10644538). All measured rates are awake and
    /// actively fed; sleep-state resynthesis is unmeasured, and the
    /// substrate gate (FuelFactor) makes refueling conditional on food
    /// availability.</summary>
    public const double SleepGlycogenPctPerHour = 7.0;

    // --- muscle damage
    /// <summary>[D] monophasic decay tau, world-clock hours (95% healed at 4
    /// days), a coarse fit to the verified recovery endpoint: eccentric-
    /// exercise force decrements generally last up to 4-5 days before
    /// complete recovery, with knee-extensor MVC loss of -14% to -55%
    /// across 37 studies (Bontemps et al. 2020, Sports Med 50(12):2083-2110,
    /// PMC7674385). Reported recovery courses are multiphasic; the single
    /// tau is the model's simplification.</summary>
    public static readonly WorldHours EimdTauHours = WorldHours.FromRaw(32.0);
    /// <summary>[D] downhill accrual rate, chosen. Downhill-only accrual
    /// matches the measured markers: at matched 60% VO2max, creatine kinase
    /// is unchanged after uphill walking and +207% at 24 h after downhill
    /// (Pokora et al. 2014, Biol Sport 31(3):173-178, PMC4135060).</summary>
    public const double EccRateFrac = 0.45;
    /// <summary>[D] downhill grade threshold (percent): no damage accrues at
    /// or above it.</summary>
    public static readonly GradePct EimdAccrualGradePct = GradePct.Pct(-6.0);

    // --- intensity / critical power
    /// <summary>[V] critical-power loss at full glycogen depletion, endpoint
    /// from Clark 2019 / Norte 2026; the quadratic shape between fresh and
    /// empty is the model's choice.</summary>
    public const double CpChoLossFrac = 0.15;
    /// <summary>[D] circadian amplitude. The measured daily swing runs 2-10%
    /// across the literature; ±5% is the model's single figure for all
    /// muscles.</summary>
    public const double CircadianAmplitudeFrac = 0.05;
    /// <summary>[D] performance peak hour. Measured strength peaks between
    /// 16:00 and 20:00 (Douglas, Hesketh &amp; Esser 2020); 17:00 is the
    /// model's chosen centre of that window.</summary>
    public static readonly TodHours CircadianPeakHours = TodHours.Hours(17.0);
    /// <summary>[D] sustained-continuous combat intensity (fraction of
    /// VO2max). Bout-averaged boxing measures 0.75-0.80 %VO2max (Finlay et
    /// al. 2018, as reported in El-Ashker et al. 2018, Sports 6(4):119,
    /// PMC6315673) and contest rounds reach 0.92-1.01 %VO2max; the model
    /// bills sustained continuous fighting, not all-out rounds, and holds
    /// the bout-averaged 0.75.</summary>
    public const double CombatIntensityFrac = 0.75;
    /// <summary>[D] damaged-legs oxygen penalty slope on the run curve,
    /// proportional to eimd: chosen so the penalty at the typical post-hike
    /// E≈38 lands at +4.9%, inside the published running-economy band. The
    /// penalty saturates at EimdCostMaxFrac so extreme damage never exceeds
    /// the published 3-7% band (Assumpção et al. 2013,
    /// ScientificWorldJournal 2013:189149, PMC3575608).</summary>
    public const double EimdCostFrac = 0.13;
    /// <summary>[V] published ceiling of running-economy impairment from
    /// muscle damage — the downhill band, -3 to -7% (Assumpção et al. 2013,
    /// ScientificWorldJournal 2013:189149, PMC3575608).</summary>
    public const double EimdCostMaxFrac = 0.07;
    /// <summary>[V] active-rest cost floor, as a fraction of VO2max-power:
    /// 1 MET = 3.5 ml/kg/min = 8.33% of VO2max-power at the 42 ml/kg/min
    /// reference (the Compendium MET convention). Measured 80-kg resting
    /// metabolic rate runs 85-90 W, about 7.5%; the model uses the
    /// MET-convention 8.33%.</summary>
    public const double RestIntensityFrac = 0.0833;
    /// <summary>[V] climbing a ladder, fast pace: ≈ 8.0 METs (Compendium of
    /// Physical Activities, 2011 listing).</summary>
    public const double LadderMets = 8.0;
    /// <summary>[D] the legs' tank cost of a jump (percent).</summary>
    public static readonly ReservePct JumpDrainPct = ReservePct.Pct(5.0);

    /// <summary>Terrain: metabolic multiplier and speed cap (m/s) by surface
    /// name. Values: grass 1.00, dirt 1.00, rock and stone 1.10, gravel
    /// 1.06, forest 1.22, sand 1.91, mud 1.64, ice 1.20, snow 2.50.
    /// Soule &amp; Goldman 1972 (J Appl Physiol 32(5):706-708, PMID 5028188)
    /// measured the published set against blacktop: treadmill 1.0, dirt
    /// road 1.1, light brush 1.2, heavy brush 1.5, swampy bog 1.8, loose
    /// sand 2.1 [V]. Rebasing that set onto grass — the walking
    /// baseline, 1.00 against the published blacktop 1.1 — is the model's
    /// design decision: dirt and grass share the published 1.1, so both sit
    /// at 1.00; the light- and heavy-brush coefficients rebased give 1.09
    /// and 1.36, bracketing the chosen forest 1.22; the bog coefficient
    /// rebased is mud 1.64. Sand 1.91 rebases Lejeune et al. 1998 (Nature)
    /// and snow 2.50 comes from Pandolf, Haisman &amp; Goldman 1976
    /// (Ergonomics; published soft-snow factors 15/25/35 cm = 2.5/3.3/4.1)
    /// — sources identified, not verified this session; snow is kept on its
    /// published blacktop basis, 2.27 on the grass basis the others use.
    /// Gravel 1.06 rebases Kowalsky 2021's measured 1.16-1.17x a sidewalk.
    /// Rock and stone have no published coefficient; their 1.10 is chosen.
    /// For ice the published evidence points the other way from a discount —
    /// low friction raises knee and hip work for stabilisation (Whitmore
    /// 2016) and needs coactivation above the minimum-energy level (Koo
    /// 2023) — so ice is a chosen 1.20 penalty, never cheaper than grass.
    /// Speed caps are chosen.</summary>
    public static readonly System.Collections.Generic.Dictionary<string, (double TerrainFrac, SpeedMps MaxSpeedMps)>
        Surfaces = new()
        {
            ["grass"] = (1.00, SpeedMps.FromRaw(5.6)),
            ["dirt"] = (1.00, SpeedMps.FromRaw(5.6)),
            ["rock"] = (1.10, SpeedMps.FromRaw(5.8)),
            ["stone"] = (1.10, SpeedMps.FromRaw(5.8)),
            ["gravel"] = (1.06, SpeedMps.FromRaw(5.4)),
            ["forest"] = (1.22, SpeedMps.FromRaw(4.5)),
            ["snow"] = (2.50, SpeedMps.FromRaw(5.3)),
            ["ice"] = (1.20, SpeedMps.FromRaw(5.8)),
            ["sand"] = (1.91, SpeedMps.FromRaw(5.2)),
            ["mud"] = (1.64, SpeedMps.FromRaw(4.8)),
        };

    /// <summary>Gross watts from VO2: L/min O2 x 20.9 kJ/L, in watts.</summary>
    public static double WattsFromVo2(double Vo2maxValue, double MassKgBody)
        => MassKgBody * Vo2maxValue * 0.001 * 20.9 * (1000.0 / 60.0);

    // Multiplication order is deliberate; reordering shifts floating-point results.
    public static readonly PowerW Vo2maxWatts =
        PowerW.FromRaw(WattsFromVo2(Vo2maxMlPerKgMin, MassKg.Value));
    /// <summary>[D] Critical power at full freshness, 0.70 of aerobic max —
    /// the model's estimate inside the published 60-80% band, not a
    /// fraction from a paper. The concept is verified: critical power is
    /// the heavy/severe boundary, with W' spent above it (Poole et al. 2016,
    /// Med Sci Sports Exerc 48(11):2320-34, PMID 27031742).</summary>
    public static readonly PowerW CriticalPowerFreshWatts =
        PowerW.FromRaw(0.70 * MassKg.Value * Vo2maxMlPerKgMin * 0.001 * 20.9 * (1000.0 / 60.0));
    public static readonly PowerW RestWatts = PowerW.FromRaw(RestIntensityFrac * Vo2maxWatts.Value);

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
    public static PowerW[] WattsPerGroup(PowerW WattsTotal, ActClass ActClass)
    {
        var (LegsFrac, ArmsFrac, TrunkFrac) = AllocationFrac[ActClass];
        return new[]
        {
            PowerW.FromRaw(WattsTotal.Value * LegsFrac),
            PowerW.FromRaw(WattsTotal.Value * ArmsFrac),
            PowerW.FromRaw(WattsTotal.Value * TrunkFrac),
        };
    }

    /// <summary>Pandolf, Givoni &amp; Goldman 1977 walking cost (W), floored
    /// at standing metabolism: M = 1.5W + 2(W+L)(L/W)^2
    /// + n(W+L)(1.5V^2 + 0.35 V G), with the terrain factor n on the
    /// movement term only [V — J Appl Physiol 43(4):577-581, PMID 908672;
    /// the coefficients 1.5/2.0/1.5/0.35 are the paper's]. The floor keeps
    /// downhill grades from going negative. Validated envelope: the paper's
    /// own data cover 0.2-1.0 m/s with 32-50 kg backpack loads; the
    /// commonly quoted envelope is speeds to ~1.67 m/s, loads to 40 kg,
    /// grades 0-10%. The model's 1.8 m/s loaded march sits at that edge —
    /// an extrapolation — and its 2.4 m/s fast-walk crossover is beyond it.
    /// Known critiques in both directions: the equation under-predicts
    /// heavy modern loads by 12-33% (Drain et al. 2017, PMID 28919496) and
    /// overestimates downhill cost 20-30% uncorrected (Santee et al. 2001);
    /// the Santee downhill correction is the recommended pairing for
    /// complex terrain (Looney et al. 2018, PMID 29860513). The grade term
    /// comes from Givoni &amp; Goldman 1971 and is untested in the 1977
    /// paper.</summary>
    public static PowerW PandolfW(MassKg MassKg, LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, double TerrainFrac = 1.0)
    {
        double LoadTermWatts = 2.0 * (MassKg.Value + LoadKg.Value)
            * (LoadKg.Value / MassKg.Value) * (LoadKg.Value / MassKg.Value);
        double MoveTermWatts = (MassKg.Value + LoadKg.Value)
            * (1.5 * SpeedMps.Value * SpeedMps.Value + 0.35 * SpeedMps.Value * GradePct.Value);
        double MetabolicWatts = 1.5 * MassKg.Value + LoadTermWatts
            + TerrainFrac * MoveTermWatts;
        double StandingWatts = 1.5 * MassKg.Value;
        return PowerW.FromRaw(MetabolicWatts < StandingWatts ? StandingWatts : MetabolicWatts);
    }

    /// <summary>Minetti, Moia, Roi, Susta &amp; Ferretti 2002 cost of
    /// running (J/kg/m) — the paper's 5th-order polynomial, whose constant
    /// term bills 3.6 J/kg/m at level grade, clamped to the measured ±0.45
    /// slope domain [V — J Appl Physiol 93(3):1039-1046, PMID 12183501;
    /// coefficients consistent with the published fit].</summary>
    public static double MinettiCost(GradeFrac GradeRatio)
    {
        double i = GradeRatio.Value;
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
    public static PowerW RunW(MassKg MassKg, LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, double EconFrac = 1.0, EimdPct EimdPct = default,
        double TerrainFrac = 1.0)
    {
        double PenaltyFrac = EimdCostFrac * EimdPct.Value / 100.0;
        if (PenaltyFrac > EimdCostMaxFrac) PenaltyFrac = EimdCostMaxFrac;
        double JPerKgPerMetre = MinettiCost(GradeFrac.FromRaw(GradePct.Value / 100.0)) * EconFrac
                    * (1.0 + PenaltyFrac);
        return PowerW.FromRaw(1.5 * MassKg.Value
             + 2.0 * (MassKg.Value + LoadKg.Value) * (LoadKg.Value / MassKg.Value) * (LoadKg.Value / MassKg.Value)
             + TerrainFrac * JPerKgPerMetre * (MassKg.Value + LoadKg.Value) * SpeedMps.Value);
    }

    /// <summary>Cheaper of the walk and run curves. The walk/run transition
    /// is this minimum, chosen at each speed. Unloaded, the published
    /// anchors are the energetic cost-curve crossing at 2.24 m/s and the
    /// preferred transition at 2.06 m/s (Hreljac 1993, Med Sci Sports Exerc
    /// 25(10):1158-62, PMID 8231761); the model's loaded crossing sits
    /// above them — the right direction for load carriage.</summary>
    public static PowerW LocomotionWatts(MassKg MassKg, LoadKg LoadKg,
        SpeedMps SpeedMps, GradePct GradePct, double EconFrac = 1.0,
        EimdPct EimdPct = default, double TerrainFrac = 1.0)
    {
        PowerW WalkWatts = PandolfW(MassKg, LoadKg, SpeedMps, GradePct,
            TerrainFrac);
        PowerW RunWatts = RunW(MassKg, LoadKg, SpeedMps, GradePct, EconFrac,
            EimdPct, TerrainFrac);
        return RunWatts.Value < WalkWatts.Value ? RunWatts : WalkWatts;
    }

    /// <summary>Vertical work at the published 8.0-MET ladder rate, applied
    /// to body mass plus carried load. [V] The 8.0-MET rate is published for
    /// body mass; applying the same rate per kilogram to the pack is the
    /// model's choice, not a measurement.</summary>
    public static PowerW LadderW(MassKg MassKg, LoadKg LoadKg)
        => PowerW.FromRaw(LadderMets * 3.5 * MassKg.Value * 0.001 * 20.9 * (1000.0 / 60.0)
           * ((MassKg.Value + LoadKg.Value) / MassKg.Value));

    /// <summary>Locomotion watts used at a speed, floored at rest.</summary>
    public static PowerW UsedW(LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, EimdPct EimdPct, double TerrainFrac)
    {
        double MetabolicWatts = LocomotionWatts(Energy.MassKg, LoadKg, SpeedMps,
            GradePct, 1.0, EimdPct, TerrainFrac).Value;
        return MetabolicWatts < RestWatts.Value ? RestWatts : PowerW.FromRaw(MetabolicWatts);
    }

    /// <summary>Watts the whole body can move at before the given group's own
    /// sustainable line is reached, for an act of the named class. The group's
    /// share of the effort is compared against its line, so the pace a drained
    /// group supports is the pace at which its share stops rising. Locomotion
    /// reads the locomotion allocation; a hand carry reads the hand-carry
    /// allocation, where the legs' walking share under load is 55 and the
    /// arms' grip share is 20.</summary>
    public static PowerW WattsForGroupAtLine(MuscleGroup Group, PowerW TargetWatts,
        ActClass ActClassUsed = ActClass.Locomotion)
    {
        var (LegsFrac, ArmsFrac, TrunkFrac) = AllocationFrac[ActClassUsed];
        double ShareFrac = Group switch
        {
            MuscleGroup.Legs => LegsFrac,
            MuscleGroup.Arms => ArmsFrac,
            _ => TrunkFrac,
        };
        return PowerW.FromRaw(TargetWatts.Value / ShareFrac);
    }

    /// <summary>Fastest speed whose used watts stay at or under the
    /// critical power target — critical power applied as a movement cap
    /// (exhaustion), solved against the named group's line through the named
    /// act class's allocation. 40-iteration bisection.</summary>
    public static SpeedMps SpeedSustainableMps(LoadKg LoadKg, GradePct GradePct,
        EimdPct EimdPct, double TerrainFrac, PowerW TargetWatts,
        MuscleGroup Group = MuscleGroup.Legs,
        ActClass ActClassUsed = ActClass.Locomotion)
    {
        double WattsAtLine = WattsForGroupAtLine(Group, TargetWatts,
            ActClassUsed).Value;
        double HighMps = 6.0; // above any pace a person runs (max sprint 4.5 m/s)
        if (UsedW(LoadKg, SpeedMps.FromRaw(HighMps), GradePct, EimdPct, TerrainFrac).Value <= WattsAtLine)
            return SpeedMps.FromRaw(HighMps);
        double LowMps = 0.0;
        for (int i = 0; i < 40; i++)
        {
            double MidMps = (LowMps + HighMps) / 2.0;
            if (UsedW(LoadKg, SpeedMps.FromRaw(MidMps), GradePct, EimdPct, TerrainFrac).Value <= WattsAtLine)
                LowMps = MidMps;
            else
                HighMps = MidMps;
        }
        return SpeedMps.FromRaw(LowMps);
    }

    /// <summary>The metabolic rate IS the effort. Ladder climbing
    /// uses the published ladder rate (terrain does not apply to a fixed
    /// structure); no displacement uses the rest floor.</summary>
    public static PowerW EffortW(MassKg MassKg, LoadKg LoadKg, SpeedMps SpeedMps,
        GradePct GradePct, double TerrainFrac, EimdPct EimdPct,
        SpeedMps SpeedVerticalMps = default)
    {
        if (SpeedVerticalMps.Value > 0.05)
        {
            double LadderWatts = LadderW(MassKg, LoadKg).Value;
            return LadderWatts < RestWatts.Value ? RestWatts : PowerW.FromRaw(LadderWatts);
        }
        if (SpeedMps.Value <= 1e-6)
            return RestWatts;
        double UsedWatts = LocomotionWatts(MassKg, LoadKg, SpeedMps, GradePct,
            1.0, EimdPct, TerrainFrac).Value;
        return UsedWatts < RestWatts.Value ? RestWatts : PowerW.FromRaw(UsedWatts);
    }

    /// <summary>Performance rhythm: symmetric cosine about the 17:00 peak,
    /// ±5%. [D]</summary>
    public static double Circadian(TodHours DayHour)
    {
        double PhaseRadians = 2.0 * System.Math.PI
            * ((DayHour.Value % 24.0) - CircadianPeakHours.Value) / 24.0;
        return 1.0 + CircadianAmplitudeFrac * System.Math.Cos(PhaseRadians);
    }

    /// <summary>How full one group's tank can be. The legs' ceiling carries
    /// the damage multiplier; arms and trunk do not — the damage is a legs
    /// condition.</summary>
    public static ReservePct CeilingPctFor(BodyState State, MuscleGroup Group)
    {
        double DamageMultiplierFrac = Group == MuscleGroup.Legs
            ? 1.0 - 0.5 * State.EimdPct.Value / 100.0
            : 1.0;
        double CeilingNowPct = State.GlycogenStorePct.Value * DamageMultiplierFrac;
        if (CeilingNowPct > MaxCapacityFedPct.Value) CeilingNowPct = MaxCapacityFedPct.Value;
        if (CeilingNowPct < BonkFloorPct.Value) CeilingNowPct = BonkFloorPct.Value;
        return ReservePct.FromRaw(CeilingNowPct);
    }

    /// <summary>Effective critical power in watts for the whole body: the
    /// fresh anchor modulated by glycogen (quadratic, endpoint -15% [V]),
    /// muscle damage (-0.4 per point of eimd [D]), and the circadian rhythm
    /// [D]. This is the legs' line, since the whole-body rate comes from
    /// leg-dominant work.</summary>
    public static PowerW CriticalPowerWatts(BodyState State, TodHours TodHours)
    {
        double ChoFrac = 1.0 - CpChoLossFrac
            * (1.0 - State.GlycogenStorePct.Value / 100.0)
            * (1.0 - State.GlycogenStorePct.Value / 100.0);
        double EimdFrac = 1.0 - 0.4 * State.EimdPct.Value / 100.0;
        return PowerW.FromRaw(CriticalPowerFreshWatts.Value * ChoFrac * EimdFrac * Circadian(TodHours));
    }

    /// <summary>The line one group drains against right now: its base
    /// rate, modulated by glycogen and the circadian rhythm, and scaled by
    /// the group's strength. Only the legs' line carries the damage factor.</summary>
    public static PowerW GroupLineWattsNow(BodyState State, MuscleGroup Group,
        TodHours TodHours)
    {
        double BaseWatts = Group == MuscleGroup.Legs
            ? CriticalPowerWatts(State, TodHours).Value
            : GroupLineWatts[Group].Value
                * Circadian(TodHours)
                * (1.0 - CpChoLossFrac
                    * (1.0 - State.GlycogenStorePct.Value / 100.0)
                    * (1.0 - State.GlycogenStorePct.Value / 100.0));
        return PowerW.FromRaw(BaseWatts * State.StrengthPctOf(Group).Value / StrengthFreshPct.Value);
    }

    /// <summary>The rate a group can still be asked for, given what its tank
    /// has in it. Coupling does not move the group's line — the critical power
    /// is unchanged — but it does cut how much of that line the group can
    /// reach, because the body withdraws drive earlier. This is the figure the
    /// pace cap and act refusal are solved against.</summary>
    public static PowerW WattsAtReserve(BodyState State, MuscleGroup Group,
        TodHours TodHours)
        => PowerW.FromRaw(GroupLineWattsNow(State, Group, TodHours).Value
            * State.UsableReservePct(Group).Value / 100.0);

    /// <summary>The fastest pace a one-hand carry can be credited at, given
    /// the body's state: the minimum of the three solves the act's bearing
    /// groups run on, each through the hand-carry allocation. The legs'
    /// walking share under load — their 55 share of the carry's locomotion
    /// watts — is solved against the legs' usable line, the same figure every
    /// pace cap solves against, so the credited pace falls with the legs'
    /// tank and strength together; this is the solve that binds a failing
    /// body's carry. The arms' grip line — the can's hold, priced through
    /// strength and not through the arms' watts tank — is solved against the
    /// arms' own sustainable line through their 20 share; it binds fast carry
    /// paces with a tired grip and leaves a fresh body's carry uncapped. The
    /// trunk's 25 share — the postural hold, priced the same way through
    /// strength — is solved against the trunk's line; it sits far under that
    /// line at walking paces and does not bind in practice, but it stays in
    /// the minimum so the allocation's third bearing group is honored.
    /// [D]</summary>
    public static SpeedMps CarryPaceCapMps(BodyState State, LoadKg LoadKg,
        GradePct GradePct, EimdPct EimdPct, double TerrainFrac, TodHours TodHours)
    {
        SpeedMps LegsCapMps = SpeedSustainableMps(LoadKg, GradePct, EimdPct,
            TerrainFrac, WattsAtReserve(State, MuscleGroup.Legs, TodHours),
            MuscleGroup.Legs, ActClass.HandCarry);
        SpeedMps GripCapMps = SpeedSustainableMps(LoadKg, GradePct, EimdPct,
            TerrainFrac, GroupLineWattsNow(State, MuscleGroup.Arms, TodHours),
            MuscleGroup.Arms, ActClass.HandCarry);
        SpeedMps TrunkCapMps = SpeedSustainableMps(LoadKg, GradePct, EimdPct,
            TerrainFrac, GroupLineWattsNow(State, MuscleGroup.Trunk, TodHours),
            MuscleGroup.Trunk, ActClass.HandCarry);
        SpeedMps CapMps = LegsCapMps < GripCapMps ? LegsCapMps : GripCapMps;
        return TrunkCapMps < CapMps ? TrunkCapMps : CapMps;
    }

    /// <summary>Fuel availability scales the refuel continuously: zero at or
    /// below the starvation floor, rising linearly to the full fed band at
    /// full availability. [D] The measured resynthesis rates are fed-state
    /// band rates and they need eaten carbohydrate — a body in deep deficit
    /// buys back only the share its intake covers, so partial feeding scales
    /// the band down proportionally.</summary>
    public static RefuelScaleFrac FuelFactor(EnergyFrac FuelFrac)
        => FuelFrac.Value > FuelMinFrac.Value
            ? RefuelScaleFrac.FromRaw((FuelFrac.Value - FuelMinFrac.Value) / (1.0 - FuelMinFrac.Value))
            : RefuelScaleFrac.Zero;

    /// <summary>Hydration scales refill between 0.5 and 1.0. [D]</summary>
    public static RefuelScaleFrac HydrationFactor(HydrationFrac HydrationLevelFrac)
        => RefuelScaleFrac.FromRaw(HydrationMinFrac.Value
            + (HydrationMaxFrac.Value - HydrationMinFrac.Value) * HydrationLevelFrac.Value);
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
    /// <summary>Deficit in points, per group and per pool.</summary>
    private readonly double[,] _StrengthPoolPct = new double[GroupCount, 3];
    private readonly bool[] _Exhausted = new bool[GroupCount];
    /// <summary>Whether a group's pace cap is being held past the exhaustion
    /// flag's release, per group. Armed when the exhaustion gate latches during
    /// effort; cleared the next time the body stops moving.</summary>
    private readonly bool[] _PaceCapHeld = new bool[GroupCount];
    /// <summary>Whether a drained group's coupling penalty is still counting
    /// down, per group.</summary>
    private readonly bool[] _CouplingArmed = new bool[GroupCount];
    private readonly double[] _CouplingTimerMin = new double[GroupCount];

    public BodyState()
    {
        for (int i = 0; i < GroupCount; i++)
            _ReservePct[i] = Energy.MaxCapacityFedPct.Value;
    }

    private static int Index(MuscleGroup Group) => (int)Group;

    // --- per-group reserves, as a percent of that group's own full

    public ReservePct ReservePctOf(MuscleGroup Group) => ReservePct.FromRaw(_ReservePct[Index(Group)]);
    public void ReservePctOf(MuscleGroup Group, ReservePct ValuePct)
        => _ReservePct[Index(Group)] = ValuePct.Value;
    public ReservePct ReserveRefillFastPctOf(MuscleGroup Group)
        => ReservePct.FromRaw(_ReserveRefillFastPct[Index(Group)]);
    public void ReserveRefillFastPctOf(MuscleGroup Group, ReservePct ValuePct)
        => _ReserveRefillFastPct[Index(Group)] = ValuePct.Value;
    public ReservePct ReserveRefillSlowPctOf(MuscleGroup Group)
        => ReservePct.FromRaw(_ReserveRefillSlowPct[Index(Group)]);
    public void ReserveRefillSlowPctOf(MuscleGroup Group, ReservePct ValuePct)
        => _ReserveRefillSlowPct[Index(Group)] = ValuePct.Value;

    public ReservePct ReserveLegsPct
    {
        get => ReservePctOf(MuscleGroup.Legs);
        set => ReservePctOf(MuscleGroup.Legs, value);
    }
    public ReservePct ReserveArmsPct
    {
        get => ReservePctOf(MuscleGroup.Arms);
        set => ReservePctOf(MuscleGroup.Arms, value);
    }
    public ReservePct ReserveTrunkPct
    {
        get => ReservePctOf(MuscleGroup.Trunk);
        set => ReservePctOf(MuscleGroup.Trunk, value);
    }

    public ReservePct ReserveRefillFastLegsPct
    {
        get => ReserveRefillFastPctOf(MuscleGroup.Legs);
        set => ReserveRefillFastPctOf(MuscleGroup.Legs, value);
    }
    public ReservePct ReserveRefillSlowLegsPct
    {
        get => ReserveRefillSlowPctOf(MuscleGroup.Legs);
        set => ReserveRefillSlowPctOf(MuscleGroup.Legs, value);
    }
    public ReservePct ReserveRefillFastArmsPct
    {
        get => ReserveRefillFastPctOf(MuscleGroup.Arms);
        set => ReserveRefillFastPctOf(MuscleGroup.Arms, value);
    }
    public ReservePct ReserveRefillSlowArmsPct
    {
        get => ReserveRefillSlowPctOf(MuscleGroup.Arms);
        set => ReserveRefillSlowPctOf(MuscleGroup.Arms, value);
    }
    public ReservePct ReserveRefillFastTrunkPct
    {
        get => ReserveRefillFastPctOf(MuscleGroup.Trunk);
        set => ReserveRefillFastPctOf(MuscleGroup.Trunk, value);
    }
    public ReservePct ReserveRefillSlowTrunkPct
    {
        get => ReserveRefillSlowPctOf(MuscleGroup.Trunk);
        set => ReserveRefillSlowPctOf(MuscleGroup.Trunk, value);
    }

    /// <summary>The three tanks as one figure: their mean. Writing it sets all
    /// three, which is what a caller that thinks in one reserve wants.</summary>
    public ReservePct ReservePct
    {
        get => ReservePct.FromRaw((_ReservePct[0] + _ReservePct[1] + _ReservePct[2]) / GroupCount);
        set
        {
            for (int i = 0; i < GroupCount; i++) _ReservePct[i] = value.Value;
        }
    }

    // --- per-group exhaustion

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

    // --- the held pace cap

    /// <summary>Whether the group's pace cap is being held past the exhaustion
    /// flag's release — sticky pacing: once the gate latches during effort, the
    /// cap stays on until the body next stops moving, so a fatiguing march
    /// settles at the capped pace instead of surging back with the refill.</summary>
    public bool PaceCapHeldOf(MuscleGroup Group) => _PaceCapHeld[Index(Group)];
    public void SetPaceCapHeld(MuscleGroup Group, bool Value)
        => _PaceCapHeld[Index(Group)] = Value;

    /// <summary>Clears every group's held pace cap. The body's rest does that;
    /// a caller that stops the effort does too.</summary>
    public void ClearPaceCapHeld()
    {
        for (int i = 0; i < GroupCount; i++) _PaceCapHeld[i] = false;
    }

    /// <summary>Sets every tank to the same figure. One value for three tanks,
    /// for callers that think in a single reserve.</summary>
    public void SetReserveAllPct(ReservePct ValuePct)
    {
        for (int i = 0; i < GroupCount; i++) _ReservePct[i] = ValuePct.Value;
    }
    // --- strength, per group: three recovery pools each

    /// <summary>The deficit in one pool, in points.</summary>
    public DosePct StrengthPoolPctOf(MuscleGroup Group, StrengthPool Pool)
        => DosePct.FromRaw(_StrengthPoolPct[Index(Group), (int)Pool]);

    /// <summary>The deficit in one pool, in points.</summary>
    public void StrengthPoolPctOf(MuscleGroup Group, StrengthPool Pool,
        DosePct ValuePct)
        => _StrengthPoolPct[Index(Group), (int)Pool] = ValuePct.Value;

    /// <summary>What the group can do right now: fresh max less the sum of its
    /// three pools.</summary>
    public StrengthPct StrengthPctOf(MuscleGroup Group)
        => StrengthPct.FromRaw(Energy.StrengthFreshPct.Value
            - StrengthPoolPctOf(Group, StrengthPool.Fast).Value
            - StrengthPoolPctOf(Group, StrengthPool.Mid).Value
            - StrengthPoolPctOf(Group, StrengthPool.Slow).Value);

    /// <summary>Puts the group at a given strength by writing the whole deficit
    /// into the mid pool, leaving the other two alone. Used to construct a
    /// state, not to integrate one.</summary>
    public void StrengthPctOf(MuscleGroup Group, StrengthPct ValuePct)
    {
        StrengthPoolPctOf(Group, StrengthPool.Fast, DosePct.Zero);
        StrengthPoolPctOf(Group, StrengthPool.Slow, DosePct.Zero);
        StrengthPoolPctOf(Group, StrengthPool.Mid,
            DosePct.FromRaw(Energy.StrengthFreshPct.Value - ValuePct.Value));
        if (StrengthPoolPctOf(Group, StrengthPool.Mid).Value < 0.0)
            StrengthPoolPctOf(Group, StrengthPool.Mid, DosePct.Zero);
    }

    public StrengthPct StrengthLegsPct
    {
        get => StrengthPctOf(MuscleGroup.Legs);
        set => StrengthPctOf(MuscleGroup.Legs, value);
    }
    public StrengthPct StrengthArmsPct
    {
        get => StrengthPctOf(MuscleGroup.Arms);
        set => StrengthPctOf(MuscleGroup.Arms, value);
    }
    public StrengthPct StrengthTrunkPct
    {
        get => StrengthPctOf(MuscleGroup.Trunk);
        set => StrengthPctOf(MuscleGroup.Trunk, value);
    }

    // --- cross-group coupling

    public bool CouplingArmedOf(MuscleGroup Group) => _CouplingArmed[Index(Group)];
    public WorldMinutes CouplingTimerMinOf(MuscleGroup Group)
        => WorldMinutes.FromRaw(_CouplingTimerMin[Index(Group)]);

    public bool IsDrainedSource(MuscleGroup Group) =>
        _ReservePct[Index(Group)] <= Energy.CouplingTriggerTankPct.Value
        || StrengthPctOf(Group).Value <= Energy.CouplingTriggerStrengthPct.Value;

    /// <summary>How much this group's usable reserve is cut by the others being
    /// drained: 38% for the first, scaled by the drained group's mass, half
    /// again for each further drained group, capped at 60%. The group's own
    /// drain does not penalise itself.</summary>
    public CapacityFrac CouplingPenaltyFrac(MuscleGroup Group)
    {
        double PenaltyFrac = 0.0;
        bool First = true;
        foreach (MuscleGroup Other in BodyState.AllGroups)
        {
            if (Other == Group) continue;
            bool Active = IsDrainedSource(Other)
                || (_CouplingArmed[Index(Other)]
                    && _CouplingTimerMin[Index(Other)] > 0.0);
            if (!Active) continue;
            double ThisPenaltyFrac = Energy.CouplingPenaltyFrac.Value
                * Energy.CouplingMassFrac[Other];
            PenaltyFrac += First ? ThisPenaltyFrac
                : Energy.CouplingAdditionalFrac * ThisPenaltyFrac;
            First = false;
        }
        return CapacityFrac.FromRaw(PenaltyFrac > Energy.CouplingPenaltyMaxFrac.Value
            ? Energy.CouplingPenaltyMaxFrac.Value : PenaltyFrac);
    }
    /// <summary>Sets a group's coupling: whether its penalty is armed, and how
    /// much of the 15-min countdown is left.</summary>
    public void SetCoupling(MuscleGroup Group, bool Armed, WorldMinutes RemainingMin)
    {
        _CouplingArmed[Index(Group)] = Armed;
        _CouplingTimerMin[Index(Group)] = RemainingMin.Value;
    }

    /// <summary>What the group's tank can actually be used for right now: the
    /// tank less the coupling penalty. The tank itself is not touched.</summary>
    public ReservePct UsableReservePct(MuscleGroup Group)
        => ReservePct.FromRaw(_ReservePct[Index(Group)] * (1.0 - CouplingPenaltyFrac(Group).Value));

    // --- persistence and copying

    public BodyState Clone()
    {
        var Copy = new BodyState();
        for (int i = 0; i < GroupCount; i++)
        {
            Copy._ReservePct[i] = _ReservePct[i];
            Copy._ReserveRefillFastPct[i] = _ReserveRefillFastPct[i];
            Copy._ReserveRefillSlowPct[i] = _ReserveRefillSlowPct[i];
            for (int Pool = 0; Pool < 3; Pool++)
                Copy._StrengthPoolPct[i, Pool] = _StrengthPoolPct[i, Pool];
            Copy._Exhausted[i] = _Exhausted[i];
            Copy._PaceCapHeld[i] = _PaceCapHeld[i];
            Copy._CouplingArmed[i] = _CouplingArmed[i];
            Copy._CouplingTimerMin[i] = _CouplingTimerMin[i];
        }
        Copy.GlycogenStorePct = GlycogenStorePct;
        Copy.EimdPct = EimdPct;
        return Copy;
    }

    public GlycogenPct GlycogenStorePct { get; set; } = GlycogenPct.Pct(100.0);
    public EimdPct EimdPct { get; set; } = EimdPct.Zero;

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
            ["GlycogenStorePct"] = GlycogenStorePct.Value,
            ["EimdPct"] = EimdPct.Value,
        };
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            Saved["Reserve" + Group + "Pct"] = ReservePctOf(Group).Value;
            Saved["ReserveRefillFast" + Group + "Pct"] = ReserveRefillFastPctOf(Group).Value;
            Saved["ReserveRefillSlow" + Group + "Pct"] = ReserveRefillSlowPctOf(Group).Value;
            Saved["Strength" + Group + "Pct"] = StrengthPctOf(Group).Value;
            Saved["CouplingArmed" + Group] = CouplingArmedOf(Group);
            Saved["CouplingTimer" + Group + "Min"] = CouplingTimerMinOf(Group).Value;
            foreach (StrengthPool Pool in new[]
            {
                StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
            })
                Saved["Strength" + Group + Pool + "Pct"] =
                    StrengthPoolPctOf(Group, Pool).Value;
            Saved["Exhausted" + Group] = ExhaustedOf(Group);
            Saved["PaceCapHeld" + Group] = PaceCapHeldOf(Group);
        }
        return Saved;
    }

    /// <summary>Restore exactly what was saved — nothing recovers.</summary>
    public static BodyState FromDictionary(
        System.Collections.Generic.Dictionary<string, object> d)
    {
        var Restored = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(System.Convert.ToDouble(d["GlycogenStorePct"])),
            EimdPct = EimdPct.Pct(System.Convert.ToDouble(d["EimdPct"])),
        };
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            Restored.ReservePctOf(Group,
                ReservePct.Pct(System.Convert.ToDouble(d["Reserve" + Group + "Pct"])));
            Restored.ReserveRefillFastPctOf(Group,
                ReservePct.Pct(System.Convert.ToDouble(d["ReserveRefillFast" + Group + "Pct"])));
            Restored.ReserveRefillSlowPctOf(Group,
                ReservePct.Pct(System.Convert.ToDouble(d["ReserveRefillSlow" + Group + "Pct"])));
            foreach (StrengthPool Pool in new[]
            {
                StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
            })
                Restored.StrengthPoolPctOf(Group, Pool,
                    DosePct.Pct(System.Convert.ToDouble(d["Strength" + Group + Pool + "Pct"])));
            Restored.SetExhausted(Group,
                System.Convert.ToBoolean(d["Exhausted" + Group]));
            Restored.SetPaceCapHeld(Group,
                System.Convert.ToBoolean(d["PaceCapHeld" + Group]));
            Restored.SetCoupling(Group,
                System.Convert.ToBoolean(d["CouplingArmed" + Group]),
                WorldMinutes.FromRaw(System.Convert.ToDouble(d["CouplingTimer" + Group + "Min"])));
        }
        return Restored;
    }
}

/// <summary>One tick's inputs to the energy system.</summary>
public sealed class SimInputs
{
    public SpeedMps SpeedMps { get; set; } = SpeedMps.Zero;
    public GradePct GradePct { get; set; } = GradePct.Pct(0.0);
    public LoadKg LoadKg { get; set; } = LoadKg.Zero;
    public EnergyFrac EnergyFrac { get; set; } = EnergyFrac.Full;
    public HydrationFrac HydrationLevelFrac { get; set; } = HydrationFrac.Full;
    public bool Sleeping { get; set; } = false;
    public bool Combat { get; set; } = false;
    public string Surface { get; set; } = "grass";
    public SpeedMps SpeedVerticalMps { get; set; } = SpeedMps.Zero;
    /// <summary>The mass, in kg, carried in one hand — the can the water run
    /// hauls. Above zero it names the act: the movement is a hand carry, whose
    /// watts split by the hand-carry allocation and whose credited pace is
    /// capped by the carry's own solve. Null-equivalent at 0: no hand load.</summary>
    public LoadKg HandCarryKg { get; set; } = LoadKg.Zero;
    /// <summary>The in-world hour (circadian phase). The harness stamps the
    /// world clock's hour after advancing; Null -> 11.0, the circadian-
    /// neutral hour (factor exactly 1.0, no bias on critical power).</summary>
    public TodHours? TodHours { get; set; } = null;
    /// <summary>Null -> Energy.MaxCapacityFedPct.</summary>
    public ReservePct? MaxCapacityPct { get; set; } = null;
    /// <summary>The force demand of the act being performed, as a percent of
    /// fresh max. With <see cref="DemandPerGroupPct"/> unset, one figure is
    /// spread across the groups by their share of the watts. With it set, each
    /// group is billed its own act's demand — a march is 20 on the legs and 16
    /// on the trunk, because it is two acts at once.</summary>
    public DemandPct DemandPct { get; set; } = DemandPct.Zero;

    /// <summary>Per-group force demands, for an act that bills more than one
    /// group at once. Null bills <see cref="DemandPct"/> spread by watts.</summary>
    public (DemandPct Legs, DemandPct Arms, DemandPct Trunk)? DemandPerGroupPct
    { get; set; } = null;
}

/// <summary>What one tick produced, for inspection and recording.</summary>
public sealed class Snapshot
{
    /// <summary>The three tanks as one figure: their mean.</summary>
    public ReservePct ReservePct { get; init; }
    public GlycogenPct GlycogenStorePct { get; init; }
    public EimdPct EimdPct { get; init; }
    public ReservePct CeilingPct { get; init; }
    public PowerW EffortWatts { get; init; }
    public PowerW CriticalPowerWatts { get; init; }
    /// <summary>The effective speed after pace caps (m/s); 0 at rest.</summary>
    public SpeedMps SpeedMps { get; init; }
    /// <summary>Whether any tank was drawing on its reserve this tick.</summary>
    public bool Drained { get; init; }
    /// <summary>Per group: true where that group's tank paid for the effort,
    /// false where it did not.</summary>
    public bool[] DrainedByArray { get; init; } = new bool[3];
    /// <summary>The same figure, keyed by group.</summary>
    public System.Collections.Generic.Dictionary<MuscleGroup, bool> DrainedBy
    {
        get
        {
            var ByGroup = new System.Collections.Generic.Dictionary<MuscleGroup, bool>();
            foreach (MuscleGroup Group in BodyState.AllGroups)
                ByGroup[Group] = DrainedByArray[(int)Group];
            return ByGroup;
        }
    }
    public bool Exhausted { get; init; }
    public ReservePct[] ReservePerGroupPct { get; init; } = new ReservePct[3];
}

public static class EnergyStepExtensions
{
    /// <summary>
    /// One tick. ElapsedWorldHours = world-clock hours elapsed this tick (from the
    /// world clock). Integrates in a fixed order; all clocks are
    /// the world clock. The effort's watts are split across the three groups
    /// by the act's class, and each group's tank pays only for its own share.
    /// </summary>
    public static Snapshot Step(this BodyState State, SimInputs Inp,
        WorldHours ElapsedWorldHours)
    {
        // Exhaustion, maintained unconditionally: engaged at the entry
        // threshold, released at the release threshold, and surviving reload
        // because they re-derive from the persisted reserves. Latching during
        // effort also arms the group's held pace cap — sticky pacing, cleared
        // the next tick the body is not moving.
        bool MovingInput = Inp.SpeedMps.Value > 1e-6
            || Inp.SpeedVerticalMps.Value > 0.05 || Inp.Combat;
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            double TankPct = State.ReservePctOf(Group).Value;
            if (TankPct <= Energy.ExhaustionEntryPct.Value)
            {
                if (MovingInput) State.SetPaceCapHeld(Group, true);
                State.SetExhausted(Group, true);
            }
            else if (State.ExhaustedOf(Group)
                && TankPct >= Energy.ExhaustionReleasePct.Value)
                State.SetExhausted(Group, false);
        }
        if (!MovingInput && !Inp.Sleeping) State.ClearPaceCapHeld();

        RefuelScaleFrac FuelFrac = Energy.FuelFactor(Inp.EnergyFrac);
        DemandPct DemandAskedPct = Inp.DemandPct;
        PowerW EffortWatts = PowerW.Zero;
        PowerW CriticalPowerNowWatts = PowerW.Zero;
        SpeedMps CreditedSpeedMps = SpeedMps.Zero;
        bool OnLadder = Inp.SpeedVerticalMps.Value > 0.05;
        // Unknown surface: neutral terrain factor (1.0) and uncapped pace —
        // the fallback for a surface name the model has no index for.
        (double TerrainFrac, SpeedMps MaxSpeedMps) =
            Energy.Surfaces.TryGetValue(Inp.Surface, out var Surface)
                ? Surface : (1.0, SpeedMps.FromRaw(6.0));

        var DrainedBy = new bool[3];
        bool OnHandCarry = Inp.HandCarryKg.Value > 1e-6;
        ActClass ActClassUsed = Inp.Combat ? ActClass.Combat
            : OnHandCarry && !OnLadder && Inp.SpeedMps.Value > 1e-6
                ? ActClass.HandCarry : ActClass.Locomotion;

        if (!Inp.Sleeping && (Inp.SpeedMps.Value > 1e-6 || OnLadder || Inp.Combat))
        {
            // Pace caps: terrain speed cap; bonk shuffles; an exhausted group
            // — or one whose held cap the exhaustion latch armed — caps at the
            // fastest pace that group's own line supports.
            double PaceMps = Inp.SpeedMps.Value;
            double PaceVerticalMps = Inp.SpeedVerticalMps.Value;
            if (PaceMps > MaxSpeedMps.Value) PaceMps = MaxSpeedMps.Value;
            if (State.GlycogenStorePct.Value <= Energy.BonkFloorPct.Value)
            {
                PaceMps *= Energy.ShuffleFrac;
                PaceVerticalMps *= Energy.ShuffleFrac; // a bonked climb is slower [D]
            }
            else if (!OnLadder && PaceMps > 1e-6)
            {
                MuscleGroup CapGroup = PaceCapGroup(State);
                if (State.ExhaustedOf(CapGroup)
                    || State.PaceCapHeldOf(CapGroup))
                {
                    // Solved against what the drained group can still be asked
                    // for: its line cut by coupling, so a drained partner costs
                    // pace as well as the group's own emptiness. While the cap
                    // is held the solve runs on every tick, so the pace follows
                    // the falling line down instead of surging back with the
                    // refill. The group's share of the effort is the act's own:
                    // a hand carry splits 55/20/25, so a drained group caps the
                    // carry through its carry share, not its locomotion one.
                    SpeedMps SustainableMps = Energy.SpeedSustainableMps(
                        Inp.LoadKg, Inp.GradePct, State.EimdPct, TerrainFrac,
                        Energy.WattsAtReserve(State, CapGroup,
                            Inp.TodHours ?? TodHours.Hours(11.0)),
                        CapGroup,
                        OnHandCarry ? ActClass.HandCarry : ActClass.Locomotion);
                    if (PaceMps > SustainableMps.Value) PaceMps = SustainableMps.Value;
                }
                if (OnHandCarry)
                {
                    // The carry act's credited pace is the body's own
                    // sustainable pace for the act: the minimum over the
                    // bearing groups — the legs' walking share under load
                    // against their usable line, the arms' grip line, and the
                    // trunk's postural share. The solve runs every tick
                    // whether or not any group is latched — the carry has no
                    // prescribed pace to protect, so its pace follows the
                    // body's state down and back.
                    SpeedMps CarryMps = Energy.CarryPaceCapMps(State, Inp.LoadKg,
                        Inp.GradePct, State.EimdPct, TerrainFrac,
                        Inp.TodHours ?? TodHours.Hours(11.0));
                    if (PaceMps > CarryMps.Value) PaceMps = CarryMps.Value;
                }
            }
            if (PaceVerticalMps > 0.05)
                PaceMps = 0.0; // climbing: the horizontal gait is not used
            CreditedSpeedMps = SpeedMps.FromRaw(PaceMps);

            // Effort in watts.
            if (Inp.Combat)
                EffortWatts = PowerW.FromRaw(Energy.Vo2maxWatts.Value * Energy.CombatIntensityFrac);
            else if (OnLadder)
                EffortWatts = Energy.LadderW(Energy.MassKg, Inp.LoadKg);
            else
                EffortWatts = Energy.LocomotionWatts(Energy.MassKg, Inp.LoadKg,
                    SpeedMps.FromRaw(PaceMps), Inp.GradePct, 1.0, State.EimdPct, TerrainFrac);
            if (EffortWatts.Value < Energy.RestWatts.Value)
                EffortWatts = Energy.RestWatts;

            CriticalPowerNowWatts = Energy.CriticalPowerWatts(State,
                Inp.TodHours ?? TodHours.Hours(11.0));
            PowerW[] WattsPerGroup = Energy.WattsPerGroup(EffortWatts, ActClassUsed);

            // Each tank pays for its own group's share of the effort, against
            // that group's own line. Nothing is moved for a group whose share
            // is at or below its line.
            foreach (MuscleGroup Group in BodyState.AllGroups)
            {
                double GroupWatts = WattsPerGroup[(int)Group].Value;
                double GroupLineWatts = Energy.GroupLineWattsNow(State, Group,
                    Inp.TodHours ?? TodHours.Hours(11.0)).Value;
                // Bonked: no tank drains further.
                double SurplusWatts = State.GlycogenStorePct.Value <= Energy.BonkFloorPct.Value
                    ? 0.0
                    : GroupWatts - GroupLineWatts;
                if (SurplusWatts <= 0.0) continue;
                double TankJ = Energy.TankJ[Group].Value;
                State.ReservePctOf(Group, ReservePct.FromRaw(State.ReservePctOf(Group).Value
                    - 100.0 * SurplusWatts * ElapsedWorldHours.Value * 3600.0 / TankJ));
                // The tank cannot be drawn below its exhaustion floor by
                // movement: past that point the pace cap has already taken over,
                // so a surplus can no longer be run up.
                if (State.ReservePctOf(Group).Value < Energy.ExhaustionEntryPct.Value)
                    State.ReservePctOf(Group, Energy.ExhaustionEntryPct);
                State.ReserveRefillFastPctOf(Group, ReservePct.Zero);
                State.ReserveRefillSlowPctOf(Group, ReservePct.Zero);
                DrainedBy[(int)Group] = true;
            }

            // Glycogen burn: watts -> kcal/min -> carbohydrate
            // g/min (crossover at fraction of VO2max) -> muscle-glycogen
            // share -> percent of store. Oxidation caps at VO2max; demand
            // above it is reserve drain, never a faster burn.
            double BurnWatts = EffortWatts.Value;
            if (BurnWatts > Energy.Vo2maxWatts.Value) BurnWatts = Energy.Vo2maxWatts.Value;
            double KcalMin = BurnWatts * 60.0 / 4184.0;
            double IntensityFrac = EffortWatts.Value / Energy.Vo2maxWatts.Value;
            double ChoG = KcalMin
                * Energy.PiecewiseLinear(Energy.CrossoverFrac, IntensityFrac)
                / Energy.ChoKcalPerG;
            double MuscleChoG = ChoG
                * Energy.PiecewiseLinear(Energy.MuscleShareFrac, IntensityFrac);
            State.GlycogenStorePct = GlycogenPct.FromRaw(State.GlycogenStorePct.Value
                - MuscleChoG / Energy.GlycogenStoreG
                * 100.0 * ElapsedWorldHours.Value * 60.0);
            if (State.GlycogenStorePct.Value < 0) State.GlycogenStorePct = GlycogenPct.Pct(0.0);

            // Muscle damage: downhill-only accrual, load term [D],
            // repeated-bout damp (prior damage reduces further damage).
            if (Inp.GradePct.Value < Energy.EimdAccrualGradePct.Value)
            {
                double DeltaEimdPct = Energy.EccRateFrac
                    * (1.0 + 0.5 * Inp.LoadKg.Value / Energy.MassKg.Value)
                    * PaceMps * System.Math.Abs(Inp.GradePct.Value) * ElapsedWorldHours.Value
                    * (1.0 - State.EimdPct.Value / 200.0);
                State.EimdPct = EimdPct.FromRaw(State.EimdPct.Value + DeltaEimdPct);
                if (State.EimdPct.Value > 100.0) State.EimdPct = EimdPct.Pct(100.0);
            }
        }

        // Glycogen refuel: sleep rate asleep, food rate awake at rest — and
        // only at rest. Working muscle takes blood glucose for itself; the
        // store resynthesizes when the body stops, not while it moves.
        // Scales with fuel availability and saturates toward full.
        if (Inp.Sleeping || !MovingInput)
        {
            double RefillPctPerHour = Inp.Sleeping
                ? Energy.SleepGlycogenPctPerHour : Energy.AwakeGlycogenPctPerHour;
            State.GlycogenStorePct = GlycogenPct.FromRaw(State.GlycogenStorePct.Value
                + RefillPctPerHour * FuelFrac.Value
                * (1.0 - State.GlycogenStorePct.Value / 100.0) * ElapsedWorldHours.Value);
            if (State.GlycogenStorePct.Value > 100.0) State.GlycogenStorePct = GlycogenPct.Pct(100.0);
        }

        // Muscle damage decays on the world clock.
        State.EimdPct = EimdPct.FromRaw(State.EimdPct.Value
            * System.Math.Exp(-ElapsedWorldHours.Value / Energy.EimdTauHours.Value));

        // Strength: the demand each group's share of the work puts on it, billed
        // through the loss law, then the pools clearing. This runs whether or not
        // the character is moving, because a demand can be billed for an act that
        // has no speed — standing under a load, for instance. With no watts to
        // split by, the demand lands on the class's leading group.
        PowerW[] WattsPerGroupNow = EffortWatts.Value > 0.0
            ? Energy.WattsPerGroup(EffortWatts, ActClassUsed)
            : new PowerW[3];
        MuscleGroup LeadGroup = ActClassUsed switch
        {
            ActClass.HandCarry => MuscleGroup.Arms,
            ActClass.Combat => MuscleGroup.Arms,
            _ => MuscleGroup.Legs,
        };
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            DemandPct GroupDemandPct;
            if (Inp.DemandPerGroupPct is { } PerGroup)
            {
                GroupDemandPct = Group switch
                {
                    MuscleGroup.Legs => PerGroup.Legs,
                    MuscleGroup.Arms => PerGroup.Arms,
                    _ => PerGroup.Trunk,
                };
            }
            else if (DemandAskedPct.Value <= 0.0)
            {
                GroupDemandPct = DemandPct.Zero;
            }
            else if (EffortWatts.Value > 0.0)
            {
                GroupDemandPct = MikeSurvival.Model.DemandPct.FromRaw(DemandAskedPct.Value
                    * WattsPerGroupNow[(int)Group].Value
                    / EffortWatts.Value);
            }
            else
            {
                GroupDemandPct = Group == LeadGroup ? DemandAskedPct : DemandPct.Zero;
            }
            Energy.StepStrength(State, Group, GroupDemandPct, ElapsedWorldHours,
                FuelFrac);
        }

        // Coupling: a group at its trigger level penalises the others' usable
        // reserve for fifteen minutes, re-triggered by further drain.
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            if (State.IsDrainedSource(Group))
            {
                State.SetCoupling(Group, true, Energy.CouplingDecayMin);
            }
            else if (State.CouplingArmedOf(Group))
            {
                double RemainingMin = State.CouplingTimerMinOf(Group).Value
                    - ElapsedWorldHours.Value * 60.0;
                State.SetCoupling(Group, RemainingMin > 0.0,
                    WorldMinutes.FromRaw(RemainingMin > 0.0 ? RemainingMin : 0.0));
            }
        }

        // Each tank refills toward its own ceiling, or snaps to it in sleep.
        var ReservePerGroupPct = new ReservePct[3];
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            ReservePct CeilingNowPct = Energy.CeilingPctFor(State, Group);
            if (Inp.Sleeping)
            {
                // Sleep is the fully-rested window: 20x dilation makes
                // phosphocreatine kinetics in real seconds meaningless, so the
                // tanks snap to their ceilings on waking. [D]
                State.ReserveRefillFastPctOf(Group, ReservePct.Zero);
                State.ReserveRefillSlowPctOf(Group, ReservePct.Zero);
                State.ReservePctOf(Group, CeilingNowPct);
            }
            else
            {
                double DeficitPct = CeilingNowPct.Value - State.ReservePctOf(Group).Value;
                bool Paying = DrainedBy[(int)Group];
                if (DeficitPct > 0 && !Paying)
                {
                    if (State.ReserveRefillFastPctOf(Group).Value == 0.0
                        && State.ReserveRefillSlowPctOf(Group).Value == 0.0)
                    {
                        State.ReserveRefillFastPctOf(Group,
                            ReservePct.FromRaw(Energy.ReserveRefillFastShareFrac * DeficitPct));
                        State.ReserveRefillSlowPctOf(Group,
                            ReservePct.FromRaw(Energy.ReserveRefillSlowShareFrac * DeficitPct));
                    }
                    double ElapsedSec = ElapsedWorldHours.Value * 3600.0;
                    // Refill is oxidative and independent of food and water at
                    // the model level: a starved character refills from empty
                    // at the fed rate. The starvation penalty falls on sprint
                    // work and glycogen instead.
                    State.ReserveRefillFastPctOf(Group,
                        ReservePct.FromRaw(State.ReserveRefillFastPctOf(Group).Value * System.Math.Exp(
                            -ElapsedSec / Energy.ReserveRefillFastTauSec.Value)));
                    State.ReserveRefillSlowPctOf(Group,
                        ReservePct.FromRaw(State.ReserveRefillSlowPctOf(Group).Value * System.Math.Exp(
                            -ElapsedSec / Energy.ReserveRefillSlowTauSec.Value)));
                    State.ReservePctOf(Group, ReservePct.FromRaw(CeilingNowPct.Value
                        - State.ReserveRefillFastPctOf(Group).Value
                        - State.ReserveRefillSlowPctOf(Group).Value));
                }
                else
                {
                    State.ReserveRefillFastPctOf(Group, ReservePct.Zero);
                    State.ReserveRefillSlowPctOf(Group, ReservePct.Zero);
                }
            }

            if (State.ReservePctOf(Group).Value > CeilingNowPct.Value)
            {
                // Easing down: the tank follows a falling ceiling
                // (<= 0.1 %/world-clock second; hard floor at the ceiling).
                State.ReservePctOf(Group, ReservePct.FromRaw(State.ReservePctOf(Group).Value
                    - 0.1 * ElapsedWorldHours.Value * 3600.0));
                if (State.ReservePctOf(Group).Value < CeilingNowPct.Value)
                    State.ReservePctOf(Group, CeilingNowPct);
            }
            if (State.ReservePctOf(Group).Value < 0.0)
                State.ReservePctOf(Group, ReservePct.Pct(0.0));
            ReservePerGroupPct[(int)Group] = State.ReservePctOf(Group);
        }

        ReservePct ReserveMeanPct = ReservePct.FromRaw((ReservePerGroupPct[0].Value
            + ReservePerGroupPct[1].Value
            + ReservePerGroupPct[2].Value) / 3.0);
        bool AnyDrained = DrainedBy[0] || DrainedBy[1]
            || DrainedBy[2];

        return new Snapshot
        {
            ReservePct = ReserveMeanPct,
            GlycogenStorePct = State.GlycogenStorePct,
            EimdPct = State.EimdPct,
            CeilingPct = Energy.CeilingPctFor(State, MuscleGroup.Legs),
            EffortWatts = EffortWatts,
            CriticalPowerWatts = CriticalPowerNowWatts,
            SpeedMps = CreditedSpeedMps,
            Drained = AnyDrained,
            DrainedByArray = DrainedBy,
            Exhausted = State.Exhausted,
            ReservePerGroupPct = ReservePerGroupPct,
        };
    }

    /// <summary>The group whose state holds the pace this tick: the first group
    /// (legs, arms, trunk) that is exhausted or whose held pace cap is on — the
    /// exhaustion gate's latch and the sticky hold it arms count the same way —
    /// defaulting to the legs when none does.</summary>
    private static MuscleGroup PaceCapGroup(BodyState State)
        => State.ExhaustedOf(MuscleGroup.Legs)
                || State.PaceCapHeldOf(MuscleGroup.Legs) ? MuscleGroup.Legs
            : State.ExhaustedOf(MuscleGroup.Arms)
                || State.PaceCapHeldOf(MuscleGroup.Arms) ? MuscleGroup.Arms
            : State.ExhaustedOf(MuscleGroup.Trunk)
                || State.PaceCapHeldOf(MuscleGroup.Trunk) ? MuscleGroup.Trunk
            : MuscleGroup.Legs;

    /// <summary>A jump is a supra-critical-power impulse on the legs'
    /// tank. Refused when the legs are exhausted, bonked, or when the drop
    /// would take the legs' usable reserve below the exhaustion threshold —
    /// usable, so a drained partner can take the jump away while the legs' own
    /// tank still looks full enough.</summary>
    public static bool Jump(this BodyState State)
    {
        if (State.ExhaustedOf(MuscleGroup.Legs)
            || State.GlycogenStorePct.Value <= Energy.BonkFloorPct.Value
            || State.UsableReservePct(MuscleGroup.Legs).Value - Energy.JumpDrainPct.Value
                <= Energy.ExhaustionEntryPct.Value)
            return false;
        State.ReserveLegsPct = ReservePct.FromRaw(State.ReserveLegsPct.Value - Energy.JumpDrainPct.Value);
        if (State.ReserveLegsPct.Value < 0.0) State.ReserveLegsPct = ReservePct.Pct(0.0);
        State.ReserveRefillFastLegsPct = ReservePct.Zero;
        State.ReserveRefillSlowLegsPct = ReservePct.Zero;
        return true;
    }
}
