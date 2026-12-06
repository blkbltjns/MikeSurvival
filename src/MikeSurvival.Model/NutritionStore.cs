namespace MikeSurvival.Model;

/// <summary>
/// Macro-aware gut digestion, liver glycogen, body fat, and lean mass balance.
/// Internal to the model assembly; exposed to the shell through <see cref="Body"/>
/// and <see cref="BodyStatus"/>. All constants carry source tags ([V] verified,
/// [D] design choice).
/// </summary>
internal sealed class NutritionStore
{
    // --- physiological constants
    /// <summary>[V] Starting adipose mass for an 80 kg fit adult male (15% BF).</summary>
    public static readonly MassKg BaselineFatMassKg = MassKg.From(Kilogram.Create(12.0));
    /// <summary>[V] Starting lean body mass (muscle, organs, bone, baseline water): 68 kg.</summary>
    public static readonly MassKg BaselineLeanMassKg = MassKg.From(Kilogram.Create(68.0));
    /// <summary>[V] Essential body fat floor (~4% of reference mass; Friedl et al. 1994).</summary>
    public static readonly MassKg EssentialFatMassKg = MassKg.From(Kilogram.Create(3.2));
    /// <summary>[V] Survival floor for wet lean mass (~33% lean loss lethal; Henry 1990).</summary>
    public static readonly MassKg MinLeanMassKg = MassKg.From(Kilogram.Create(45.0));

    /// <summary>[V] Liver glycogen store capacity (g): 100 g = 400 kcal (80-110 g
    /// fed adult, depleted in ~24-48 h fasting; Rothman et al. 1991).</summary>
    public static readonly Fraction LiverGlycogenMaxG = Fraction.Of(100.0);
    /// <summary>[V] Body fat mass energy density (kcal/kg): 9,440 (39.5 MJ/kg;
    /// Hall 2008, Int J Obes 32(3):573-576, PMID 17848938).</summary>
    public static readonly Fraction FatKcalPerKg = Fraction.Of(9440.0);
    /// <summary>[V] Lean (fat-free) tissue energy density (kcal/kg): 1,815 (7.6 MJ/kg;
    /// Hall 2008, Int J Obes 32(3):573-576, PMID 17848938).</summary>
    public static readonly Fraction LeanKcalPerKg = Fraction.Of(1815.0);
    /// <summary>[V] Forbes body-composition partitioning constant C (kg): 10.4
    /// (dFFM/dFM = C / FM; Hall 2008, PMID 17848938).</summary>
    public static readonly Fraction ForbesConstantKg = Fraction.Of(10.4);
    /// <summary>[V] Maximal fat oxidation rate per kg fat-free mass during fasted walking
    /// (mg/kg FFM/min): 7.8 (~0.53 g/min = 31.8 g/h = ~300 kcal/h for 68 kg FFM;
    /// Venables, Achten &amp; Jeukendrup 2005, J Appl Physiol 98(1):160-167, PMID 15333616).</summary>
    public static readonly Fraction MaximalFatOxMgPerKgFfmMin = Fraction.Of(7.8);

    /// <summary>[V] Awake quiet resting metabolic rate for 80 kg adult: 105 W
    /// (~1.20 x 88 W supine BMR; ~53 W/m² seated/standing 1.0 MET, ASHRAE 55 /
    /// Ainsworth Compendium; slightly above 1-MET 97.5 W Energy.RestWatts).</summary>
    public static readonly PowerW BasalAwakeWatts = PowerW.W(Fraction.Of(105.0));
    /// <summary>[V] Sleeping metabolic rate (~0.85 x 88 W BMR): 75 W.</summary>
    public static readonly PowerW BasalSleepWatts = PowerW.W(Fraction.Of(75.0));
    /// <summary>[V] Postabsorptive brain glucose use: 5.0 g/h (~120 g/day), falling
    /// toward 1.7 g/h (~40 g/day) in ketotic starvation (Cahill 2006, Annu Rev Nutr).</summary>
    public static readonly Fraction BrainGlucoseFedGPerHour = Fraction.Of(5.0);
    public static readonly Fraction BrainGlucoseKetoticGPerHour = Fraction.Of(1.7);

