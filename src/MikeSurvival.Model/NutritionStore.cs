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
    public static readonly MassG LiverGlycogenMaxMassG = MassG.G(100.0);
    public static readonly Fraction LiverGlycogenMaxG = LiverGlycogenMaxMassG.Grams();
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

    public MassG LiverGlycogenMassG { get; internal set; } = LiverGlycogenMaxMassG;
    public Fraction LiverGlycogenG
    {
        get => LiverGlycogenMassG.Grams();
        internal set => LiverGlycogenMassG = MassG.FromArithmetic(value);
    }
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
        (Fraction.Of(100.0) * (LiverGlycogenMassG / LiverGlycogenMaxMassG))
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
        if (ElapsedWorldHours <= WorldHours.Zero)
            return new StomachAbsorption(EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero,
                WorldHours.Zero, WorldHours.Zero);

        EnergyKcal StomachTotal = StomachCarbKcal + StomachFatKcal + StomachProteinKcal;
        if (StomachTotal <= EnergyKcal.Zero)
            return new StomachAbsorption(EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero,
                WorldHours.Zero, ElapsedWorldHours);

        Fraction CarbShare = StomachCarbKcal / StomachTotal;
        Fraction FatShare = StomachFatKcal / StomachTotal;
        Fraction ProtShare = StomachProteinKcal / StomachTotal;

        Fraction InvRate = CarbShare / GastricCarbKcalPerHour
            + FatShare / GastricFatKcalPerHour
            + ProtShare / GastricProteinKcalPerHour;
        Fraction RateKcalPerH = InvRate > Fraction.Zero ? Fraction.One / InvRate : GastricCarbKcalPerHour;

        PowerW Vo2W = PowerW.Max(PowerW.W(Fraction.Of(200.0)), EffectiveVo2maxWatts);
        Fraction Intensity = (ActivityEffortWatts / Vo2W).Limit01();
        Fraction ExerciseSlowdown = Intensity > Fraction.Of(0.70)
            ? Fraction.One - ((Intensity - Fraction.Of(0.70)) / Fraction.Of(0.30)) * Fraction.Of(0.40)
            : Fraction.One;

        Fraction EffRateKcalPerH = RateKcalPerH * ExerciseSlowdown;
        Fraction Hours = ElapsedWorldHours.Hours();
        WorldHours EmptyDurationH = EffRateKcalPerH > Fraction.Zero
            ? WorldHours.Hours(Hours.Min(StomachTotal.Kcal() / EffRateKcalPerH))
            : WorldHours.Zero;
        EnergyKcal ClearedTotal = EnergyKcal.Kcal(
            StomachTotal.Kcal().Min(EffRateKcalPerH * Hours));
        EnergyKcal AbsorbedCarb = ClearedTotal * CarbShare;
        EnergyKcal AbsorbedFat = ClearedTotal * FatShare;
        EnergyKcal AbsorbedProt = ClearedTotal * ProtShare;

        // Exact duration spent below the 50 kcal fasting threshold within this tick.
        EnergyKcal FastingThresholdKcal = EnergyKcal.Kcal(Fraction.Of(50.0));
        Fraction TimeAbove50H = StomachTotal <= FastingThresholdKcal || EffRateKcalPerH <= Fraction.Zero
            ? Fraction.Zero
            : Hours.Min((StomachTotal - FastingThresholdKcal).Kcal() / EffRateKcalPerH);
        WorldHours FastingDurationH = WorldHours.Hours((Hours - TimeAbove50H).Max(Fraction.Zero));

        StomachCarbKcal = EnergyKcal.Kcal((StomachCarbKcal - AbsorbedCarb).Kcal().Max(Fraction.Zero));
        StomachFatKcal = EnergyKcal.Kcal((StomachFatKcal - AbsorbedFat).Kcal().Max(Fraction.Zero));
        StomachProteinKcal = EnergyKcal.Kcal((StomachProteinKcal - AbsorbedProt).Kcal().Max(Fraction.Zero));
        return new StomachAbsorption(
            AbsorbedCarb,
            AbsorbedFat,
            AbsorbedProt,
            EmptyDurationH,
            FastingDurationH);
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
        MassG ExogenousCarbUsedInBurnG,
        MassG ExoForPlasmaFeedG,
        MassG RawPlasmaFeedG,
        MassG RawPlasmaPostG,
        MassG MuscleProtGngUsedG,
        bool ActivelyExercising,
        bool AmbientFed,
        WorldHours ElapsedWorldHours,
        bool AddBasalBrainToPlasma = false,
        bool LightWalking = false)
    {
        if (ElapsedWorldHours <= WorldHours.Zero)
            return new NutritionStepResult(EnergyKcal.Zero, EnergyKcal.Zero,
                VolumeL.Zero, PowerW.Zero, EnergyKcal.Zero);

        EnergyKcal AbsorbedTotal = Absorbed.CarbKcal + Absorbed.FatKcal + Absorbed.ProteinKcal;
        EnergyKcal TefKcal = AbsorbedTotal * ThermicEffectFrac;
        WorldSeconds ElapsedSec = ElapsedWorldHours.ToWorldSeconds();
        PowerW TefW = PowerW.W(TefKcal.Kcal() * JoulesPerKcal / ElapsedSec.Seconds());

        PowerW TotalBurnW = BaseMetabolicWatts + TefW;
        EnergyKcal TotalBurnKcal = EnergyKcal.Kcal(
            (TotalBurnW * ElapsedSec).J() / JoulesPerKcal);
        VolumeL MetabolicWaterL = VolumeL.L(TotalBurnKcal.Kcal() * MetabolicWaterLPerKcal);

        CumulativeIntakeKcal += AbsorbedTotal;
        CumulativeBurnKcal += TotalBurnKcal;

        if (AmbientFed)
        {
            HoursSinceMeal = WorldHours.Zero;
            if (LiverGlycogenMassG < LiverGlycogenMaxMassG)
            {
                MassG RefilledG = MassG.FromArithmetic(
                    LiverGlycogenMassG.Grams() + Fraction.Of(15.0) * ElapsedWorldHours.Hours());
                LiverGlycogenMassG = MassG.Min(LiverGlycogenMaxMassG, RefilledG);
            }
            return new NutritionStepResult(
                Absorbed.CarbKcal,
                AbsorbedTotal,
                MetabolicWaterL,
                TefW,
                TotalBurnKcal);
        }

        // Advance fasting timer strictly by the exact post-50-kcal duration in this tick.
        if (Absorbed.FastingDurationHours > WorldHours.Zero)
            HoursSinceMeal += Absorbed.FastingDurationHours;

        // 2. Exact piecewise analytical liver glycogen ODE, split at stomach emptying
        // time t_empty. Exogenous plasma CHO offsets max(brain(L), RawPlasmaRate) directly
        // without double-billing basal brain glucose, and dietary GNG engages only once
        // liver falls to or below the 65 g GNG ceiling (solved at exact crossing tCross65).
        Fraction ChoKcalPerG = Fraction.Of(Energy.ChoKcalPerG);
        MassG LiverBefore = LiverGlycogenMassG;
        MassG CarbFundedRefillG = MassG.FromArithmetic(
            (CarbFundedMuscleRefillKcal.Kcal() / ChoKcalPerG).Max(Fraction.Zero));
        MassG RemDietaryCarbG = MassG.FromArithmetic(
            (Absorbed.CarbKcal.Kcal() / ChoKcalPerG - ExogenousCarbUsedInBurnG.Grams()).Max(Fraction.Zero));
        MassG CarbLeftForLiverG = MassG.FromArithmetic(
            (RemDietaryCarbG.Grams() - CarbFundedRefillG.Grams()).Max(Fraction.Zero));
        MassG ExoPlasmaG = MassG.Max(MassG.Zero, ExoForPlasmaFeedG);

        // Dietary protein + glycerol hepatic gluconeogenesis (Nuttall et al. 2008;
        // Bisschop et al. 2000; Cahill 1970): ~0.50 g glucose/g protein (minus grams
        // already used for muscle GNG) + ~0.10 g/g fat, capped at 6.0 g/h and 65 g liver.
        WorldHours EmptyH = WorldHours.Hours(
            Absorbed.AbsorbedDurationHours.Hours().LimitTo(Fraction.Zero, ElapsedWorldHours.Hours()));
        WorldHours PostH = WorldHours.Hours((ElapsedWorldHours.Hours() - EmptyH.Hours()).Max(Fraction.Zero));
        MassG RawDietaryGngG = MassG.FromArithmetic(
            ((Absorbed.ProteinKcal.Kcal() / Fraction.Of(4.0)) * Fraction.Of(0.50) - MuscleProtGngUsedG.Grams())
                .Max(Fraction.Zero)
            + (Absorbed.FatKcal.Kcal() / Fraction.Of(9.0)) * Fraction.Of(0.10));
        MassG DietaryGngG = EmptyH > WorldHours.Zero
            ? MassG.Min(RawDietaryGngG, MassG.FromArithmetic(Fraction.Of(6.0) * EmptyH.Hours()))
            : MassG.Zero;

        Fraction KPerH = (BrainGlucoseFedGPerHour - BrainGlucoseKetoticGPerHour)
            / LiverGlycogenMaxMassG.Grams(); // 0.033 /h
        MassG GngLiverCapG = MassG.G(65.0);
        Fraction MaxSynthGPerH = ActivelyExercising
            ? Fraction.Zero
            : LightWalking
                ? MaxHepaticSynthLightWalkGPerHour
                : MaxHepaticSynthRestGPerHour;

        MassG NextLiver = LiverBefore;
        MassG LiverAfterFeed = LiverBefore;
        if (EmptyH > WorldHours.Zero)
        {
            Fraction CarbRateGPerH = (CarbLeftForLiverG + ExoPlasmaG).Grams() / EmptyH.Hours();
            Fraction GngRateGPerH = DietaryGngG.Grams() / EmptyH.Hours();
            Fraction PlasmaFeedRateGPerH = RawPlasmaFeedG.Grams() / EmptyH.Hours();

            MassG AfterCarb = IntegrateLiverExact(NextLiver, CarbRateGPerH, PlasmaFeedRateGPerH,
                BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour, KPerH,
                LiverGlycogenMaxMassG, EmptyH, AddBasalBrainToPlasma, MaxSynthGPerH);
            MassG AfterFeed = AfterCarb;
            if (GngRateGPerH > Fraction.Zero)
            {
                if (NextLiver <= GngLiverCapG)
                {
                    MassG WithGng = IntegrateLiverExact(NextLiver, CarbRateGPerH + GngRateGPerH,
                        PlasmaFeedRateGPerH, BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour,
                        KPerH, LiverGlycogenMaxMassG, EmptyH, AddBasalBrainToPlasma, MaxSynthGPerH);
                    if (WithGng <= GngLiverCapG)
                    {
                        AfterFeed = WithGng;
                    }
                    else
                    {
                        // Solve exact upward crossing time through 65 g so GNG turns off
                        // strictly above 65 g while dietary carb continues lifting above 65 g
                        // (invariant across 1-min, 1-h, and 10-h ticks).
                        Fraction LoT = Fraction.Zero, HiT = EmptyH.Hours();
                        for (int i = 0; i < 24; i++)
                        {
                            Fraction MidT = Fraction.Of(0.5) * (LoT + HiT);
                            MassG Val = IntegrateLiverExact(NextLiver, CarbRateGPerH + GngRateGPerH,
                                PlasmaFeedRateGPerH, BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour,
                                KPerH, LiverGlycogenMaxMassG, WorldHours.Hours(MidT),
                                AddBasalBrainToPlasma, MaxSynthGPerH);
                            if (Val < GngLiverCapG) LoT = MidT;
                            else HiT = MidT;
                        }
                        WorldHours PostCrossH = WorldHours.Hours((EmptyH.Hours() - HiT).Max(Fraction.Zero));
                        MassG Above65 = IntegrateLiverExact(GngLiverCapG, CarbRateGPerH,
                            PlasmaFeedRateGPerH, BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour,
                            KPerH, LiverGlycogenMaxMassG, PostCrossH,
                            AddBasalBrainToPlasma, MaxSynthGPerH);
                        AfterFeed = MassG.Max(GngLiverCapG, Above65);
                    }
                }
                else if (AfterCarb < GngLiverCapG)
                {
                    // Solve exact downward crossing time through 65 g so GNG turns on
                    // strictly below 65 g (invariant across 1-min, 1-h, and 10-h ticks).
                    Fraction LoT = Fraction.Zero, HiT = EmptyH.Hours();
                    for (int i = 0; i < 24; i++)
                    {
                        Fraction MidT = Fraction.Of(0.5) * (LoT + HiT);
                        MassG Val = IntegrateLiverExact(NextLiver, CarbRateGPerH, PlasmaFeedRateGPerH,
                            BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour, KPerH,
                            LiverGlycogenMaxMassG, WorldHours.Hours(MidT),
                            AddBasalBrainToPlasma, MaxSynthGPerH);
                        if (Val > GngLiverCapG) LoT = MidT;
                        else HiT = MidT;
                    }
                    WorldHours PostCrossH = WorldHours.Hours((EmptyH.Hours() - HiT).Max(Fraction.Zero));
                    MassG WithGng = IntegrateLiverExact(GngLiverCapG, CarbRateGPerH + GngRateGPerH,
                        PlasmaFeedRateGPerH, BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour,
                        KPerH, LiverGlycogenMaxMassG, PostCrossH,
                        AddBasalBrainToPlasma, MaxSynthGPerH);
                    AfterFeed = MassG.Min(WithGng, GngLiverCapG);
                }
            }
            NextLiver = ActivelyExercising ? MassG.Min(NextLiver, AfterFeed) : AfterFeed;
            LiverAfterFeed = NextLiver;
        }
        if (PostH > WorldHours.Zero)
        {
            Fraction InputAfterFeedGPerH = EmptyH <= WorldHours.Zero
                ? (CarbLeftForLiverG + ExoPlasmaG).Grams() / PostH.Hours()
                : Fraction.Zero;
            Fraction PlasmaPostRateGPerH = RawPlasmaPostG.Grams() / PostH.Hours();
            MassG AfterPost = IntegrateLiverExact(NextLiver, InputAfterFeedGPerH, PlasmaPostRateGPerH,
                BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour, KPerH,
                LiverGlycogenMaxMassG, PostH, AddBasalBrainToPlasma, MaxSynthGPerH);
            NextLiver = ActivelyExercising ? MassG.Min(NextLiver, AfterPost) : AfterPost;
        }

        NextLiver = NextLiver.LimitTo(MassG.Zero, LiverGlycogenMaxMassG);
        LiverGlycogenMassG = NextLiver;

        // 3. First-law tissue energy balance split at EmptyH with exact per-segment muscle
        // glycogen deltas so fat vs lean Forbes-Hall partitioning is step-size invariant.
        EnergyKcal BaseBurnKcal = EnergyKcal.Kcal(
            (BaseMetabolicWatts * ElapsedSec).J() / JoulesPerKcal);
        if (EmptyH > WorldHours.Zero && PostH > WorldHours.Zero)
        {
            Fraction FeedFrac = EmptyH / ElapsedWorldHours;
            EnergyKcal FeedBurnKcal = BaseBurnKcal * FeedFrac + TefKcal;
            EnergyKcal PostBurnKcal = BaseBurnKcal * (Fraction.One - FeedFrac);
            EnergyKcal FeedLiverNetKcal = EnergyKcal.Kcal(
                (LiverAfterFeed.Grams() - LiverBefore.Grams()) * ChoKcalPerG);
            EnergyKcal PostLiverNetKcal = EnergyKcal.Kcal(
                (NextLiver.Grams() - LiverAfterFeed.Grams()) * ChoKcalPerG);
            ApplyTissueBalance(
                AbsorbedTotal - FeedBurnKcal - FeedMuscleNetChangeKcal - FeedLiverNetKcal,
                Absorbed.ProteinKcal, EmptyH);
            ApplyTissueBalance(
                EnergyKcal.Zero - PostBurnKcal - PostMuscleNetChangeKcal - PostLiverNetKcal,
                EnergyKcal.Zero, PostH);
        }
        else
        {
            EnergyKcal LiverNetKcal = EnergyKcal.Kcal(
                (NextLiver.Grams() - LiverBefore.Grams()) * ChoKcalPerG);
            ApplyTissueBalance(
                AbsorbedTotal - TotalBurnKcal - (FeedMuscleNetChangeKcal + PostMuscleNetChangeKcal) - LiverNetKcal,
                Absorbed.ProteinKcal, ElapsedWorldHours);
        }

        return new NutritionStepResult(
            Absorbed.CarbKcal,
            AbsorbedTotal,
            MetabolicWaterL,
            TefW,
            TotalBurnKcal);
    }

    private void ApplyTissueBalance(EnergyKcal TissueNetKcal, EnergyKcal AbsorbedProtKcal,
        WorldHours SegmentHours)
    {
        if (SegmentHours <= WorldHours.Zero || TissueNetKcal.Kcal().Abs() <= Fraction.Zero) return;
        Fraction FatKg = FatMassKg.Kg();
        Fraction LeanKg = LeanMassKg.Kg();
        Fraction LeanTerm = ForbesConstantKg * LeanKcalPerKg;
        Fraction FatTerm = FatKg * FatKcalPerKg;
        Fraction ForbesFatShare = FatTerm / (LeanTerm + FatTerm);

        if (TissueNetKcal < EnergyKcal.Zero)
        {
            EnergyKcal DeficitKcal = EnergyKcal.Zero - TissueNetKcal;
            Fraction EssentialFatKg = EssentialFatMassKg.Kg();
            Fraction BaselineFatKg = BaselineFatMassKg.Kg();
            Fraction MinLeanKg = MinLeanMassKg.Kg();
            // Smooth taper to 0 at EssentialFatMassKg (no step discontinuity at 3.200 kg).
            Fraction ReserveFrac = ((FatKg - EssentialFatKg) / (BaselineFatKg - EssentialFatKg)).Limit01();
            Fraction MfoScale = ReserveFrac.Sqrt();
            Fraction MfoGPerH = LeanKg * MaximalFatOxMgPerKgFfmMin
                * Fraction.Of(60.0) / Fraction.Of(1000.0) * MfoScale;
            Fraction MfoKcalPerH = MfoGPerH * (FatKcalPerKg / Fraction.Of(1000.0));
            EnergyKcal MaxFatBurnKcal = EnergyKcal.Kcal(
                (MfoKcalPerH * SegmentHours.Hours())
                    .Min((FatKg - EssentialFatKg).Max(Fraction.Zero) * FatKcalPerKg));

            EnergyKcal FatBurnKcal = EnergyKcal.Kcal(
                (DeficitKcal * ForbesFatShare).Kcal().Min(MaxFatBurnKcal.Kcal()));
            EnergyKcal LeanBurnKcal = EnergyKcal.Kcal(
                (DeficitKcal - FatBurnKcal).Kcal().Max(Fraction.Zero));

            FatMassKg = MassKg.From(Kilogram.Kg(
                (FatKg - FatBurnKcal.Kcal() / FatKcalPerKg).Max(EssentialFatKg)));
            LeanMassKg = MassKg.From(Kilogram.Kg(
                (LeanKg - LeanBurnKcal.Kcal() / LeanKcalPerKg).Max(MinLeanKg)));
        }
        else if (TissueNetKcal > EnergyKcal.Zero)
        {
            // Symmetric Forbes-Hall refeeding: when lean mass is below baseline and dietary
            // protein is present, route the Forbes lean share back into lean tissue up to baseline.
            Fraction BaseLeanKg = BaselineLeanMassKg.Kg();
            EnergyKcal LeanGainKcal = EnergyKcal.Zero;
            if (LeanMassKg < BaselineLeanMassKg && AbsorbedProtKcal > EnergyKcal.Zero)
            {
                EnergyKcal MaxLeanRestoreKcal = EnergyKcal.Kcal((BaseLeanKg - LeanKg) * LeanKcalPerKg);
                EnergyKcal ProtCapKcal = AbsorbedProtKcal * Fraction.Of(1.5);
                EnergyKcal ForbesLeanKcal = TissueNetKcal * (Fraction.One - ForbesFatShare);
                LeanGainKcal = EnergyKcal.Kcal(
                    ForbesLeanKcal.Kcal().Min(MaxLeanRestoreKcal.Kcal().Min(ProtCapKcal.Kcal())));
            }
            EnergyKcal FatGainKcal = EnergyKcal.Kcal(
                (TissueNetKcal - LeanGainKcal).Kcal().Max(Fraction.Zero));
            LeanMassKg = MassKg.From(Kilogram.Kg(
                (LeanKg + LeanGainKcal.Kcal() / LeanKcalPerKg).Min(BaseLeanKg)));
            FatMassKg = MassKg.From(Kilogram.Kg(FatKg + FatGainKcal.Kcal() / FatKcalPerKg));
        }
    }

    /// <summary>Exact analytical piecewise solution to dL/dt = min(maxSynthRate, netInput - drain(L)),
    /// where drain(L) is either max(brainKetotic + k*L, plasmaRate) during gross exercise or
    /// (brainKetotic + k*L) + plasmaRate during net resting shivering, invariant across tick sizes.</summary>
    private static MassG IntegrateLiverExact(MassG startL, Fraction netInput, Fraction plasmaRate,
        Fraction brainKetotic, Fraction brainFed, Fraction k, MassG maxL, WorldHours duration,
        bool addBasalBrain = false, Fraction? maxSynthRateOpt = null)
    {
        Fraction maxSynthRate = maxSynthRateOpt ?? Fraction.Of(10.0);
        Fraction maxG = maxL.Grams();
        Fraction l = startL.Grams().LimitTo(Fraction.Zero, maxG);
        if (duration <= WorldHours.Zero) return MassG.FromArithmetic(l);

        Fraction rem = duration.Hours();
        // If starting in the synthesis-rate-capped regime (netInput - drain(l) > maxSynthRate),
        // integrate linearly at maxSynthRate until drain(L) rises enough to exit the cap
        // (at lCap = (netInput - maxSynthRate - brainBase) / k), guaranteeing exact step-size invariance.
        Fraction drainAtL = addBasalBrain
            ? (brainKetotic + k * l) + plasmaRate
            : (brainKetotic + k * l).Max(plasmaRate);
        if (netInput - drainAtL > maxSynthRate)
        {
            if (maxSynthRate <= Fraction.Zero)
                return MassG.FromArithmetic(l);
            Fraction effBase = addBasalBrain ? brainKetotic + plasmaRate : brainKetotic;
            Fraction lCap = (netInput - maxSynthRate - effBase) / k;
            if (!addBasalBrain && plasmaRate > brainKetotic + k * lCap)
                lCap = maxG;
            Fraction targetCap = lCap.LimitTo(l, maxG);
            Fraction tCap = (targetCap - l) / maxSynthRate;
            if (rem <= tCap)
                return MassG.FromArithmetic((l + maxSynthRate * rem).LimitTo(Fraction.Zero, maxG));
            l = targetCap;
            rem -= tCap;
            if (l >= maxG || rem <= Fraction.Zero)
                return MassG.FromArithmetic(l.LimitTo(Fraction.Zero, maxG));
        }

        if (addBasalBrain)
        {
            Fraction a = netInput - plasmaRate - brainKetotic;
            Fraction exp = (-(k * rem)).Exp();
            return MassG.FromArithmetic((l * exp + (a / k) * (Fraction.One - exp)).LimitTo(Fraction.Zero, maxG));
        }

        if (plasmaRate >= brainFed)
            return MassG.FromArithmetic((l + maxSynthRate.Min(netInput - plasmaRate) * rem).LimitTo(Fraction.Zero, maxG));

        if (plasmaRate <= brainKetotic)
        {
            Fraction a = netInput - brainKetotic;
            Fraction exp = (-(k * rem)).Exp();
            return MassG.FromArithmetic((l * exp + (a / k) * (Fraction.One - exp)).LimitTo(Fraction.Zero, maxG));
        }

        Fraction lSwitch = ((plasmaRate - brainKetotic) / k).LimitTo(Fraction.Zero, maxG);
        Fraction aExp = netInput - brainKetotic;
        Fraction lEq = aExp / k;

        if (l > lSwitch)
        {
            // Exponential regime above lSwitch; check if it crosses downward to lSwitch.
            if (lEq < lSwitch)
            {
                Fraction tCross = -((lSwitch - lEq) / (l - lEq)).Log() / k;
                if (rem <= tCross)
                {
                    Fraction exp = (-(k * rem)).Exp();
                    return MassG.FromArithmetic((l * exp + lEq * (Fraction.One - exp)).LimitTo(Fraction.Zero, maxG));
                }
                l = lSwitch;
                rem -= tCross;
                return MassG.FromArithmetic((l + (netInput - plasmaRate) * rem).LimitTo(Fraction.Zero, maxG));
            }
            Fraction expAll = (-(k * rem)).Exp();
            return MassG.FromArithmetic((l * expAll + lEq * (Fraction.One - expAll)).LimitTo(Fraction.Zero, maxG));
        }

        // Linear regime at or below lSwitch; check if netInput > plasmaRate lifts it above lSwitch.
        Fraction linSlope = maxSynthRate.Min(netInput - plasmaRate);
        if (linSlope > Fraction.Zero)
        {
            Fraction tCross = (lSwitch - l) / linSlope;
            if (rem <= tCross)
                return MassG.FromArithmetic((l + linSlope * rem).LimitTo(Fraction.Zero, maxG));
            l = lSwitch;
            rem -= tCross;
            Fraction exp = (-(k * rem)).Exp();
            return MassG.FromArithmetic((l * exp + lEq * (Fraction.One - exp)).LimitTo(Fraction.Zero, maxG));
        }
        return MassG.FromArithmetic((l + linSlope * rem).LimitTo(Fraction.Zero, maxG));
    }

    /// <summary>Convenience combined step for callers that do not pre-absorb stomach macros.</summary>
    public NutritionStepResult Step(
        PowerW BaseMetabolicWatts,
        PowerW ActivityEffortWatts,
        EnergyKcal MuscleGlycogenNetChangeKcal,
        MassG PlasmaChoBurnedG,
        bool AmbientFed,
        WorldHours ElapsedWorldHours)
    {
        StomachAbsorption Abs = AbsorbStomach(ActivityEffortWatts, Energy.Vo2maxWatts, ElapsedWorldHours);
        EnergyKcal GrossRefill = MuscleGlycogenNetChangeKcal > EnergyKcal.Zero
            ? MuscleGlycogenNetChangeKcal : EnergyKcal.Zero;
        Fraction EmptyFrac = ElapsedWorldHours > WorldHours.Zero
            ? (Abs.AbsorbedDurationHours / ElapsedWorldHours).Limit01()
            : Fraction.Zero;
        MassG FeedG = PlasmaChoBurnedG * EmptyFrac;
        MassG PostG = PlasmaChoBurnedG * (Fraction.One - EmptyFrac);
        EnergyKcal FeedMuscle = MuscleGlycogenNetChangeKcal * EmptyFrac;
        EnergyKcal PostMuscle = MuscleGlycogenNetChangeKcal * (Fraction.One - EmptyFrac);
        return StepBalance(Abs, BaseMetabolicWatts, FeedMuscle, PostMuscle,
            GrossRefill, MassG.Zero, MassG.Zero, FeedG, PostG, MassG.Zero,
            false, AmbientFed, ElapsedWorldHours);
    }

    public void CopyFrom(NutritionStore Other)
    {
        StomachCarbKcal = Other.StomachCarbKcal;
        StomachFatKcal = Other.StomachFatKcal;
        StomachProteinKcal = Other.StomachProteinKcal;
        LiverGlycogenMassG = Other.LiverGlycogenMassG;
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
