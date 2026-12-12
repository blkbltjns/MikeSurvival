namespace MikeSurvival.Model;

/// <summary>
/// The energy system — pure model, no engine or I/O dependencies.
///
/// A two-compartment stamina model: each muscle group holds a finite
/// reserve behind all-out effort, refilled on two timescales, under a
/// whole-body critical power and a shared glycogen store.
///
/// Constants carry source tags: [V] verified against the cited primary
/// source, [T] from memory of the literature, unverified — verify against a
/// primary source before trusting, [D] design choice, science-silent,
/// [F] fitted to the cited measured points.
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
    public static readonly Fraction Vo2maxMlPerKgMin = Fraction.Of(42.0);

    // --- reserves and limits
    /// <summary>[D] glycogen store out-of-fuel floor (hard floor) at 20%.
    /// Depleted glycogen ending in collapse is the measured mechanism
    /// (Coyle, Coggan, Hemmert &amp; Ivy 1986, J Appl Physiol 61(1):165-72,
    /// PMID 3525502); the threshold itself is an unsourced modeling
    /// assumption.</summary>
    public static readonly GlycogenPct OutOfFuelFloorPct = GlycogenPct.Pct(20.0);
    /// <summary>[D] glycogen store level below which sustainable pace begins
    /// tapering smoothly toward <see cref="OutOfFuelPaceFrac"/> as fat
    /// oxidation takes over: 35%.</summary>
    public static readonly GlycogenPct LowGlycogenTaperStartPct = GlycogenPct.Pct(35.0);
    /// <summary>[D] leg strength percent below which accumulated muscle
    /// weakness scales down sustainable walking pace (nonlinearly down to a
    /// 0.45 floor): 75%.</summary>
    public static readonly StrengthPct StrengthPaceTaperStartPct = StrengthPct.Pct(75.0);
    /// <summary>[D] tank exhaustion threshold. Exhaustion reads the tank
    /// against it directly — there is no separate release threshold.</summary>
    public static readonly ReserveTankPct ExhaustionEntryPct = ReserveTankPct.Pct(2.0);
    /// <summary>[D] out of fuel speed fraction.</summary>
    public static readonly Fraction OutOfFuelPaceFrac = Fraction.Of(0.35);

    // --- reserve refill
    // Two-exponential refill from a full deficit: shares 0.30/0.70, taus
    // 45/550 s. Fitted [F] parameters reproducing Ferguson et al. 2010's
    // measured W' reconstitution of 37/65/86% at 2/6/15 min, t½ ≈ 234 s
    // (J Appl Physiol 108(4):866-874, PMID 20093659); the fit lands on the
    // 6- and 15-min points and overshoots the 2-min point, ~42% against 37.
    public static readonly WorldSeconds ReserveRefillFastTauSec = WorldSeconds.Seconds(45.0);   // [F] with the slow tau, reproduces the points above
    public static readonly WorldSeconds ReserveRefillSlowTauSec = WorldSeconds.Seconds(550.0);  // [F]
    public const double ReserveRefillFastShareFrac = 0.30; // [F]
    public const double ReserveRefillSlowShareFrac = 0.70; // [F]

    /// <summary>[D] Metabolic W' tank sizes: legs 44.2 kJ, arms 20 kJ, back 8 kJ.
    /// Whole-body metabolic W' is 52 kJ (13 kJ mechanical ergometer W' at gross
    /// muscular efficiency η ≈ 0.25; Burnley, Davison &amp; Baker 2011 measured
    /// 16.0 ± 4.8 kJ mechanical -> ~64 kJ metabolic, PMID 21552161); legs hold
    /// their 0.85 locomotion share (0.85 × 52 = 44.2 kJ) matching their 0.85 × CP
    /// sustainable line so time-to-exhaustion at any supra-CP pace equals
    /// 52 kJ / (P - CP) (~87 s at 121% VO2max, matching Billat 1996 / Poole 2016).
    /// A tank is stored as a percent of its own full, so every group's scale runs
    /// 0 to 100 whatever its size in joules.</summary>
    public static readonly System.Collections.Generic.Dictionary<GroupKind, EnergyJ> TankJ = new()
    {
        [GroupKind.Legs] = EnergyJ.J(Fraction.Of(44200.0)),
        [GroupKind.Arms] = EnergyJ.J(Fraction.Of(20000.0)),
        [GroupKind.Back] = EnergyJ.J(Fraction.Of(8000.0)),
    };

    /// <summary>[D] Each group's sustainable metabolic limit: effort above it
    /// drains that group's tank, effort below it lets the tank refill.
    /// Legs sit at 0.85 × whole-body critical power (696.4 W) so locomotion's
    /// 85% leg allocation reaches critical power at exact 70% VO2max (819.3 W
    /// whole-body; Poole et al. 2016, PMID 27031742). Arms sit at 130 W gross
    /// metabolic (~30 W mechanical upper-body endurance at ~22% efficiency;
    /// Dekerle et al. 2002 / Nakamura et al. 2008); Back sits at 160 W gross
    /// metabolic so unloaded flat sprinting stays aerobic for the trunk while
    /// heavy pack climbs (&gt; 1,600 W) and fighting (220 W back share) tax
    /// postural back reserves.</summary>
    public static readonly System.Collections.Generic.Dictionary<GroupKind, PowerW> GroupLimitWatts = new()
    {
        [GroupKind.Legs] = PowerW.W(Fraction.Of(0.85 * 0.70) * MassKg.Kg() * Vo2maxMlPerKgMin
            * Fraction.Of(0.001) * Fraction.Of(20.9) * Fraction.Of(1000.0 / 60.0)),
        [GroupKind.Arms] = PowerW.W(Fraction.Of(130.0)),
        [GroupKind.Back] = PowerW.W(Fraction.Of(160.0)),
    };

    /// <summary>[D] How an act's metabolic watts split across the groups, by
    /// activity type: locomotion (walking, running, climbing)
    /// 85/5/10; hauling and pulling 45/30/25; carrying in the hands 55/20/25;
    /// combat 40/35/25. The three always add back to the whole effort.</summary>
    public static readonly System.Collections.Generic.Dictionary<
        ActClass, (Fraction Legs, Fraction Arms, Fraction Back)> AllocationFrac = new()
    {
        [ActClass.Locomotion] = (Fraction.Of(0.85), Fraction.Of(0.05), Fraction.Of(0.10)),
        [ActClass.Pulling] = (Fraction.Of(0.45), Fraction.Of(0.30), Fraction.Of(0.25)),
        [ActClass.HandCarry] = (Fraction.Of(0.55), Fraction.Of(0.20), Fraction.Of(0.25)),
        [ActClass.Fight] = (Fraction.Of(0.40), Fraction.Of(0.35), Fraction.Of(0.25)),
    };

    // The class's own DemandPct table field shares the quantity type's name,
    // so the type's parse factory is reached through this shorthand; the
    // entries below are the same DemandPct.Pct calls the other tables spell
    // out.
    private static DemandPct Pct(double value) => MikeSurvival.Model.DemandPct.Pct(value);
    /// <summary>[D] The force demands the design table gives, per group, as
    /// a percent of fresh max. The point values are the model's, each row
    /// anchored to the source cited on it; the sources are not one
    /// instrument — surface EMG as a percent of maximal activation (Ericson,
    /// Son, Kao, Ellestad), joint moments against a maximal force
    /// (Hortobágyi, Kulmala), and a friction calculation (Seo).</summary>
    public static readonly System.Collections.Generic.Dictionary<
        DemandKind, (DemandPct Legs, DemandPct Arms, DemandPct Back)> DemandTablePct = new()
    {
        // Level walking: peak hip and knee activation of 5-15% of maximal
        // isometric EMG at heel-strike (Ericson 1986); 5 is the bottom of it.
        [DemandKind.LevelWalk] = (Pct(5.0), Pct(0.0), Pct(0.0)),
        // A 25 kg pack: from memory, unverified, Son 2013 measured vastus
        // medialis at 45.7% of maximal EMG under a 20%-bodyweight pack; the
        // row sets 20, the model's own value on the force scale — the EMG
        // reading is the anchor, not a derivation.
        [DemandKind.LoadedMarch25Kg] = (Pct(20.0), Pct(0.0), Pct(0.0)),
        // Walking up about a 15% grade raises rectus femoris to 165% and
        // vastus medialis to 366% of their level-walking activation (Franz &
        // Kram 2012); at the level-walk anchor of 5 that spans 8-18, and the
        // table sets 20, just above the vastus-medialis reading.
        [DemandKind.SteepGrade15Pct] = (Pct(20.0), Pct(0.0), Pct(0.0)),
        // Ladder climbing has no strength measurement behind it; design values.
        [DemandKind.LadderUp] = (Pct(20.0), Pct(25.0), Pct(0.0)),
        // A 23 kg cart: finger flexor activation 57% and extensor digitorum
        // 63% of maximal voluntary EMG, pulling the harder direction of the
        // two (Kao 2015). The row sets 21 arms, anchored to those readings,
        // not scaled from them.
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
        // 27-43 kg loads (PLoS One 7(8):e43586, PMID 22927995); 21 h at
        // this demand costs about 10 points of strength.
        [DemandKind.MultiDayFieldWork] = (Pct(13.9), Pct(0.0), Pct(0.0)),
        // A strike is a discrete near-maximal effort, set against measured
        // impact forces of 2-4 bodyweights (Xu 2025).
        [DemandKind.Fight] = (Pct(50.0), Pct(0.0), Pct(50.0)),
        [DemandKind.FightArms] = (Pct(0.0), Pct(60.0), Pct(0.0)),
    };

    /// <summary>[D] Fraction of the per-cycle peak a gait-class cycle drains:
    /// 0.40, above the 22-34% stride-average band measured at the reference
    /// paper's speeds (Grimmer 2023). Sustained holds drain their level
    /// directly and do not take this factor.</summary>
    public const double GaitCycleFrac = 0.40;

    // --- the real acts, mapped

    /// <summary>[D] The gradient past which walking is drained as steep ground
    /// rather than flat: 10%.</summary>
    public static readonly GradePct SteepGroundPct = GradePct.Pct(10.0);
    /// <summary>[D] Pack mass at or above which locomotion in World dispatches
    /// as a loaded march (draining legs and back together) rather than a day
    /// walk: 10 kg.</summary>
    public static readonly LoadKg LoadedMarchThresholdKg = LoadKg.From(Kilogram.Create(10.0));
    /// <summary>[D] Heaviest load a fresh 80 kg baseline survivor can carry in
    /// one hand while walking: 26 kg (~57 lb, matching Liberty Mutual / NIOSH
    /// short-distance one-hand carry limits rather than 0-second peak grip
    /// MVC).</summary>
    public static readonly LoadKg FreshOneHandCarryMaxKg = LoadKg.From(Kilogram.Create(26.0));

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
    /// others, before its mass scaling: 0.38, the model's setting, not a
    /// verified measurement. From memory, an electrical-stimulation study
    /// found fatiguing one leg's quadriceps cut performance in the other
    /// leg by about this much (Laginestra 2021, unverified).</summary>
    public static readonly CapacityFraction CouplingPenaltyFraction = CapacityFraction.Fraction(0.38);

    /// <summary>[D] The mass scaling on that penalty — legs 1.0, back 0.6,
    /// arms 0.4 — so handgrip-scale fatigue transfers almost nothing.</summary>
    public static readonly System.Collections.Generic.Dictionary<GroupKind, Fraction> CouplingMassFrac = new()
    {
        [GroupKind.Legs] = Fraction.Of(1.0),
        [GroupKind.Arms] = Fraction.Of(0.4),
        [GroupKind.Back] = Fraction.Of(0.6),
    };

    /// <summary>[D] Countdown from the last trigger, in minutes.</summary>
    public static readonly WorldMinutes CouplingDecayMin = WorldMinutes.Minutes(Fraction.Of(15.0));
    /// <summary>[D] A further drained group adds half its own penalty.</summary>
    public static readonly Fraction CouplingAdditionalFrac = Fraction.Of(0.5);
    /// <summary>[D] Ceiling on the total penalty.</summary>
    public static readonly CapacityFraction CouplingPenaltyMaxFrac = CapacityFraction.Fraction(0.60);
    /// <summary>[D] A group triggers the penalty at this tank level.</summary>
    public static readonly ReserveTankPct CouplingTriggerTankPct = ReserveTankPct.Pct(2.0);
    /// <summary>[D] Or at this strength.</summary>
    public static readonly StrengthPct CouplingTriggerStrengthPct = StrengthPct.Pct(10.0);
    /// <summary>[D] Groups start fresh.</summary>
    public static readonly StrengthPct StrengthFreshPct = StrengthPct.Pct(100.0);

    // --- strength: the loss law and the recovery pools
    /// <summary>[D] The demand where the superlinear loss curve begins: 12%.
    /// Below it the loss falls to a small straight-line trickle, and acts at
    /// or below this demand stay available at any strength (the availability
    /// threshold in BodyState.CanPerformAct). The measured basis for a floor
    /// is blood flow keeping pace below ~10% of max (Sjøgaard 1988); the
    /// floor sits at the shallow end of the published asymptote band, 8-15%
    /// MVC (Rohmert 1960) and 6.1-9.4% per joint (Frey-Law 2012). The value
    /// is the model's choice, not a measured threshold.</summary>
    public static readonly DemandPct StrengthFloorPct = Pct(12.0);
    /// <summary>[D] Yield at maximal demand, the curve's own scale.</summary>
    public const double StrengthYieldAtMaxPctPerHour = 1200.0;
    /// <summary>[D] Exponent on the slow yield, steeply superlinear.</summary>
    public const double StrengthYieldExponent = 2.12;
    /// <summary>[D] The rate light work costs, in points an hour per point of
    /// demand, for demand below the floor: 0.02.</summary>
    public const double StrengthLightSlopePctPerHour = 0.02;
    /// <summary>[D] The rate the curve stands at when demand reaches the floor, so
    /// that light and heavy work meet without a step.</summary>
    public const double StrengthYieldFloorPctPerHour = 0.24;
    /// <summary>[D] The accrual premium: 1 + 2.5 x (demand/100)^2.</summary>
    public const double StrengthPremiumScale = 2.5;
    /// <summary>[D] Multiplier on discrete near-maximal efforts — strikes,
    /// jumps, maximal lifts: 2.2, the model's reading of intermittent maximal
    /// contractions reaching the same force-time integral in half the
    /// contraction time a sustained effort needs (Skurvydas 2016).</summary>
    public const double StrengthDiscreteMultiplier = 2.2;
    /// <summary>[D] The demand at which the discrete multiplier applies.</summary>
    public static readonly DemandPct StrengthDiscreteDemandPct = Pct(85.0);
    /// <summary>[D] The structural share a dose sends to the slow pool,
    /// interpolated linearly between two published anchors: 0.91 at demand
    /// 20 (Blacker 2010's loaded-march course, -13% acute and -10% at 24 h
    /// with a 24-h residual the 42-hour pool must carry) and 0.50 at demand
    /// 100 (Khassetarash et al. 2022, J Sport Health Sci 11(3):319-329,
    /// PMC9189713: knee-extensor MVC -16.5% after a near-maximal eccentric
    /// bout, significantly reduced at 48 h and resolved by 72 h; with the
    /// slow pool at share f3 the residual is f3 x D x e^(-t/151200 s), so
    /// the 48-h and 72-h residuals bracket f3 at 0.38-0.67, and 0.50 is the
    /// mid-bracket choice. Bontemps et al. 2020, Sports Med 50(12):2083-2110,
    /// PMC7674385, puts full recovery at 4-5 days, which the 42-hour tau
    /// meets). The march at 62% demand derives 0.70.</summary>
    public static readonly SlowShareFraction StrengthSlowShareAtLightDemand = SlowShareFraction.Fraction(0.91);
    public static readonly SlowShareFraction StrengthSlowShareAtMaxDemand = SlowShareFraction.Fraction(0.50);
    /// <summary>[D] Pool time constants in seconds: fast 540 (~9 min), mid
    /// 2700 (45 min), slow 151200 (42 h). Multi-timescale recovery is
    /// qualitatively supported; the specific values are calibrated, not
    /// measured.</summary>
    public static readonly WorldSeconds StrengthFastTauSec = WorldSeconds.Seconds(540.0);
    public static readonly WorldSeconds StrengthMidTauSec = WorldSeconds.Seconds(2700.0);
    public static readonly WorldSeconds StrengthSlowTauSec = WorldSeconds.Seconds(151200.0);
    /// <summary>[D] Endurance rule scale: T = EnduranceScaleSec x
    /// (0.88 / (x - 0.12))^2.5, where x is the demand as a fraction of
    /// current capacity. The scale is set so the rule lands exactly on the
    /// design's 3 min at 52% demand.</summary>
    public static readonly WorldSeconds EnduranceScaleSec = WorldSeconds.Seconds(25.0745);
    public const double EnduranceSpan = 0.88;
    public const double EnduranceExponent = 2.5;
    /// <summary>[D] Endurance is not clocked at or below the floor.</summary>
    public static readonly CapacityFraction EnduranceFloorFraction = CapacityFraction.Fraction(0.12);

    /// <summary>[D] fuel ratio below which glycogen refuel = 0.</summary>
    public static readonly FoodFraction FuelMinFraction = FoodFraction.Fraction(0.05);

    // --- glycogen store
    /// <summary>[D] Working-muscle glycogen store (g): 200.</summary>
    public static readonly MassG GlycogenStoreMassG = MassG.G(200.0);
    /// <summary>[D] Working-muscle glycogen store (g): 200. Baseline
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
    /// <summary>[D at the ends, measured between] Carbohydrate share of
    /// oxidation vs relative intensity. Anchored to the measured shares at
    /// 40, 55 and 75% Wmax (44, 57 and 72% VO2max), where total
    /// carbohydrate provided 46, 51 and 76% of energy (van Loon et al.
    /// 2001, J Physiol 536:295-304, PMID 11579177, Table 2); the 25%
    /// floor and the full-intensity ceiling are design choices following
    /// the same direction, carbohydrate supply dominating as intensity
    /// rises (Romijn et al. 1993, Am J Physiol 265:E380-91,
    /// PMID 8214047).</summary>
    public static readonly double[] CrossoverFrac =
        { 0.25, 0.34, 0.45, 0.46, 0.60, 0.52, 0.75, 0.76, 1.00, 1.00 };
    /// <summary>[D at the ends, measured between] Muscle-glycogen share of
    /// carbohydrate oxidation vs relative intensity. The measured
    /// contribution is nearly flat across the working range — muscle
    /// glycogen supplied 76, 75 and 76% of all carbohydrate oxidized at
    /// 44, 57 and 72% VO2max (van Loon et al. 2001, Table 2; plasma
    /// glucose the rest) — so the table holds near 0.75 across the middle,
    /// lower at the walk's easy end where plasma glucose covers more, and
    /// higher at the ceiling where glucose delivery lags demand.</summary>
    public static readonly double[] MuscleShareFrac =
        { 0.25, 0.65, 0.45, 0.76, 0.60, 0.74, 0.75, 0.76, 1.00, 0.80 };
    /// <summary>[D] %/h sustained awake fed glycogen resynthesis rate: 2.5%/h
    /// (sustained mixed-diet field restoration across a 10 h camp day; immediate
    /// 0-4 h high-glycemic CHO loading runs 4.9-9.7%/h per Ivy et al. 1988 /
    /// Blom et al. 1987, tapering sharply over 24 h per Burke et al. 2017).</summary>
    public const double AwakeGlycogenPctPerHour = 2.5;
    /// <summary>[D] Sleep refuel rate, percent per hour: 7, a mid-band
    /// design choice. Measured fed-state post-exercise resynthesis runs
    /// 4.9-9.7%/h of a 200 g store (Ivy et al. 1988, PMID 3145274; Blom et
    /// al. 1987, PMID 3316904); without dietary carbohydrate about 0.5
    /// mmol/kg/h, near 0.8%/h (Casey et al. 2000, PMID 10644538). All
    /// measured rates are awake and actively fed; sleep-state resynthesis
    /// is unmeasured.</summary>
    public const double SleepGlycogenPctPerHour = 7.0;
    /// <summary>[D] Gastric clearance rate (kcal/h) when food on board is not
    /// being banked into muscle glycogen (moving, or store already full): 200,
    /// inside the human mixed-meal emptying range of 2-4 kcal/min (120-240
    /// kcal/h; Hunt &amp; Stubbs 1975).</summary>
    public static readonly Fraction DigestionClearanceKcalPerHour = Fraction.Of(200.0);

    // --- muscle damage
    /// <summary>[D] Muscle-damage decay tau, world-clock hours: 32, a 95%
    /// heal at 4 days, fit to the verified recovery endpoint: eccentric-
    /// exercise force decrements generally last 4-5 days before complete
    /// recovery, with knee-extensor MVC loss of -14% to -55% across 37
    /// studies (Bontemps et al. 2020, Sports Med 50(12):2083-2110,
    /// PMC7674385). Reported recovery courses are multiphasic; the single
    /// tau is the model's simplification.</summary>
    public static readonly WorldHours EimdTauHours = WorldHours.Hours(Fraction.Of(32.0));
    /// <summary>[D] Downhill damage accrual rate: 0.45, chosen. Accrual on
    /// every descent, at any grade below zero, matches the measured
    /// markers: the damage literature measures braking work, not a
    /// threshold grade — 30 minutes of a -25% descent cost 25% of peak
    /// plantar-flexor torque right after and still 18% two days on
    /// (Girard et al. 2018, Front Physiol 9:1304) — and at matched 60%
    /// VO2max, creatine kinase is unchanged after uphill walking and
    /// +207% at 24 h after downhill (Pokora et al. 2014, Biol Sport
    /// 31(3):173-178, PMC4135060). The rate scales with the braking
    /// work's own levers: speed, grade, and the load carried.</summary>
    public static readonly Fraction EccRateFrac = Fraction.Of(0.45);
    /// <summary>[D] The strength the day's miles cost per walked hour, in
    /// points of the legs' fresh max an hour, on top of the demand law's
    /// own charge — the force half of the occupational whole-day band.
    /// 1.4 chosen: a two-hour walk costs under 3 points, below any
    /// measurement's resolution (two hours of unloaded walking cost no
    /// measurable force — Blacker 2013); a ten-hour walking day costs
    /// about 12, the scale of fatigue the felt words describe and the
    /// scale between Blacker's zero and the measured −10.2% knee strength
    /// after a 21-h military mission whose moving hours sit above the
    /// demand floor and ride that law instead (Grenier 2012, PLoS One
    /// 7(8):e43586); a three-hour race's larger loss rides the demand
    /// law's superlinear region (Millet).</summary>
    public static readonly PctPerHour DayStrengthLossPctPerHour = PctPerHour.PerHour(Fraction.Of(1.4));

    // --- intensity / critical power
    /// <summary>[V] critical-power loss at full glycogen depletion, endpoint
    /// from Clark 2019 / Norte 2026; the quadratic shape between fresh and
    /// empty is the model's choice.</summary>
    public static readonly Fraction CpChoLossFrac = Fraction.Of(0.15);
    /// <summary>[D] Circadian amplitude: ±5%. The measured daily swing runs
    /// 2-10% across the literature.</summary>
    public const double CircadianAmplitudeFrac = 0.05;
    /// <summary>[D] Performance peak hour: 17:00. Measured strength peaks
    /// between 16:00 and 20:00 (Douglas, Hesketh &amp; Esser 2020).</summary>
    public static readonly HourOfDay CircadianPeakHour = HourOfDay.Hours(17.0);
    /// <summary>[D] Sustained-continuous combat intensity, fraction of
    /// VO2max: 0.75. Bout-averaged boxing measures 0.75-0.80 %VO2max
    /// (Finlay et al. 2018, as reported in El-Ashker et al. 2018, Sports
    /// 6(4):119, PMC6315673); contest rounds reach 0.92-1.01 %VO2max, and
    /// the model drains sustained continuous fighting, not all-out
    /// rounds.</summary>
    public static readonly Fraction CombatIntensityFrac = Fraction.Of(0.75);
    /// <summary>[D] Damaged-legs oxygen penalty slope on the run curve,
    /// proportional to muscle damage: 0.13, chosen so the penalty at heavy
    /// damage lands at +4.9%, inside the published running-economy band.
    /// The penalty saturates at EimdCostMaxFrac so extreme damage never
    /// exceeds the published 3-7% band (Assumpção et al. 2013,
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
    public static readonly Fraction RestIntensityFrac = Fraction.Of(0.0833);
    /// <summary>[V] climbing a ladder, fast pace: ≈ 8.0 METs (Compendium of
    /// Physical Activities, 2011 listing).</summary>
    public static readonly Fraction LadderMets = Fraction.Of(8.0);
    /// <summary>[D] Jump cost to the legs' tank, percent: 5.</summary>
    public static readonly ReserveTankPct JumpDrainPct = ReserveTankPct.Pct(5.0);

    /// <summary>[D] Terrain: metabolic multiplier and speed cap (m/s) by
    /// surface name, rebased to grass as the 1.00 walking baseline.
    /// Soule &amp; Goldman 1972 (J Appl Physiol 32(5):706-708,
    /// PMID 5028188) measured the published set against blacktop:
    /// treadmill 1.0, dirt road 1.1, light brush 1.2, heavy brush 1.5,
    /// swampy bog 1.8, loose sand 2.1 [V]; dirt and grass share the
    /// published 1.1 and sit at 1.00, brush rebases to 1.09/1.36 bracketing
    /// the chosen forest 1.22, and the bog rebases to mud 1.64. Sand 1.91
    /// rebases Lejeune et al. 1998 (Nature); snow 2.50 is from Pandolf,
    /// Haisman &amp; Goldman 1976 (Ergonomics, published soft-snow factors
    /// 15/25/35 cm = 2.5/3.3/4.1), kept on its published blacktop basis.
    /// Gravel 1.06 rebases Kowalsky 2021's measured 1.16-1.17x a sidewalk.
    /// Rock, stone and ice have no published coefficient and are chosen —
    /// for ice the published evidence points against a discount, low
    /// friction raising knee and hip work for stabilisation (Whitmore
    /// 2016) and needing coactivation above the minimum-energy level (Koo
    /// 2023). Speed caps are chosen.</summary>
    public static readonly System.Collections.Generic.Dictionary<string, (TerrainMultiplier TerrainFrac, SpeedMps MaxMps)>
        Surfaces = new()
        {
            // The fallback an unknown surface name reads.
            ["road"] = (TerrainMultiplier.Fraction(1.00), SpeedMps.Mps(Fraction.Of(6.0))),
            ["grass"] = (TerrainMultiplier.Fraction(1.00), SpeedMps.Mps(Fraction.Of(5.6))),
            ["dirt"] = (TerrainMultiplier.Fraction(1.00), SpeedMps.Mps(Fraction.Of(5.6))),
            ["rock"] = (TerrainMultiplier.Fraction(1.10), SpeedMps.Mps(Fraction.Of(5.8))),
            ["stone"] = (TerrainMultiplier.Fraction(1.10), SpeedMps.Mps(Fraction.Of(5.8))),
            ["gravel"] = (TerrainMultiplier.Fraction(1.06), SpeedMps.Mps(Fraction.Of(5.4))),
            ["forest"] = (TerrainMultiplier.Fraction(1.22), SpeedMps.Mps(Fraction.Of(4.5))),
            ["snow"] = (TerrainMultiplier.Fraction(2.50), SpeedMps.Mps(Fraction.Of(5.3))),
            ["ice"] = (TerrainMultiplier.Fraction(1.20), SpeedMps.Mps(Fraction.Of(5.8))),
            ["sand"] = (TerrainMultiplier.Fraction(1.91), SpeedMps.Mps(Fraction.Of(5.2))),
            ["mud"] = (TerrainMultiplier.Fraction(1.64), SpeedMps.Mps(Fraction.Of(4.8))),
        };

    /// <summary>Gross watts from VO2: L/min O2 x 20.9 kJ/L, in watts.</summary>
    public static PowerW WattsFromVo2(Fraction Vo2maxMlPerKgMin, MassKg MassKgBody)
        => PowerW.W(MassKgBody.Kg() * Vo2maxMlPerKgMin * Fraction.Of(0.001) * Fraction.Of(20.9)
            * Fraction.Of(1000.0 / 60.0));

    // Multiplication order is deliberate; reordering shifts floating-point results.
    public static readonly PowerW Vo2maxWatts =
        WattsFromVo2(Vo2maxMlPerKgMin, MassKg);
    /// <summary>[D] Critical power at full freshness: 0.70 of aerobic max,
    /// the model's estimate inside the published 60-80% band. The concept
    /// is verified: critical power is the heavy/severe boundary, with W'
    /// spent above it (Poole et al. 2016, Med Sci Sports Exerc 48(11):2320-34,
    /// PMID 27031742).</summary>
    public static readonly PowerW CriticalPowerFreshWatts =
        PowerW.W(Fraction.Of(0.70) * MassKg.Kg() * Vo2maxMlPerKgMin
            * Fraction.Of(0.001) * Fraction.Of(20.9) * Fraction.Of(1000.0 / 60.0));
    public static readonly PowerW RestWatts = PowerW.W(RestIntensityFrac * Vo2maxWatts.W());

}
