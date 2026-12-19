namespace MikeSurvival.Model.Tests;

/// <summary>
/// Verification suite for food/digestion/energy balance, Gagge two-node
/// thermoregulation and clothing, fluid/sodium hydration,
/// and heart-rate / breathing / tunnel-vision readouts.
/// </summary>
public class VitalsSubsystemsTests
{
    [Fact]
    public void EnergyConservationHoldsAcrossEatingWalkingAndSleeping()
    {
        var body = new Body();
        double initialStoredKcal = StoredEnergyKcal(body.State);

        body.Perform(new Eat(EnergyKcal.Kcal(800.0)));
        body.Perform(new Drink(VolumeL.L(0.6)));

        // Walk 3 hours, rest 3 hours, eat 800 kcal, sleep 8 hours.
        var walk = new Walk(TestValues.Mps(1.3), GradePct.Pct(0.0), LoadKg.Zero);
        BodyTestHelpers.StepMinutesWithClock(body, walk, h => BodyTestHelpers.SurvivalContext(hourOfDay: h), 8.0, 180);
        BodyTestHelpers.StepMinutesWithClock(body, new Stand(), h => BodyTestHelpers.SurvivalContext(hourOfDay: h), 11.0, 180);

        body.Perform(new Eat(EnergyKcal.Kcal(800.0)));
        BodyTestHelpers.StepMinutesWithClock(body, new Stand(), h => BodyTestHelpers.SurvivalContext(sleeping: true, hourOfDay: h), 22.0, 480);

        double finalStoredKcal = StoredEnergyKcal(body.State);
        double intakeKcal = body.State.Nutrition.CumulativeIntakeKcal.Kcal().ToDisplayDouble();
        double burnKcal = body.State.Nutrition.CumulativeBurnKcal.Kcal().ToDisplayDouble();

        double netEnergyKcal = intakeKcal - burnKcal;
        double storedDeltaKcal = finalStoredKcal - initialStoredKcal;

        Assert.True(intakeKcal > 1590.0 && intakeKcal <= 1600.1,
            $"Expected both 800 kcal meals to clear, got {intakeKcal:0.0} kcal.");
        Assert.InRange(Math.Abs(netEnergyKcal - storedDeltaKcal), 0.0, 2.0);
    }

    /// <summary>Verifies 48-hour fast liver depletion (Rothman et al. 1991) and fat/lean partitioning (Forbes-Hall, Hall 2008; Cahill 2006).</summary>
    [Fact]
    public void MultiDayFastDepletesLiverGlycogenAndPartitionsFatAndLeanLoss()
    {
        var body = new Body();
        double startFatKg = body.State.Nutrition.FatMassKg.Kg().ToDisplayDouble();
        double startLeanKg = body.State.Nutrition.LeanMassKg.Kg().ToDisplayDouble();

        // 48 hours resting fast with adequate water so dehydration doesn't dominate.
        for (int h = 0; h < 48; h++)
        {
            if (h % 6 == 0)
                body.Perform(new Drink(VolumeL.L(0.45), MassKg.Kg(0.0005)));
            BodyTestHelpers.StepMinutes(body, new Stand(), BodyTestHelpers.SurvivalContext(hourOfDay: 6.0 + h), 60);
        }

        // Rothman et al. 1991: liver glycogen virtually exhausted after 24-48 h total fast.
        Assert.True(body.State.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble() < 5.0,
            $"Liver glycogen should exhaust over 48 h fast, got {body.State.Nutrition.LiverGlycogenMassG}.");

        double fatLostKg = startFatKg - body.State.Nutrition.FatMassKg.Kg().ToDisplayDouble();
        double leanLostKg = startLeanKg - body.State.Nutrition.LeanMassKg.Kg().ToDisplayDouble();
        // Forbes-Hall (Hall 2008) & Cahill (2006) 48 h awake resting fast (~105 W RMR): ~320-390 g fat + ~220-340 g wet lean.
        Assert.InRange(fatLostKg, 0.28, 0.42);
        Assert.InRange(leanLostKg, 0.18, 0.36);

        // Body mass dynamically tracks tissue loss.
        Assert.True(body.State.BodyMassKg.Kg().ToDisplayDouble() < 79.5);
        Assert.NotNull(body.GetStatus().Hunger);
    }

