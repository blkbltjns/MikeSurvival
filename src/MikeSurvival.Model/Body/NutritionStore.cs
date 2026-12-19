namespace MikeSurvival.Model;

/// <summary>
/// Macro-aware stomach digestion, liver glycogen, body fat, and lean mass balance.
/// Internal to the model assembly; exposed to the shell through <see cref="Body"/>
/// and <see cref="BodyStatus"/>. All constants carry source tags ([V] verified,
/// [D] design choice).
/// </summary>
internal sealed class NutritionStore
{
    // --- physiological constants
    /// <summary>[V] Starting adipose mass for an 80 kg fit adult male (15% body fat).</summary>
    public static readonly MassKg BaselineFatMassKg = MassKg.Kg(12.0);
    /// <summary>[V] Starting lean body mass (muscle, organs, bone, baseline water): 68 kg.</summary>
    public static readonly MassKg BaselineLeanMassKg = MassKg.Kg(68.0);
    /// <summary>[V] Essential body fat floor (~4% of reference mass; Friedl et al. 1994).</summary>
    public static readonly MassKg EssentialFatMassKg = MassKg.Kg(3.2);
    /// <summary>[V] Survival floor for wet lean mass (~33% lean loss lethal; Henry 1990).</summary>
    public static readonly MassKg MinLeanMassKg = MassKg.Kg(45.0);

    /// <summary>[V] Unified clinical starvation lean-mass thresholds (kg).</summary>
    public static readonly MassKg StrainedLeanMassKg = MassKg.Kg(56.0);
    public static readonly MassKg CriticalLeanMassKg = MassKg.Kg(50.0);
    public static readonly MassKg CollapsedLeanMassKg = MassKg.Kg(46.0);

    /// <summary>[V] Liver glycogen store capacity (g): 100 g = 400 kcal (80-110 g
    /// fed adult, depleted in ~24-48 h fasting; Rothman et al. 1991).</summary>
    public static readonly MassG LiverGlycogenMaxMassG = MassG.G(100.0);
    /// <summary>[V] Body fat mass energy density (kcal/kg): 9,440 (39.5 MJ/kg;
    /// Hall 2008, Int J Obes 32(3):573-576, PMID 17848938).</summary>
    public static readonly Fraction FatKcalPerKg = Fraction.Of(9440.0);
    /// <summary>[V] Lean (fat-free) tissue energy density (kcal/kg): 1,815 (7.6 MJ/kg;
    /// Hall 2008, Int J Obes 32(3):573-576, PMID 17848938).</summary>
    public static readonly Fraction LeanKcalPerKg = Fraction.Of(1815.0);
    /// <summary>[V] Forbes body-composition partitioning constant C (kg): 10.4
    /// (dFFM/dFM = C / FM; Hall 2008, PMID 17848938).</summary>
    public static readonly MassKg ForbesConstantKg = MassKg.Kg(10.4);
    /// <summary>[D] Maximum lean-tissue energy restoration per kcal of absorbed dietary
    /// protein during refeeding: 1.5 kcal lean tissue per kcal protein (wet lean tissue
    /// is ~20% protein by mass / ~1,815 kcal/kg, capping rebuild rate by amino acid supply).</summary>
    public static readonly Fraction ProteinToLeanRestoreCapRatio = Fraction.Of(1.5);
    /// <summary>[V] Maximal fat oxidation rate (MFO) per kg fat-free mass during fasted walking
    /// (mg/kg fat-free mass/min): 7.8 (~0.53 g/min = 31.8 g/h = ~300 kcal/h for 68 kg FFM;
    /// Venables, Achten &amp; Jeukendrup 2005, J Appl Physiol 98(1):160-167, PMID 15333616).</summary>
    public static readonly Fraction MaxFatOxidationMgPerKgLeanMin = Fraction.Of(7.8);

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
    /// <summary>[V] Thermic effect of food (TEF / digestion heat) as a fraction of absorbed calories: 10%.</summary>
    public static readonly Fraction ThermicEffectFrac = Fraction.Of(0.10);
    /// <summary>[V] Metabolic water produced per kcal oxidized: 0.12 mL/kcal
    /// (~250-350 mL/day at rest; Sawka et al. 2005, Nutr Rev, PMID 16028570).</summary>
    public static readonly Fraction MetabolicWaterLPerKcal = Fraction.Of(0.00012);
    /// <summary>[V] Maximum physiological oral liver glycogen refill rate at rest
    /// (g/h): 10.0 (13C-MRS post-exercise/fasting peak ~3.3-10 g/h; Fuchs &amp; Gonzalez 2016,
    /// Casey et al. 2000; full 100 g restoration takes ~10 h).</summary>
    public static readonly Fraction MaxLiverRefillRestGPerHour = Fraction.Of(10.0);
    /// <summary>[V] Maximum liver glycogen refill rate during light walking (&lt; 35% VO2max):
    /// 4.0 g/h (reduced gut blood flow vs seated/sleeping rest).</summary>
    public static readonly Fraction MaxLiverRefillLightWalkGPerHour = Fraction.Of(4.0);
    /// <summary>[D] Physical stomach capacity ceiling (kcal) before refusing more food.</summary>
    public static readonly EnergyKcal StomachCapacityKcal = EnergyKcal.Kcal(Fraction.Of(2500.0));

