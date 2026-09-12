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

/// <summary>The real acts of the game, each wired to what it costs: the class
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
/// - Hydration and starvation do not slow the refill of a reserve. In the
///   SCUM mod they only moved the stamina bar's smoothing; the pool decay
///   rates below are the physiology.
/// - Surfaces are keyed by name rather than by the source engine's surface
///   index.
/// - Maximum reserve capacity is passed in (default 87, the fed ceiling).
///   The running ceiling is derived from body state (CeilingPctFor): the
///   glycogen store times the legs' damage multiplier, clamped to this
///   ceiling and the bonk floor.
/// </summary>
public static class Energy
{
    // --- body reference (spec §6)
    /// <summary>[D] Reference body mass (kg) — a chosen reference, not a
    /// measured population value.</summary>
    public const double MassKg = 80.0;
    /// <summary>[D] reference VO2max (ml/kg/min) — a chosen reference. From
    /// memory, unverified: 42 sits around the 35th percentile of published
    /// norms for men aged 20-29 (median 45.4), a low-average adult rather
    /// than an untrained one.</summary>
    public const double Vo2maxMlPerKgMin = 42.0;

    // --- reserves and limits (spec §5)
    /// <summary>[T] fed, fresh ceiling anchor (spec A_RATIO 0.87).
    /// Placeholder — real derivation undecided.</summary>
    public const double MaxCapacityFedPct = 87.0;
    /// <summary>[D] glycogen store bonk floor (hard floor).</summary>
    public const double BonkFloorPct = 20.0;
    /// <summary>[D] tank exhaustion threshold.</summary>
    public const double ExhaustionEntryPct = 2.0;
    /// <summary>[D] exhaustion release threshold.</summary>
    public const double ExhaustionReleasePct = 10.0;
    /// <summary>[D] bonk speed fraction.</summary>
    public const double ShuffleFrac = 0.35;

    // --- reserve refill (spec §5.1)
    // Two-exponential refill from a full deficit: shares 0.30/0.70, taus
    // 45/550 s. Ferguson 2010's recovery points (37/65/86% at 2/6/15 min —
    // from memory, unverified) are the anchor, not a fit: the model lands
    // on the 6- and 15-min points and overshoots the 2-min point, ~42%
    // against 37. Ferguson is recalled as reporting a single curvilinear
    // recovery (t½ 234±32 s) with no biphasic fit. τ2 550 s falls between
    // the two-component estimates, 256 s trained [Caen 2021] and 862 s at
    // full rest [Skiba 2012] — both from memory, unverified.
    public const double ReserveRefillFastTauSec = 45.0;   // [D] phosphocreatine-scale
    public const double ReserveRefillSlowTauSec = 550.0;  // [D] metabolite clearance
    public const double ReserveRefillFastShareFrac = 0.30; // [D]
    public const double ReserveRefillSlowShareFrac = 0.70; // [D]

    /// <summary>[D] Tank sizes. W' is measured per limb, not partitioned by
    /// muscle group, so this split is the model's. From memory, unverified:
    /// single-limb W' runs 9.2 ± 2.8 kJ for arm cranking and 11.0 ± 4.0 kJ
    /// for leg cycling against a whole-body span of 10-30 kJ. Tank fulls:
    /// legs 13 kJ, arms 5 kJ, trunk 2 kJ — chosen to sit inside that span.
    /// A tank is stored as a percent of its own full, so every group's
    /// scale runs 0 to 100 whatever its size in joules.</summary>
    public static readonly System.Collections.Generic.Dictionary<MuscleGroup, double> TankJ = new()
    {
        [MuscleGroup.Legs] = 13000.0,
        [MuscleGroup.Arms] = 5000.0,
        [MuscleGroup.Trunk] = 2000.0,
    };

    /// <summary>[D] The whole-body W' the three tanks divide. The tanks sum
    /// to it by construction; 20 kJ sits inside the 10-30 kJ whole-body
    /// span quoted above, which is from memory and unverified.</summary>
    public const double WholeBodyReserveJ = 20000.0;

    /// <summary>[D] Each group's sustainable line: effort above it drains that
    /// group's tank, effort below it lets the tank refill even while moving.
    /// Legs carry the whole-body sustainable rate, because that rate comes
    /// from leg-dominant work; their 0.70 fraction of aerobic max is the
    /// model's choice (see CriticalPowerFreshWatts). Arms sit at 100 W —
    /// from memory, unverified, arm-crank critical power runs 90-105 W in
    /// recreationally active men, and 100 is the model's value inside that
    /// band. Trunk is a design constant for the postural stabilizers.</summary>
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

