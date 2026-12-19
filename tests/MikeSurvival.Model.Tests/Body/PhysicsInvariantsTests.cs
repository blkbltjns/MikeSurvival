namespace MikeSurvival.Model.Tests;

/// <summary>
/// Hard physical invariants, conservation laws, monotonicity guarantees, and
/// survival-regime checks across locomotion, metabolism, thermoregulation,
/// hydration, and cardiorespiratory subsystems.
/// </summary>
public class PhysicsInvariantsTests
{
    // --- Locomotion and strength invariants ---

    [Fact]
    public void DownhillCostNeverDropsBelowStandingAndSnowNeverCheaperThanDirt()
    {
        MassKg massKg = Energy.ReferenceBodyMassKg;
        TerrainMultiplier snowTerrain = Energy.Surfaces["snow"].TerrainMultiplier;
        TerrainMultiplier dirtTerrain = Energy.Surfaces["dirt"].TerrainMultiplier;

        foreach (double loadKg in new[] { 0.0, 15.0, 25.0 })
        {
            LoadKg packKg = TestValues.Kg(loadKg);
            double standingWatts = Gait.StandingCarryWatts(massKg, packKg).W().ToDisplayDouble();

            foreach (double gradePct in new[] { -20.0, -15.0, -10.0, -5.0, 0.0, 5.0, 10.0, 15.0, 20.0 })
            {
                double dirtWatts = Gait.CostWatts(massKg, packKg, TestValues.Mps(1.2),
                    GradePct.Pct(gradePct), Fraction.One, MuscleDamagePct.Zero, dirtTerrain).W().ToDisplayDouble();
                double snowWatts = Gait.CostWatts(massKg, packKg, TestValues.Mps(1.2),
                    GradePct.Pct(gradePct), Fraction.One, MuscleDamagePct.Zero, snowTerrain).W().ToDisplayDouble();

                Assert.True(dirtWatts >= standingWatts - 1e-6,
                    $"Dirt cost {dirtWatts:0.0} W fell below standing {standingWatts:0.0} W at {gradePct}% / {loadKg} kg.");
                Assert.True(snowWatts > dirtWatts,
                    $"Snow ({snowWatts:0.0} W) was not costlier than dirt ({dirtWatts:0.0} W) at {gradePct}% / {loadKg} kg.");
            }
        }
    }

    [Fact]
    public void AddingGradeOrPackNeverReducesLegOrBackStrengthLoss()
    {
        double RunLegLossPct(double gradePct, double packKg)
        {
            var body = new Body();
            var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "road" };
            var walk = new Walk(TestValues.Mps(1.1), GradePct.Pct(gradePct), TestValues.Kg(packKg));
            BodyTestHelpers.StepMinutes(body, walk, ctx, 30);
            return 100.0 - body.State.StrengthLevelLegsPct.Percent().ToDisplayDouble();
        }