    /// <summary>Joules per kilocalorie (exact thermochemical kcal = 4,184 J).</summary>
    public static readonly Fraction JoulesPerKcal = Fraction.Of(4184.0);

    // --- state
    public EnergyKcal StomachCarbKcal { get; internal set; } = EnergyKcal.Zero;
    public EnergyKcal StomachFatKcal { get; internal set; } = EnergyKcal.Zero;
    public EnergyKcal StomachProteinKcal { get; internal set; } = EnergyKcal.Zero;

    public MassG LiverGlycogenMassG { get; internal set; } = LiverGlycogenMaxMassG;
    public MassKg FatMassKg { get; internal set; } = BaselineFatMassKg;
    public MassKg LeanMassKg { get; internal set; } = BaselineLeanMassKg;

    public EnergyKcal CumulativeIntakeKcal { get; internal set; } = EnergyKcal.Zero;
    public EnergyKcal CumulativeBurnKcal { get; internal set; } = EnergyKcal.Zero;
    /// <summary>World hours elapsed since the last meal of at least 100 kcal.</summary>
    public WorldHours HoursSinceMeal { get; internal set; } = WorldHours.Zero;

    /// <summary>Total food energy currently in the stomach (all macros).</summary>
    public EnergyKcal FoodOnBoardKcal => StomachCarbKcal + StomachFatKcal + StomachProteinKcal;

    /// <summary>Liver glycogen as a percent of its 100 g full capacity.</summary>
    public GlycogenPct LiverGlycogenPct =>
        GlycogenPct.Pct((Fraction.Of(100.0) * (LiverGlycogenMassG / LiverGlycogenMaxMassG))
            .LimitTo(Fraction.Zero, Fraction.Of(100.0)));

    /// <summary>Digestion heat power (thermic effect of food, TEF) generated by
    /// absorbing <paramref name="absorbedTotalKcal"/> over <paramref name="elapsedWorldHours"/>.</summary>
    internal static PowerW ThermicEffectWattsFor(
        EnergyKcal absorbedTotalKcal, WorldHours elapsedWorldHours)
        => elapsedWorldHours > WorldHours.Zero && absorbedTotalKcal > EnergyKcal.Zero
            ? (absorbedTotalKcal * ThermicEffectFrac).ToJoules() / elapsedWorldHours
            : PowerW.Zero;

    /// <summary>Sets total stomach calories as a balanced 50/30/20 mixed meal.</summary>
    public void SetFoodOnBoardMixed(EnergyKcal totalKcal)
    {
        StomachCarbKcal = EnergyKcal.Zero;
        StomachFatKcal = EnergyKcal.Zero;
        StomachProteinKcal = EnergyKcal.Zero;
        AddMixedMeal(totalKcal);
    }

    /// <summary>Adds a balanced mixed meal (50% carb, 30% fat, 20% protein).</summary>
    public void AddMixedMeal(EnergyKcal totalKcal)
    {
        if (totalKcal <= EnergyKcal.Zero) return;
        AddMacros(
            totalKcal * Fraction.Of(0.50),
            totalKcal * Fraction.Of(0.30),
            totalKcal * Fraction.Of(0.20));
    }

    /// <summary>Adds a macro-specified meal into the stomach.</summary>
    public void AddMacros(EnergyKcal carbKcal, EnergyKcal fatKcal, EnergyKcal proteinKcal)
    {
        if (carbKcal > EnergyKcal.Zero) StomachCarbKcal += carbKcal;
        if (fatKcal > EnergyKcal.Zero) StomachFatKcal += fatKcal;
        if (proteinKcal > EnergyKcal.Zero) StomachProteinKcal += proteinKcal;
        if (FoodOnBoardKcal >= EnergyKcal.Kcal(Fraction.Of(100.0)))
            HoursSinceMeal = WorldHours.Zero;
    }