    /// <summary>[D] The force demands the design table gives, per group, as a
    /// percent of fresh max. Physiology supplies the anchors these are tied to;
    /// the point values are the model's. The sources are not one instrument —
    /// Ericson, Son, Kao and Ellestad measured surface EMG as a percent of
    /// maximal activation, Hortobágyi and Kulmala measured joint moments
    /// against a maximal force, and Seo is a friction calculation — and the
    /// table mixes those scales deliberately, each row governed by whichever
    /// measurement is closest to the act's own demand.</summary>
    public static readonly System.Collections.Generic.Dictionary<
        DemandKind, (double Legs, double Arms, double Trunk)> DemandPct = new()
    {
        // Level walking: peak hip and knee activation of 5-15% of maximal
        // isometric EMG at heel-strike (Ericson 1986); 5 is the bottom of it.
        [DemandKind.LevelWalk] = (5.0, 0.0, 0.0),
        // A 25 kg pack: from memory, unverified, Son 2013 measured vastus
        // medialis at 45.7% of maximal EMG under a 20%-bodyweight pack, and
        // its +36% per 20% bodyweight response carries that to about 55% at
        // this pack's 31%-bodyweight load. The row sets 20, the model's own
        // value on the force scale — the EMG reading is the anchor, not a
        // derivation.
        [DemandKind.LoadedMarch25Kg] = (20.0, 0.0, 0.0),
        // Walking up 9 degrees, about a 15% grade: rectus femoris to 165% and
        // vastus medialis to 366% of their level-walking activation (Franz &
        // Kram 2012). At the level-walk anchor of 5 that spans 8-18; the table
        // sets 20, just above the vastus-medialis reading.
        [DemandKind.SteepGrade15Pct] = (20.0, 0.0, 0.0),
        // Up stairs asks 54% of maximal knee effort, down 42% (Hortobágyi
        // 2003 via Kulmala 2020). The rows set 24 and 19, the model's values
        // anchored to those figures, not scaled from them. The descent's
        // braking bills muscle damage, not strength.
        [DemandKind.StairsUp] = (24.0, 0.0, 0.0),
        [DemandKind.StairsDown] = (19.0, 0.0, 0.0),
        // Ladder climbing has no strength measurement behind it; design values.
        [DemandKind.LadderUp] = (20.0, 25.0, 0.0),
        // A 23 kg cart: finger flexor activation 57% and extensor digitorum
        // 63% of maximal voluntary EMG, pulling the harder direction of the
        // two (Kao 2015). The row sets 21 arms, the model's value anchored
        // to those readings, not scaled from them.
        [DemandKind.PushCart23Kg] = (0.0, 21.0, 0.0),
        // Minimum grip is the load over twice the friction coefficient, held at
        // roughly double the minimum (Seo 2009).
        [DemandKind.OneHandCarry20Kg] = (0.0, 45.0, 0.0),
        // Multifidus 14-16% and longissimus 14-16% (Ellestad 2024). The arms
        // carry the grip, which that study did not measure.
        [DemandKind.FarmersCarry25Kg] = (0.0, 55.0, 15.0),
        // Contralateral longissimus 29% and multifidus 21% (Ellestad 2024).
        [DemandKind.SuitcaseCarry25Kg] = (0.0, 0.0, 25.0),
        // The back extensors hold the pack upright every step. No measurement
        // covers hours of it; the value is the model's.
        [DemandKind.LoadedCarriage] = (0.0, 0.0, 16.0),
        [DemandKind.SoccerMatch] = (21.0, 0.0, 0.0),
        // Aimed at Grenier 2012's measured -10% strength loss over a 21-h
        // mission. Under the current loss law 21 h at this demand costs about
        // 18 points, so the value no longer reproduces the measurement it was
        // set from.
        [DemandKind.MultiDayFieldWork] = (14.4, 0.0, 0.0),
        // Hours of chopping and digging are unmeasured; a design value.
        [DemandKind.ChoppingAndDigging] = (0.0, 23.0, 0.0),
        // A strike is a discrete near-maximal effort, set against measured
        // impact forces of 2-4 bodyweights (Xu 2025).
        [DemandKind.CombatStrike] = (50.0, 0.0, 50.0),
        [DemandKind.CombatStrikeArms] = (0.0, 60.0, 0.0),
        [DemandKind.FightingGuard] = (25.0, 0.0, 0.0),
        [DemandKind.FightingGuardTrunk] = (0.0, 0.0, 30.0),
        [DemandKind.FightingGuardArms] = (0.0, 20.0, 0.0),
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
    public static double DemandPctFor(ActClass ActType, DemandKind Kind,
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
    public static double BilledDemandPct(ActKind Act, MuscleGroup Group,
        double GradePct = 0.0)
        => DemandOf(Act, Group, GradePct) * (IsGaitClass(Act) ? GaitCycleFrac : 1.0);

    // --- the real acts, mapped

    /// <summary>[D] The gradient past which walking is billed as steep ground rather
    /// than flat. Below it a rise is the same work as the flat.</summary>
    public const double SteepGroundPct = 10.0;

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
    public static double DemandOf(ActKind Act, MuscleGroup Group,
        double GradePct = 0.0)
        => DemandPctFor(ActClassFor(Act),
            DemandKindFor(Act, Group,
                System.Math.Abs(GradePct) >= SteepGroundPct),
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
    public static double EffortWFor(ActKind Act, SimInputs Inp, BodyState State)
    {
        if (Act == ActKind.LadderClimb || Inp.SpeedVerticalMps > 0.05)
            return LadderW(MassKg, Inp.LoadKg);
        if (Act == ActKind.Strike || Act == ActKind.FightingGuard
            || Inp.Combat)
            return Vo2maxWatts * CombatIntensityFrac;
        (double TerrainFrac, double MaxSpeedMps) =
            Surfaces.TryGetValue(Inp.Surface, out var Surface)
                ? Surface : (1.0, 6.0);
        double SpeedNowMps = Inp.SpeedMps;
        if (SpeedNowMps > MaxSpeedMps) SpeedNowMps = MaxSpeedMps;
        double Watts = LocomotionWatts(MassKg, Inp.LoadKg, SpeedNowMps,
            Inp.GradePct, 1.0, State.EimdPct, TerrainFrac);
        return Watts < RestWatts ? RestWatts : Watts;
    }

    /// <summary>Whether the group that carries an act can still produce the
    /// force it demands. A demand above current strength is refused, except for
    /// acts at or below the floor, which stay available at any strength. The
    /// comparison reads usable strength, so a drained partner can take an act
    /// away that the acting group's own state would still allow.</summary>
    public static bool CanPerformAct(BodyState State, ActKind Act)
    {
        MuscleGroup Group = LeadGroupFor(Act);
        double DemandPct = DemandOf(Act, Group);
        if (DemandPct <= StrengthFloorPct) return true;
        double UsableStrengthPct = State.StrengthPctOf(Group)
            * (1.0 - State.CouplingPenaltyFrac(Group));
        return DemandPct <= UsableStrengthPct;
    }

    /// <summary>The refusal read for the diary: an act is refused for force when
    /// it is above the floor and the acting group cannot pay it.</summary>
    public static bool IsRefusedForForce(BodyState State, ActKind Act)
        => !CanPerformAct(State, Act);

    /// <summary>The heaviest one-hand carry the arms can still hold: the
    /// reference carry costs 45% of fresh max at 20 kg, so the mass scales with
    /// what the arms have left.</summary>
    public static double HeaviestOneHandCarryKg(BodyState State)
        => State.StrengthPctOf(MuscleGroup.Arms) * 20.0
            / DemandPctFor(ActClass.HandCarry, DemandKind.OneHandCarry20Kg,
                MuscleGroup.Arms);

    /// <summary>The body-part note for a group, for the diary. The doc's own
    /// examples: a failing grip, a stooped back. This is a reading of strength,
    /// so it says nothing about reserve tiredness, which is a different state.</summary>
    public static string BodyNoteOf(BodyState State, MuscleGroup Group)
    {
        double StrengthPct = State.StrengthPctOf(Group);
        string What = Group switch
        {
            MuscleGroup.Arms => "grip",
            MuscleGroup.Trunk => "back",
            _ => "legs",
        };
        if (Group == MuscleGroup.Legs && StrengthPct >= 75.0) return "legs fine";
        if (StrengthPct >= 75.0) return $"{What} fine";
        if (StrengthPct >= 50.0) return $"failing {What}";
        return $"failing {What}, badly";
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
    /// and the body-part notes. Every figure here is a reading of strength, so
    /// the line says nothing about reserve tiredness.</summary>
    public static string CapabilityReport(BodyState State)
    {
        var Parts = new System.Collections.Generic.List<string>();
        Parts.Add($"heaviest one-hand carry "
            + $"{HeaviestOneHandCarryKg(State):0} kg");

        var Refused = new System.Collections.Generic.List<string>();
        foreach (var (Act, Name) in ReportedActs)
        {
            if (IsRefusedForForce(State, Act)) Refused.Add(Name);
        }
        Parts.Add(Refused.Count == 0
            ? "every reported act available"
            : "refused for force: " + string.Join(", ", Refused));

        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            string Note = BodyNoteOf(State, Group);
            if (!Note.EndsWith("fine")) Parts.Add(Note);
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
    public static double StrengthYieldPctPerHour(double DemandPct)
    {
        if (DemandPct <= 0.0) return 0.0;
        if (DemandPct < StrengthFloorPct)
            return StrengthLightSlopePctPerHour * DemandPct;
        double Ratio = (DemandPct - StrengthFloorPct)
            / (100.0 - StrengthFloorPct);
        // The small rate at the floor keeps the join with the straight line below
        // it from stepping backwards, and is far too small to matter above it.
        return StrengthYieldFloorPctPerHour
            + StrengthYieldAtMax * System.Math.Pow(Ratio, StrengthYieldExponent);
    }

    /// <summary>The accrual premium: 1 + 2.5 x (demand/100)^2, which is 1.1 at
    /// the march and 3.5 at maximal effort.</summary>
    public static double StrengthAccrualFactor(double DemandPct)
        => 1.0 + StrengthPremiumScale
            * (DemandPct / 100.0) * (DemandPct / 100.0);

    /// <summary>The loss an hour of this demand costs, premium included. The
    /// design targets are stated in this figure: about 7.7 points an hour at
    /// the march (8.5 with the premium) and 1200 at maximal effort. Both
    /// targets are the model's, not measurements.</summary>
    public static double StrengthLossPctPerHour(BodyState State, MuscleGroup Group,
        double DemandPct, double TodHours)
    {
        double Yield = StrengthYieldPctPerHour(DemandPct);
        double Factor = StrengthAccrualFactor(DemandPct);
        double Discrete = DemandPct >= StrengthDiscreteDemandPct
            ? StrengthDiscreteMultiplier : 1.0;
        return Yield * Factor * Discrete;
    }

    /// <summary>Seconds a held target lasts, from the endurance rule. The
    /// demand is a percent of current capacity. Below the floor the rule does
    /// not run and the hold has no limit.</summary>
    public static double EnduranceSec(double DemandPctOfCapacity)
    {
        double X = DemandPctOfCapacity / 100.0;
        if (X <= EnduranceFloorFrac) return double.PositiveInfinity;
        return EnduranceScaleSec * System.Math.Pow(
            EnduranceSpan / (X - EnduranceFloorFrac), EnduranceExponent);
    }

    /// <summary>The same rule read against what the group can do now: a demand
    /// of 50 on a group at half strength is a maximal hold.</summary>
    public static double EnduranceSecFor(BodyState State, MuscleGroup Group,
        double DemandPct)
    {
        double CurrentPct = State.StrengthPctOf(Group);
        if (CurrentPct <= 0.0) return 0.0;
        return EnduranceSec(100.0 * DemandPct / CurrentPct);
    }

    /// <summary>Buys a deficit outright. The pools take it in the split the
    /// intensity earned: 1/gamma to the slow pool, then 55/45 of the rest
    /// between fast and mid.</summary>
    public static void ApplyStrengthDose(BodyState State, MuscleGroup Group,
        double DeficitPct, double DemandPct)
    {
        double Factor = StrengthAccrualFactor(DemandPct);
        double SlowShare = 1.0 / Factor;
        double FastShare = 0.55 * (1.0 - SlowShare);
        double MidShare = 0.45 * (1.0 - SlowShare);

        State.StrengthPoolPctOf(Group, StrengthPool.Slow,
            State.StrengthPoolPctOf(Group, StrengthPool.Slow)
            + DeficitPct * SlowShare);
        State.StrengthPoolPctOf(Group, StrengthPool.Fast,
            State.StrengthPoolPctOf(Group, StrengthPool.Fast)
            + DeficitPct * FastShare);
        State.StrengthPoolPctOf(Group, StrengthPool.Mid,
            State.StrengthPoolPctOf(Group, StrengthPool.Mid)
            + DeficitPct * MidShare);
        ClampStrengthPools(State, Group);
    }

    /// <summary>The law's own route: an hour of this demand, applied over the
    /// time it was actually held.</summary>
    public static void ApplyStrengthLoss(BodyState State, MuscleGroup Group,
        double DeficitPct)
        => ApplyStrengthDose(State, Group, DeficitPct,
            DemandPct: StrengthDiscreteDemandPct);

    /// <summary>One pass of strength over a tick: the loss the current demand
    /// earns, then the pools clearing. Every demand is charged, however light;
    /// nothing is discarded. Both run on game time, like every other process in
    /// the body, so a dilated night of sleep clears the fast and mid pools the
    /// way the same stretch of game time awake would.</summary>
    public static void StepStrength(BodyState State, MuscleGroup Group,
        double DemandPct, double ElapsedGameHours)
    {
        double LossPct = StrengthLossPctPerHour(State, Group, DemandPct,
            TodHours: 12.0) * ElapsedGameHours;
        ApplyStrengthDose(State, Group, LossPct, DemandPct);

        double ElapsedSec = ElapsedGameHours * 3600.0;
        State.StrengthPoolPctOf(Group, StrengthPool.Fast,
            State.StrengthPoolPctOf(Group, StrengthPool.Fast)
            * System.Math.Exp(-ElapsedSec / StrengthFastTauSec));
        State.StrengthPoolPctOf(Group, StrengthPool.Mid,
            State.StrengthPoolPctOf(Group, StrengthPool.Mid)
            * System.Math.Exp(-ElapsedSec / StrengthMidTauSec));
        State.StrengthPoolPctOf(Group, StrengthPool.Slow,
            State.StrengthPoolPctOf(Group, StrengthPool.Slow)
            * System.Math.Exp(-ElapsedSec / StrengthSlowTauSec));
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
            if (State.StrengthPoolPctOf(Group, Pool) < 0.0)
                State.StrengthPoolPctOf(Group, Pool, 0.0);
        }
        // Read the total straight from the pools rather than through the
        // strength accessor, so the clamp cannot be defeated by anything the
        // accessor does.
        double TotalDeficit = State.StrengthPoolPctOf(Group, StrengthPool.Fast)
            + State.StrengthPoolPctOf(Group, StrengthPool.Mid)
            + State.StrengthPoolPctOf(Group, StrengthPool.Slow);
        double ExcessPct = TotalDeficit - StrengthFreshPct;
        if (ExcessPct <= 0.0) return;
        foreach (StrengthPool Pool in new[]
        {
            StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
        })
        {
            double Removed = System.Math.Min(ExcessPct,
                State.StrengthPoolPctOf(Group, Pool));
            State.StrengthPoolPctOf(Group, Pool,
                State.StrengthPoolPctOf(Group, Pool) - Removed);
            ExcessPct -= Removed;
        }
    }

    /// <summary>[D] How much of the penalty one drained group applies to the
    /// others, before its mass scaling. 0.38 is the model's setting, not a
    /// verified measurement: from memory, an electrical-stimulation study
    /// found fatiguing one leg's quadriceps — no central drive involved —
    /// cut performance in the other leg by about this much (Laginestra
    /// 2021, unverified).</summary>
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
    public const double StrengthFloorPct = 12.0;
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
    public const double StrengthYieldFloorPctPerHour = 0.24;    /// <summary>[D] The accrual premium: 1 + 2.5 x (demand/100)^2, which is
    /// 1.1 at the march and 3.5 at maximal effort.</summary>
    public const double StrengthPremiumScale = 2.5;
    /// <summary>[D] Multiplier on discrete near-maximal efforts — strikes,
    /// jumps, maximal lifts: intermittent maximal contractions reach the same
    /// force-time integral in half the contraction time a sustained effort
    /// needs (Skurvydas 2016), and 2.2 is this model's reading of that, not a
    /// figure the paper supplies.</summary>
    public const double StrengthDiscreteMultiplier = 2.2;
    /// <summary>[D] The demand at which the discrete multiplier applies.</summary>
    public const double StrengthDiscreteDemandPct = 85.0;
    /// <summary>[D] Pool time constants in seconds: fast ~9 min, mid 45 min,
    /// slow 42 h.</summary>
    public const double StrengthFastTauSec = 540.0;
    public const double StrengthMidTauSec = 2700.0;
    public const double StrengthSlowTauSec = 151200.0;
    /// <summary>[D] Endurance rule: T = c x (0.88 / (x - 0.12))^2.5, where x is
    /// the demand as a fraction of current capacity. The scale is set so the
    /// rule lands exactly on the design's 3 min at 52% demand, which also puts a
    /// maximal hold at 25 s and 22 min at 30%. It stands in for the published
    /// power law, which has no asymptote of its own.</summary>
    public const double EnduranceScaleSec = 25.0745;
    public const double EnduranceSpan = 0.88;
    public const double EnduranceExponent = 2.5;
    /// <summary>[D] Endurance is not clocked at or below the floor.</summary>
    public const double EnduranceFloorFrac = 0.12;

    /// <summary>[D] fuel ratio below which glycogen refuel = 0.</summary>
    public const double FuelMinFrac = 0.05;
    /// <summary>[D] starved refill factor. Inert at the model
    /// level (spec §9: a starved character refills at the fed rate); the
    /// SCUM mod applied it to the stamina bar only, so it is kept to match
    /// the mod's constant table and nothing reads it.</summary>
    public const double StarvedRefillFrac = 0.5;
    /// <summary>[D] hydration factor bounds on refill — inert at
    /// the model level, same as StarvedRefillFrac.</summary>
    public const double HydrationMinFrac = 0.5;
    public const double HydrationMaxFrac = 1.0;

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
    /// <summary>[D] downhill accrual rate, chosen.</summary>
    public const double EccRateFrac = 0.45;
    /// <summary>[D] downhill grade threshold (percent): no damage accrues at
    /// or above it.</summary>
    public const double EimdAccrualGradePct = -6.0;

    // --- intensity / critical power (spec §6)
    /// <summary>[V] critical-power loss at full glycogen depletion, endpoint
    /// from Clark 2019 / Norte 2026; the quadratic shape between fresh and
    /// empty is the model's choice.</summary>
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
    /// <summary>[D] damaged-legs oxygen penalty slope on the run curve,
    /// proportional to eimd: chosen so the penalty at the typical post-hike
    /// E≈38 lands at +4.9%, inside the published running-economy band. The
    /// penalty saturates at EimdCostMaxFrac so extreme damage never exceeds
    /// the published 3-7% band (Assumpção 2013 review).</summary>
    public const double EimdCostFrac = 0.13;
    /// <summary>[V] published ceiling of running-economy impairment from
    /// muscle damage (3-7% band, Assumpção 2013).</summary>
    public const double EimdCostMaxFrac = 0.07;
    /// <summary>[D] Active-rest cost floor, fraction of VO2max — chosen; it
    /// sits just above resting metabolic rate.</summary>
    public const double RestIntensityFrac = 0.10;
    /// <summary>[V] Compendium of Physical Activities 2024, code 17130:
    /// climbing a ladder.</summary>
    public const double LadderMets = 8.0;
    /// <summary>[D] the legs' tank cost of a jump (percent).</summary>
    public const double JumpDrainPct = 5.0;

    /// <summary>Terrain: metabolic multiplier and speed cap (m/s) by surface
    /// name. Sources, rebased onto grass (the game's walking baseline,
    /// set to 1.00; the published tables are relative to blacktop) — snow is
    /// the one exception, kept on its published blacktop basis:
    /// dirt and grass are the same published coefficient, 1.1 on blacktop
    /// (Soule &amp; Goldman 1972 via Herzog 2014); light brush 1.2 and bog 1.8
    /// [V] (Soule &amp; Goldman 1972); heavy brush 1.5 [V] (same); sand 1.91
    /// rebases Lejeune 1998's measured 2.1-2.7x the hard-surface cost [V];
    /// snow 2.50 at 15 cm depression [V] (Pandolf, Haisman &amp; Goldman 1976,
    /// published soft-snow factors 15/25/35 cm = 2.5/3.3/4.1) — unrebased; on
    /// the same grass basis as the others it would be 2.27; gravel 1.06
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
    public static readonly double Vo2maxWatts =
        WattsFromVo2(Vo2maxMlPerKgMin, MassKg);
    /// <summary>[D] Critical power at full freshness, set at 0.70 of aerobic
    /// max. [T] Critical power typically sits a little under 80% of VO2max
    /// in untrained adults.</summary>
    public static readonly double CriticalPowerFreshWatts =
        0.70 * MassKg * Vo2maxMlPerKgMin * 0.001 * 20.9 * (1000.0 / 60.0);
    public static readonly double RestWatts = RestIntensityFrac * Vo2maxWatts;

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
    /// to body mass plus carried load. [V] The 8.0-MET rate is published for
    /// body mass; applying the same rate per kilogram to the pack is the
    /// model's choice, not a measurement.</summary>
    public static double LadderW(double MassKg, double LoadKg)
        => LadderMets * 3.5 * MassKg * 0.001 * 20.9 * (1000.0 / 60.0)
           * ((MassKg + LoadKg) / MassKg);

    /// <summary>Locomotion watts used at a speed, floored at rest.</summary>
    public static double UsedW(double LoadKg, double SpeedMps,
        double GradePct, double EimdPct, double TerrainFrac)
    {
        double MetabolicWatts = LocomotionWatts(Energy.MassKg, LoadKg, SpeedMps,
            GradePct, 1.0, EimdPct, TerrainFrac);
        return MetabolicWatts < RestWatts ? RestWatts : MetabolicWatts;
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
            return LadderWatts < RestWatts ? RestWatts : LadderWatts;
        }
        if (SpeedMps <= 1e-6)
            return RestWatts;
        double UsedWatts = LocomotionWatts(MassKg, LoadKg, SpeedMps, GradePct,
            1.0, EimdPct, TerrainFrac);
        return UsedWatts < RestWatts ? RestWatts : UsedWatts;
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
    public static double CriticalPowerWatts(BodyState State, double TodHours)
    {
        double ChoFrac = 1.0 - CpChoLossFrac
            * (1.0 - State.GlycogenStorePct / 100.0)
            * (1.0 - State.GlycogenStorePct / 100.0);
        double EimdFrac = 1.0 - 0.4 * State.EimdPct / 100.0;
        return CriticalPowerFreshWatts * ChoFrac * EimdFrac * Circadian(TodHours);
    }

    /// <summary>The line one group drains against right now: its base
    /// rate, modulated by glycogen and the circadian rhythm, and scaled by
    /// the group's strength. Only the legs' line carries the damage factor.</summary>
    public static double GroupLineWattsNow(BodyState State, MuscleGroup Group,
        double TodHours)
    {
        double BaseWatts = Group == MuscleGroup.Legs
            ? CriticalPowerWatts(State, TodHours)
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
    public static double HydrationFactor(double HydrationLevelFrac)
        => HydrationMinFrac + (HydrationMaxFrac - HydrationMinFrac) * HydrationLevelFrac;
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
    /// <summary>Whether a drained group's coupling penalty is still counting
    /// down, per group.</summary>
    private readonly bool[] _CouplingArmed = new bool[GroupCount];
    private readonly double[] _CouplingTimerMin = new double[GroupCount];

    public BodyState()
    {
        for (int i = 0; i < GroupCount; i++)
            _ReservePct[i] = Energy.MaxCapacityFedPct;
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

    /// <summary>Sets every tank to the same figure. One value for three tanks,
    /// for callers that think in a single reserve.</summary>
    public void SetReserveAllPct(double ValuePct)
    {
        for (int i = 0; i < GroupCount; i++) _ReservePct[i] = ValuePct;
    }
    // --- strength, per group: three recovery pools each

    /// <summary>The deficit in one pool, in points.</summary>
    public double StrengthPoolPctOf(MuscleGroup Group, StrengthPool Pool)
        => _StrengthPoolPct[Index(Group), (int)Pool];

    /// <summary>The deficit in one pool, in points.</summary>
    public void StrengthPoolPctOf(MuscleGroup Group, StrengthPool Pool,
        double ValuePct)
        => _StrengthPoolPct[Index(Group), (int)Pool] = ValuePct;

    /// <summary>What the group can do right now: fresh max less the sum of its
    /// three pools.</summary>
    public double StrengthPctOf(MuscleGroup Group)
        => Energy.StrengthFreshPct
            - StrengthPoolPctOf(Group, StrengthPool.Fast)
            - StrengthPoolPctOf(Group, StrengthPool.Mid)
            - StrengthPoolPctOf(Group, StrengthPool.Slow);

    /// <summary>Puts the group at a given strength by writing the whole deficit
    /// into the mid pool, leaving the other two alone. Used to construct a
    /// state, not to integrate one.</summary>
    public void StrengthPctOf(MuscleGroup Group, double ValuePct)
    {
        StrengthPoolPctOf(Group, StrengthPool.Fast, 0.0);
        StrengthPoolPctOf(Group, StrengthPool.Slow, 0.0);
        StrengthPoolPctOf(Group, StrengthPool.Mid,
            Energy.StrengthFreshPct - ValuePct);
        if (StrengthPoolPctOf(Group, StrengthPool.Mid) < 0.0)
            StrengthPoolPctOf(Group, StrengthPool.Mid, 0.0);
    }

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

    public bool CouplingArmedOf(MuscleGroup Group) => _CouplingArmed[Index(Group)];
    public double CouplingTimerMinOf(MuscleGroup Group)
        => _CouplingTimerMin[Index(Group)];

    public bool IsDrainedSource(MuscleGroup Group) =>
        _ReservePct[Index(Group)] <= Energy.CouplingTriggerTankPct
        || StrengthPctOf(Group) <= Energy.CouplingTriggerStrengthPct;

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
                || (_CouplingArmed[Index(Other)]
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
    /// <summary>Sets a group's coupling: whether its penalty is armed, and how
    /// much of the 15-min countdown is left.</summary>
    public void SetCoupling(MuscleGroup Group, bool Armed, double RemainingMin)
    {
        _CouplingArmed[Index(Group)] = Armed;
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
            for (int Pool = 0; Pool < 3; Pool++)
                Copy._StrengthPoolPct[i, Pool] = _StrengthPoolPct[i, Pool];
            Copy._Exhausted[i] = _Exhausted[i];
            Copy._CouplingArmed[i] = _CouplingArmed[i];
            Copy._CouplingTimerMin[i] = _CouplingTimerMin[i];
        }
        Copy.GlycogenStorePct = GlycogenStorePct;
        Copy.EimdPct = EimdPct;
        return Copy;
    }

    public double GlycogenStorePct { get; set; } = 100.0;
    public double EimdPct { get; set; } = 0.0;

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
            ["GlycogenStorePct"] = GlycogenStorePct,
            ["EimdPct"] = EimdPct,
        };
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            Saved["Reserve" + Group + "Pct"] = ReservePctOf(Group);
            Saved["ReserveRefillFast" + Group + "Pct"] = ReserveRefillFastPctOf(Group);
            Saved["ReserveRefillSlow" + Group + "Pct"] = ReserveRefillSlowPctOf(Group);
            Saved["Strength" + Group + "Pct"] = StrengthPctOf(Group);
            Saved["CouplingArmed" + Group] = CouplingArmedOf(Group);
            Saved["CouplingTimer" + Group + "Min"] = CouplingTimerMinOf(Group);
            foreach (StrengthPool Pool in new[]
            {
                StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
            })
                Saved["Strength" + Group + Pool + "Pct"] =
                    StrengthPoolPctOf(Group, Pool);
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
            GlycogenStorePct = System.Convert.ToDouble(d["GlycogenStorePct"]),
            EimdPct = System.Convert.ToDouble(d["EimdPct"]),
        };
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            Restored.ReservePctOf(Group,
                System.Convert.ToDouble(d["Reserve" + Group + "Pct"]));
            Restored.ReserveRefillFastPctOf(Group,
                System.Convert.ToDouble(d["ReserveRefillFast" + Group + "Pct"]));
            Restored.ReserveRefillSlowPctOf(Group,
                System.Convert.ToDouble(d["ReserveRefillSlow" + Group + "Pct"]));
            foreach (StrengthPool Pool in new[]
            {
                StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
            })
                Restored.StrengthPoolPctOf(Group, Pool,
                    System.Convert.ToDouble(d["Strength" + Group + Pool + "Pct"]));
            Restored.SetExhausted(Group,
                System.Convert.ToBoolean(d["Exhausted" + Group]));
            Restored.SetCoupling(Group,
                System.Convert.ToBoolean(d["CouplingArmed" + Group]),
                System.Convert.ToDouble(d["CouplingTimer" + Group + "Min"]));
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
    public double HydrationLevelFrac { get; set; } = 1.0;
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
    /// <summary>The force demand of the act being performed, as a percent of
    /// fresh max. With <see cref="DemandPerGroupPct"/> unset, one figure is
    /// spread across the groups by their share of the watts. With it set, each
    /// group is billed its own act's demand — a march is 20 on the legs and 16
    /// on the trunk, because it is two acts at once.</summary>
    public double DemandPct { get; set; } = 0.0;

    /// <summary>Per-group force demands, for an act that bills more than one
    /// group at once. Null bills <see cref="DemandPct"/> spread by watts.</summary>
    public (double Legs, double Arms, double Trunk)? DemandPerGroupPct
    { get; set; } = null;
}

/// <summary>What one tick produced, for inspection and recording.</summary>
public sealed class Snapshot
{
    /// <summary>The three tanks as one figure: their mean.</summary>
    public double ReservePct { get; init; }
    public double GlycogenStorePct { get; init; }
    public double EimdPct { get; init; }
    public double CeilingPct { get; init; }
    public double EffortWatts { get; init; }
    public double CriticalPowerWatts { get; init; }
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
        // Exhaustion, maintained unconditionally: engaged at the entry
        // threshold, released at the release threshold, and surviving reload
        // because they re-derive from the persisted reserves.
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
        double DemandPct = Inp.DemandPct;
        double EffortWatts = 0.0;
        double CriticalPowerNowWatts = 0.0;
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
            // Pace caps: terrain speed cap; bonk shuffles; an exhausted group
            // caps at the fastest pace that group's own line supports.
            double PaceMps = Inp.SpeedMps;
            double PaceVerticalMps = Inp.SpeedVerticalMps;
            if (PaceMps > MaxSpeedMps) PaceMps = MaxSpeedMps;
            if (State.GlycogenStorePct <= Energy.BonkFloorPct)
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
                        Inp.LoadKg, Inp.GradePct, State.EimdPct, TerrainFrac,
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
                EffortWatts = Energy.Vo2maxWatts * Energy.CombatIntensityFrac;
            else if (OnLadder)
                EffortWatts = Energy.LadderW(Energy.MassKg, Inp.LoadKg);
            else
                EffortWatts = Energy.LocomotionWatts(Energy.MassKg, Inp.LoadKg,
                    PaceMps, Inp.GradePct, 1.0, State.EimdPct, TerrainFrac);
            if (EffortWatts < Energy.RestWatts)
                EffortWatts = Energy.RestWatts;

            CriticalPowerNowWatts = Energy.CriticalPowerWatts(State,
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
                double SurplusWatts = State.GlycogenStorePct <= Energy.BonkFloorPct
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
            if (BurnWatts > Energy.Vo2maxWatts) BurnWatts = Energy.Vo2maxWatts;
            double KcalMin = BurnWatts * 60.0 / 4184.0;
            double IntensityFrac = EffortWatts / Energy.Vo2maxWatts;
            double ChoG = KcalMin
                * Energy.PiecewiseLinear(Energy.CrossoverFrac, IntensityFrac)
                / Energy.ChoKcalPerG;
            double MuscleChoG = ChoG
                * Energy.PiecewiseLinear(Energy.MuscleShareFrac, IntensityFrac);
            State.GlycogenStorePct -= MuscleChoG / Energy.GlycogenStoreG
                * 100.0 * ElapsedGameHours * 60.0;
            if (State.GlycogenStorePct < 0) State.GlycogenStorePct = 0.0;

            // Muscle damage: downhill-only accrual, load term [D],
            // repeated-bout damp (prior damage reduces further damage).
            if (Inp.GradePct < Energy.EimdAccrualGradePct)
            {
                double DeltaEimdPct = Energy.EccRateFrac
                    * (1.0 + 0.5 * Inp.LoadKg / Energy.MassKg)
                    * PaceMps * System.Math.Abs(Inp.GradePct) * ElapsedGameHours
                    * (1.0 - State.EimdPct / 200.0);
                State.EimdPct += DeltaEimdPct;
                if (State.EimdPct > 100.0) State.EimdPct = 100.0;
            }
        }

        // Glycogen refuel: sleep rate asleep, food rate awake, both requiring
        // fuel supply and saturating toward full.
        double RefillPctPerHour = Inp.Sleeping
            ? Energy.SleepGlycogenPctPerHour : Energy.AwakeGlycogenPctPerHour;
        State.GlycogenStorePct += RefillPctPerHour * FuelFrac
            * (1.0 - State.GlycogenStorePct / 100.0) * ElapsedGameHours;
        if (State.GlycogenStorePct > 100.0) State.GlycogenStorePct = 100.0;

        // Muscle damage decays on the world clock.
        State.EimdPct *= System.Math.Exp(-ElapsedGameHours / Energy.EimdTauHours);

        // Strength: the demand each group's share of the work puts on it, billed
        // through the loss law, then the pools clearing. This runs whether or not
        // the character is moving, because a demand can be billed for an act that
        // has no speed — standing under a load, for instance. With no watts to
        // split by, the demand lands on the class's leading group.
        double[] WattsPerGroupNow = EffortWatts > 0.0
            ? Energy.WattsPerGroup(EffortWatts, ActClassUsed)
            : new double[3];
        MuscleGroup LeadGroup = ActClassUsed switch
        {
            ActClass.HandCarry => MuscleGroup.Arms,
            ActClass.Combat => MuscleGroup.Arms,
            _ => MuscleGroup.Legs,
        };
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            double GroupDemandPct;
            if (Inp.DemandPerGroupPct is { } PerGroup)
            {
                GroupDemandPct = Group switch
                {
                    MuscleGroup.Legs => PerGroup.Legs,
                    MuscleGroup.Arms => PerGroup.Arms,
                    _ => PerGroup.Trunk,
                };
            }
            else if (DemandPct <= 0.0)
            {
                GroupDemandPct = 0.0;
            }
            else if (EffortWatts > 0.0)
            {
                GroupDemandPct = DemandPct * WattsPerGroupNow[(int)Group]
                    / EffortWatts;
            }
            else
            {
                GroupDemandPct = Group == LeadGroup ? DemandPct : 0.0;
            }
            Energy.StepStrength(State, Group, GroupDemandPct, ElapsedGameHours);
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
                            Energy.ReserveRefillFastShareFrac * DeficitPct);
                        State.ReserveRefillSlowPctOf(Group,
                            Energy.ReserveRefillSlowShareFrac * DeficitPct);
                    }
                    double ElapsedSec = ElapsedGameHours * 3600.0;
                    // Refill is oxidative and independent of food and water at
                    // the model level: the SCUM mod applied its hydration and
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
            GlycogenStorePct = State.GlycogenStorePct,
            EimdPct = State.EimdPct,
            CeilingPct = Energy.CeilingPctFor(State, MuscleGroup.Legs),
            EffortWatts = EffortWatts,
            CriticalPowerWatts = CriticalPowerNowWatts,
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
            || State.GlycogenStorePct <= Energy.BonkFloorPct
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
