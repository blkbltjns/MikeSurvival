namespace MikeSurvival.Model;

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
/// - Starvation does not slow the refill of a reserve — the pool decay rates
///   below are the physiology; starvation's cost falls on sprint work and
///   glycogen instead.
/// - Surfaces are keyed by name; an unknown name reads neutral (factor
///   1.0, capped only by the fallback 6.0 m/s surface cap).
/// - The running reserve refill cap is derived from body state
///   (BodyState.CeilingPct): the glycogen store times the legs' damage
///   multiplier — a fully-fueled body's ceiling is its tank's own full —
///   floored at the out-of-fuel floor.
///
/// The constants surface carries typed members wherever a quantity type
/// exists (percents, masses, powers, energies, durations); the derivation
/// coefficients with no quantity type — exponents, METs, kcal per gram,
/// intensity fractions, the interpolation tables — stay raw, cited here.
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
    /// <summary>[D] glycogen store out-of-fuel floor (hard floor). Depleted
    /// glycogen ending in collapse is the measured mechanism (Coyle, Coggan,
    /// Hemmert &amp; Ivy 1986, J Appl Physiol 61(1):165-72, PMID 3525502);
    /// the 20% threshold is an unsourced modeling assumption.</summary>
    public static readonly GlycogenPct OutOfFuelFloorPct = GlycogenPct.Pct(20.0);
    /// <summary>[D] tank exhaustion threshold.</summary>
    public static readonly ReserveTankPct ExhaustionEntryPct = ReserveTankPct.Pct(2.0);
    /// <summary>[D] exhaustion release threshold.</summary>
    public static readonly ReserveTankPct ExhaustionReleasePct = ReserveTankPct.Pct(10.0);
    /// <summary>[D] out of fuel speed fraction.</summary>
    public static readonly Fraction SlowFrac = Fraction.Of(0.35);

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
    /// Tank fulls: legs 13 kJ, arms 5 kJ, back 2 kJ — a modelling split of
    /// the whole-body scale at its chosen 20 kJ point. A tank is stored as a
    /// percent of its own full, so every group's scale runs 0 to 100
    /// whatever its size in joules.</summary>
    public static readonly System.Collections.Generic.Dictionary<GroupKind, EnergyJ> TankJ = new()
    {
        [GroupKind.Legs] = EnergyJ.J(Fraction.Of(13000.0)),
        [GroupKind.Arms] = EnergyJ.J(Fraction.Of(5000.0)),
        [GroupKind.Back] = EnergyJ.J(Fraction.Of(2000.0)),
    };

    /// <summary>[D] Each group's sustainable limit: effort above it drains that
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
    /// band. Back is a design constant for the postural stabilizers.</summary>
    public static readonly System.Collections.Generic.Dictionary<GroupKind, PowerW> GroupLimitWatts = new()
    {
        [GroupKind.Legs] = PowerW.W(Fraction.Of(0.70) * MassKg.Kg() * Fraction.Of(Vo2maxMlPerKgMin)
            * Fraction.Of(0.001) * Fraction.Of(20.9) * Fraction.Of(1000.0 / 60.0)),
        [GroupKind.Arms] = PowerW.W(Fraction.Of(100.0)),
        [GroupKind.Back] = PowerW.W(Fraction.Of(210.0)),
    };

    /// <summary>[D] How an act's metabolic watts split across the groups, by
    /// activity type: locomotion (walking, running, climbing)
    /// 85/5/10; hauling and pulling 45/30/25; carrying in the hands 55/20/25;
    /// combat 40/35/25. The three always add back to the whole effort.</summary>
    public static readonly System.Collections.Generic.Dictionary<
        ActClass, (double Legs, double Arms, double Back)> AllocationFrac = new()
    {
        [ActClass.Locomotion] = (0.85, 0.05, 0.10),
        [ActClass.Pulling] = (0.45, 0.30, 0.25),
        [ActClass.HandCarry] = (0.55, 0.20, 0.25),
        [ActClass.Fight] = (0.40, 0.35, 0.25),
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
        DemandKind, (DemandPct Legs, DemandPct Arms, DemandPct Back)> DemandTablePct = new()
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
        // Ladder climbing has no strength measurement behind it; design values.
        [DemandKind.LadderUp] = (Pct(20.0), Pct(25.0), Pct(0.0)),
        // A 23 kg cart: finger flexor activation 57% and extensor digitorum
        // 63% of maximal voluntary EMG, pulling the harder direction of the
        // two (Kao 2015). The row sets 21 arms, the model's value anchored
        // to those readings, not scaled from them.
        [DemandKind.PullCart23Kg] = (Pct(0.0), Pct(21.0), Pct(0.0)),
        // Minimum grip is the load over twice the friction coefficient, held at
        // roughly double the minimum (Seo 2009).
        [DemandKind.OneHandCarry20Kg] = (Pct(0.0), Pct(45.0), Pct(0.0)),
        // Multifidus 14-16% and longissimus 14-16% (Ellestad 2024). The arms
        // carry the grip, which that study did not measure.
        [DemandKind.FarmersCarry25Kg] = (Pct(0.0), Pct(55.0), Pct(15.0)),
        // The back extensors hold the pack upright every step. No measurement
        // covers hours of it; the value is the model's.
        [DemandKind.LoadedCarriage] = (Pct(0.0), Pct(0.0), Pct(16.0)),
        // Set against Grenier et al. 2012's measured knee-extensor MVC loss
        // of -10.2 ± 3.6% after a 21-h simulated military mission carrying
        // 27-43 kg loads (PLoS One 7(8):e43586, PMID 22927995): 21 h at
        // this demand costs about 10 points of strength, the measurement
        // the row reproduces.
        [DemandKind.MultiDayFieldWork] = (Pct(13.9), Pct(0.0), Pct(0.0)),
        // A strike is a discrete near-maximal effort, set against measured
        // impact forces of 2-4 bodyweights (Xu 2025).
        [DemandKind.Fight] = (Pct(50.0), Pct(0.0), Pct(50.0)),
        [DemandKind.FightArms] = (Pct(0.0), Pct(60.0), Pct(0.0)),
    };

    /// <summary>[D] Gait-class cycles bill a fraction of their per-cycle peak,
    /// because the demand over one movement cycle is a profile whose peaks sit
    /// well above its average: arithmetic stride averages run 22-34% of the peak
    /// at the reference paper's speeds (Grimmer 2023). The 0.40 sits above that
    /// measured band; it is a deliberate margin, not the measured average.
    /// Sustained holds bill their level directly and do not take this
    /// factor.</summary>
    public const double GaitCycleFrac = 0.40;

    // --- the real acts, mapped

    /// <summary>[D] The gradient past which walking is billed as steep ground rather
    /// than flat. Below it a rise is the same work as the flat.</summary>
    public static readonly GradePct SteepGroundPct = GradePct.Pct(10.0);

    /// <summary>The acts whose availability is worth reporting to the diary, in
    /// the order they are named.</summary>
    public static readonly (ActKind Act, string Name)[] ReportedActs =
    {
        (ActKind.LoadedMarch, "loaded march"),
        (ActKind.OneHandCarry, "20 kg one-hand carry"),
        (ActKind.FarmersCarry, "farmer's carry"),
        (ActKind.PullCart, "cart push"),
        (ActKind.LadderClimb, "ladder climb"),
        (ActKind.Fight, "strike"),
    };

    /// <summary>[D] How much of the penalty one drained group applies to the
    /// others, before its mass scaling. 0.38 is the model's setting, not a
    /// verified measurement: from memory, an electrical-stimulation study
    /// found fatiguing one leg's quadriceps — no central drive involved —
    /// cut performance in the other leg by about this much (Laginestra
    /// 2021, unverified).</summary>
    public static readonly CapacityFraction CouplingPenaltyFraction = CapacityFraction.Fraction(0.38);

    /// <summary>[D] The mass scaling on that penalty — legs 1.0, back 0.6,
    /// arms 0.4 — so handgrip-scale fatigue transfers almost nothing.</summary>
    public static readonly System.Collections.Generic.Dictionary<GroupKind, double> CouplingMassFrac = new()
    {
        [GroupKind.Legs] = 1.0,
        [GroupKind.Arms] = 0.4,
        [GroupKind.Back] = 0.6,
    };

    /// <summary>[D] Countdown from the last trigger, in minutes.</summary>
    public static readonly WorldMinutes CouplingDecayMin = WorldMinutes.Minutes(Fraction.Of(15.0));
    /// <summary>[D] A further drained group adds half its own penalty.</summary>
    public const double CouplingAdditionalFrac = 0.5;
    /// <summary>[D] Ceiling on the total penalty.</summary>
    public static readonly CapacityFraction CouplingPenaltyMaxFrac = CapacityFraction.Fraction(0.60);
    /// <summary>[D] A group triggers the penalty at this tank level.</summary>
    public static readonly ReserveTankPct CouplingTriggerTankPct = ReserveTankPct.Pct(2.0);
    /// <summary>[D] Or at this strength.</summary>
    public static readonly StrengthPct CouplingTriggerStrengthPct = StrengthPct.Pct(10.0);
    /// <summary>[D] Groups start fresh.</summary>
    public static readonly StrengthPct StrengthFreshPct = StrengthPct.Pct(100.0);

    // --- strength: the loss law and the recovery pools
    /// <summary>[D] The demand where the superlinear loss curve begins. Below
    /// it the loss does not stop: it falls to a small straight-line trickle,
    /// and acts at or below this demand stay available at any strength (the
    /// availability threshold in BodyState.CanPerformAct). The measured basis for a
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
    public static readonly SlowShareFraction StrengthSlowShareAtLightDemand = SlowShareFraction.Fraction(0.91);
    public static readonly SlowShareFraction StrengthSlowShareAtMaxDemand = SlowShareFraction.Fraction(0.50);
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
    public static readonly CapacityFraction EnduranceFloorFraction = CapacityFraction.Fraction(0.12);

    /// <summary>[D] fuel ratio below which glycogen refuel = 0.</summary>
    public static readonly FoodFraction FuelMinFraction = FoodFraction.Fraction(0.05);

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
    /// substrate gate (BodyState.FuelFactor) makes refueling conditional on food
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
    public static readonly WorldHours EimdTauHours = WorldHours.Hours(Fraction.Of(32.0));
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
    public static readonly HourOfDay CircadianPeakHours = HourOfDay.Hours(17.0);
    /// <summary>[D] sustained-continuous combat intensity (fraction of
    /// VO2max). Bout-averaged boxing measures 0.75-0.80 %VO2max (Finlay et
    /// al. 2018, as reported in El-Ashker et al. 2018, Sports 6(4):119,
    /// PMC6315673) and contest rounds reach 0.92-1.01 %VO2max; the model
    /// bills sustained continuous fighting, not all-out rounds, and holds
    /// the bout-averaged 0.75.</summary>
    public const double CombatIntensityFrac = 0.75;
    /// <summary>[D] damaged-legs oxygen penalty slope on the run curve,
    /// proportional to muscle damage: chosen so the penalty at heavy
    /// damage (E = 38) lands at +4.9%, inside the published running-economy band. The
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
    public static readonly ReserveTankPct JumpDrainPct = ReserveTankPct.Pct(5.0);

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
    /// — sources identified from the cited papers; snow is kept on its
    /// published blacktop basis, 2.27 on the grass basis the others use.
    /// Gravel 1.06 rebases Kowalsky 2021's measured 1.16-1.17x a sidewalk.
    /// Rock and stone have no published coefficient; their 1.10 is chosen.
    /// For ice the published evidence points the other way from a discount —
    /// low friction raises knee and hip work for stabilisation (Whitmore
    /// 2016) and needs coactivation above the minimum-energy level (Koo
    /// 2023) — so ice is a chosen 1.20 penalty, never cheaper than grass.
    /// Speed caps are chosen.</summary>
    public static readonly System.Collections.Generic.Dictionary<string, (TerrainFraction TerrainFrac, SpeedMps MaxMps)>
        Surfaces = new()
        {
            // A road costs what neutral ground costs and caps nothing a person
            // reaches; it is also the fallback an unknown name reads.
            ["road"] = (TerrainFraction.Fraction(1.00), SpeedMps.Mps(Fraction.Of(6.0))),
            ["grass"] = (TerrainFraction.Fraction(1.00), SpeedMps.Mps(Fraction.Of(5.6))),
            ["dirt"] = (TerrainFraction.Fraction(1.00), SpeedMps.Mps(Fraction.Of(5.6))),
            ["rock"] = (TerrainFraction.Fraction(1.10), SpeedMps.Mps(Fraction.Of(5.8))),
            ["stone"] = (TerrainFraction.Fraction(1.10), SpeedMps.Mps(Fraction.Of(5.8))),
            ["gravel"] = (TerrainFraction.Fraction(1.06), SpeedMps.Mps(Fraction.Of(5.4))),
            ["forest"] = (TerrainFraction.Fraction(1.22), SpeedMps.Mps(Fraction.Of(4.5))),
            ["snow"] = (TerrainFraction.Fraction(2.50), SpeedMps.Mps(Fraction.Of(5.3))),
            ["ice"] = (TerrainFraction.Fraction(1.20), SpeedMps.Mps(Fraction.Of(5.8))),
            ["sand"] = (TerrainFraction.Fraction(1.91), SpeedMps.Mps(Fraction.Of(5.2))),
            ["mud"] = (TerrainFraction.Fraction(1.64), SpeedMps.Mps(Fraction.Of(4.8))),
        };

    /// <summary>Gross watts from VO2: L/min O2 x 20.9 kJ/L, in watts.</summary>
    public static PowerW WattsFromVo2(Fraction Vo2maxValue, MassKg MassKgBody)
        => PowerW.W(MassKgBody.Kg() * Vo2maxValue * Fraction.Of(0.001) * Fraction.Of(20.9)
            * Fraction.Of(1000.0 / 60.0));

    // Multiplication order is deliberate; reordering shifts floating-point results.
    public static readonly PowerW Vo2maxWatts =
        WattsFromVo2(Fraction.Of(Vo2maxMlPerKgMin), MassKg);
    /// <summary>[D] Critical power at full freshness, 0.70 of aerobic max —
    /// the model's estimate inside the published 60-80% band, not a
    /// fraction from a paper. The concept is verified: critical power is
    /// the heavy/severe boundary, with W' spent above it (Poole et al. 2016,
    /// Med Sci Sports Exerc 48(11):2320-34, PMID 27031742).</summary>
    public static readonly PowerW CriticalPowerFreshWatts =
        PowerW.W(Fraction.Of(0.70) * MassKg.Kg() * Fraction.Of(Vo2maxMlPerKgMin)
            * Fraction.Of(0.001) * Fraction.Of(20.9) * Fraction.Of(1000.0 / 60.0));
    public static readonly PowerW RestWatts = PowerW.W(Fraction.Of(RestIntensityFrac) * Vo2maxWatts.W());

}