    [Fact]
    public void CarbMealEmptiesFasterThanFatMealAndHardExerciseSlowsDigestion()
    {
        var carbBody = new Body();
        var fatBody = new Body();
        var hardBody = new Body();

        var carbMeal = new EatMeal(EnergyKcal.Kcal(600.0), EnergyKcal.Zero,
            EnergyKcal.Zero, VolumeL.Zero, MassKg.Zero);
        var fatMeal = new EatMeal(EnergyKcal.Zero, EnergyKcal.Kcal(600.0),
            EnergyKcal.Zero, VolumeL.Zero, MassKg.Zero);

        carbBody.Perform(carbMeal);
        fatBody.Perform(fatMeal);
        hardBody.Perform(carbMeal);

        SimContext restCtx = BodyTestHelpers.SurvivalContext();
        var hardWalk = new Walk(TestValues.Mps(2.4), GradePct.Pct(8.0), LoadKg.Zero);

        BodyTestHelpers.StepMinutes(carbBody, new Stand(), restCtx, 60);
        BodyTestHelpers.StepMinutes(fatBody, new Stand(), restCtx, 60);
        BodyTestHelpers.StepMinutes(hardBody, hardWalk, restCtx, 60);

        Assert.True(carbBody.State.FoodOnBoardKcal < fatBody.State.FoodOnBoardKcal,
            $"Carbohydrate meal ({carbBody.State.FoodOnBoardKcal}) should empty faster than fat ({fatBody.State.FoodOnBoardKcal}).");
        Assert.True(carbBody.State.FoodOnBoardKcal < hardBody.State.FoodOnBoardKcal,
            $"Rest digestion ({carbBody.State.FoodOnBoardKcal}) should clear faster than hard uphill work ({hardBody.State.FoodOnBoardKcal}).");

        // Stomach fullness refusal past 2,500 kcal.
        var fullBody = new Body();
        Assert.True(fullBody.Perform(new Eat(EnergyKcal.Kcal(2000.0))).Performed);
        PerformResult overflow = fullBody.Perform(new Eat(EnergyKcal.Kcal(1000.0)));
        Assert.False(overflow.Performed);
    }

    [Fact]
    public void FreezingColdTriggersShiveringBurnsGlycogenAndDropsCoreTemperature()
    {
        var body = new Body();
        body.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(0.55); // light clothes
        body.State.Clothing.WetnessFrac = Fraction.Of(0.75);                   // soaked in freezing wind
        var coldEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(-15.0),
            WindSpeedMps = TestValues.Mps(10.0),
            RelativeHumidityFrac = Fraction.Of(0.70),
        };

        SimContext coldCtx = BodyTestHelpers.SurvivalContext(coldEnv);
        double peakShiverWatts = 0.0;
        for (int m = 0; m < 180; m++)
        {
            body.Perform(new Stand(), coldCtx, WorldHours.Hours(1.0 / 60.0));
            peakShiverWatts = Math.Max(peakShiverWatts,
                body.State.Thermal.LastShiveringWatts.W().ToDisplayDouble());
        }