    /// <summary>Basal metabolic rate scaled to current lean and fat mass using
    /// physiological organ/muscle vs adipose tissue weights (~97% lean, ~3% fat;
    /// Wang et al. 2010).</summary>
    public PowerW BasalWatts(bool sleeping)
    {
        PowerW baseRef = sleeping ? BasalSleepWatts : BasalAwakeWatts;
        Fraction massScale = (Fraction.Of(0.97) * (LeanMassKg / BaselineLeanMassKg)
            + Fraction.Of(0.03) * (FatMassKg / BaselineFatMassKg))
            .LimitTo(Fraction.Of(0.50), Fraction.Of(1.50));
        return baseRef * massScale;
    }

    /// <summary>Empties stomach macros proportionally over one tick (slowed up
    /// to 40% above 70% EffectiveVo2max; Leiper et al. 2001). Returns exact
    /// emptying duration and fasting duration so mid-step emptying never smears
    /// downstream liver or refeeding calculations.</summary>
    public StomachAbsorption AbsorbStomach(PowerW activityEffortWatts,
        PowerW effectiveVo2maxWatts, WorldHours elapsedWorldHours)
    {
        if (elapsedWorldHours <= WorldHours.Zero)
            return new StomachAbsorption(EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero,
                WorldHours.Zero, WorldHours.Zero);

        EnergyKcal stomachTotal = StomachCarbKcal + StomachFatKcal + StomachProteinKcal;
        if (stomachTotal <= EnergyKcal.Zero)
            return new StomachAbsorption(EnergyKcal.Zero, EnergyKcal.Zero, EnergyKcal.Zero,
                WorldHours.Zero, elapsedWorldHours);

        Fraction carbShare = StomachCarbKcal / stomachTotal;
        Fraction fatShare = StomachFatKcal / stomachTotal;
        Fraction protShare = StomachProteinKcal / stomachTotal;

        Fraction invRate = carbShare / GastricCarbKcalPerHour
            + fatShare / GastricFatKcalPerHour
            + protShare / GastricProteinKcalPerHour;
        Fraction rateKcalPerH = invRate > Fraction.Zero ? Fraction.One / invRate : GastricCarbKcalPerHour;

        PowerW vo2W = PowerW.Max(PowerW.W(Fraction.Of(200.0)), effectiveVo2maxWatts);
        Fraction intensity = (activityEffortWatts / vo2W).Limit01();
        Fraction exerciseSlowdown = intensity > Fraction.Of(0.70)
            ? Fraction.One - ((intensity - Fraction.Of(0.70)) / Fraction.Of(0.30)) * Fraction.Of(0.40)
            : Fraction.One;

        Fraction effRateKcalPerH = rateKcalPerH * exerciseSlowdown;
        Fraction hours = elapsedWorldHours.Hours();
        WorldHours emptyDurationH = effRateKcalPerH > Fraction.Zero
            ? WorldHours.Hours(hours.Min(stomachTotal.Kcal() / effRateKcalPerH))
            : WorldHours.Zero;
        EnergyKcal clearedTotal = EnergyKcal.Kcal(
            stomachTotal.Kcal().Min(effRateKcalPerH * hours));
        EnergyKcal absorbedCarb = clearedTotal * carbShare;
        EnergyKcal absorbedFat = clearedTotal * fatShare;
        EnergyKcal absorbedProt = clearedTotal * protShare;

        // Exact duration spent below the 50 kcal fasting threshold within this tick.
        EnergyKcal fastingThresholdKcal = EnergyKcal.Kcal(Fraction.Of(50.0));
        Fraction timeAbove50H = stomachTotal <= fastingThresholdKcal || effRateKcalPerH <= Fraction.Zero
            ? Fraction.Zero
            : hours.Min((stomachTotal - fastingThresholdKcal).Kcal() / effRateKcalPerH);
        WorldHours fastingDurationH = WorldHours.Hours((hours - timeAbove50H).Max(Fraction.Zero));

        StomachCarbKcal = EnergyKcal.Kcal((StomachCarbKcal - absorbedCarb).Kcal().Max(Fraction.Zero));
        StomachFatKcal = EnergyKcal.Kcal((StomachFatKcal - absorbedFat).Kcal().Max(Fraction.Zero));
        StomachProteinKcal = EnergyKcal.Kcal((StomachProteinKcal - absorbedProt).Kcal().Max(Fraction.Zero));
        return new StomachAbsorption(
            absorbedCarb,
            absorbedFat,
            absorbedProt,
            emptyDurationH,
            fastingDurationH);
    }