    /// <summary>[V] Gastric emptying rate for carbohydrate kcal (kcal/h): 240 (~4 kcal/min,
    /// nutritive-density regulated; Hunt &amp; Stubbs 1975, J Physiol 245(1):209-225,
    /// PMID 1127608).</summary>
    public static readonly Fraction GastricCarbKcalPerHour = Fraction.Of(240.0);
    /// <summary>[D] Gastric emptying rate for protein kcal (kcal/h): 180.</summary>
    public static readonly Fraction GastricProteinKcalPerHour = Fraction.Of(180.0);
    /// <summary>[D] Gastric emptying rate for fat kcal (kcal/h): 135 (slowest macro).</summary>
    public static readonly Fraction GastricFatKcalPerHour = Fraction.Of(135.0);
    /// <summary>[V] Thermic effect of food as a fraction of absorbed calories: 10%.</summary>
    public static readonly Fraction ThermicEffectFrac = Fraction.Of(0.10);
    /// <summary>[V] Metabolic water produced per kcal oxidized: 0.12 mL/kcal
    /// (~250-350 mL/day at rest; Sawka et al. 2005, Nutr Rev, PMID 16028570).</summary>
    public static readonly Fraction MetabolicWaterLPerKcal = Fraction.Of(0.00012);
    /// <summary>[V] Maximum physiological oral hepatic glycogen synthesis rate at rest
    /// (g/h): 10.0 (13C-MRS post-exercise/fasting peak ~3.3-10 g/h; Fuchs &amp; Gonzalez 2016,
    /// Casey et al. 2000; full 100 g restoration takes ~10 h).</summary>
    public static readonly Fraction MaxHepaticSynthRestGPerHour = Fraction.Of(10.0);
    /// <summary>[V] Maximum hepatic glycogen synthesis rate during light walking (&lt; 35% VO2max):
    /// 4.0 g/h (reduced splanchnic perfusion vs seated/sleeping rest).</summary>
    public static readonly Fraction MaxHepaticSynthLightWalkGPerHour = Fraction.Of(4.0);
    /// <summary>[D] Physical stomach capacity ceiling (kcal) before refusing more food.</summary>
    public static readonly EnergyKcal StomachCapacityKcal = EnergyKcal.Kcal(Fraction.Of(2500.0));

    /// <summary>Joules per kilocalorie (exact thermochemical kcal = 4,184 J).</summary>
    public static readonly Fraction JoulesPerKcal = Fraction.Of(4184.0);

    // --- state
    public EnergyKcal StomachCarbKcal { get; internal set; } = EnergyKcal.Zero;
    public EnergyKcal StomachFatKcal { get; internal set; } = EnergyKcal.Zero;
    public EnergyKcal StomachProteinKcal { get; internal set; } = EnergyKcal.Zero;

    public Fraction LiverGlycogenG { get; internal set; } = LiverGlycogenMaxG;
    public MassKg FatMassKg { get; internal set; } = BaselineFatMassKg;
    public MassKg LeanMassKg { get; internal set; } = BaselineLeanMassKg;

    public EnergyKcal CumulativeIntakeKcal { get; internal set; } = EnergyKcal.Zero;
    public EnergyKcal CumulativeBurnKcal { get; internal set; } = EnergyKcal.Zero;
    /// <summary>World hours elapsed since the last meal of at least 100 kcal.</summary>
    public WorldHours HoursSinceMeal { get; internal set; } = WorldHours.Zero;

    /// <summary>Total food energy currently in the stomach (all macros).</summary>
    public EnergyKcal FoodOnBoardKcal => StomachCarbKcal + StomachFatKcal + StomachProteinKcal;

    /// <summary>Liver glycogen as a percent of its 100 g full capacity.</summary>
    public Fraction LiverGlycogenPct =>
        (Fraction.Of(100.0) * LiverGlycogenG / LiverGlycogenMaxG)
            .LimitTo(Fraction.Zero, Fraction.Of(100.0));

    /// <summary>Sets total stomach calories as a balanced 50/30/20 mixed meal.</summary>
    public void SetFoodOnBoardMixed(EnergyKcal TotalKcal)
    {
        if (TotalKcal <= EnergyKcal.Zero)
        {
            StomachCarbKcal = EnergyKcal.Zero;
            StomachFatKcal = EnergyKcal.Zero;
            StomachProteinKcal = EnergyKcal.Zero;
            return;
        }
        StomachCarbKcal = TotalKcal * Fraction.Of(0.50);
        StomachFatKcal = TotalKcal * Fraction.Of(0.30);
        StomachProteinKcal = TotalKcal * Fraction.Of(0.20);
        if (TotalKcal >= EnergyKcal.Kcal(Fraction.Of(100.0)))
            HoursSinceMeal = WorldHours.Zero;
    }

    /// <summary>Adds a balanced mixed meal (50% carb, 30% fat, 20% protein).</summary>
    public void AddMixedMeal(EnergyKcal TotalKcal)
    {
        if (TotalKcal <= EnergyKcal.Zero) return;
        StomachCarbKcal += TotalKcal * Fraction.Of(0.50);
        StomachFatKcal += TotalKcal * Fraction.Of(0.30);
        StomachProteinKcal += TotalKcal * Fraction.Of(0.20);
        if (FoodOnBoardKcal >= EnergyKcal.Kcal(Fraction.Of(100.0)))
            HoursSinceMeal = WorldHours.Zero;
    }