        Assert.True(peakShiverWatts > 200.0, $"Expected vigorous shivering, peaked at {peakShiverWatts:0.0} W.");
        Assert.True(body.State.Thermal.CoreTempC < ThermalState.MildHypothermiaC,
            $"Expected hypothermia < 35 C in -15 C soaked clothes, got {body.State.Thermal.CoreTempC}.");
        Assert.True(body.State.GlycogenStorePct.Percent().ToDisplayDouble() < 95.0,
            $"Shivering should consume real glycogen, left at {body.State.GlycogenStorePct}.");
        Assert.NotNull(body.GetStatus().ThermalFelt);
    }

    [Fact]
    public void WetWindyRainCoolsFasterThanDryCalmAirAtSameTemperature()
    {
        var dryBody = new Body();
        var wetBody = new Body();
        var dryEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(4.0),
            WindSpeedMps = TestValues.Mps(0.5),
            RelativeHumidityFrac = Fraction.Of(0.50),
            PrecipitationFrac = Fraction.Zero,
        };
        var wetEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(4.0),
            WindSpeedMps = TestValues.Mps(8.0),
            RelativeHumidityFrac = Fraction.Of(0.95),
            PrecipitationFrac = Fraction.Of(0.90),
        };

        BodyTestHelpers.StepMinutes(dryBody, new Stand(), BodyTestHelpers.SurvivalContext(dryEnv), 120);
        BodyTestHelpers.StepMinutes(wetBody, new Stand(), BodyTestHelpers.SurvivalContext(wetEnv), 120);

        Assert.True(wetBody.State.Clothing.WetnessFrac.ToDisplayDouble() > 0.50);
        Assert.True(wetBody.State.Thermal.CoreTempC < dryBody.State.Thermal.CoreTempC,
            $"Wet+windy ({wetBody.State.Thermal.CoreTempC}) should cool more than dry calm ({dryBody.State.Thermal.CoreTempC}).");
    }

    [Fact]
    public void HotHumidMarchRaisesCoreTempAndCutsAerobicCeiling()
    {
        var coolBody = new Body();
        var hotBody = new Body();
        hotBody.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(1.60);
        var hotEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(37.0),
            WindSpeedMps = TestValues.Mps(0.5),
            RelativeHumidityFrac = Fraction.Of(0.75),
            SolarRadiationWPerM2 = IrradianceWPerM2.WPerM2(650.0),
        };
        var walk = new Walk(TestValues.Mps(1.5), GradePct.Pct(2.0), LoadKg.Zero);

        BodyTestHelpers.StepMinutes(coolBody, walk, BodyTestHelpers.SurvivalContext(), 90);
        BodyTestHelpers.StepMinutes(hotBody, walk, BodyTestHelpers.SurvivalContext(hotEnv), 90);

        Assert.True(hotBody.State.Thermal.CoreTempC > TempC.C(38.5),
            $"Expected heat strain > 38.5 C, got {hotBody.State.Thermal.CoreTempC}.");
        Assert.True(hotBody.State.CriticalPowerWatts(HourOfDay.Hours(12.0))
            < coolBody.State.CriticalPowerWatts(HourOfDay.Hours(12.0)));
    }

    [Fact]
    public void DrinkRespectsGastricAbsorptionCapAndStomachFullness()
    {
        var body = new Body();
        body.State.Hydration.TotalBodyWaterL = VolumeL.L(46.0);

        Assert.True(body.Perform(new Drink(VolumeL.L(1.0))).Performed);
        PerformResult overflow = body.Perform(new Drink(VolumeL.L(0.5)));
        Assert.False(overflow.Performed);

        // After 30 min at 1.0 L/h cap, ~0.5 L absorbed and ~0.5 L remains in stomach.
        BodyTestHelpers.StepMinutes(body, new Stand(), BodyTestHelpers.SurvivalContext(), 30);

        Assert.InRange(body.State.Hydration.GutWaterL.Liters().ToDisplayDouble(), 0.45, 0.55);
        Assert.True(body.State.Hydration.TotalBodyWaterL > VolumeL.L(46.3));
    }

    [Fact]
    public void PlainWaterDuringHeavySweatingDropsPlasmaSodiumWhileElectrolytesProtectIt()
    {
        var plainBody = new Body();
        var saltBody = new Body();
        var hotEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(34.0),
            WindSpeedMps = TestValues.Mps(1.5),
            RelativeHumidityFrac = Fraction.Of(0.40),
            SolarRadiationWPerM2 = IrradianceWPerM2.WPerM2(400.0),
        };
        SimContext hotCtx = BodyTestHelpers.SurvivalContext(hotEnv);
        var walk = new Walk(TestValues.Mps(1.4), GradePct.Pct(0.0), LoadKg.Zero);

        // 5 hours of hot marching, drinking 0.75 L every hour (plain vs salted 1 g Na/L).
        for (int h = 0; h < 5; h++)
        {
            Assert.True(plainBody.Perform(new Drink(VolumeL.L(0.75))).Performed);
            Assert.True(saltBody.Perform(new Drink(VolumeL.L(0.75), MassKg.Kg(0.00075))).Performed);
            BodyTestHelpers.StepMinutes(plainBody, walk, hotCtx, 60);
            BodyTestHelpers.StepMinutes(saltBody, walk, hotCtx, 60);
        }

        double plainSodiumMmolL = plainBody.State.Hydration.PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble();
        double saltSodiumMmolL = saltBody.State.Hydration.PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble();
        Assert.True(plainSodiumMmolL < 140.0,
            $"Plain water during heavy sweating should dilute plasma sodium strictly below baseline 140.0 mmol/L, got {plainSodiumMmolL:0.00} mmol/L.");
        Assert.InRange(saltSodiumMmolL, 137.0, 143.0);
        Assert.True(plainSodiumMmolL < saltSodiumMmolL,
            $"Plain water ({plainSodiumMmolL:0.00} mmol/L) should dilute sodium below electrolyte water ({saltSodiumMmolL:0.00} mmol/L).");
    }

    [Fact]
    public void HeartRateAndBreathingRespondToEffortHeatAndDehydration()
    {
        var fresh = new Body();
        var dehydratedWarm = new Body();
        dehydratedWarm.State.Hydration.TotalBodyWaterL = VolumeL.L(45.2); // 3.5% body mass loss
        dehydratedWarm.State.Thermal.CoreTempC = TempC.C(38.4);

        SimContext ctx = BodyTestHelpers.SurvivalContext();
        var walk = new Walk(TestValues.Mps(1.4), GradePct.Pct(0.0), LoadKg.Zero);
        BodyTestHelpers.StepMinutes(fresh, walk, ctx, 10);
        BodyTestHelpers.StepMinutes(dehydratedWarm, walk, ctx, 10);

        double freshHeartRateBpm = fresh.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        double strainedHeartRateBpm = dehydratedWarm.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        Assert.InRange(freshHeartRateBpm, 80.0, 125.0);
        Assert.True(strainedHeartRateBpm > freshHeartRateBpm + 15.0,
            $"Heat + dehydration drift should push heart rate well above fresh ({strainedHeartRateBpm:0.0} vs {freshHeartRateBpm:0.0} bpm).");

        // Hard climb (~75% VO2max, clearly above the 65% ventilatory threshold)
        // pushes breathing steeply above 34 breaths/min within 2 minutes.
        var climb = new Walk(TestValues.Mps(1.38), GradePct.Pct(12.0), TestValues.Kg(12.0));
        BodyTestHelpers.StepMinutes(fresh, climb, ctx, 2);

        Assert.True(fresh.State.Cardio.BreathingRateBreathsPerMin > BreathingRatePerMin.BreathsPerMin(34.0),
            $"Hard climb should push breathing past the ventilatory threshold, got {fresh.State.Cardio.BreathingRateBreathsPerMin}.");
    }

    [Fact]
    public void HeartRateRecoveryIsBiExponentialWithSlowSympatheticTailAfterHardMarch()
    {
        var body = new Body();
        SimContext ctx = BodyTestHelpers.SurvivalContext();
        var fastMarch = new Walk(TestValues.Mps(2.1), GradePct.Pct(4.0), TestValues.Kg(10.0));
        // 8 minutes of hard sustained marching builds sympathetic/EPOC cardiac tail.
        BodyTestHelpers.StepMinutes(body, fastMarch, ctx, 8);

        double peakHeartRateBpm = body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        Assert.True(peakHeartRateBpm > 145.0, $"Expected hard march heart rate > 145 bpm, got {peakHeartRateBpm:0.0}.");

        // 1 minute rest: realistic healthy-adult HRR60 drop (~25-45 bpm, NOT 65-80 bpm)
        // and breathing remains elevated rather than collapsing to rest in 60 s.
        double peakBreathingPerMin = body.State.Cardio.BreathingRateBreathsPerMin.BreathsPerMin().ToDisplayDouble();
        body.Perform(new Stand(), ctx, WorldHours.Hours(1.0 / 60.0));
        double heartRateAt1MinBpm = body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        double breathingAt1MinPerMin = body.State.Cardio.BreathingRateBreathsPerMin.BreathsPerMin().ToDisplayDouble();
        Assert.InRange(peakHeartRateBpm - heartRateAt1MinBpm, 20.0, 48.0);
        Assert.True(heartRateAt1MinBpm > 110.0, $"Expected 1-min heart rate still > 110 bpm, got {heartRateAt1MinBpm:0.0}.");
        Assert.True(breathingAt1MinPerMin > 22.0 && breathingAt1MinPerMin < peakBreathingPerMin,
            $"Expected 1-min breathing still elevated (> 22/min) after hard march, got {breathingAt1MinPerMin:0.0} (peak {peakBreathingPerMin:0.0}).");

        // 3 minutes rest total: slow sympathetic withdrawal keeps pulse and breathing elevated.
        BodyTestHelpers.StepMinutes(body, new Stand(), ctx, 2);
        double heartRateAt3MinBpm = body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        double breathingAt3MinPerMin = body.State.Cardio.BreathingRateBreathsPerMin.BreathsPerMin().ToDisplayDouble();
        Assert.True(heartRateAt3MinBpm > 85.0, $"Expected slow sympathetic tail > 85 bpm at 3 min, got {heartRateAt3MinBpm:0.0}.");
        Assert.True(breathingAt3MinPerMin > 18.0, $"Expected EPOC breathing > 18/min at 3 min, got {breathingAt3MinPerMin:0.0}.");

        // 25 minutes rest total: settles back near baseline.
        BodyTestHelpers.StepMinutes(body, new Stand(), ctx, 22);
        double heartRateAt25MinBpm = body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        Assert.True(heartRateAt25MinBpm < heartRateAt3MinBpm - 10.0,
            $"Expected pulse to settle over 25 min ({heartRateAt3MinBpm:0.0} -> {heartRateAt25MinBpm:0.0}).");
        Assert.InRange(heartRateAt25MinBpm, 58.0, 72.0);
    }

    private static double StoredEnergyKcal(BodyState state)
    {
        double muscleGlycogenKcal = state.GlycogenStorePct.Fraction().ToDisplayDouble()
            * Energy.GlycogenStoreMassG.Grams().ToDisplayDouble() * Energy.CarbKcalPerG.ToDisplayDouble();
        double liverGlycogenKcal = state.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble()
            * Energy.CarbKcalPerG.ToDisplayDouble();
        double fatKcal = state.Nutrition.FatMassKg.Kg().ToDisplayDouble()
            * NutritionStore.FatKcalPerKg.ToDisplayDouble();
        double leanKcal = state.Nutrition.LeanMassKg.Kg().ToDisplayDouble()
            * NutritionStore.LeanKcalPerKg.ToDisplayDouble();
        return muscleGlycogenKcal + liverGlycogenKcal + fatKcal + leanKcal;
    }

    [Fact]
    public void StarvationLeanMassLoss_TracksReferenceLeanMassAndAvoidsSpuriousHypernatremia()
    {
        var body = new Body();
        double startLeanKg = body.State.Nutrition.LeanMassKg.Kg().ToDisplayDouble();
        double baselineWaterL = body.State.Hydration.NormalBodyWaterLiters.Liters().ToDisplayDouble();

        // 14-day fasting survival with regular water + trace electrolyte intake so hydration stays adequate.
        for (int h = 0; h < 14 * 24; h++)
        {
            if (h % 6 == 0)
                body.Perform(new Drink(VolumeL.L(0.60), MassKg.Kg(0.0005)));
            SimContext ctx = BodyTestHelpers.SurvivalContext(hourOfDay: 6.0 + h);
            for (int q = 0; q < 4; q++)
                body.Perform(new Stand(), ctx, WorldHours.Hours(0.25));
        }

        double endLeanKg = body.State.Nutrition.LeanMassKg.Kg().ToDisplayDouble();
        double endFatKg = body.State.Nutrition.FatMassKg.Kg().ToDisplayDouble();
        double leanLostKg = startLeanKg - endLeanKg;
        double referenceLeanKg = body.State.Hydration.ReferenceLeanMassKg.Kg().ToDisplayDouble();
        double normalWaterL = body.State.Hydration.NormalBodyWaterLiters.Liters().ToDisplayDouble();
        double totalBodyWaterL = body.State.Hydration.TotalBodyWaterL.Liters().ToDisplayDouble();
        double plasmaSodiumMmolL = body.State.Hydration.PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble();

        Assert.True(leanLostKg > 1.5, $"Expected noticeable lean mass loss > 1.5 kg over 14-day fast, got {leanLostKg:F2} kg.");
        Assert.Equal(endLeanKg, referenceLeanKg, 6);

        double expectedNormalWaterL = HydrationState.BaselineWaterL.Liters().ToDisplayDouble()
            * (endLeanKg / NutritionStore.BaselineLeanMassKg.Kg().ToDisplayDouble());
        Assert.Equal(expectedNormalWaterL, normalWaterL, 5);
        Assert.True(baselineWaterL - normalWaterL > 1.0,
            $"Expected dynamic NormalBodyWaterLiters to drop > 1.0 L with lean loss, dropped {baselineWaterL - normalWaterL:F2} L.");
        Assert.InRange(plasmaSodiumMmolL, 135.0, 145.0);

        // BodyMassKg must not double-count lost intracellular water that is already part of wet LeanMassKg.
        double waterDeltaKg = totalBodyWaterL - normalWaterL;
        double muscleGlycogenDeltaG = (body.State.GlycogenStorePct.Fraction().ToDisplayDouble() - 1.0)
            * Energy.GlycogenStoreMassG.Grams().ToDisplayDouble();
        double liverGlycogenDeltaG = body.State.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble()
            - NutritionStore.LiverGlycogenMaxMassG.Grams().ToDisplayDouble();
        double glycogenBoundMassDeltaKg = (muscleGlycogenDeltaG + liverGlycogenDeltaG) * 4.0 / 1000.0;
        double gutMassKg = body.State.Hydration.GutWaterL.Liters().ToDisplayDouble();
        double expectedBodyMassKg = endFatKg + endLeanKg + waterDeltaKg + glycogenBoundMassDeltaKg + gutMassKg;
        double actualBodyMassKg = body.State.BodyMassKg.Kg().ToDisplayDouble();
        Assert.Equal(expectedBodyMassKg, actualBodyMassKg, 4);

        double doubleCountedBodyMassKg = expectedBodyMassKg - (48.0 / 68.0) * leanLostKg;
        Assert.True(actualBodyMassKg > doubleCountedBodyMassKg + 1.0,
            $"BodyMassKg ({actualBodyMassKg:F2} kg) must not double-count lost lean intracellular water ({doubleCountedBodyMassKg:F2} kg).");
    }

    /// <summary>Verifies body surface area (Du Bois &amp; Du Bois 1916), basal metabolic heat, and shivering scaling for a wasted body.</summary>
    [Fact]
    public void BodySurfaceAreaAndBasalHeat_ScaleProportionallyForWastedBodyAndMatchShivering()
    {
        var baseline = new Body();
        var wasted = new Body();
        wasted.State.Nutrition.LeanMassKg = MassKg.Kg(47.0);
        wasted.State.Nutrition.FatMassKg = MassKg.Kg(8.0);
        wasted.State.Hydration.SyncReferenceMass(wasted.State.Nutrition.LeanMassKg, wasted.State.Nutrition.FatMassKg);
        wasted.State.Hydration.TotalBodyWaterL = wasted.State.Hydration.NormalBodyWaterLiters;
        wasted.State.Hydration.TotalSodiumMmol = wasted.State.Hydration.NormalSodiumMmol;
        wasted.State.RecomputeDynamicMass();

        double wastedMassKg = wasted.State.BodyMassKg.Kg().ToDisplayDouble();
        Assert.InRange(wastedMassKg, 54.5, 55.5);

        double surfaceArea80M2 = ThermalState.SurfaceAreaM2For(baseline.State.BodyMassKg).SquareMeters().ToDisplayDouble();
        double surfaceArea55M2 = ThermalState.SurfaceAreaM2For(wasted.State.BodyMassKg).SquareMeters().ToDisplayDouble();
        double expectedSurfaceAreaRatio = Math.Pow(wastedMassKg / 80.0, 0.425);
        Assert.Equal(expectedSurfaceAreaRatio, surfaceArea55M2 / surfaceArea80M2, 6);
        // Floor guard at 20 kg must prevent sub-20 kg collapse.
        Assert.Equal(
            ThermalState.SurfaceAreaM2For(MassKg.Kg(20.0)).SquareMeters().ToDisplayDouble(),
            ThermalState.SurfaceAreaM2For(MassKg.Kg(10.0)).SquareMeters().ToDisplayDouble(),
            6);

        double basalAwake80Watts = baseline.State.Nutrition.BasalWatts(false).W().ToDisplayDouble();
        double basalAwake55Watts = wasted.State.Nutrition.BasalWatts(false).W().ToDisplayDouble();
        double basalSleep80Watts = baseline.State.Nutrition.BasalWatts(true).W().ToDisplayDouble();
        double basalSleep55Watts = wasted.State.Nutrition.BasalWatts(true).W().ToDisplayDouble();
        double expectedBasalRatio = 0.97 * (47.0 / 68.0) + 0.03 * (8.0 / 12.0);
        Assert.Equal(expectedBasalRatio, basalAwake55Watts / basalAwake80Watts, 6);
        Assert.Equal(expectedBasalRatio, basalSleep55Watts / basalSleep80Watts, 6);
        Assert.True(basalAwake55Watts < basalAwake80Watts * 0.72,
            $"Expected wasted body basal heat ({basalAwake55Watts:F1} W) proportionally below 80 kg ({basalAwake80Watts:F1} W).");

        // At matched core/skin hypothermia above peripheral threshold (29.0 C skin, 35.8 C core),
        // ShiveringWattsNow scales directly with dynamic DuBois surface area.
        baseline.State.Thermal.CoreTempC = TempC.C(35.8);
        baseline.State.Thermal.SkinTempC = TempC.C(29.0);
        wasted.State.Thermal.CoreTempC = TempC.C(35.8);
        wasted.State.Thermal.SkinTempC = TempC.C(29.0);

        double shiver80Watts = baseline.State.Thermal.ShiveringWattsNow(
            false, null, PowerW.Zero, false, baseline.State.BodyMassKg).W().ToDisplayDouble();
        double shiver55Watts = wasted.State.Thermal.ShiveringWattsNow(
            false, null, PowerW.Zero, false, wasted.State.BodyMassKg).W().ToDisplayDouble();
        Assert.True(shiver80Watts > 0.0 && shiver55Watts > 0.0);
        Assert.Equal(surfaceArea55M2 / surfaceArea80M2, shiver55Watts / shiver80Watts, 6);

        // Coupled cold step: wasted body's lower basal heat and surface area produce lower core temperature
        // and lower surface-area-scaled shivering power than the 80 kg body in identical 5 C conditions.
        var coolEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(5.0),
            WindSpeedMps = TestValues.Mps(3.0),
            RelativeHumidityFrac = Fraction.Of(0.50),
        };
        SimContext coolCtx = BodyTestHelpers.SurvivalContext(coolEnv);
        BodyTestHelpers.StepMinutes(baseline, new Stand(), coolCtx, 60);
        BodyTestHelpers.StepMinutes(wasted, new Stand(), coolCtx, 60);

        Assert.True(wasted.State.Thermal.CoreTempC < baseline.State.Thermal.CoreTempC,
            $"Expected lighter wasted body ({wasted.State.Thermal.CoreTempC}) to cool below 80 kg ({baseline.State.Thermal.CoreTempC}).");
        double expectedWastedShiverWatts = wasted.State.Thermal.ShiveringWattsNow(
            wasted.State.IsOutOfFuel, HourOfDay.Hours(12.0), PowerW.Zero, false, wasted.State.BodyMassKg).W().ToDisplayDouble();
        double actualWastedShiverWatts = wasted.State.Thermal.LastShiveringWatts.W().ToDisplayDouble();
        Assert.InRange(actualWastedShiverWatts, expectedWastedShiverWatts - 1.5, expectedWastedShiverWatts + 1.5);
        double unscaled80KgShiverAtWastedTempsWatts = wasted.State.Thermal.ShiveringWattsNow(
            wasted.State.IsOutOfFuel, HourOfDay.Hours(12.0), PowerW.Zero, false, baseline.State.BodyMassKg).W().ToDisplayDouble();
        Assert.True(actualWastedShiverWatts < unscaled80KgShiverAtWastedTempsWatts,
            $"Expected wasted body shivering ({actualWastedShiverWatts:F1} W) < 80 kg shivering at identical core/skin temp ({unscaled80KgShiverAtWastedTempsWatts:F1} W).");
    }

    [Fact]
    public void FoodOnBoardClearsWhenStoreIsFullAndWhileWalking()
    {
        // Eating when glycogen is already full clears food on board over time
        // rather than leaving it stuck forever.
        var fullBody = new Body();
        fullBody.Perform(new Eat(EnergyKcal.Kcal(300.0)));
        fullBody.Perform(new Stand(), BodyTestHelpers.SurvivalContext(), WorldHours.Hours(2.0));
        Assert.Equal(EnergyKcal.Zero, fullBody.State.FoodOnBoardKcal);

        // Eating and then walking also clears the stomach so hunger can return.
        var walkingBody = new Body(new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(30.0),
        });
        walkingBody.Perform(new Eat(EnergyKcal.Kcal(200.0)));
        Assert.Null(walkingBody.GetStatus().Hunger);
        walkingBody.Perform(
            new Walk(TestValues.Mps(1.2), GradePct.Pct(0.0), LoadKg.Zero),
            BodyTestHelpers.SurvivalContext(),
            WorldHours.Hours(1.5));
        Assert.Equal(EnergyKcal.Zero, walkingBody.State.FoodOnBoardKcal);
        Assert.NotNull(walkingBody.GetStatus().Hunger);
    }
}