    /// <summary>Integrates liver glycogen (exact piecewise analytical ODE split at
    /// stomach emptying) and first-law Forbes-Hall fat/lean tissue balance from
    /// already-absorbed stomach macros.</summary>
    public NutritionStepResult StepBalance(
        StomachAbsorption absorbed,
        PowerW baseMetabolicWatts,
        GlycogenTickFlux flux,
        bool activelyExercising,
        bool ambientFed,
        WorldHours elapsedWorldHours,
        bool addBasalBrainToPlasma = false,
        bool lightWalking = false)
    {
        if (elapsedWorldHours <= WorldHours.Zero)
            return new NutritionStepResult(VolumeL.Zero, PowerW.Zero);

        EnergyKcal absorbedTotal = absorbed.CarbKcal + absorbed.FatKcal + absorbed.ProteinKcal;
        EnergyKcal digestionHeatKcal = absorbedTotal * ThermicEffectFrac;
        PowerW digestionHeatW = ThermicEffectWattsFor(absorbedTotal, elapsedWorldHours);

        PowerW totalBurnW = baseMetabolicWatts + digestionHeatW;
        EnergyKcal totalBurnKcal = (totalBurnW * elapsedWorldHours).ToKcal();
        VolumeL metabolicWaterL = VolumeL.L(totalBurnKcal.Kcal() * MetabolicWaterLPerKcal);

        CumulativeIntakeKcal += absorbedTotal;
        CumulativeBurnKcal += totalBurnKcal;

        if (ambientFed)
        {
            HoursSinceMeal = WorldHours.Zero;
            if (LiverGlycogenMassG < LiverGlycogenMaxMassG)
            {
                MassG refilledG = MassG.FromClamped(
                    LiverGlycogenMassG.Grams() + Fraction.Of(15.0) * elapsedWorldHours.Hours());
                LiverGlycogenMassG = MassG.Min(LiverGlycogenMaxMassG, refilledG);
            }
            return new NutritionStepResult(
                metabolicWaterL,
                digestionHeatW);
        }

        // Advance fasting timer strictly by the exact post-50-kcal duration in this tick.
        if (absorbed.FastingDurationHours > WorldHours.Zero)
            HoursSinceMeal += absorbed.FastingDurationHours;

        WorldHours emptyH = WorldHours.Hours(
            absorbed.AbsorbedDurationHours.Hours().LimitTo(Fraction.Zero, elapsedWorldHours.Hours()));
        WorldHours postH = WorldHours.Hours((elapsedWorldHours.Hours() - emptyH.Hours()).Max(Fraction.Zero));

        MassG liverBefore = LiverGlycogenMassG;
        var (liverAfterFeed, finalLiver) = StepLiverGlycogen(
            liverBefore, absorbed, flux, emptyH, postH,
            activelyExercising, addBasalBrainToPlasma, lightWalking);
        LiverGlycogenMassG = finalLiver;

        // First-law tissue energy balance split at emptyH with exact per-segment muscle
        // glycogen deltas so fat vs lean Forbes-Hall partitioning is step-size invariant.
        Fraction carbKcalPerG = Energy.CarbKcalPerG;
        EnergyKcal baseBurnKcal = (baseMetabolicWatts * elapsedWorldHours).ToKcal();
        if (emptyH > WorldHours.Zero && postH > WorldHours.Zero)
        {
            Fraction feedFrac = emptyH / elapsedWorldHours;
            EnergyKcal feedBurnKcal = baseBurnKcal * feedFrac + digestionHeatKcal;
            EnergyKcal postBurnKcal = baseBurnKcal * (Fraction.One - feedFrac);
            EnergyKcal feedLiverNetKcal = EnergyKcal.Kcal(
                (liverAfterFeed.Grams() - liverBefore.Grams()) * carbKcalPerG);
            EnergyKcal postLiverNetKcal = EnergyKcal.Kcal(
                (finalLiver.Grams() - liverAfterFeed.Grams()) * carbKcalPerG);
            ApplyTissueBalance(
                absorbedTotal - feedBurnKcal - flux.FeedMuscleNetChangeKcal - feedLiverNetKcal,
                absorbed.ProteinKcal, emptyH);
            ApplyTissueBalance(
                EnergyKcal.Zero - postBurnKcal - flux.PostMuscleNetChangeKcal - postLiverNetKcal,
                EnergyKcal.Zero, postH);
        }
        else
        {
            EnergyKcal liverNetKcal = EnergyKcal.Kcal(
                (finalLiver.Grams() - liverBefore.Grams()) * carbKcalPerG);
            ApplyTissueBalance(
                absorbedTotal - totalBurnKcal
                    - (flux.FeedMuscleNetChangeKcal + flux.PostMuscleNetChangeKcal) - liverNetKcal,
                absorbed.ProteinKcal, elapsedWorldHours);
        }

        return new NutritionStepResult(
            metabolicWaterL,
            digestionHeatW);
    }