    /// <summary>Adds a macro-specified meal into the stomach.</summary>
    public void AddMacros(EnergyKcal CarbKcal, EnergyKcal FatKcal, EnergyKcal ProteinKcal)
    {
        if (CarbKcal > EnergyKcal.Zero) StomachCarbKcal += CarbKcal;
        if (FatKcal > EnergyKcal.Zero) StomachFatKcal += FatKcal;
        if (ProteinKcal > EnergyKcal.Zero) StomachProteinKcal += ProteinKcal;
        if (FoodOnBoardKcal >= EnergyKcal.Kcal(Fraction.Of(100.0)))
            HoursSinceMeal = WorldHours.Zero;
    }

    /// <summary>Basal metabolic rate scaled to current lean and fat mass using
    /// physiological organ/muscle vs adipose tissue weights (~97% lean, ~3% fat;
    /// Wang et al. 2010).</summary>
    public PowerW BasalWatts(bool Sleeping)
    {
        PowerW BaseRef = Sleeping ? BasalSleepWatts : BasalAwakeWatts;
        Fraction MassScale = (Fraction.Of(0.97) * (LeanMassKg / BaselineLeanMassKg)
            + Fraction.Of(0.03) * (FatMassKg / BaselineFatMassKg))
            .LimitTo(Fraction.Of(0.50), Fraction.Of(1.50));
        return BaseRef * MassScale;
    }

    /// <summary>Empties stomach macros proportionally over one tick (slowed up
    /// to 40% above 70% EffectiveVo2max; Leiper et al. 2001). Returns exact
    /// emptying duration and fasting duration so mid-step emptying never smears
    /// downstream hepatic or refeeding calculations.</summary>
    public StomachAbsorption AbsorbStomach(PowerW ActivityEffortWatts,
        PowerW EffectiveVo2maxWatts, WorldHours ElapsedWorldHours)
    {
        double Hours = ElapsedWorldHours.Hours().ToDisplayDouble();
        if (Hours <= 0.0)
            return new StomachAbsorption(EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero,
                WorldHours.Zero, WorldHours.Zero);

        double CarbStomach = StomachCarbKcal.Kcal().ToDisplayDouble();
        double FatStomach = StomachFatKcal.Kcal().ToDisplayDouble();
        double ProtStomach = StomachProteinKcal.Kcal().ToDisplayDouble();
        double StomachTotal = CarbStomach + FatStomach + ProtStomach;
        if (StomachTotal <= 0.0)
            return new StomachAbsorption(EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero,
                WorldHours.Zero, ElapsedWorldHours);

        double CarbShare = CarbStomach / StomachTotal;
        double FatShare = FatStomach / StomachTotal;
        double ProtShare = ProtStomach / StomachTotal;

        double CarbRate = GastricCarbKcalPerHour.ToDisplayDouble();
        double FatRate = GastricFatKcalPerHour.ToDisplayDouble();
        double ProtRate = GastricProteinKcalPerHour.ToDisplayDouble();
        double InvRate = CarbShare / CarbRate + FatShare / FatRate + ProtShare / ProtRate;
        double RateKcalPerH = InvRate > 0.0 ? 1.0 / InvRate : CarbRate;

        double Vo2W = System.Math.Max(200.0, EffectiveVo2maxWatts.W().ToDisplayDouble());
        double Intensity = System.Math.Clamp(ActivityEffortWatts.W().ToDisplayDouble() / Vo2W, 0.0, 1.0);
        double ExerciseSlowdown = Intensity > 0.70
            ? 1.0 - ((Intensity - 0.70) / 0.30) * 0.40
            : 1.0;

        double EffRateKcalPerH = RateKcalPerH * ExerciseSlowdown;
        double EmptyDurationH = EffRateKcalPerH > 0.0
            ? System.Math.Min(Hours, StomachTotal / EffRateKcalPerH)
            : 0.0;
        double ClearedTotal = System.Math.Min(StomachTotal, EffRateKcalPerH * Hours);
        double AbsorbedCarb = ClearedTotal * CarbShare;
        double AbsorbedFat = ClearedTotal * FatShare;
        double AbsorbedProt = ClearedTotal * ProtShare;

        // Exact duration spent below the 50 kcal fasting threshold within this tick.
        double TimeAbove50H = StomachTotal <= 50.0 || EffRateKcalPerH <= 0.0
            ? 0.0
            : System.Math.Min(Hours, (StomachTotal - 50.0) / EffRateKcalPerH);
        double FastingDurationH = System.Math.Max(0.0, Hours - TimeAbove50H);

        StomachCarbKcal = EnergyKcal.Kcal(Fraction.Of(System.Math.Max(0.0, CarbStomach - AbsorbedCarb)));
        StomachFatKcal = EnergyKcal.Kcal(Fraction.Of(System.Math.Max(0.0, FatStomach - AbsorbedFat)));
        StomachProteinKcal = EnergyKcal.Kcal(Fraction.Of(System.Math.Max(0.0, ProtStomach - AbsorbedProt)));
        return new StomachAbsorption(
            EnergyKcal.Kcal(Fraction.Of(AbsorbedCarb)),
            EnergyKcal.Kcal(Fraction.Of(AbsorbedFat)),
            EnergyKcal.Kcal(Fraction.Of(AbsorbedProt)),
            WorldHours.Hours(Fraction.Of(EmptyDurationH)),
            WorldHours.Hours(Fraction.Of(FastingDurationH)));
    }