        double RunBackLossPct(double packKg)
        {
            var body = new Body();
            var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "road" };
            var walk = new Walk(TestValues.Mps(1.1), GradePct.Pct(5.0), TestValues.Kg(packKg));
            BodyTestHelpers.StepMinutes(body, walk, ctx, 60);
            return 100.0 - body.State.StrengthLevelBackPct.Percent().ToDisplayDouble();
        }

        double firstGradeLossPct = RunLegLossPct(0.0, 0.0);
        double prevGradeLossPct = firstGradeLossPct;
        foreach (double gradePct in new[] { 5.0, 10.0, 15.0 })
        {
            double lossPct = RunLegLossPct(gradePct, 0.0);
            Assert.True(lossPct >= prevGradeLossPct - 1e-6,
                $"Leg loss decreased at grade {gradePct}%: {lossPct:0.000}% < {prevGradeLossPct:0.000}%.");
            prevGradeLossPct = lossPct;
        }
        Assert.True(prevGradeLossPct > firstGradeLossPct,
            $"Steep 15% grade must cause strictly greater leg strength loss than flat: {prevGradeLossPct:0.000}% vs {firstGradeLossPct:0.000}%.");

        double firstPackLegLossPct = RunLegLossPct(0.0, 0.0);
        double prevPackLegLossPct = firstPackLegLossPct;
        foreach (double packKg in new[] { 5.0, 10.0, 15.0, 25.0 })
        {
            double lossPct = RunLegLossPct(0.0, packKg);
            Assert.True(lossPct >= prevPackLegLossPct - 1e-6,
                $"Leg loss decreased at pack {packKg} kg: {lossPct:0.000}% < {prevPackLegLossPct:0.000}%.");
            prevPackLegLossPct = lossPct;
        }
        Assert.True(prevPackLegLossPct > firstPackLegLossPct,
            $"25 kg pack must cause strictly greater leg strength loss than 0 kg: {prevPackLegLossPct:0.000}% vs {firstPackLegLossPct:0.000}%.");

        double firstPackBackLossPct = RunBackLossPct(0.0);
        double prevPackBackLossPct = firstPackBackLossPct;
        foreach (double packKg in new[] { 10.0, 20.0, 25.0 })
        {
            double lossPct = RunBackLossPct(packKg);
            Assert.True(lossPct >= prevPackBackLossPct - 1e-6,
                $"Back loss decreased at pack {packKg} kg: {lossPct:0.000}% < {prevPackBackLossPct:0.000}%.");
            prevPackBackLossPct = lossPct;
        }
        Assert.True(prevPackBackLossPct > firstPackBackLossPct,
            $"25 kg pack must cause strictly greater back strength loss than 0 kg: {prevPackBackLossPct:0.000}% vs {firstPackBackLossPct:0.000}%.");
    }

    [Fact]
    public void UphillSnowWith25KgPackPushesBaselineAdultPastVo2maxAndTaxesLegsAndBack()
    {
        var body = new Body();
        var ctx = new SimContext
        {
            HourOfDay = HourOfDay.Hours(11.0),
            SurfaceName = "snow",
            Environment = new EnvironmentState
            {
                AmbientTempC = TempC.C(-4.0),
                WindSpeedMps = TestValues.Mps(2.0),
                RelativeHumidityFrac = Fraction.Of(0.75),
                SolarRadiationWPerM2 = IrradianceWPerM2.Zero,
                PrecipitationFrac = Fraction.Zero,
            },
        };
        var march = new March(TestValues.Mps(1.0), GradePct.Pct(8.0), TestValues.Kg(25.0));

        PerformResult first = body.Perform(march, ctx, WorldHours.Hours(1.0 / 60.0));
        Assert.True(first.Performed);
        double percentVo2max = first.Tick!.EffortWatts.W().ToDisplayDouble()
            / Energy.Vo2maxWatts.W().ToDisplayDouble() * 100.0;
        Assert.True(percentVo2max > 110.0,
            $"25 kg pack up +8% snow at 1.0 m/s should exceed 110% VO2max for baseline adult, got {percentVo2max:0.0}%.");
        Assert.True(first.Tick.DrainedBy[GroupKind.Legs]);

        BodyTestHelpers.StepMinutes(body, march, ctx, 14);

        Assert.True(body.State.ReserveLegsPct.Percent().ToDisplayDouble() < 50.0,
            $"Legs reserve should drain sharply on uphill snow with 25 kg pack, got {body.State.ReserveLegsPct}.");
        Assert.True(body.State.StrengthLevelLegsPct.Percent().ToDisplayDouble() < 98.5);
        Assert.True(body.State.StrengthLevelBackPct.Percent().ToDisplayDouble() < 99.6);
    }

    [Fact]
    public void GaitAndBody_OverrideTerrainMultiplier_DoesNotDoubleApplyLoadSinkage()
    {
        MassKg massKg = Energy.ReferenceBodyMassKg;
        LoadKg packKg = TestValues.Kg(25.0);
        SpeedMps paceMps = TestValues.Mps(1.0);
        GradePct gradePct = GradePct.Pct(0.0);
        TerrainMultiplier overrideMult = TerrainMultiplier.Factor(2.5);

        PowerW directNoDoubleCountWatts = Gait.CostWatts(
            massKg, packKg, paceMps, gradePct, Fraction.One, MuscleDamagePct.Zero, overrideMult,
            terrainIncludesLoadSinkage: true);
        PowerW doubleCountedWatts = Gait.CostWatts(
            massKg, packKg, paceMps, gradePct, Fraction.One, MuscleDamagePct.Zero, overrideMult,
            terrainIncludesLoadSinkage: false);

        Assert.True(directNoDoubleCountWatts < doubleCountedWatts,
            $"Expected non-double-counted effort ({directNoDoubleCountWatts}) < double-counted ({doubleCountedWatts}).");

        var body = new Body();
        var ctx = new SimContext
        {
            SurfaceName = "snow",
            OverrideTerrainMultiplier = overrideMult,
            OverrideTerrainIncludesLoadSinkage = true,
        };
        PerformResult result = body.Perform(new Walk(paceMps, gradePct, packKg), ctx, WorldHours.Hours(1.0 / 3600.0));
        Assert.True(result.Performed);
        Assert.NotNull(result.Tick);
        Assert.Equal(
            directNoDoubleCountWatts.W().ToDisplayDouble(),
            result.Tick!.EffortWatts.W().ToDisplayDouble(),
            precision: 4);

        var estBody = new Body();
        (SpeedMps estPaceMps, PowerW estEffortWatts) = estBody.EstimateLocomotion(
            paceMps, gradePct, packKg, LoadKg.Zero, "snow", HourOfDay.Hours(12.0),
            overrideTerrainMultiplier: overrideMult,
            overrideTerrainIncludesLoadSinkage: true);
        Assert.Equal(paceMps.Mps().ToDisplayDouble(), estPaceMps.Mps().ToDisplayDouble(), precision: 4);
        Assert.Equal(directNoDoubleCountWatts.W().ToDisplayDouble(), estEffortWatts.W().ToDisplayDouble(), precision: 4);
    }

    [Fact]
    public void SubCriticalPowerWalkingNeverRecoversReserveFasterThanStandingStill()
    {
        var restState = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(2.0), GlycogenStorePct = GlycogenPct.Pct(90.0) };
        var walkState = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(2.0), GlycogenStorePct = GlycogenPct.Pct(90.0) };
        var restBody = new Body(restState);
        var walkBody = new Body(walkState);
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "road" };
        var easyWalk = new Walk(TestValues.Mps(1.2), GradePct.Pct(0.0), LoadKg.Zero);

        BodyTestHelpers.StepSeconds(restBody, new Stand(), ctx, 360);
        BodyTestHelpers.StepSeconds(walkBody, easyWalk, ctx, 360);

        Assert.True(walkState.ReserveLegsPct.Percent().ToDisplayDouble() < restState.ReserveLegsPct.Percent().ToDisplayDouble(),
            $"Sub-critical-power walking recovered anaerobic reserve faster than standing still: walk={walkState.ReserveLegsPct} vs rest={restState.ReserveLegsPct}.");
    }

    [Fact]
    public void DehydratedVitalScaleNeverJumpsUpwardOnExhaustionOrOutOfFuel()
    {
        BodyState MakeDehydrated(double reservePct, double glycogenPct)
        {
            var state = new BodyState
            {
                ReserveLegsPct = ReserveTankPct.Pct(reservePct),
                GlycogenStorePct = GlycogenPct.Pct(glycogenPct),
            };
            state.Hydration.TotalBodyWaterL = VolumeL.L(43.2); // 6% body-mass dehydration -> VitalPaceScale < 1
            return state;
        }

        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "grass" };
        PerformResult freshPace = new Body(MakeDehydrated(100.0, 100.0)).Perform(
            new Walk(TestValues.Mps(2.0), GradePct.Pct(1.0), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 60.0));
        PerformResult exhaustedPace = new Body(MakeDehydrated(2.0, 100.0)).Perform(
            new Walk(TestValues.Mps(2.0), GradePct.Pct(1.0), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 60.0));
        Assert.True(exhaustedPace.CreditedPaceMps.Mps().ToDisplayDouble() <= freshPace.CreditedPaceMps.Mps().ToDisplayDouble() + 1e-6,
            $"Exhaustion raised pace under dehydration: {exhaustedPace.CreditedPaceMps} > {freshPace.CreditedPaceMps}.");

        PerformResult nearOutOfFuel = new Body(MakeDehydrated(100.0, 20.1)).Perform(
            new Walk(TestValues.Mps(4.2), GradePct.Pct(0.0), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 60.0));
        PerformResult outOfFuel = new Body(MakeDehydrated(100.0, 20.0)).Perform(
            new Walk(TestValues.Mps(4.2), GradePct.Pct(0.0), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 60.0));
        Assert.True(outOfFuel.CreditedPaceMps.Mps().ToDisplayDouble() <= nearOutOfFuel.CreditedPaceMps.Mps().ToDisplayDouble() + 1e-6,
            $"Running out of fuel raised pace under dehydration: {outOfFuel.CreditedPaceMps} > {nearOutOfFuel.CreditedPaceMps}.");
    }

    [Fact]
    public void ColdHandsHandCarryRefusesCleanlyWithoutThrowing()
    {
        var state = new BodyState();
        state.Thermal.SkinTempC = TempC.C(4.0); // ColdGrip = 0.40 -> 45% / 0.40 = 112.5%
        var body = new Body(state);
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "road" };

        PerformResult result = body.Perform(
            new HandCarry(TestValues.Mps(1.0), GradePct.Pct(0.0), TestValues.Kg(20.0)),
            ctx, WorldHours.Hours(1.0 / 60.0));
        Assert.False(result.Performed);
        Assert.Contains("too fatigued right now:", result.RefusalReason);
        Assert.False(state.CanPerformAct(ActKind.OneHandCarry));
    }

    [Fact]
    public void HandCarryPaceCapIncludesHandGripWattsAndNeverOvershootsCriticalPower()
    {
        var body = new Body();
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "grass" };
        PerformResult result = body.Perform(
            new HandCarry(TestValues.Mps(2.0), GradePct.Pct(0.0), TestValues.Kg(20.0)),
            ctx, WorldHours.Hours(1.0 / 60.0));

        Assert.True(result.Performed);
        GroupTriple<PowerW> split = BodyState.SplitWattsTriple(result.Tick!.EffortWatts, ActClass.HandCarry);
        Assert.True(split[GroupKind.Back].W().ToDisplayDouble()
            <= body.State.GroupLimitWattsNow(GroupKind.Back, HourOfDay.Hours(11.0)).W().ToDisplayDouble() + 1.0);
        Assert.True(split[GroupKind.Arms].W().ToDisplayDouble()
            <= body.State.GroupLimitWattsNow(GroupKind.Arms, HourOfDay.Hours(11.0)).W().ToDisplayDouble() + 1.0);
    }

    /// <summary>Verifies one-hand carry initiation cap and isometric hold endurance against Rohmert (1960).</summary>
    [Fact]
    public void OneHandCarryRefusalMatchesHeaviestCarryAndIsometricHoldMatchesEnduranceCurve()
    {
        var body = new Body();
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "road" };
        // Fresh HeaviestOneHandCarryKg is 26 kg: 25.5 kg succeeds, 26.5 kg is refused.
        Assert.True(body.Perform(new HandCarry(TestValues.Mps(1.0), GradePct.Pct(0.0),
            TestValues.Kg(25.5), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);
        Assert.False(body.Perform(new HandCarry(TestValues.Mps(1.0), GradePct.Pct(0.0),
            TestValues.Kg(26.5), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);

        // Standing 20 kg isometric hold fails in ~3-7 min (Rohmert ~4.85 min) without 42-h structural tears.
        var holdBody = new Body();
        int heldSeconds = 0;
        var hold = new HandCarry(SpeedMps.Zero, GradePct.Pct(0.0), TestValues.Kg(20.0), LoadKg.Zero);
        for (int s = 0; s < 900; s++)
        {
            if (!holdBody.Perform(hold, ctx, WorldHours.Hours(1.0 / 3600.0)).Performed) break;
            heldSeconds++;
        }
        Assert.InRange(heldSeconds, 180, 420);
        Assert.True(holdBody.State.StrengthPoolPctOf(GroupKind.Arms, StrengthPool.Slow).Points().ToDisplayDouble() < 15.0,
            $"Static isometric hold should not deposit heavy 42-h slow structural damage: {holdBody.State.StrengthPoolPctOf(GroupKind.Arms, StrengthPool.Slow)}.");

        // At 0% arms, even 2 kg standing or walking must be refused (no 12% floor bypass).
        var zeroBody = new Body(new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(0.0) });
        Assert.False(zeroBody.Perform(new HandCarry(SpeedMps.Zero, GradePct.Pct(0.0),
            TestValues.Kg(2.0), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);
        Assert.False(zeroBody.Perform(new HandCarry(TestValues.Mps(1.0), GradePct.Pct(0.0),
            TestValues.Kg(2.0), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);
    }

    [Fact]
    public void TinyHandCarryMassHasNoSprintOrBackExhaustionDiscontinuity()
    {
        var bareBody = new Body();
        var tinyCarryBody = new Body();
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "grass" };
        BodyTestHelpers.StepSeconds(bareBody, new Walk(TestValues.Mps(5.0), GradePct.Pct(0.0), LoadKg.Zero), ctx, 60);
        BodyTestHelpers.StepSeconds(tinyCarryBody, new HandCarry(TestValues.Mps(5.0), GradePct.Pct(0.0),
            TestValues.Kg(0.01), LoadKg.Zero), ctx, 60);

        Assert.InRange(
            Math.Abs(bareBody.State.ReserveLegsPct.Percent().ToDisplayDouble()
                - tinyCarryBody.State.ReserveLegsPct.Percent().ToDisplayDouble()),
            0.0, 3.0);
        Assert.False(tinyCarryBody.State.ExhaustedOf(GroupKind.Back),
            $"Holding 10 g should never exhaust Back during a 60 s sprint (Back reserve={tinyCarryBody.State.ReserveBackPct}).");
    }

    // --- Nutrition and metabolism invariants ---

    [Fact]
    public void PureFatMealProducesZeroMuscleGlycogenGain()
    {
        var body = new Body(new BodyState { GlycogenStorePct = GlycogenPct.Pct(40.0) });
        body.Perform(new EatMeal(EnergyKcal.Zero, EnergyKcal.Kcal(600.0),
            EnergyKcal.Zero, VolumeL.Zero, MassKg.Zero));
        var ctx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            HourOfDay = HourOfDay.Hours(12.0),
        };
        BodyTestHelpers.StepMinutes(body, new Stand(), ctx, 240);

        Assert.Equal(40.0, body.State.GlycogenStorePct.Percent().ToDisplayDouble(), 4);
    }

    [Fact]
    public void FastedSprintNeverGainsBodyFat()
    {
        var body = new Body();
        double startFatKg = body.State.Nutrition.FatMassKg.Kg().ToDisplayDouble();
        var ctx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            HourOfDay = HourOfDay.Hours(12.0),
            SurfaceName = "road",
        };
        var fastWalk = new Walk(TestValues.Mps(3.2), GradePct.Pct(4.0), LoadKg.Zero);
        BodyTestHelpers.StepMinutes(body, fastWalk, ctx, 30);

        double endFatKg = body.State.Nutrition.FatMassKg.Kg().ToDisplayDouble();
        Assert.True(endFatKg < startFatKg,
            $"Fasted high-intensity effort must burn fat, not gain it: {startFatKg:0.0000} -> {endFatKg:0.0000} kg.");
    }

    [Fact]
    public void EmptyStomachStillAllowsAcuteStrengthRecovery()
    {
        var body = new Body();
        body.State.GroupFor(GroupKind.Legs).ApplyStrengthLoss(
            PctPoints.Points(25.0), demandPct: DemandPct.Pct(85.0));
        double fatiguedPct = body.State.StrengthLevelLegsPct.Percent().ToDisplayDouble();

        var fastedCtx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            HourOfDay = HourOfDay.Hours(14.0),
        };
        BodyTestHelpers.StepMinutes(body, new Stand(), fastedCtx, 60);

        Assert.True(body.State.StrengthLevelLegsPct.Percent().ToDisplayDouble() > fatiguedPct + 5.0,
            $"Acute neuromuscular pools should recover even with empty stomach: {fatiguedPct:0.0}% -> {body.State.StrengthLevelLegsPct}.");
    }

    [Fact]
    public void ShiveringAtRestDoesNotConjureCarbohydrateFromFat()
    {
        var state = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(50.0),
        };
        state.Nutrition.LiverGlycogenMassG = MassG.G(50.0);
        state.Thermal.CoreTempC = TempC.C(35.8);
        state.Thermal.SkinTempC = TempC.C(26.0);
        var body = new Body(state);
        body.Perform(new EatMeal(EnergyKcal.Kcal(20.0), EnergyKcal.Zero, EnergyKcal.Zero,
            VolumeL.Zero, MassKg.Zero));
        double startTotalCarbG = 100.0 + 50.0; // 100 g muscle + 50 g liver
        var coldCtx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            Sleeping = false,
            HourOfDay = HourOfDay.Hours(12.0),
            Environment = new EnvironmentState
            {
                AmbientTempC = TempC.C(2.0),
                WindSpeedMps = TestValues.Mps(3.0),
            },
        };
        body.Perform(new Stand(), coldCtx, WorldHours.Hours(1.0));
        double endTotalCarbG = body.State.GlycogenStorePct.Fraction().ToDisplayDouble()
                * Energy.GlycogenStoreMassG.Grams().ToDisplayDouble()
            + body.State.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble();
        // Ate only 5 g carbohydrate while shivering hard: net stored carbohydrate must fall, never rise.
        Assert.True(endTotalCarbG < startTotalCarbG,
            $"Shivering at rest conjured carbohydrate out of fat: {startTotalCarbG:0.0} g -> {endTotalCarbG:0.0} g.");
    }

    [Fact]
    public void GlycogenBelow20TaperNeverOvershoots5PctOrDumpsToLiver()
    {
        var singleStep = new GlycogenStore { StorePct = GlycogenPct.Pct(20.0) };
        var fineStep = new GlycogenStore { StorePct = GlycogenPct.Pct(20.0) };
        GlycogenBurnResult singleResult = singleStep.Burn(PowerW.W(700.0), Energy.Vo2maxWatts, WorldHours.Hours(1.0), MassG.Zero);
        double fineHepaticG = 0.0;
        for (int i = 0; i < 60; i++)
        {
            fineHepaticG += fineStep.Burn(PowerW.W(700.0), Energy.Vo2maxWatts, WorldHours.Hours(1.0 / 60.0), MassG.Zero)
                .HepaticPlasmaDemandG.Grams().ToDisplayDouble();
        }

        Assert.True(singleStep.StorePct.Percent().ToDisplayDouble() >= 5.0,
            $"1 h step overshot 5% floor: {singleStep.StorePct}.");
        Assert.InRange(
            Math.Abs(singleStep.StorePct.Percent().ToDisplayDouble() - fineStep.StorePct.Percent().ToDisplayDouble()),
            0.0, 0.05);
        Assert.InRange(singleResult.HepaticPlasmaDemandG.Grams().ToDisplayDouble(), fineHepaticG - 0.5, fineHepaticG + 0.5);
        // Plasma/hepatic demand at 700 W (60% VO2max) stays ~19 g/h (not dumped to ~70 g/h).
        Assert.True(singleResult.HepaticPlasmaDemandG.Grams().ToDisplayDouble() < 26.0);

        // Exogenous sparing across the sub-20% glycogen taper is step-size invariant.
        var exoSingle = new GlycogenStore { StorePct = GlycogenPct.Pct(20.0) };
        var exoFine = new GlycogenStore { StorePct = GlycogenPct.Pct(20.0) };
        double exoCoarseG = exoSingle.Burn(PowerW.W(700.0), Energy.Vo2maxWatts,
            WorldHours.Hours(1.0), MassG.G(30.0)).ExogenousCarbUsedG.Grams().ToDisplayDouble();
        double exoFineSumG = Enumerable.Range(0, 60).Sum(_ => exoFine.Burn(
            PowerW.W(700.0), Energy.Vo2maxWatts,
            WorldHours.Hours(1.0 / 60.0), MassG.G(0.5)).ExogenousCarbUsedG.Grams().ToDisplayDouble());
        Assert.InRange(Math.Abs(exoCoarseG - exoFineSumG), 0.0, 0.05);
    }

    [Fact]
    public void LowLiverGlycogenFuelCapHasNoStepCliffAt30Pct()
    {
        double PaceAtMps(double glycogenPct)
        {
            var state = new BodyState { GlycogenStorePct = GlycogenPct.Pct(glycogenPct) };
            state.Nutrition.LiverGlycogenMassG = MassG.G(4.0);
            PerformResult result = new Body(state).Perform(
                new Walk(TestValues.Mps(4.0), GradePct.Pct(0.0), LoadKg.Zero),
                new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "grass" },
                WorldHours.Hours(1.0 / 60.0));
            return result.CreditedPaceMps.Mps().ToDisplayDouble();
        }

        double aboveMps = PaceAtMps(30.1);
        double belowMps = PaceAtMps(29.9);
        Assert.True(Math.Abs(aboveMps - belowMps) < 0.15,
            $"Discontinuous cliff across 30% glycogen with low liver: 30.1%={aboveMps:0.000} vs 29.9%={belowMps:0.000} m/s.");
    }

    [Fact]
    public void ZeroCarbProteinDietAndFastedRestPreventPermanentOutOfFuelLock()
    {
        // Fasted out-of-fuel survivor resting 24 h escapes the 20% out-of-fuel floor via gluconeogenesis.
        var fastState = new BodyState { GlycogenStorePct = GlycogenPct.Pct(20.0) };
        var fastBody = new Body(fastState);
        var restCtx = new SimContext { FoodFraction = FoodFraction.Fraction(0.0), HourOfDay = HourOfDay.Hours(12.0) };
        for (int h = 0; h < 24; h++)
            fastBody.Perform(new Stand(), restCtx, WorldHours.Hours(1.0));
        Assert.True(fastState.GlycogenStorePct.Percent().ToDisplayDouble() > 22.0,
            $"Fasted out-of-fuel rest should slowly recover above 20% via gluconeogenesis, got {fastState.GlycogenStorePct}.");

        // Eucaloric zero-carb protein + fat diet maintains liver glycogen (> 35 g) over 48 h.
        var ketoState = new BodyState { GlycogenStorePct = GlycogenPct.Pct(20.0) };
        ketoState.Nutrition.LiverGlycogenMassG = MassG.G(40.0);
        var ketoBody = new Body(ketoState);
        for (int h = 0; h < 48; h++)
        {
            if (h % 8 == 0)
            {
                ketoBody.Perform(new EatMeal(EnergyKcal.Zero,
                    EnergyKcal.Kcal(600.0), EnergyKcal.Kcal(350.0),
                    VolumeL.Zero, MassKg.Zero));
            }
            ketoBody.Perform(new Stand(), restCtx, WorldHours.Hours(1.0));
        }
        Assert.True(ketoState.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble() > 35.0,
            $"Zero-carb protein+fat diet should sustain liver glycogen via gluconeogenesis, got {ketoState.Nutrition.LiverGlycogenMassG}.");
        Assert.True(ketoState.GlycogenStorePct.Percent().ToDisplayDouble() > 35.0,
            $"Zero-carb protein+fat diet should restore muscle glycogen above 35%, got {ketoState.GlycogenStorePct}.");
    }

    [Fact]
    public void FedExerciseExogenousCarbDoesNotDoubleBillBasalBrainGlucose()
    {
        // Walking ~350 W while absorbing 60 g/h pure carbohydrate covers 100% of plasma glucose + sparing;
        // liver must remain near 100 g instead of losing 5 g/h to double-billed basal brain glucose.
        var body = new Body();
        body.Perform(new EatMeal(EnergyKcal.Kcal(600.0), EnergyKcal.Zero, EnergyKcal.Zero,
            VolumeL.Zero, MassKg.Zero));
        var ctx = new SimContext { FoodFraction = FoodFraction.Fraction(0.0), HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "road" };
        BodyTestHelpers.StepMinutes(body, new Walk(TestValues.Mps(1.4), GradePct.Pct(0.0), LoadKg.Zero), ctx, 120);
        Assert.True(body.State.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble() >= 99.0,
            $"Fed moderate walk double-billed basal brain glucose: liver dropped to {body.State.Nutrition.LiverGlycogenMassG}.");
    }

    [Fact]
    public void HepaticSynthCapAndUpwardGluconeogenesisCrossing()
    {
        // Pure carb hepatic synthesis at rest is capped at <= 10.5 g/h.
        var liverBody = new Body();
        liverBody.State.Nutrition.LiverGlycogenMassG = MassG.Zero;
        liverBody.Perform(new EatMeal(EnergyKcal.Kcal(1000.0), EnergyKcal.Zero, EnergyKcal.Zero,
            VolumeL.Zero, MassKg.Zero));
        liverBody.Perform(new Stand(), new SimContext { FoodFraction = FoodFraction.Fraction(0.0), HourOfDay = HourOfDay.Hours(12.0) },
            WorldHours.Hours(1.0));
        Assert.InRange(liverBody.State.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble(), 8.0, 10.5);

        // Upward crossing through the 65 g gluconeogenesis cap is step-size invariant.
        double RunUpwardLiverG(double stepHours)
        {
            var body = new Body(new BodyState { GlycogenStorePct = GlycogenPct.Pct(100.0) });
            body.State.Nutrition.LiverGlycogenMassG = MassG.Zero;
            body.Perform(new EatMeal(EnergyKcal.Kcal(600.0),
                EnergyKcal.Kcal(400.0), EnergyKcal.Kcal(600.0),
                VolumeL.Zero, MassKg.Zero));
            var restCtx = new SimContext { FoodFraction = FoodFraction.Fraction(0.0), HourOfDay = HourOfDay.Hours(12.0) };
            int steps = (int)Math.Round(8.0 / stepHours);
            WorldHours dt = WorldHours.Hours(stepHours);
            for (int i = 0; i < steps; i++)
                body.Perform(new Stand(), restCtx, dt);
            return body.State.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble();
        }
        Assert.InRange(Math.Abs(RunUpwardLiverG(1.0 / 60.0) - RunUpwardLiverG(8.0)), 0.0, 0.25);
    }

    // --- Thermal, hydration, and cardiorespiratory invariants ---

    [Fact]
    public void WetZeroDegreeGaleInducesHypothermiaWithinThreeHours()
    {
        var body = new Body();
        body.State.Clothing.WetnessFrac = Fraction.One;
        var gale = new EnvironmentState
        {
            AmbientTempC = TempC.C(0.0),
            WindSpeedMps = TestValues.Mps(10.0),
            RelativeHumidityFrac = Fraction.Of(0.85),
            SolarRadiationWPerM2 = IrradianceWPerM2.Zero,
            PrecipitationFrac = Fraction.Of(0.8),
        };
        var ctx = new SimContext
        {
            Environment = gale,
            HourOfDay = HourOfDay.Hours(12.0),
        };
        BodyTestHelpers.StepMinutes(body, new Stand(), ctx, 180);

        Assert.True(body.State.Thermal.CoreTempC.Celsius().ToDisplayDouble() < 35.0,
            $"Soaked 0 C 10 m/s gale must induce hypothermia (< 35.0 C) within 3 h, got {body.State.Thermal.CoreTempC}.");
    }

    [Fact]
    public void ClothingDryingRespectsThermodynamicsInFogAndSubZeroCold()
    {
        double WetnessAfterTwoHoursFrac(EnvironmentState env)
        {
            var body = new Body();
            body.State.Clothing.WetnessFrac = Fraction.One;
            var ctx = new SimContext { Environment = env, HourOfDay = HourOfDay.Hours(12.0) };
            BodyTestHelpers.StepMinutes(body, new Stand(), ctx, 120);
            return body.State.Clothing.WetnessFrac.ToDisplayDouble();
        }

        double fogWetnessFrac = WetnessAfterTwoHoursFrac(new EnvironmentState
        {
            AmbientTempC = TempC.C(10.0),
            WindSpeedMps = TestValues.Mps(2.0),
            RelativeHumidityFrac = Fraction.One,
            SolarRadiationWPerM2 = IrradianceWPerM2.Zero,
            PrecipitationFrac = Fraction.Zero,
        });
        double subZeroWetnessFrac = WetnessAfterTwoHoursFrac(new EnvironmentState
        {
            AmbientTempC = TempC.C(-15.0),
            WindSpeedMps = TestValues.Mps(3.0),
            RelativeHumidityFrac = Fraction.Of(0.60),
            SolarRadiationWPerM2 = IrradianceWPerM2.Zero,
            PrecipitationFrac = Fraction.Zero,
        });
        double warmDryWetnessFrac = WetnessAfterTwoHoursFrac(new EnvironmentState
        {
            AmbientTempC = TempC.C(30.0),
            WindSpeedMps = TestValues.Mps(3.0),
            RelativeHumidityFrac = Fraction.Of(0.30),
            SolarRadiationWPerM2 = IrradianceWPerM2.Zero,
            PrecipitationFrac = Fraction.Zero,
        });

        Assert.True(fogWetnessFrac > 0.99, $"Soaked gear should not dry in 100% RH fog, got {fogWetnessFrac:0.000}.");
        Assert.True(subZeroWetnessFrac > 0.96, $"Frozen gear at -15 C should barely sublimate in 2 h, got {subZeroWetnessFrac:0.000}.");
        Assert.InRange(warmDryWetnessFrac, 0.30, 0.70); // Wet-bulb psychrometric equilibrium: ~3.5-5 h full dry at 30 C 30% RH.
    }

    [Fact]
    public void ThermalSaveRestoreConservesEnthalpy()
    {
        var coldEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(5.0),
            WindSpeedMps = TestValues.Mps(1.0),
        };
        var ctx = new SimContext { Environment = coldEnv, HourOfDay = HourOfDay.Hours(12.0) };

        var continuous = new Body();
        var roundTripped = new Body();
        for (int i = 0; i < 60; i++)
        {
            continuous.Perform(new Stand(), ctx, WorldHours.Hours(30.0 / 3600.0));
            roundTripped.Perform(new Stand(), ctx, WorldHours.Hours(30.0 / 3600.0));
            roundTripped = new Body(BodyState.FromDictionary(roundTripped.State.ToDictionary()));
        }

        Assert.InRange(
            Math.Abs((continuous.State.Thermal.CoreTempC - roundTripped.State.Thermal.CoreTempC).ToDisplayDouble()),
            0.0, 0.005);
        Assert.InRange(
            Math.Abs((continuous.State.Thermal.SkinTempC - roundTripped.State.Thermal.SkinTempC).ToDisplayDouble()),
            0.0, 0.01);
    }

    [Fact]
    public void DehydratedHyponatremicBodyConservesUrineAndSodium()
    {
        // True 5% body-mass dehydration on an 80 kg baseline body is 4.0 L below 48.0 L (44.0 L total body water).
        var hydration = new HydrationState
        {
            TotalBodyWaterL = VolumeL.L(44.0),
            TotalSodiumMmol = SoluteMmol.Mmol(44.0 * 132.0), // 132 mmol/L hyponatremic
        };
        Assert.InRange(hydration.DehydrationPct.Points().ToDisplayDouble(), 4.95, 5.05);

        double startWaterL = hydration.TotalBodyWaterL.Liters().ToDisplayDouble();
        double startSodiumMmol = hydration.TotalSodiumMmol.Millimoles().ToDisplayDouble();
        hydration.Step(VolumeL.Zero, VolumeL.Zero, VolumeL.Zero, VolumeL.Zero,
            ambientHydration: false, WorldHours.Hours(1.0));
        double urineLostL = startWaterL - hydration.TotalBodyWaterL.Liters().ToDisplayDouble();
        double sodiumLostMmol = startSodiumMmol - hydration.TotalSodiumMmol.Millimoles().ToDisplayDouble();

        Assert.True(urineLostL < 0.05,
            $"5% dehydrated body must stay oliguric (< 0.05 L/h), got {urineLostL:0.000} L.");
        Assert.True(sodiumLostMmol < 0.2,
            $"Renal sodium conservation should hold hourly urinary Na loss < 0.2 mmol during oliguria, got {sodiumLostMmol:0.000} mmol.");
        Assert.True(hydration.PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble() >= 132.0,
            $"Oliguria should protect plasma sodium at or above starting 132.0 mmol/L, got {hydration.PlasmaSodiumMmolL}.");
    }

    [Fact]
    public void SleepingAtLowGlycogenMaintainsCalmRestingHeartAndBreathingRates()
    {
        var body = new Body(new BodyState { GlycogenStorePct = GlycogenPct.Pct(25.0) });
        body.State.ReservePct = ReserveTankPct.Pct(25.0);
        var sleepCtx = new SimContext
        {
            Sleeping = true,
            HourOfDay = HourOfDay.Hours(23.0),
        };
        BodyTestHelpers.StepMinutes(body, new Stand(), sleepCtx, 30);

        Assert.True(body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble() < 65.0,
            $"Sleeping heart rate at 25% glycogen should stay calm (< 65 bpm), got {body.State.Cardio.HeartRateBpm}.");
        Assert.True(body.State.Cardio.BreathingRateBreathsPerMin.BreathsPerMin().ToDisplayDouble() < 15.0,
            $"Sleeping breathing at 25% glycogen should stay calm (< 15 breaths/min), got {body.State.Cardio.BreathingRateBreathsPerMin}.");
    }

    [Fact]
    public void HeartRateHasNoDiscontinuityAtHypothermiaBoundaryAndRecoversRealistically()
    {
        double SteadyHeartRateAtBpm(double coreTempC)
        {
            var cardio = new CardioState();
            for (int i = 0; i < 60; i++)
            {
                cardio.Step(PowerW.W(105.0), PowerW.W(105.0),
                    Energy.Vo2maxWatts, false, TempC.C(coreTempC), PctPoints.Zero,
                    ConcentrationMmolL.MmolL(140.0), ReserveTankPct.Pct(100.0),
                    ReserveTankPct.Pct(100.0), WorldHours.Zero, WorldHours.Hours(5.0 / 3600.0),
                    skinTempC: TempC.C(24.0));
            }
            return cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        }

        // Bracket the actual cold-sympathetic and bradycardia transitions (35.0 C, 34.5 C, and 33.5 C)
        // with cool skin (24.0 C) so cold sympathetic drive is genuinely active.
        double hrAt35_1Bpm = SteadyHeartRateAtBpm(35.1);
        double hrAt34_9Bpm = SteadyHeartRateAtBpm(34.9);
        double hrAt34_6Bpm = SteadyHeartRateAtBpm(34.6);
        double hrAt34_4Bpm = SteadyHeartRateAtBpm(34.4);
        double hrAt33_6Bpm = SteadyHeartRateAtBpm(33.6);
        double hrAt33_4Bpm = SteadyHeartRateAtBpm(33.4);

        Assert.True(hrAt35_1Bpm > 65.0,
            $"Expected cold sympathetic elevation above resting 60 bpm at 35.1 C core / 24 C skin, got {hrAt35_1Bpm:0.0} bpm.");
        Assert.True(hrAt33_4Bpm < 55.0,
            $"Expected hypothermic bradycardia below resting 60 bpm at 33.4 C core, got {hrAt33_4Bpm:0.0} bpm.");
        Assert.True(Math.Abs(hrAt35_1Bpm - hrAt34_9Bpm) < 3.0,
            $"Heart rate jumped across 35.0 C: 35.1 C={hrAt35_1Bpm:0.0}, 34.9 C={hrAt34_9Bpm:0.0} bpm.");
        Assert.True(Math.Abs(hrAt34_6Bpm - hrAt34_4Bpm) < 3.0,
            $"Heart rate jumped across 34.5 C: 34.6 C={hrAt34_6Bpm:0.0}, 34.4 C={hrAt34_4Bpm:0.0} bpm.");
        Assert.True(Math.Abs(hrAt33_6Bpm - hrAt33_4Bpm) < 3.0,
            $"Heart rate jumped across 33.5 C: 33.6 C={hrAt33_6Bpm:0.0}, 33.4 C={hrAt33_4Bpm:0.0} bpm.");

        // Post-sprint 60 s heart-rate recovery (Imai 1994 / Cole 1999: ~15-35 bpm for baseline adult).
        var body = new Body();
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "road" };
        BodyTestHelpers.StepSeconds(body, new Walk(TestValues.Mps(4.2), GradePct.Pct(4.0), LoadKg.Zero), ctx, 60);
        double peakHeartRateBpm = body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        BodyTestHelpers.StepSeconds(body, new Stand(), ctx, 60);
        double recovery60sBpm = peakHeartRateBpm - body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        Assert.InRange(recovery60sBpm, 14.0, 38.0);
    }
}