    /// <summary>Exact piecewise analytical liver glycogen ODE, split at stomach emptying
    /// time <paramref name="emptyH"/>. Exogenous plasma carbohydrate offsets
    /// max(brain(L), rawPlasmaRate) directly without double-billing basal brain glucose,
    /// and dietary protein/glycerol gluconeogenesis (GNG) engages only once liver falls
    /// to or below the 65 g ceiling (solved at exact crossing time).</summary>
    private (MassG LiverAfterFeed, MassG FinalLiver) StepLiverGlycogen(
        MassG liverBefore,
        StomachAbsorption absorbed,
        GlycogenTickFlux flux,
        WorldHours emptyH,
        WorldHours postH,
        bool activelyExercising,
        bool addBasalBrainToPlasma,
        bool lightWalking)
    {
        Fraction carbKcalPerG = Energy.CarbKcalPerG;
        MassG carbFundedRefillG = MassG.FromClamped(
            flux.CarbFundedMuscleRefillKcal.Kcal() / carbKcalPerG);
        MassG remDietaryCarbG = MassG.FromClamped(
            absorbed.CarbKcal.Kcal() / carbKcalPerG - flux.ExogenousCarbUsedInBurnG.Grams());
        MassG carbLeftForLiverG = MassG.FromClamped(
            remDietaryCarbG.Grams() - carbFundedRefillG.Grams());
        MassG exoPlasmaG = MassG.Max(MassG.Zero, flux.ExogenousCarbForPlasmaFeedG);

        // Dietary protein + glycerol liver gluconeogenesis (GNG; Nuttall et al. 2008;
        // Bisschop et al. 2000; Cahill 1970): ~0.50 g glucose/g protein (minus grams
        // already used for muscle GNG) + ~0.10 g/g fat, capped at 6.0 g/h and 65 g liver.
        MassG rawDietaryProteinToGlucoseG = MassG.FromClamped(
            ((absorbed.ProteinKcal.Kcal() / Fraction.Of(4.0)) * Fraction.Of(0.50)
                - flux.MuscleProteinToGlucoseUsedG.Grams()).Max(Fraction.Zero)
            + (absorbed.FatKcal.Kcal() / Fraction.Of(9.0)) * Fraction.Of(0.10));
        MassG dietaryProteinToGlucoseG = emptyH > WorldHours.Zero
            ? MassG.Min(rawDietaryProteinToGlucoseG, MassG.FromClamped(Fraction.Of(6.0) * emptyH.Hours()))
            : MassG.Zero;

        Fraction kPerH = (BrainGlucoseFedGPerHour - BrainGlucoseKetoticGPerHour)
            / LiverGlycogenMaxMassG.Grams(); // 0.033 /h
        MassG proteinToGlucoseLiverCapG = MassG.G(65.0);
        Fraction maxRefillGPerH = activelyExercising
            ? Fraction.Zero
            : lightWalking
                ? MaxLiverRefillLightWalkGPerHour
                : MaxLiverRefillRestGPerHour;

        MassG nextLiver = liverBefore;
        MassG liverAfterFeed = liverBefore;
        if (emptyH > WorldHours.Zero)
        {
            Fraction carbRateGPerH = (carbLeftForLiverG + exoPlasmaG).Grams() / emptyH.Hours();
            Fraction proteinToGlucoseRateGPerH = dietaryProteinToGlucoseG.Grams() / emptyH.Hours();
            Fraction plasmaFeedRateGPerH = flux.RawPlasmaFeedG.Grams() / emptyH.Hours();

            MassG afterCarb = IntegrateLiverExact(nextLiver, carbRateGPerH, plasmaFeedRateGPerH,
                BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour, kPerH,
                LiverGlycogenMaxMassG, emptyH, addBasalBrainToPlasma, maxRefillGPerH);
            MassG afterFeed = afterCarb;
            if (proteinToGlucoseRateGPerH > Fraction.Zero)
            {
                if (nextLiver <= proteinToGlucoseLiverCapG)
                {
                    MassG withProteinToGlucose = IntegrateLiverExact(
                        nextLiver, carbRateGPerH + proteinToGlucoseRateGPerH,
                        plasmaFeedRateGPerH, BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour,
                        kPerH, LiverGlycogenMaxMassG, emptyH, addBasalBrainToPlasma, maxRefillGPerH);
                    if (withProteinToGlucose <= proteinToGlucoseLiverCapG)
                    {
                        afterFeed = withProteinToGlucose;
                    }
                    else
                    {
                        // Solve exact upward crossing time through 65 g so gluconeogenesis turns off
                        // strictly above 65 g while dietary carb continues lifting above 65 g.
                        afterFeed = SolveCrossing65H(
                            nextLiver, carbRateGPerH + proteinToGlucoseRateGPerH, carbRateGPerH,
                            plasmaFeedRateGPerH, kPerH, proteinToGlucoseLiverCapG, emptyH,
                            addBasalBrainToPlasma, maxRefillGPerH, upward: true);
                    }
                }
                else if (afterCarb < proteinToGlucoseLiverCapG)
                {
                    // Solve exact downward crossing time through 65 g so gluconeogenesis turns on
                    // strictly below 65 g.
                    afterFeed = SolveCrossing65H(
                        nextLiver, carbRateGPerH, carbRateGPerH + proteinToGlucoseRateGPerH,
                        plasmaFeedRateGPerH, kPerH, proteinToGlucoseLiverCapG, emptyH,
                        addBasalBrainToPlasma, maxRefillGPerH, upward: false);
                }
            }
            nextLiver = activelyExercising ? MassG.Min(nextLiver, afterFeed) : afterFeed;
            liverAfterFeed = nextLiver;
        }
        if (postH > WorldHours.Zero)
        {
            Fraction plasmaPostRateGPerH = flux.RawPlasmaPostG.Grams() / postH.Hours();
            MassG afterPost = IntegrateLiverExact(nextLiver, Fraction.Zero, plasmaPostRateGPerH,
                BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour, kPerH,
                LiverGlycogenMaxMassG, postH, addBasalBrainToPlasma, maxRefillGPerH);
            nextLiver = activelyExercising ? MassG.Min(nextLiver, afterPost) : afterPost;
        }

        return (liverAfterFeed, nextLiver.LimitTo(MassG.Zero, LiverGlycogenMaxMassG));
    }