    /// <summary>Integrates liver glycogen (exact piecewise analytical ODE split at
    /// stomach emptying) and first-law Forbes-Hall fat/lean tissue balance from
    /// already-absorbed stomach macros.</summary>
    public NutritionStepResult StepBalance(
        StomachAbsorption Absorbed,
        PowerW BaseMetabolicWatts,
        EnergyKcal FeedMuscleNetChangeKcal,
        EnergyKcal PostMuscleNetChangeKcal,
        EnergyKcal CarbFundedMuscleRefillKcal,
        Fraction ExogenousCarbUsedInBurnG,
        Fraction ExoForPlasmaFeedG,
        Fraction RawPlasmaFeedG,
        Fraction RawPlasmaPostG,
        Fraction MuscleProtGngUsedG,
        bool ActivelyExercising,
        bool AmbientFed,
        WorldHours ElapsedWorldHours,
        bool AddBasalBrainToPlasma = false,
        bool LightWalking = false)
    {
        double Hours = ElapsedWorldHours.Hours().ToDisplayDouble();
        if (Hours <= 0.0)
            return new NutritionStepResult(EnergyKcal.Zero, EnergyKcal.Zero,
                VolumeL.Zero, PowerW.Zero, EnergyKcal.Zero);

        double AbsorbedCarb = Absorbed.CarbKcal.Kcal().ToDisplayDouble();
        double AbsorbedFat = Absorbed.FatKcal.Kcal().ToDisplayDouble();
        double AbsorbedProt = Absorbed.ProteinKcal.Kcal().ToDisplayDouble();
        double JoulesPerKcalD = JoulesPerKcal.ToDisplayDouble();
        double AbsorbedTotal = AbsorbedCarb + AbsorbedFat + AbsorbedProt;
        double TefKcal = AbsorbedTotal * ThermicEffectFrac.ToDisplayDouble();
        double TefW = TefKcal * JoulesPerKcalD / (Hours * 3600.0);

        double TotalBurnW = BaseMetabolicWatts.W().ToDisplayDouble() + TefW;
        double TotalBurnKcal = TotalBurnW * Hours * 3600.0 / JoulesPerKcalD;
        double MetabolicWaterL = TotalBurnKcal * MetabolicWaterLPerKcal.ToDisplayDouble();

        CumulativeIntakeKcal = EnergyKcal.Kcal(Fraction.Of(
            CumulativeIntakeKcal.Kcal().ToDisplayDouble() + AbsorbedTotal));
        CumulativeBurnKcal = EnergyKcal.Kcal(Fraction.Of(
            CumulativeBurnKcal.Kcal().ToDisplayDouble() + TotalBurnKcal));

        double LiverMaxG = LiverGlycogenMaxG.ToDisplayDouble();
        if (AmbientFed)
        {
            HoursSinceMeal = WorldHours.Zero;
            double Liver = LiverGlycogenG.ToDisplayDouble();
            if (Liver < LiverMaxG)
                LiverGlycogenG = Fraction.Of(System.Math.Min(LiverMaxG, Liver + 15.0 * Hours));
            return new NutritionStepResult(
                EnergyKcal.Kcal(Fraction.Of(AbsorbedCarb)),
                EnergyKcal.Kcal(Fraction.Of(AbsorbedTotal)),
                VolumeL.L(MetabolicWaterL),
                PowerW.W(Fraction.Of(TefW)),
                EnergyKcal.Kcal(Fraction.Of(TotalBurnKcal)));
        }

        // Advance fasting timer strictly by the exact post-50-kcal duration in this tick.
        if (Absorbed.FastingDurationHours > WorldHours.Zero)
            HoursSinceMeal += Absorbed.FastingDurationHours;

        // 2. Exact piecewise analytical liver glycogen ODE, split at stomach emptying
        // time t_empty. Exogenous plasma CHO offsets max(brain(L), RawPlasmaRate) directly
        // without double-billing basal brain glucose, and dietary GNG engages only once
        // liver falls to or below the 65 g GNG ceiling (solved at exact crossing tCross65).
        double LiverBefore = LiverGlycogenG.ToDisplayDouble();
        double FeedMuscleNetKcal = FeedMuscleNetChangeKcal.Kcal().ToDisplayDouble();
        double PostMuscleNetKcal = PostMuscleNetChangeKcal.Kcal().ToDisplayDouble();
        double CarbFundedRefillG = System.Math.Max(0.0, CarbFundedMuscleRefillKcal.Kcal().ToDisplayDouble() / Energy.ChoKcalPerG);
        double RemDietaryCarbG = System.Math.Max(0.0, AbsorbedCarb / Energy.ChoKcalPerG - ExogenousCarbUsedInBurnG.ToDisplayDouble());
        double CarbLeftForLiverG = System.Math.Max(0.0, RemDietaryCarbG - CarbFundedRefillG);
        double ExoPlasmaG = System.Math.Max(0.0, ExoForPlasmaFeedG.ToDisplayDouble());

        // Dietary protein + glycerol hepatic gluconeogenesis (Nuttall et al. 2008;
        // Bisschop et al. 2000; Cahill 1970): ~0.50 g glucose/g protein (minus grams
        // already used for muscle GNG) + ~0.10 g/g fat, capped at 6.0 g/h and 65 g liver.
        double EmptyH = System.Math.Clamp(Absorbed.AbsorbedDurationHours.Hours().ToDisplayDouble(), 0.0, Hours);
        double PostH = Hours - EmptyH;
        double RawDietaryGngG = System.Math.Max(0.0,
            (AbsorbedProt / 4.0) * 0.50 - MuscleProtGngUsedG.ToDisplayDouble())
            + (AbsorbedFat / 9.0) * 0.10;
        double DietaryGngG = EmptyH > 1e-9 ? System.Math.Min(RawDietaryGngG, 6.0 * EmptyH) : 0.0;

        double BrainKetotic = BrainGlucoseKetoticGPerHour.ToDisplayDouble();
        double BrainFed = BrainGlucoseFedGPerHour.ToDisplayDouble();
        double K = (BrainFed - BrainKetotic) / LiverMaxG; // 0.033 /h
        const double GngLiverCapG = 65.0;
        double MaxSynthGPerH = ActivelyExercising
            ? 0.0
            : LightWalking
                ? MaxHepaticSynthLightWalkGPerHour.ToDisplayDouble()
                : MaxHepaticSynthRestGPerHour.ToDisplayDouble();

        double NextLiver = LiverBefore;
        double LiverAfterFeed = LiverBefore;
        if (EmptyH > 1e-9)
        {
            double CarbRateGPerH = (CarbLeftForLiverG + ExoPlasmaG) / EmptyH;
            double GngRateGPerH = DietaryGngG / EmptyH;
            double PlasmaFeedRateGPerH = RawPlasmaFeedG.ToDisplayDouble() / EmptyH;

            double AfterCarb = IntegrateLiverExact(NextLiver, CarbRateGPerH, PlasmaFeedRateGPerH,
                BrainKetotic, BrainFed, K, LiverMaxG, EmptyH, AddBasalBrainToPlasma, MaxSynthGPerH);
            double AfterFeed = AfterCarb;
            if (GngRateGPerH > 1e-9)
            {
                if (NextLiver <= GngLiverCapG)
                {
                    double WithGng = IntegrateLiverExact(NextLiver, CarbRateGPerH + GngRateGPerH, PlasmaFeedRateGPerH,
                        BrainKetotic, BrainFed, K, LiverMaxG, EmptyH, AddBasalBrainToPlasma, MaxSynthGPerH);
                    if (WithGng <= GngLiverCapG)
                    {
                        AfterFeed = WithGng;
                    }
                    else
                    {
                        // Solve exact upward crossing time through 65 g so GNG turns off
                        // strictly above 65 g while dietary carb continues lifting above 65 g
                        // (invariant across 1-min, 1-h, and 10-h ticks).
                        double LoT = 0.0, HiT = EmptyH;
                        for (int i = 0; i < 24; i++)
                        {
                            double MidT = 0.5 * (LoT + HiT);
                            double Val = IntegrateLiverExact(NextLiver, CarbRateGPerH + GngRateGPerH,
                                PlasmaFeedRateGPerH, BrainKetotic, BrainFed, K, LiverMaxG, MidT,
                                AddBasalBrainToPlasma, MaxSynthGPerH);
                            if (Val < GngLiverCapG) LoT = MidT;
                            else HiT = MidT;
                        }
                        double PostCrossH = System.Math.Max(0.0, EmptyH - HiT);
                        double Above65 = IntegrateLiverExact(GngLiverCapG, CarbRateGPerH,
                            PlasmaFeedRateGPerH, BrainKetotic, BrainFed, K, LiverMaxG, PostCrossH,
                            AddBasalBrainToPlasma, MaxSynthGPerH);
                        AfterFeed = System.Math.Max(GngLiverCapG, Above65);
                    }
                }
                else if (AfterCarb < GngLiverCapG)
                {
                    // Solve exact downward crossing time through 65 g so GNG turns on
                    // strictly below 65 g (invariant across 1-min, 1-h, and 10-h ticks).
                    double LoT = 0.0, HiT = EmptyH;
                    for (int i = 0; i < 24; i++)
                    {
                        double MidT = 0.5 * (LoT + HiT);
                        double Val = IntegrateLiverExact(NextLiver, CarbRateGPerH, PlasmaFeedRateGPerH,
                            BrainKetotic, BrainFed, K, LiverMaxG, MidT, AddBasalBrainToPlasma, MaxSynthGPerH);
                        if (Val > GngLiverCapG) LoT = MidT;
                        else HiT = MidT;
                    }
                    double PostCrossH = System.Math.Max(0.0, EmptyH - HiT);
                    double WithGng = IntegrateLiverExact(GngLiverCapG, CarbRateGPerH + GngRateGPerH,
                        PlasmaFeedRateGPerH, BrainKetotic, BrainFed, K, LiverMaxG, PostCrossH,
                        AddBasalBrainToPlasma, MaxSynthGPerH);
                    AfterFeed = System.Math.Min(WithGng, GngLiverCapG);
                }
            }
            NextLiver = ActivelyExercising ? System.Math.Min(NextLiver, AfterFeed) : AfterFeed;
            LiverAfterFeed = NextLiver;
        }
        if (PostH > 1e-9)
        {
            double InputAfterFeedGPerH = EmptyH <= 1e-9 ? (CarbLeftForLiverG + ExoPlasmaG) / PostH : 0.0;
            double PlasmaPostRateGPerH = RawPlasmaPostG.ToDisplayDouble() / PostH;
            double AfterPost = IntegrateLiverExact(NextLiver, InputAfterFeedGPerH, PlasmaPostRateGPerH,
                BrainKetotic, BrainFed, K, LiverMaxG, PostH, AddBasalBrainToPlasma, MaxSynthGPerH);
            NextLiver = ActivelyExercising ? System.Math.Min(NextLiver, AfterPost) : AfterPost;
        }

        NextLiver = System.Math.Clamp(NextLiver, 0.0, LiverMaxG);
        LiverGlycogenG = Fraction.Of(NextLiver);

        // 3. First-law tissue energy balance split at EmptyH with exact per-segment muscle
        // glycogen deltas so fat vs lean Forbes-Hall partitioning is step-size invariant.
        double BaseBurnKcal = BaseMetabolicWatts.W().ToDisplayDouble() * Hours * 3600.0 / JoulesPerKcalD;
        if (EmptyH > 1e-9 && PostH > 1e-9)
        {
            double FeedFrac = EmptyH / Hours;
            double FeedBurnKcal = BaseBurnKcal * FeedFrac + TefKcal;
            double PostBurnKcal = BaseBurnKcal * (1.0 - FeedFrac);
            double FeedLiverNetKcal = (LiverAfterFeed - LiverBefore) * Energy.ChoKcalPerG;
            double PostLiverNetKcal = (NextLiver - LiverAfterFeed) * Energy.ChoKcalPerG;
            ApplyTissueBalance(AbsorbedTotal - FeedBurnKcal - FeedMuscleNetKcal - FeedLiverNetKcal,
                AbsorbedProt, EmptyH);
            ApplyTissueBalance(-PostBurnKcal - PostMuscleNetKcal - PostLiverNetKcal,
                0.0, PostH);
        }
        else
        {
            double LiverNetKcal = (NextLiver - LiverBefore) * Energy.ChoKcalPerG;
            ApplyTissueBalance(AbsorbedTotal - TotalBurnKcal - (FeedMuscleNetKcal + PostMuscleNetKcal) - LiverNetKcal,
                AbsorbedProt, Hours);
        }

        return new NutritionStepResult(
            EnergyKcal.Kcal(Fraction.Of(AbsorbedCarb)),
            EnergyKcal.Kcal(Fraction.Of(AbsorbedTotal)),
            VolumeL.L(MetabolicWaterL),
            PowerW.W(Fraction.Of(TefW)),
            EnergyKcal.Kcal(Fraction.Of(TotalBurnKcal)));
    }

