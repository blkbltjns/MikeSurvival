namespace MikeSurvival.Model.Tests;

/// <summary>
/// Verification suite for real food/digestion/energy balance, Gagge two-node
/// thermoregulation &amp; clothing, fluid/sodium hydration, and heart-rate /
/// breathing / tunnel-vision readouts.
/// </summary>
public class VitalsSubsystemsTests
{
    private static SimContext SurvivalContext(EnvironmentState? env = null,
        bool sleeping = false, double hour = 12.0) => new()
    {
        FoodFraction = FoodFraction.Fraction(0.0),
        AmbientHydration = false,
        Environment = env ?? EnvironmentState.TemperateDefault,
        Sleeping = sleeping,
        HourOfDay = HourOfDay.Hours(hour),
    };

    [Fact]
    public void EnergyConservationHoldsAcrossEatingWalkingAndSleeping()
    {
        var body = new Body();
        double initialStoredKcal = StoredEnergyKcal(body.State);

        body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(800.0))));
        body.Perform(new Drink(VolumeL.L(0.6)));

        // Walk 3 hours, rest 3 hours, eat 800 kcal, sleep 8 hours.
        var walk = new Walk(SpeedMps.Mps(Fraction.Of(1.3)), GradePct.Pct(0.0), LoadKg.Zero);
        for (int m = 0; m < 180; m++)
            body.Perform(walk, SurvivalContext(hour: 8.0 + m / 60.0), WorldHours.Hours(1.0 / 60.0));
        for (int m = 0; m < 180; m++)
            body.Perform(new Stand(), SurvivalContext(hour: 11.0 + m / 60.0), WorldHours.Hours(1.0 / 60.0));

        body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(800.0))));
        for (int m = 0; m < 480; m++)
            body.Perform(new Stand(), SurvivalContext(sleeping: true, hour: (22.0 + m / 60.0) % 24.0),
                WorldHours.Hours(1.0 / 60.0));

        double finalStoredKcal = StoredEnergyKcal(body.State);
        double intakeKcal = body.State.Nutrition.CumulativeIntakeKcal.Kcal().ToDisplayDouble();
        double burnKcal = body.State.Nutrition.CumulativeBurnKcal.Kcal().ToDisplayDouble();

        double lhs = intakeKcal - burnKcal;
        double rhs = finalStoredKcal - initialStoredKcal;

        Assert.True(intakeKcal > 1590.0 && intakeKcal <= 1600.1,
            $"Expected both 800 kcal meals to clear, got {intakeKcal:0.0} kcal");
        Assert.InRange(Math.Abs(lhs - rhs), 0.0, 2.0);
    }

    [Fact]
    public void MultiDayFastDepletesLiverAndPartitionsFatAndLeanPerForbesHall()
    {
        var body = new Body();
        double startFat = body.State.Nutrition.FatMassKg.Kg().ToDisplayDouble();
        double startLean = body.State.Nutrition.LeanMassKg.Kg().ToDisplayDouble();

        // 48 hours resting fast with adequate water so dehydration doesn't dominate.
        for (int h = 0; h < 48; h++)
        {
            if (h % 6 == 0)
                body.Perform(new Drink(VolumeL.L(0.45), MassKg.From(Kilogram.Create(0.0005))));
            for (int m = 0; m < 60; m++)
                body.Perform(new Stand(), SurvivalContext(hour: (6.0 + h) % 24.0),
                    WorldHours.Hours(1.0 / 60.0));
        }

        // Rothman et al. 1991: liver glycogen virtually exhausted after 24-48 h total fast.
        Assert.True(body.State.Nutrition.LiverGlycogenG.ToDisplayDouble() < 5.0,
            $"Liver glycogen should exhaust over 48 h fast, got {body.State.Nutrition.LiverGlycogenG}");

        double fatLostKg = startFat - body.State.Nutrition.FatMassKg.Kg().ToDisplayDouble();
        double leanLostKg = startLean - body.State.Nutrition.LeanMassKg.Kg().ToDisplayDouble();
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

        var carbMeal = new EatMeal(EnergyKcal.Kcal(Fraction.Of(600.0)), EnergyKcal.Zero,
            EnergyKcal.Zero, VolumeL.Zero, MassKg.Zero);
        var fatMeal = new EatMeal(EnergyKcal.Zero, EnergyKcal.Kcal(Fraction.Of(600.0)),
            EnergyKcal.Zero, VolumeL.Zero, MassKg.Zero);

        carbBody.Perform(carbMeal);
        fatBody.Perform(fatMeal);
        hardBody.Perform(carbMeal);

        var restCtx = SurvivalContext();
        var hardWalk = new Walk(SpeedMps.Mps(Fraction.Of(2.4)), GradePct.Pct(8.0), LoadKg.Zero);

        for (int m = 0; m < 60; m++)
        {
            carbBody.Perform(new Stand(), restCtx, WorldHours.Hours(1.0 / 60.0));
            fatBody.Perform(new Stand(), restCtx, WorldHours.Hours(1.0 / 60.0));
            hardBody.Perform(hardWalk, restCtx, WorldHours.Hours(1.0 / 60.0));
        }

        Assert.True(carbBody.State.FoodOnBoardKcal < fatBody.State.FoodOnBoardKcal,
            $"Carb meal ({carbBody.State.FoodOnBoardKcal}) should empty faster than fat ({fatBody.State.FoodOnBoardKcal})");
        Assert.True(carbBody.State.FoodOnBoardKcal < hardBody.State.FoodOnBoardKcal,
            $"Rest digestion ({carbBody.State.FoodOnBoardKcal}) should clear faster than hard uphill work ({hardBody.State.FoodOnBoardKcal})");

        // Stomach fullness refusal past 2,500 kcal.
        var fullBody = new Body();
        Assert.True(fullBody.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(2000.0)))).Performed);
        PerformResult overflow = fullBody.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(1000.0))));
        Assert.False(overflow.Performed);
    }

    [Fact]
    public void FreezingColdTriggersShiveringBurnsGlycogenAndDropsCoreTemperature()
    {
        var body = new Body();
        body.State.Clothing.DryInsulationClo = Fraction.Of(0.55); // light clothes
        body.State.Clothing.WetnessFrac = Fraction.Of(0.75);      // soaked in freezing wind
        var coldEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(-15.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(10.0)),
            RelativeHumidityFrac = Fraction.Of(0.70),
        };

        double peakShiverW = 0.0;
        for (int m = 0; m < 180; m++)
        {
            body.Perform(new Stand(), SurvivalContext(coldEnv), WorldHours.Hours(1.0 / 60.0));
            peakShiverW = Math.Max(peakShiverW,
                body.State.Thermal.LastShiveringWatts.W().ToDisplayDouble());
        }

        Assert.True(peakShiverW > 200.0, $"Expected vigorous shivering, peaked at {peakShiverW:0.0} W");
        Assert.True(body.State.Thermal.CoreTempC < ThermalState.MildHypothermiaC,
            $"Expected hypothermia < 35 C in -15 C soaked clothes, got {body.State.Thermal.CoreTempC}");
        Assert.True(Num(body.State.GlycogenStorePct) < 95.0,
            $"Shivering should consume real glycogen, left at {body.State.GlycogenStorePct}");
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
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(0.5)),
            RelativeHumidityFrac = Fraction.Of(0.50),
            PrecipitationFrac = Fraction.Zero,
        };
        var wetEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(4.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(8.0)),
            RelativeHumidityFrac = Fraction.Of(0.95),
            PrecipitationFrac = Fraction.Of(0.90),
        };

        for (int m = 0; m < 120; m++)
        {
            dryBody.Perform(new Stand(), SurvivalContext(dryEnv), WorldHours.Hours(1.0 / 60.0));
            wetBody.Perform(new Stand(), SurvivalContext(wetEnv), WorldHours.Hours(1.0 / 60.0));
        }

        Assert.True(wetBody.State.Clothing.WetnessFrac.ToDisplayDouble() > 0.50);
        Assert.True(wetBody.State.Thermal.CoreTempC < dryBody.State.Thermal.CoreTempC,
            $"Wet+windy ({wetBody.State.Thermal.CoreTempC}) should cool more than dry calm ({dryBody.State.Thermal.CoreTempC})");
    }

    [Fact]
    public void SleepingInFreezingColdWakesSurvivorEarly()
    {
        var route = new Route(new List<Stretch>
        {
            new(Meter.Create(1000.0), GradePct.Pct(0.0), "snow"),
        });
        var world = new World(route)
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            AmbientHydration = false,
            Environment = new EnvironmentState
            {
                AmbientTempC = TempC.C(-15.0),
                WindSpeedMps = SpeedMps.Mps(Fraction.Of(6.0)),
            },
        };
        world.Body.State.Clothing.DryInsulationClo = Fraction.Of(0.60);
        world.SetIntent(new SleepingUntil(HourOfDay.Hours(14.0), LoadKg.Zero));

        // 8 world hours at 20x sleep dilation = 1,440 real seconds.
        for (int i = 0; i < 60; i++)
            world.Advance(Second.Create(24.0));

        Assert.IsType<Idling>(world.CurrentActivity);
        Assert.Contains(world.Events, e => e.What.Contains("woke up shivering"));
    }

    [Fact]
    public void HotHumidMarchRaisesCoreTempAndCutsAerobicCeiling()
    {
        var coolBody = new Body();
        var hotBody = new Body();
        hotBody.State.Clothing.DryInsulationClo = Fraction.Of(1.60);
        var hotEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(37.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(0.5)),
            RelativeHumidityFrac = Fraction.Of(0.75),
            SolarRadiationWPerM2 = Fraction.Of(650.0),
        };
        var walk = new Walk(SpeedMps.Mps(Fraction.Of(1.5)), GradePct.Pct(2.0), LoadKg.Zero);

        for (int m = 0; m < 90; m++)
        {
            coolBody.Perform(walk, SurvivalContext(), WorldHours.Hours(1.0 / 60.0));
            hotBody.Perform(walk, SurvivalContext(hotEnv), WorldHours.Hours(1.0 / 60.0));
        }

        Assert.True(hotBody.State.Thermal.CoreTempC > TempC.C(38.5),
            $"Expected heat strain > 38.5 C, got {hotBody.State.Thermal.CoreTempC}");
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
        for (int m = 0; m < 30; m++)
            body.Perform(new Stand(), SurvivalContext(), WorldHours.Hours(1.0 / 60.0));

        Assert.InRange(body.State.Hydration.GutWaterL.Litres().ToDisplayDouble(), 0.45, 0.55);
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
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(1.5)),
            RelativeHumidityFrac = Fraction.Of(0.40),
            SolarRadiationWPerM2 = Fraction.Of(400.0),
        };
        var walk = new Walk(SpeedMps.Mps(Fraction.Of(1.4)), GradePct.Pct(0.0), LoadKg.Zero);

        // 5 hours of hot marching, drinking 0.7 L every hour (plain vs salted 1 g Na/L).
        for (int h = 0; h < 5; h++)
        {
            plainBody.Perform(new Drink(VolumeL.L(0.75)));
            saltBody.Perform(new Drink(VolumeL.L(0.75), MassKg.From(Kilogram.Create(0.00075))));
            for (int m = 0; m < 60; m++)
            {
                plainBody.Perform(walk, SurvivalContext(hotEnv), WorldHours.Hours(1.0 / 60.0));
                saltBody.Perform(walk, SurvivalContext(hotEnv), WorldHours.Hours(1.0 / 60.0));
            }
        }

        Assert.True(plainBody.State.Hydration.PlasmaSodiumMmolL < saltBody.State.Hydration.PlasmaSodiumMmolL,
            $"Plain water ({plainBody.State.Hydration.PlasmaSodiumMmolL}) should dilute sodium below electrolyte water ({saltBody.State.Hydration.PlasmaSodiumMmolL})");
    }

    [Fact]
    public void HeartRateAndBreathingRespondToEffortHeatAndDehydration()
    {
        var fresh = new Body();
        var dehydratedWarm = new Body();
        dehydratedWarm.State.Hydration.TotalBodyWaterL = VolumeL.L(45.2); // 3.5% body mass loss
        dehydratedWarm.State.Thermal.CoreTempC = TempC.C(38.4);

        var walk = new Walk(SpeedMps.Mps(Fraction.Of(1.4)), GradePct.Pct(0.0), LoadKg.Zero);
        for (int m = 0; m < 10; m++)
        {
            fresh.Perform(walk, SurvivalContext(), WorldHours.Hours(1.0 / 60.0));
            dehydratedWarm.Perform(walk, SurvivalContext(), WorldHours.Hours(1.0 / 60.0));
        }

        double freshHr = fresh.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        double strainedHr = dehydratedWarm.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        Assert.InRange(freshHr, 80.0, 125.0);
        Assert.True(strainedHr > freshHr + 18.0,
            $"Heat + dehydration drift should push HR well above fresh ({strainedHr:0.0} vs {freshHr:0.0} bpm)");

        // Hard climb (~75% VO2max, clearly above the 65% ventilatory threshold)
        // pushes breathing steeply above 34 breaths/min within 2 minutes.
        var climb = new Walk(SpeedMps.Mps(Fraction.Of(1.38)), GradePct.Pct(12.0),
            LoadKg.From(Kilogram.Create(12.0)));
        for (int m = 0; m < 2; m++)
            fresh.Perform(climb, SurvivalContext(), WorldHours.Hours(1.0 / 60.0));

        Assert.True(fresh.State.Cardio.BreathingRateBpm > RateBpm.Bpm(34.0),
            $"Hard climb should push breathing past VT, got {fresh.State.Cardio.BreathingRateBpm}");
    }

    [Fact]
    public void VitalsSubsystemsAreStepSizeInvariant()
    {
        BodyState RunAtStep(double stepSec)
        {
            var body = new Body();
            body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(600.0))));
            body.Perform(new Drink(VolumeL.L(0.6), MassKg.From(Kilogram.Create(0.0004))));
            var warmEnv = new EnvironmentState
            {
                AmbientTempC = TempC.C(28.0),
                WindSpeedMps = SpeedMps.Mps(Fraction.Of(1.5)),
                RelativeHumidityFrac = Fraction.Of(0.55),
            };
            var walk = new Walk(SpeedMps.Mps(Fraction.Of(1.3)), GradePct.Pct(2.0), LoadKg.Zero);
            int steps = (int)Math.Round(2.0 * 3600.0 / stepSec);
            WorldHours dt = WorldHours.Hours(stepSec / 3600.0);
            for (int i = 0; i < steps; i++)
                body.Perform(walk, SurvivalContext(warmEnv), dt);
            return body.State;
        }

        BodyState at5s = RunAtStep(5.0);
        BodyState at60s = RunAtStep(60.0);

        Assert.InRange(Math.Abs((at5s.Thermal.CoreTempC - at60s.Thermal.CoreTempC).ToDisplayDouble()), 0.0, 0.03);
        Assert.InRange(Math.Abs((at5s.Thermal.SkinTempC - at60s.Thermal.SkinTempC).ToDisplayDouble()), 0.0, 0.05);
        Assert.InRange(Math.Abs((at5s.Hydration.TotalBodyWaterL - at60s.Hydration.TotalBodyWaterL).Litres().ToDisplayDouble()), 0.0, 0.02);
        Assert.InRange(Math.Abs(at5s.Nutrition.FatMassKg.Kg().ToDisplayDouble() - at60s.Nutrition.FatMassKg.Kg().ToDisplayDouble()), 0.0, 0.002);
        Assert.InRange(Math.Abs(at5s.Cardio.HeartRateBpm.PerMin().ToDisplayDouble() - at60s.Cardio.HeartRateBpm.PerMin().ToDisplayDouble()), 0.0, 0.5);
    }

    [Fact]
    public void SaveVersion2RoundTripsAllNutritionThermalHydrationAndCardioFields()
    {
        var state = new BodyState();
        state.Nutrition.AddMacros(EnergyKcal.Kcal(Fraction.Of(210.0)),
            EnergyKcal.Kcal(Fraction.Of(140.0)), EnergyKcal.Kcal(Fraction.Of(90.0)));
        state.Nutrition.LiverGlycogenG = Fraction.Of(42.5);
        state.Nutrition.FatMassKg = MassKg.From(Kilogram.Create(10.8));
        state.Nutrition.LeanMassKg = MassKg.From(Kilogram.Create(67.2));
        state.Nutrition.HoursSinceMeal = WorldHours.Hours(9.5);
        state.Clothing.DryInsulationClo = Fraction.Of(2.4);
        state.Clothing.WetnessFrac = Fraction.Of(0.35);
        state.Thermal.CoreTempC = TempC.C(36.2);
        state.Thermal.SkinTempC = TempC.C(29.8);
        state.Hydration.TotalBodyWaterL = VolumeL.L(46.1);
        state.Hydration.TotalSodiumMmol = Fraction.Of(6510.0);
        state.Hydration.GutWaterL = VolumeL.L(0.45);
        state.Hydration.ThirstReliefFrac = Fraction.Of(0.65);
        state.Cardio.HeartRateBpm = RateBpm.Bpm(134.5);
        state.Cardio.SympatheticHrBpm = RateBpm.Bpm(18.5);
        state.Cardio.BreathingRateBpm = RateBpm.Bpm(28.0);
        state.Cardio.TunnelVisionFrac = Fraction.Of(0.25);

        state.ReserveLegsPct = ReserveTankPct.Pct(61.5);
        state.ReserveArmsPct = ReserveTankPct.Pct(42.25);
        state.ReserveBackPct = ReserveTankPct.Pct(13.75);
        state.ReserveRefillFastLegsPct = ReserveTankPct.Pct(1.5);
        state.ReserveRefillSlowLegsPct = ReserveTankPct.Pct(4.5);
        state.ReserveRefillFastArmsPct = ReserveTankPct.Pct(2.5);
        state.ReserveRefillSlowArmsPct = ReserveTankPct.Pct(5.5);
        state.ReserveRefillFastBackPct = ReserveTankPct.Pct(3.5);
        state.ReserveRefillSlowBackPct = ReserveTankPct.Pct(6.5);
        state.Legs.ApplyStrengthLoss(PctPoints.Points(10.0), DemandPct: DemandPct.Pct(100.0));
        state.Back.ApplyStrengthLoss(PctPoints.Points(5.0), DemandPct: DemandPct.Pct(20.0));
        state.SetCoupling(GroupKind.Legs, true, WorldMinutes.Minutes(Fraction.Of(11.5)));
        state.SetCoupling(GroupKind.Back, false, WorldMinutes.Minutes(Fraction.Of(0.0)));

        var saved = state.ToDictionary();
        Assert.Equal(BodyState.CurrentSaveVersion, saved["SaveVersion"]);
        var restored = BodyState.FromDictionary(saved);

        Assert.Equal(state.Nutrition.StomachCarbKcal, restored.Nutrition.StomachCarbKcal);
        Assert.Equal(state.Nutrition.StomachFatKcal, restored.Nutrition.StomachFatKcal);
        Assert.Equal(state.Nutrition.StomachProteinKcal, restored.Nutrition.StomachProteinKcal);
        Assert.Equal(state.Nutrition.LiverGlycogenG, restored.Nutrition.LiverGlycogenG);
        Assert.Equal(state.Nutrition.FatMassKg, restored.Nutrition.FatMassKg);
        Assert.Equal(state.Nutrition.LeanMassKg, restored.Nutrition.LeanMassKg);
        Assert.Equal(state.Nutrition.HoursSinceMeal, restored.Nutrition.HoursSinceMeal);
        Assert.Equal(state.Clothing.DryInsulationClo, restored.Clothing.DryInsulationClo);
        Assert.Equal(state.Clothing.WetnessFrac, restored.Clothing.WetnessFrac);
        Assert.Equal(state.Thermal.CoreTempC, restored.Thermal.CoreTempC);
        Assert.Equal(state.Thermal.SkinTempC, restored.Thermal.SkinTempC);
        Assert.Equal(state.Hydration.TotalBodyWaterL, restored.Hydration.TotalBodyWaterL);
        Assert.Equal(state.Hydration.TotalSodiumMmol, restored.Hydration.TotalSodiumMmol);
        Assert.Equal(state.Hydration.GutWaterL, restored.Hydration.GutWaterL);
        Assert.Equal(state.Hydration.ThirstReliefFrac, restored.Hydration.ThirstReliefFrac);
        Assert.Equal(state.Cardio.HeartRateBpm, restored.Cardio.HeartRateBpm);
        Assert.Equal(state.Cardio.SympatheticHrBpm, restored.Cardio.SympatheticHrBpm);
        Assert.Equal(state.Cardio.BreathingRateBpm, restored.Cardio.BreathingRateBpm);
        Assert.Equal(state.Cardio.TunnelVisionFrac, restored.Cardio.TunnelVisionFrac);

        foreach (GroupKind group in BodyState.AllGroups)
        {
            Assert.Equal(Num(state.ReservePctOf(group)), Num(restored.ReservePctOf(group)), 6);
            Assert.Equal(Num(state.ReserveRefillFastPctOf(group)), Num(restored.ReserveRefillFastPctOf(group)), 6);
            Assert.Equal(Num(state.ReserveRefillSlowPctOf(group)), Num(restored.ReserveRefillSlowPctOf(group)), 6);
            Assert.Equal(Num(state.StrengthPctOf(group)), Num(restored.StrengthPctOf(group)), 6);
            Assert.Equal(state.CouplingArmedOf(group), restored.CouplingArmedOf(group));
            Assert.Equal(Num(state.CouplingTimerMinOf(group)), Num(restored.CouplingTimerMinOf(group)), 6);
            foreach (StrengthPool pool in new[] { StrengthPool.Fast, StrengthPool.Middle, StrengthPool.Slow })
                Assert.Equal(Num(state.StrengthPoolPctOf(group, pool)), Num(restored.StrengthPoolPctOf(group, pool)), 6);
        }
    }

    [Fact]
    public void HeartRateRecoveryIsBiExponentialWithSlowSympatheticTailAfterHardMarch()
    {
        var body = new Body();
        var fastMarch = new Walk(SpeedMps.Mps(Fraction.Of(2.1)), GradePct.Pct(4.0),
            LoadKg.From(Kilogram.Create(10.0)));
        // 8 minutes of hard sustained marching builds sympathetic/EPOC cardiac tail.
        for (int m = 0; m < 8; m++)
            body.Perform(fastMarch, SurvivalContext(), WorldHours.Hours(1.0 / 60.0));

        double peakHr = body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        Assert.True(peakHr > 145.0, $"Expected hard march HR > 145 bpm, got {peakHr:0.0}");

        // 1 minute rest: realistic healthy-adult HRR60 drop (~25–45 bpm, NOT 65–80 bpm)
        // and breathing remains elevated rather than collapsing to rest in 60 s.
        double peakBreath = body.State.Cardio.BreathingRateBpm.PerMin().ToDisplayDouble();
        body.Perform(new Stand(), SurvivalContext(), WorldHours.Hours(1.0 / 60.0));
        double hr1m = body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        double br1m = body.State.Cardio.BreathingRateBpm.PerMin().ToDisplayDouble();
        Assert.InRange(peakHr - hr1m, 20.0, 48.0);
        Assert.True(hr1m > 110.0, $"Expected 1-min HR still > 110 bpm, got {hr1m:0.0}");
        Assert.True(br1m > 22.0 && br1m < peakBreath,
            $"Expected 1-min breathing still elevated (>22/min) after hard march, got {br1m:0.0} (peak {peakBreath:0.0})");

        // 3 minutes rest total: slow sympathetic withdrawal keeps pulse and breathing elevated.
        for (int m = 0; m < 2; m++)
            body.Perform(new Stand(), SurvivalContext(), WorldHours.Hours(1.0 / 60.0));
        double hr3m = body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        double br3m = body.State.Cardio.BreathingRateBpm.PerMin().ToDisplayDouble();
        Assert.True(hr3m > 85.0, $"Expected slow sympathetic tail > 85 bpm at 3 min, got {hr3m:0.0}");
        Assert.True(br3m > 18.0, $"Expected EPOC breathing > 18/min at 3 min, got {br3m:0.0}");

        // 25 minutes rest total: settles back near baseline.
        for (int m = 0; m < 22; m++)
            body.Perform(new Stand(), SurvivalContext(), WorldHours.Hours(1.0 / 60.0));
        double hr25m = body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        Assert.True(hr25m < hr3m - 10.0, $"Expected pulse to settle over 25 min ({hr3m:0.0} -> {hr25m:0.0})");
        Assert.InRange(hr25m, 58.0, 72.0);
    }

    private static double StoredEnergyKcal(BodyState state)
    {
        double muscleGlycKcal = state.GlycogenStorePct.Fraction().ToDisplayDouble()
            * Energy.GlycogenStoreG * Energy.ChoKcalPerG;
        double liverGlycKcal = state.Nutrition.LiverGlycogenG.ToDisplayDouble()
            * Energy.ChoKcalPerG;
        double fatKcal = state.Nutrition.FatMassKg.Kg().ToDisplayDouble()
            * NutritionStore.FatKcalPerKg.ToDisplayDouble();
        double leanKcal = state.Nutrition.LeanMassKg.Kg().ToDisplayDouble()
            * NutritionStore.LeanKcalPerKg.ToDisplayDouble();
        return muscleGlycKcal + liverGlycKcal + fatKcal + leanKcal;
    }
}