    private void ApplyTissueBalance(EnergyKcal tissueNetKcal, EnergyKcal absorbedProteinKcal,
        WorldHours segmentHours)
    {
        if (segmentHours <= WorldHours.Zero || tissueNetKcal.Kcal().Abs() <= Fraction.Zero) return;
        Fraction fatKg = FatMassKg.Kg();
        Fraction leanKg = LeanMassKg.Kg();
        Fraction leanTerm = ForbesConstantKg.Kg() * LeanKcalPerKg;
        Fraction fatTerm = fatKg * FatKcalPerKg;
        Fraction forbesFatShare = fatTerm / (leanTerm + fatTerm);

        if (tissueNetKcal < EnergyKcal.Zero)
        {
            EnergyKcal deficitKcal = EnergyKcal.Zero - tissueNetKcal;
            Fraction essentialFatKg = EssentialFatMassKg.Kg();
            Fraction baselineFatKg = BaselineFatMassKg.Kg();
            Fraction minLeanKg = MinLeanMassKg.Kg();
            // Smooth taper to 0 at EssentialFatMassKg (no step discontinuity at 3.200 kg).
            Fraction reserveFrac = ((fatKg - essentialFatKg) / (baselineFatKg - essentialFatKg)).Limit01();
            Fraction maxFatBurnScale = reserveFrac.Sqrt();
            Fraction maxFatBurnGPerH = leanKg * MaxFatOxidationMgPerKgLeanMin
                * Fraction.Of(60.0) / Fraction.Of(1000.0) * maxFatBurnScale;
            Fraction maxFatBurnKcalPerH = maxFatBurnGPerH * (FatKcalPerKg / Fraction.Of(1000.0));
            EnergyKcal maxFatBurnKcal = EnergyKcal.Kcal(
                (maxFatBurnKcalPerH * segmentHours.Hours())
                    .Min((fatKg - essentialFatKg).Max(Fraction.Zero) * FatKcalPerKg));

            EnergyKcal fatBurnKcal = EnergyKcal.Kcal(
                (deficitKcal * forbesFatShare).Kcal().Min(maxFatBurnKcal.Kcal()));
            EnergyKcal leanBurnKcal = EnergyKcal.Kcal(
                (deficitKcal - fatBurnKcal).Kcal().Max(Fraction.Zero));

            FatMassKg = MassKg.Kg(
                (fatKg - fatBurnKcal.Kcal() / FatKcalPerKg).Max(essentialFatKg));
            LeanMassKg = MassKg.Kg(
                (leanKg - leanBurnKcal.Kcal() / LeanKcalPerKg).Max(minLeanKg));
        }
        else if (tissueNetKcal > EnergyKcal.Zero)
        {
            // Symmetric Forbes-Hall refeeding: when lean mass is below baseline and dietary
            // protein is present, route the Forbes lean share back into lean tissue up to baseline.
            Fraction baseLeanKg = BaselineLeanMassKg.Kg();
            EnergyKcal leanGainKcal = EnergyKcal.Zero;
            if (LeanMassKg < BaselineLeanMassKg && absorbedProteinKcal > EnergyKcal.Zero)
            {
                EnergyKcal maxLeanRestoreKcal = EnergyKcal.Kcal((baseLeanKg - leanKg) * LeanKcalPerKg);
                EnergyKcal proteinCapKcal = absorbedProteinKcal * ProteinToLeanRestoreCapRatio;
                EnergyKcal forbesLeanKcal = tissueNetKcal * (Fraction.One - forbesFatShare);
                leanGainKcal = EnergyKcal.Kcal(
                    forbesLeanKcal.Kcal().Min(maxLeanRestoreKcal.Kcal().Min(proteinCapKcal.Kcal())));
            }
            EnergyKcal fatGainKcal = EnergyKcal.Kcal(
                (tissueNetKcal - leanGainKcal).Kcal().Max(Fraction.Zero));
            LeanMassKg = MassKg.Kg(
                (leanKg + leanGainKcal.Kcal() / LeanKcalPerKg).Min(baseLeanKg));
            FatMassKg = MassKg.Kg(fatKg + fatGainKcal.Kcal() / FatKcalPerKg);
        }
    }