    private void ApplyTissueBalance(double TissueNetKcal, double AbsorbedProtKcal, double SegmentHours)
    {
        if (SegmentHours <= 0.0 || System.Math.Abs(TissueNetKcal) <= 1e-12) return;
        double FatKg = FatMassKg.Kg().ToDisplayDouble();
        double LeanKg = LeanMassKg.Kg().ToDisplayDouble();
        double FatDensity = FatKcalPerKg.ToDisplayDouble();
        double LeanDensity = LeanKcalPerKg.ToDisplayDouble();
        double LeanTerm = ForbesConstantKg.ToDisplayDouble() * LeanDensity;
        double FatTerm = FatKg * FatDensity;
        double ForbesFatShare = FatTerm / (LeanTerm + FatTerm);

        if (TissueNetKcal < 0.0)
        {
            double DeficitKcal = -TissueNetKcal;
            double EssentialFatKg = EssentialFatMassKg.Kg().ToDisplayDouble();
            double BaselineFatKg = BaselineFatMassKg.Kg().ToDisplayDouble();
            double MinLeanKg = MinLeanMassKg.Kg().ToDisplayDouble();
            // Smooth taper to 0 at EssentialFatMassKg (no step discontinuity at 3.200 kg).
            double ReserveFrac = System.Math.Clamp(
                (FatKg - EssentialFatKg) / (BaselineFatKg - EssentialFatKg), 0.0, 1.0);
            double MfoScale = System.Math.Sqrt(ReserveFrac);
            double MfoGPerH = LeanKg * MaximalFatOxMgPerKgFfmMin.ToDisplayDouble()
                * 60.0 / 1000.0 * MfoScale;
            double MfoKcalPerH = MfoGPerH * (FatDensity / 1000.0);
            double MaxFatBurnKcal = System.Math.Min(
                MfoKcalPerH * SegmentHours,
                System.Math.Max(0.0, FatKg - EssentialFatKg) * FatDensity);

            double FatBurnKcal = System.Math.Min(DeficitKcal * ForbesFatShare, MaxFatBurnKcal);
            double LeanBurnKcal = System.Math.Max(0.0, DeficitKcal - FatBurnKcal);

            FatMassKg = MassKg.From(Kilogram.Create(System.Math.Max(EssentialFatKg, FatKg - FatBurnKcal / FatDensity)));
            LeanMassKg = MassKg.From(Kilogram.Create(System.Math.Max(MinLeanKg, LeanKg - LeanBurnKcal / LeanDensity)));
        }
        else if (TissueNetKcal > 0.0)
        {
            // Symmetric Forbes-Hall refeeding: when lean mass is below baseline and dietary
            // protein is present, route the Forbes lean share back into lean tissue up to baseline.
            double BaseLeanKg = BaselineLeanMassKg.Kg().ToDisplayDouble();
            double LeanGainKcal = 0.0;
            if (LeanKg < BaseLeanKg && AbsorbedProtKcal > 0.0)
            {
                double MaxLeanRestoreKcal = (BaseLeanKg - LeanKg) * LeanDensity;
                LeanGainKcal = System.Math.Min(
                    TissueNetKcal * (1.0 - ForbesFatShare),
                    System.Math.Min(MaxLeanRestoreKcal, AbsorbedProtKcal * 1.5));
            }
            double FatGainKcal = System.Math.Max(0.0, TissueNetKcal - LeanGainKcal);
            LeanMassKg = MassKg.From(Kilogram.Create(System.Math.Min(BaseLeanKg, LeanKg + LeanGainKcal / LeanDensity)));
            FatMassKg = MassKg.From(Kilogram.Create(FatKg + FatGainKcal / FatDensity));
        }
    }