    private static MassG SolveCrossing65H(
        MassG startL, Fraction preCrossRate, Fraction postCrossRate, Fraction plasmaFeedRate,
        Fraction k, MassG capG, WorldHours emptyH, bool addBasalBrain, Fraction maxRefillRate,
        bool upward)
    {
        Fraction loT = Fraction.Zero, hiT = emptyH.Hours();
        for (int i = 0; i < 24; i++)
        {
            Fraction midT = Fraction.Of(0.5) * (loT + hiT);
            MassG val = IntegrateLiverExact(startL, preCrossRate, plasmaFeedRate,
                BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour, k,
                LiverGlycogenMaxMassG, WorldHours.Hours(midT), addBasalBrain, maxRefillRate);
            if (upward ? val < capG : val > capG) loT = midT;
            else hiT = midT;
        }
        WorldHours postCrossH = WorldHours.Hours((emptyH.Hours() - hiT).Max(Fraction.Zero));
        MassG post = IntegrateLiverExact(capG, postCrossRate, plasmaFeedRate,
            BrainGlucoseKetoticGPerHour, BrainGlucoseFedGPerHour, k,
            LiverGlycogenMaxMassG, postCrossH, addBasalBrain, maxRefillRate);
        return upward ? MassG.Max(capG, post) : MassG.Min(post, capG);
    }

    /// <summary>Exact analytical piecewise solution to dL/dt = min(maxRefillRate, netInput - drain(L)),
    /// where drain(L) is either max(brainKetotic + k*L, plasmaRate) during gross exercise or
    /// (brainKetotic + k*L) + plasmaRate during net resting shivering, invariant across tick sizes.</summary>
    private static MassG IntegrateLiverExact(MassG startL, Fraction netInput, Fraction plasmaRate,
        Fraction brainKetotic, Fraction brainFed, Fraction k, MassG maxL, WorldHours duration,
        bool addBasalBrain = false, Fraction? maxRefillRateOpt = null)
    {
        Fraction maxRefillRate = maxRefillRateOpt ?? MaxLiverRefillRestGPerHour;
        Fraction maxG = maxL.Grams();
        Fraction l = startL.Grams().LimitTo(Fraction.Zero, maxG);
        if (duration <= WorldHours.Zero) return MassG.FromClamped(l);

        MassG ExpStep(Fraction startG, Fraction eqG, Fraction dtH)
        {
            Fraction exp = (-(k * dtH)).Exp();
            return MassG.FromClamped((startG * exp + eqG * (Fraction.One - exp)).LimitTo(Fraction.Zero, maxG));
        }

        MassG LinStep(Fraction startG, Fraction slope, Fraction dtH)
            => MassG.FromClamped((startG + slope * dtH).LimitTo(Fraction.Zero, maxG));

        Fraction rem = duration.Hours();
        // If starting in the synthesis-rate-capped regime (netInput - drain(l) > maxRefillRate),
        // integrate linearly at maxRefillRate until drain(L) rises enough to exit the cap
        // (at lCap = (netInput - maxRefillRate - brainBase) / k), guaranteeing exact step-size invariance.
        Fraction drainAtL = addBasalBrain
            ? (brainKetotic + k * l) + plasmaRate
            : (brainKetotic + k * l).Max(plasmaRate);
        if (netInput - drainAtL > maxRefillRate)
        {
            if (maxRefillRate <= Fraction.Zero)
                return MassG.FromClamped(l);
            Fraction effBase = addBasalBrain ? brainKetotic + plasmaRate : brainKetotic;
            Fraction lCap = (netInput - maxRefillRate - effBase) / k;
            Fraction targetCap = lCap.LimitTo(l, maxG);
            Fraction tCap = (targetCap - l) / maxRefillRate;
            if (rem <= tCap)
                return LinStep(l, maxRefillRate, rem);
            l = targetCap;
            rem -= tCap;
            if (l >= maxG || rem <= Fraction.Zero)
                return MassG.FromClamped(l.LimitTo(Fraction.Zero, maxG));
        }

        if (addBasalBrain)
            return ExpStep(l, (netInput - plasmaRate - brainKetotic) / k, rem);

        if (plasmaRate >= brainFed)
            return LinStep(l, maxRefillRate.Min(netInput - plasmaRate), rem);

        if (plasmaRate <= brainKetotic)
            return ExpStep(l, (netInput - brainKetotic) / k, rem);

        Fraction lSwitch = ((plasmaRate - brainKetotic) / k).LimitTo(Fraction.Zero, maxG);
        Fraction lEq = (netInput - brainKetotic) / k;

        if (l > lSwitch)
        {
            // Exponential regime above lSwitch; check if it crosses downward to lSwitch.
            if (lEq < lSwitch)
            {
                Fraction tCross = -((lSwitch - lEq) / (l - lEq)).Log() / k;
                if (rem <= tCross)
                    return ExpStep(l, lEq, rem);
                return LinStep(lSwitch, netInput - plasmaRate, rem - tCross);
            }
            return ExpStep(l, lEq, rem);
        }

        // Linear regime at or below lSwitch; check if netInput > plasmaRate lifts it above lSwitch.
        Fraction linSlope = maxRefillRate.Min(netInput - plasmaRate);
        if (linSlope > Fraction.Zero)
        {
            Fraction tCross = (lSwitch - l) / linSlope;
            if (rem <= tCross)
                return LinStep(l, linSlope, rem);
            return ExpStep(lSwitch, lEq, rem - tCross);
        }
        return LinStep(l, linSlope, rem);
    }

    public void CopyFrom(NutritionStore other)
    {
        StomachCarbKcal = other.StomachCarbKcal;
        StomachFatKcal = other.StomachFatKcal;
        StomachProteinKcal = other.StomachProteinKcal;
        LiverGlycogenMassG = other.LiverGlycogenMassG;
        FatMassKg = other.FatMassKg;
        LeanMassKg = other.LeanMassKg;
        CumulativeIntakeKcal = other.CumulativeIntakeKcal;
        CumulativeBurnKcal = other.CumulativeBurnKcal;
        HoursSinceMeal = other.HoursSinceMeal;
    }
}

internal readonly record struct StomachAbsorption(
    EnergyKcal CarbKcal,
    EnergyKcal FatKcal,
    EnergyKcal ProteinKcal,
    WorldHours AbsorbedDurationHours,
    WorldHours FastingDurationHours);

internal readonly record struct GlycogenTickFlux(
    EnergyKcal FeedMuscleNetChangeKcal,
    EnergyKcal PostMuscleNetChangeKcal,
    EnergyKcal CarbFundedMuscleRefillKcal,
    MassG ExogenousCarbUsedInBurnG,
    MassG ExogenousCarbForPlasmaFeedG,
    MassG RawPlasmaFeedG,
    MassG RawPlasmaPostG,
    MassG MuscleProteinToGlucoseUsedG);

internal readonly record struct NutritionStepResult(
    VolumeL MetabolicWaterL,
    PowerW ThermicEffectWatts);