    /// <summary>Exact analytical piecewise solution to dL/dt = min(maxSynthRate, netInput - drain(L)),
    /// where drain(L) is either max(brainKetotic + k*L, plasmaRate) during gross exercise or
    /// (brainKetotic + k*L) + plasmaRate during net resting shivering, invariant across tick sizes.</summary>
    private static double IntegrateLiverExact(double startL, double netInput, double plasmaRate,
        double brainKetotic, double brainFed, double k, double maxL, double hours,
        bool addBasalBrain = false, double maxSynthRate = 10.0)
    {
        double l = System.Math.Clamp(startL, 0.0, maxL);
        if (hours <= 0.0) return l;

        double rem = hours;
        // If starting in the synthesis-rate-capped regime (netInput - drain(l) > maxSynthRate),
        // integrate linearly at maxSynthRate until drain(L) rises enough to exit the cap
        // (at lCap = (netInput - maxSynthRate - brainBase) / k), guaranteeing exact step-size invariance.
        double drainAtL = addBasalBrain
            ? (brainKetotic + k * l) + plasmaRate
            : System.Math.Max(brainKetotic + k * l, plasmaRate);
        if (netInput - drainAtL > maxSynthRate)
        {
            if (maxSynthRate <= 0.0)
                return l;
            double effBase = addBasalBrain ? brainKetotic + plasmaRate : brainKetotic;
            double lCap = (netInput - maxSynthRate - effBase) / k;
            if (!addBasalBrain && plasmaRate > brainKetotic + k * lCap)
                lCap = maxL;
            double targetCap = System.Math.Clamp(lCap, l, maxL);
            double tCap = (targetCap - l) / maxSynthRate;
            if (rem <= tCap)
                return System.Math.Clamp(l + maxSynthRate * rem, 0.0, maxL);
            l = targetCap;
            rem -= tCap;
            if (l >= maxL || rem <= 1e-12)
                return System.Math.Clamp(l, 0.0, maxL);
        }

        if (addBasalBrain)
        {
            double a = netInput - plasmaRate - brainKetotic;
            double exp = System.Math.Exp(-k * rem);
            return System.Math.Clamp(l * exp + (a / k) * (1.0 - exp), 0.0, maxL);
        }

        if (plasmaRate >= brainFed)
            return System.Math.Clamp(l + System.Math.Min(maxSynthRate, netInput - plasmaRate) * rem, 0.0, maxL);

        if (plasmaRate <= brainKetotic)
        {
            double a = netInput - brainKetotic;
            double exp = System.Math.Exp(-k * rem);
            return System.Math.Clamp(l * exp + (a / k) * (1.0 - exp), 0.0, maxL);
        }

        double lSwitch = System.Math.Clamp((plasmaRate - brainKetotic) / k, 0.0, maxL);
        double aExp = netInput - brainKetotic;
        double lEq = aExp / k;

        if (l > lSwitch)
        {
            // Exponential regime above lSwitch; check if it crosses downward to lSwitch.
            if (lEq < lSwitch)
            {
                double tCross = -System.Math.Log((lSwitch - lEq) / (l - lEq)) / k;
                if (rem <= tCross)
                {
                    double exp = System.Math.Exp(-k * rem);
                    return System.Math.Clamp(l * exp + lEq * (1.0 - exp), 0.0, maxL);
                }
                l = lSwitch;
                rem -= tCross;
                return System.Math.Clamp(l + (netInput - plasmaRate) * rem, 0.0, maxL);
            }
            double expAll = System.Math.Exp(-k * rem);
            return System.Math.Clamp(l * expAll + lEq * (1.0 - expAll), 0.0, maxL);
        }

        // Linear regime at or below lSwitch; check if netInput > plasmaRate lifts it above lSwitch.
        double linSlope = System.Math.Min(maxSynthRate, netInput - plasmaRate);
        if (linSlope > 0.0)
        {
            double tCross = (lSwitch - l) / linSlope;
            if (rem <= tCross)
                return System.Math.Clamp(l + linSlope * rem, 0.0, maxL);
            l = lSwitch;
            rem -= tCross;
            double exp = System.Math.Exp(-k * rem);
            return System.Math.Clamp(l * exp + lEq * (1.0 - exp), 0.0, maxL);
        }
        return System.Math.Clamp(l + linSlope * rem, 0.0, maxL);
    }

    /// <summary>Convenience combined step for callers that do not pre-absorb stomach macros.</summary>
    public NutritionStepResult Step(
        PowerW BaseMetabolicWatts,
        PowerW ActivityEffortWatts,
        EnergyKcal MuscleGlycogenNetChangeKcal,
        Fraction PlasmaChoBurnedG,
        bool AmbientFed,
        WorldHours ElapsedWorldHours)
    {
        StomachAbsorption Abs = AbsorbStomach(ActivityEffortWatts, Energy.Vo2maxWatts, ElapsedWorldHours);
        EnergyKcal GrossRefill = MuscleGlycogenNetChangeKcal > EnergyKcal.Zero
            ? MuscleGlycogenNetChangeKcal : EnergyKcal.Zero;
        double TotalH = ElapsedWorldHours.Hours().ToDisplayDouble();
        double EmptyFrac = TotalH > 1e-9
            ? System.Math.Clamp(Abs.AbsorbedDurationHours.Hours().ToDisplayDouble() / TotalH, 0.0, 1.0)
            : 0.0;
        Fraction FeedG = PlasmaChoBurnedG * Fraction.Of(EmptyFrac);
        Fraction PostG = PlasmaChoBurnedG * Fraction.Of(1.0 - EmptyFrac);
        EnergyKcal FeedMuscle = MuscleGlycogenNetChangeKcal * Fraction.Of(EmptyFrac);
        EnergyKcal PostMuscle = MuscleGlycogenNetChangeKcal * Fraction.Of(1.0 - EmptyFrac);
        return StepBalance(Abs, BaseMetabolicWatts, FeedMuscle, PostMuscle,
            GrossRefill, Fraction.Zero, Fraction.Zero, FeedG, PostG, Fraction.Zero,
            false, AmbientFed, ElapsedWorldHours);
    }

    public void CopyFrom(NutritionStore Other)
    {
        StomachCarbKcal = Other.StomachCarbKcal;
        StomachFatKcal = Other.StomachFatKcal;
        StomachProteinKcal = Other.StomachProteinKcal;
        LiverGlycogenG = Other.LiverGlycogenG;
        FatMassKg = Other.FatMassKg;
        LeanMassKg = Other.LeanMassKg;
        CumulativeIntakeKcal = Other.CumulativeIntakeKcal;
        CumulativeBurnKcal = Other.CumulativeBurnKcal;
        HoursSinceMeal = Other.HoursSinceMeal;
    }
}

internal readonly record struct StomachAbsorption(
    EnergyKcal CarbKcal,
    EnergyKcal FatKcal,
    EnergyKcal ProteinKcal,
    WorldHours AbsorbedDurationHours,
    WorldHours FastingDurationHours);

internal readonly record struct NutritionStepResult(
    EnergyKcal AbsorbedCarbKcal,
    EnergyKcal AbsorbedTotalKcal,
    VolumeL MetabolicWaterL,
    PowerW ThermicEffectWatts,
    EnergyKcal TotalBurnKcal);
