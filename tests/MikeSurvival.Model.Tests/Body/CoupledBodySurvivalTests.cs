namespace MikeSurvival.Model.Tests;

/// <summary>
/// Coupled multi-hour end-to-end physiology system-invariant tests exercising
/// real interacting subsystems (locomotion, thermoregulation, clothing moisture,
/// hydration/sodium, nutrition/Forbes-Hall, muscle damage, muscle pools, and sleep).
/// </summary>
public class CoupledBodySurvivalTests
{
    private static bool IsFinite(double value) => double.IsFinite(value);

    [Fact]
    public void SweatInducedWettingDuringColdClimb_CausesFasterAfterdropHypothermiaAndGripLossAtRest()
    {
        var wetClimber = new Body();
        wetClimber.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(2.2);
        wetClimber.State.Clothing.WaterproofFrac = Fraction.Of(0.85);
        wetClimber.State.Clothing.WindproofFrac = Fraction.Of(0.85);
        wetClimber.State.Clothing.WetnessFrac = Fraction.Zero;

        var climbEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(-5.0),
            WindSpeedMps = TestValues.Mps(0.2),
            RelativeHumidityFrac = Fraction.Of(0.65),
            SolarRadiationWPerM2 = IrradianceWPerM2.Zero,
            PrecipitationFrac = Fraction.Zero,
        };
        SimContext climbCtx = BodyTestHelpers.SurvivalContext(climbEnv, hourOfDay: 10.0, surfaceName: "dirt");
        var uphillMarch = new March(TestValues.Mps(1.4), GradePct.Pct(12.0), TestValues.Kg(20.0));

        double startCoreTempC = wetClimber.State.Thermal.CoreTempC.Celsius().ToDisplayDouble();
        BodyTestHelpers.StepMinutes(wetClimber, uphillMarch, climbCtx, 90, requirePerformed: true);

        double postClimbCoreTempC = wetClimber.State.Thermal.CoreTempC.Celsius().ToDisplayDouble();
        double postClimbWetnessFrac = wetClimber.State.Clothing.WetnessFrac.ToDisplayDouble();
        Assert.True(postClimbCoreTempC > startCoreTempC + 0.5,
            $"Heavy cold uphill march should raise core temp from {startCoreTempC:0.00} C, got {postClimbCoreTempC:0.00} C.");
        Assert.True(postClimbWetnessFrac > 0.15,
            $"Low-breathability shell during heavy climb with zero precipitation must accumulate sweat > 0.15, got {postClimbWetnessFrac:0.000}.");

        // Dry control starts the exposed rest in an identical dry winter shell at the same post-climb body state.
        var dryControl = new Body(wetClimber.State.Clone());
        dryControl.State.Clothing.WetnessFrac = Fraction.Zero;

        var exposedRestEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(-15.0),
            WindSpeedMps = TestValues.Mps(8.0),
            RelativeHumidityFrac = Fraction.Of(0.65),
            SolarRadiationWPerM2 = IrradianceWPerM2.Zero,
            PrecipitationFrac = Fraction.Zero,
        };
        SimContext restCtx = BodyTestHelpers.SurvivalContext(exposedRestEnv, hourOfDay: 11.5);

        double wetPeakShiverWatts = 0.0;
        double dryPeakShiverWatts = 0.0;
        for (int m = 0; m < 120; m++)
        {
            wetClimber.Perform(new Stand(), restCtx, WorldHours.Hours(1.0 / 60.0));
            dryControl.Perform(new Stand(), restCtx, WorldHours.Hours(1.0 / 60.0));
            wetPeakShiverWatts = Math.Max(wetPeakShiverWatts, wetClimber.State.Thermal.LastShiveringWatts.W().ToDisplayDouble());
            dryPeakShiverWatts = Math.Max(dryPeakShiverWatts, dryControl.State.Thermal.LastShiveringWatts.W().ToDisplayDouble());
        }

        double wetEndCoreTempC = wetClimber.State.Thermal.CoreTempC.Celsius().ToDisplayDouble();
        double dryEndCoreTempC = dryControl.State.Thermal.CoreTempC.Celsius().ToDisplayDouble();
        double wetDropTempC = postClimbCoreTempC - wetEndCoreTempC;
        double dryDropTempC = postClimbCoreTempC - dryEndCoreTempC;

        Assert.True(wetDropTempC > dryDropTempC && wetEndCoreTempC < dryEndCoreTempC,
            $"Sweat-wetted shell must cool core strictly faster than dry control: wet {postClimbCoreTempC:0.00}->{wetEndCoreTempC:0.00} C vs dry {postClimbCoreTempC:0.00}->{dryEndCoreTempC:0.00} C.");
        Assert.True(wetPeakShiverWatts > dryPeakShiverWatts && wetPeakShiverWatts > 50.0,
            $"Sweat-wetted shell must drive harder shivering: wet peak {wetPeakShiverWatts:0.0} W vs dry {dryPeakShiverWatts:0.0} W.");

        double wetColdGripFrac = wetClimber.State.Thermal.ColdGripMultiplier().ToDisplayDouble();
        double dryColdGripFrac = dryControl.State.Thermal.ColdGripMultiplier().ToDisplayDouble();
        double wetMaxCarryKg = wetClimber.State.HeaviestOneHandCarryKg.Kg().ToDisplayDouble();
        double dryMaxCarryKg = dryControl.State.HeaviestOneHandCarryKg.Kg().ToDisplayDouble();
        double freshMaxCarryKg = Energy.FreshOneHandCarryMaxKg.Kg().ToDisplayDouble();

        Assert.True(wetColdGripFrac < 1.0 && wetColdGripFrac < dryColdGripFrac,
            $"Sweat-wetted climber must lose more cold grip than dry control: wet {wetColdGripFrac:0.000} vs dry {dryColdGripFrac:0.000}.");
        Assert.True(wetMaxCarryKg < dryMaxCarryKg && wetMaxCarryKg < freshMaxCarryKg,
            $"Sweat-wetted max one-hand carry ({wetMaxCarryKg:0.00} kg) must drop strictly below dry control ({dryMaxCarryKg:0.00} kg) and fresh ({freshMaxCarryKg:0.00} kg).");

        // A concrete sub-fresh load between the wet and dry limits must be refused on the wet climber yet still carried by the dry control.
        double subFreshCarryKg = 0.5 * (wetMaxCarryKg + dryMaxCarryKg);
        Assert.True(subFreshCarryKg < freshMaxCarryKg);
        var testCarry = new HandCarry(TestValues.Mps(1.0), GradePct.Pct(0.0), TestValues.Kg(subFreshCarryKg));
        Assert.False(wetClimber.Perform(testCarry, restCtx, WorldHours.Hours(1.0 / 60.0)).Performed);
        Assert.True(dryControl.Perform(testCarry, restCtx, WorldHours.Hours(1.0 / 60.0)).Performed);

        Assert.True(IsFinite(wetClimber.State.Thermal.CoreTempC.Celsius().ToDisplayDouble())
            && IsFinite(wetClimber.State.Thermal.SkinTempC.Celsius().ToDisplayDouble()));
    }

    [Fact]
    public void HotDehydratedMarchVsPlainWater_ProducesHyperthermiaPlasmaSodiumDilutionAndMonotonicPaceDrop()
    {
        var hotEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(36.0),
            RelativeHumidityFrac = Fraction.Of(0.40),
            SolarRadiationWPerM2 = IrradianceWPerM2.WPerM2(650.0),
            WindSpeedMps = TestValues.Mps(1.5),
            PrecipitationFrac = Fraction.Zero,
        };
        var march = new Walk(TestValues.Mps(1.4), GradePct.Pct(2.0), TestValues.Kg(15.0));

        var unhydrated = new Body();
        var plainWater = new Body();
        unhydrated.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(1.15);
        plainWater.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(1.15);
        // Both start fed and eat a midday carbohydrate snack so 6 h heat/hydration strain is not masked by running out of fuel.
        var preMarchMeal = new EatMeal(
            EnergyKcal.Kcal(1400.0),
            EnergyKcal.Kcal(300.0),
            EnergyKcal.Kcal(200.0),
            VolumeL.Zero, MassKg.Zero);
        unhydrated.Perform(preMarchMeal);
        plainWater.Perform(preMarchMeal);

        double initialPaceUnhydratedMps = 0.0;
        var hourlyPacesUnhydratedMps = new List<double>();
        double unhydratedPeakCoreTempC = 0.0;
        for (int h = 0; h < 6; h++)
        {
            if (h == 3)
            {
                var snack = new EatMeal(EnergyKcal.Kcal(800.0), EnergyKcal.Zero, EnergyKcal.Zero, VolumeL.Zero, MassKg.Zero);
                unhydrated.Perform(snack);
                plainWater.Perform(snack);
            }
            for (int m = 0; m < 60; m++)
            {
                if (m % 30 == 0)
                    Assert.True(plainWater.Perform(new Drink(VolumeL.L(0.4))).Performed);

                SimContext ctx = BodyTestHelpers.SurvivalContext(hotEnv, hourOfDay: 10.0 + h + m / 60.0, surfaceName: "dirt");
                PerformResult unhydratedResult = unhydrated.Perform(march, ctx, WorldHours.Hours(1.0 / 60.0));
                PerformResult waterResult = plainWater.Perform(march, ctx, WorldHours.Hours(1.0 / 60.0));
                Assert.True(unhydratedResult.Performed && waterResult.Performed);
                if (h == 0 && m == 0)
                    initialPaceUnhydratedMps = unhydratedResult.CreditedPaceMps.Mps().ToDisplayDouble();
                unhydratedPeakCoreTempC = Math.Max(unhydratedPeakCoreTempC, unhydrated.State.Thermal.CoreTempC.Celsius().ToDisplayDouble());
                if (m == 59)
                    hourlyPacesUnhydratedMps.Add(unhydratedResult.CreditedPaceMps.Mps().ToDisplayDouble());
            }
        }

        double unhydratedDehydrationPct = unhydrated.State.Hydration.DehydrationPct.Points().ToDisplayDouble();
        double unhydratedCoreTempC = unhydrated.State.Thermal.CoreTempC.Celsius().ToDisplayDouble();
        double unhydratedHeartRateBpm = unhydrated.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        double unhydratedTunnelVisionFrac = unhydrated.State.Cardio.TunnelVisionFrac.ToDisplayDouble();
        BodyStatus unhydratedStatus = unhydrated.GetStatus();

        Assert.True(unhydratedDehydrationPct >= 5.0, $"Expected unhydrated dehydration >= 5%, got {unhydratedDehydrationPct:0.00}%.");
        Assert.True(unhydratedPeakCoreTempC > 38.5, $"Expected unhydrated peak core temp > 38.5 C, got {unhydratedPeakCoreTempC:0.00} C.");
        Assert.True(unhydratedHeartRateBpm > 135.0, $"Expected unhydrated heart rate > 135 bpm, got {unhydratedHeartRateBpm:0.0}.");
        Assert.True(unhydratedTunnelVisionFrac > 0.0, $"Expected tunnel vision > 0, got {unhydratedTunnelVisionFrac:0.000}.");
        Assert.True(unhydratedStatus.VitalStatus >= VitalStatus.Strained, $"Expected Strained+, got {unhydratedStatus.VitalStatus}.");

        // Credited pace drops across the march as dehydration and thermal strain mount
        // (after hour 1->2 sweat-wetting of the initially dry 1.15 clo jacket stabilizes).
        for (int i = 2; i < hourlyPacesUnhydratedMps.Count; i++)
        {
            Assert.True(hourlyPacesUnhydratedMps[i] <= hourlyPacesUnhydratedMps[i - 1] + 1e-6,
                $"Unhydrated pace rose between hour {i} ({hourlyPacesUnhydratedMps[i - 1]:0.000} m/s) and hour {i + 1} ({hourlyPacesUnhydratedMps[i]:0.000} m/s).");
        }
        Assert.True(hourlyPacesUnhydratedMps[^1] < initialPaceUnhydratedMps && hourlyPacesUnhydratedMps[^1] < hourlyPacesUnhydratedMps[0],
            $"Unhydrated credited pace should fall over 6 h hot march: init={initialPaceUnhydratedMps:0.000}, h1={hourlyPacesUnhydratedMps[0]:0.000}, end={hourlyPacesUnhydratedMps[^1]:0.000}.");
        Assert.True(hourlyPacesUnhydratedMps[^1] < 1.30,
            $"Unhydrated credited pace should drop well below asked 1.4 m/s, got {hourlyPacesUnhydratedMps[^1]:0.000}.");

        double waterDehydrationPct = plainWater.State.Hydration.DehydrationPct.Points().ToDisplayDouble();
        double waterCoreTempC = plainWater.State.Thermal.CoreTempC.Celsius().ToDisplayDouble();
        double waterHeartRateBpm = plainWater.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        double waterSodiumMmolL = plainWater.State.Hydration.PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble();
        double unhydratedSodiumMmolL = unhydrated.State.Hydration.PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble();

        Assert.True(waterDehydrationPct < 3.0, $"Plain-water replacement should stay < 3% dehydrated, got {waterDehydrationPct:0.00}%.");
        Assert.True(waterCoreTempC < unhydratedCoreTempC, $"Plain-water core ({waterCoreTempC:0.00} C) should stay below unhydrated ({unhydratedCoreTempC:0.00} C).");
        Assert.True(waterHeartRateBpm < unhydratedHeartRateBpm, $"Plain-water heart rate ({waterHeartRateBpm:0.0} bpm) should stay below unhydrated ({unhydratedHeartRateBpm:0.0} bpm).");
        // With 40 mmol/L sweat sodium and 0.8 L/h plain water over 6 h, total body water conservation dilutes sodium below baseline (140) and far below unhydrated hypernatremia.
        Assert.True(waterSodiumMmolL < 139.5 && waterSodiumMmolL < unhydratedSodiumMmolL - 4.0,
            $"Plain water without salt during heavy sweat should dilute plasma sodium below baseline and unhydrated: water={waterSodiumMmolL:0.00} vs unhydrated={unhydratedSodiumMmolL:0.00} mmol/L.");

        Assert.True(IsFinite(unhydratedCoreTempC) && IsFinite(unhydratedHeartRateBpm)
            && IsFinite(unhydratedSodiumMmolL) && IsFinite(waterSodiumMmolL));
    }

    /// <summary>Verifies three-day fasting and loaded mountain circuit bounds against
    /// Forbes-Hall (Hall 2008) tissue partitioning and downhill muscle damage recovery.</summary>
    [Fact]
    public void ThreeDayStarvationAndLoadedMountainCircuit_FollowsFatLeanAndMuscleDamageEndStateBounds()
    {
        var body = new Body();
        double startFatKg = body.State.Nutrition.FatMassKg.Kg().ToDisplayDouble();
        double startLeanKg = body.State.Nutrition.LeanMassKg.Kg().ToDisplayDouble();
        double startMassKg = body.State.BodyMassKg.Kg().ToDisplayDouble();
        double startVo2maxWatts = body.State.FreshVo2maxWatts.W().ToDisplayDouble();
        double startBasalWatts = body.State.Nutrition.BasalWatts(false).W().ToDisplayDouble();

        LoadKg packKg = TestValues.Kg(18.0);
        var climb = new March(TestValues.Mps(0.65), GradePct.Pct(3.0), packKg);
        var descent = new March(TestValues.Mps(2.0), GradePct.Pct(-14.0), packKg);

        static SimContext CircuitContext(double hour, bool sleeping = false)
            => BodyTestHelpers.SurvivalContext(sleeping: sleeping, hourOfDay: hour, surfaceName: "dirt");

        for (int day = 0; day < 3; day++)
        {
            // 4 h loaded climb (06:00-10:00)
            BodyTestHelpers.StepMinutesWithClock(body, climb, h => CircuitContext(h), 6.0, 240, requirePerformed: true);

            // 2 h steep descent (10:00-12:00)
            BodyTestHelpers.StepMinutesWithClock(body, descent, h => CircuitContext(h), 10.0, 120, requirePerformed: true);
            double postDescentDamagePct = body.State.MuscleDamagePct.Percent().ToDisplayDouble();
            Assert.True(postDescentDamagePct > 15.0,
                $"Downhill legs on day {day + 1} must accrue MuscleDamagePct > 15%, got {postDescentDamagePct:0.0}%.");

            // Midday small ration (500 kcal, 1.5 L water, 1 g sodium split across stomach limit) + 10 h camp rest
            Assert.True(body.Perform(new Eat(EnergyKcal.Kcal(500.0))).Performed);
            Assert.True(body.Perform(new Drink(VolumeL.L(0.75), MassKg.Kg(0.0005))).Performed);
            BodyTestHelpers.StepMinutesWithClock(body, new Stand(), h => CircuitContext(h), 12.0, 60);
            Assert.True(body.Perform(new Drink(VolumeL.L(0.75), MassKg.Kg(0.0005))).Performed);
            BodyTestHelpers.StepMinutesWithClock(body, new Stand(), h => CircuitContext(h), 13.0, 9 * 60);

            Assert.True(body.State.WalkedSinceSleepHours.Hours().ToDisplayDouble() > 5.0);

            // 8 h sleep (22:00-06:00)
            BodyTestHelpers.StepMinutesWithClock(body, new Stand(), h => CircuitContext(h, sleeping: true), 22.0, 480);

            Assert.Equal(WorldHours.Zero, body.State.WalkedSinceSleepHours);
            Assert.Equal(0.0, body.State.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Fast).Points().ToDisplayDouble(), 3);
            Assert.Equal(0.0, body.State.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Middle).Points().ToDisplayDouble(), 3);
            Assert.True(body.State.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Slow).Points().ToDisplayDouble() > 0.5,
                $"Slow structural deficit should persist after 8 h sleep on day {day + 1}.");
        }

        double endLiverG = body.State.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble();
        double endFatKg = body.State.Nutrition.FatMassKg.Kg().ToDisplayDouble();
        double endLeanKg = body.State.Nutrition.LeanMassKg.Kg().ToDisplayDouble();
        double endMassKg = body.State.BodyMassKg.Kg().ToDisplayDouble();
        double endVo2maxWatts = body.State.FreshVo2maxWatts.W().ToDisplayDouble();
        double endBasalWatts = body.State.Nutrition.BasalWatts(false).W().ToDisplayDouble();
        double endMuscleDamagePct = body.State.MuscleDamagePct.Percent().ToDisplayDouble();

        Assert.True(endLiverG < 15.0, $"Expected liver glycogen < 15 g after 72 h deficit circuit, got {endLiverG:0.0} g.");
        Assert.True(endFatKg < startFatKg, $"Expected FatMassKg drop: {startFatKg:0.000} -> {endFatKg:0.000}.");
        Assert.True(endLeanKg < startLeanKg, $"Expected LeanMassKg drop: {startLeanKg:0.000} -> {endLeanKg:0.000}.");
        Assert.True(endMassKg < startMassKg, $"Expected BodyMassKg drop: {startMassKg:0.000} -> {endMassKg:0.000}.");
        Assert.True(endVo2maxWatts < startVo2maxWatts, $"Expected FreshVo2maxWatts drop: {startVo2maxWatts:0.0} -> {endVo2maxWatts:0.0}.");
        Assert.True(endBasalWatts < startBasalWatts, $"Expected BasalWatts drop: {startBasalWatts:0.0} -> {endBasalWatts:0.0}.");
        Assert.True(endMuscleDamagePct > 10.0,
            $"Expected 72 h residual MuscleDamagePct > 10%, got {endMuscleDamagePct:0.0}%.");

        TerrainMultiplier dirtTerrain = BodyState.LookupSurface("dirt").TerrainMultiplier;
        double damagedSustainablePaceMps = BodyState.SustainablePaceMps(
            body.State.BodyMassKg, packKg, GradePct.Pct(-14.0), body.State.MuscleDamagePct,
            dirtTerrain,
            body.State.GroupLimitWattsNow(GroupKind.Legs, HourOfDay.Hours(6.0)),
            GroupKind.Legs).Mps().ToDisplayDouble();
        double freshSustainablePaceMps = BodyState.SustainablePaceMps(
            Energy.ReferenceBodyMassKg, packKg, GradePct.Pct(-14.0), MuscleDamagePct.Zero,
            dirtTerrain,
            new BodyState().GroupLimitWattsNow(GroupKind.Legs, HourOfDay.Hours(6.0)),
            GroupKind.Legs).Mps().ToDisplayDouble();
        Assert.True(damagedSustainablePaceMps < freshSustainablePaceMps,
            $"Muscle damage plus lean/glycogen loss must cut sustainable pace: {damagedSustainablePaceMps:0.000} vs {freshSustainablePaceMps:0.000} m/s.");

        Assert.True(IsFinite(body.State.Thermal.CoreTempC.Celsius().ToDisplayDouble()));
        Assert.True(IsFinite(body.State.Hydration.TotalBodyWaterL.Liters().ToDisplayDouble()));
        Assert.True(IsFinite(body.State.Hydration.PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble()));
        Assert.True(IsFinite(body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble()));
        Assert.True(IsFinite(body.State.Cardio.BreathingRateBreathsPerMin.BreathsPerMin().ToDisplayDouble()));
        Assert.True(IsFinite(body.State.GlycogenStorePct.Percent().ToDisplayDouble()));
        Assert.InRange(body.State.Thermal.CoreTempC.Celsius().ToDisplayDouble(), 32.0, 40.5);
        Assert.InRange(body.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble(), 35.0, 190.0);
    }

    [Fact]
    public void HighAltitudeBarometricHypoxia_ReducesAerobicCapacityElevatesBreathingAndScalesThermalTransfer()
    {
        // 1. Acute hypobaric hypoxia at 4,000 m ASL vs sea level (Fulco et al. 1998; Wehrlin & Hallén 2006; West 2012).
        var seaEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(10.0),
            WindSpeedMps = TestValues.Mps(4.0),
            RelativeHumidityFrac = Fraction.Of(0.45),
            SolarRadiationWPerM2 = IrradianceWPerM2.Zero,
            ElevationAslMeters = Meter.Zero,
        };
        var alpineEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(10.0),
            WindSpeedMps = TestValues.Mps(4.0),
            RelativeHumidityFrac = Fraction.Of(0.45),
            SolarRadiationWPerM2 = IrradianceWPerM2.Zero,
            ElevationAslMeters = Meter.Create(4000.0),
        };

        // ISA hypsometry auto-derives ~61.6 kPa at 4,000 m ASL vs 101.325 kPa at sea level.
        Assert.InRange(seaEnv.StationPressureKpa.Kpa().ToDisplayDouble(), 101.0, 101.5);
        Assert.InRange(alpineEnv.StationPressureKpa.Kpa().ToDisplayDouble(), 60.5, 63.0);

        var seaBody = new Body();
        var alpineBody = new Body();
        var climb = new March(TestValues.Mps(1.0), GradePct.Pct(6.0), TestValues.Kg(10.0));
        HourOfDay hour = HourOfDay.Hours(11.0);
        var seaCtx = new SimContext { Environment = seaEnv, SurfaceName = "dirt", HourOfDay = hour };
        var alpineCtx = new SimContext { Environment = alpineEnv, SurfaceName = "dirt", HourOfDay = hour };

        double seaEffortWatts = 0.0;
        double alpineEffortWatts = 0.0;
        for (int m = 0; m < 15; m++)
        {
            PerformResult seaResult = seaBody.Perform(climb, seaCtx, WorldHours.Hours(1.0 / 60.0));
            PerformResult alpineResult = alpineBody.Perform(climb, alpineCtx, WorldHours.Hours(1.0 / 60.0));
            Assert.True(seaResult.Performed && alpineResult.Performed);
            seaEffortWatts = seaResult.Tick!.EffortWatts.W().ToDisplayDouble();
            alpineEffortWatts = alpineResult.Tick!.EffortWatts.W().ToDisplayDouble();
        }

        // VO2max & CriticalPower drop ~16.25% at 4,000 m ASL (15-20% published acute hypoxia range).
        double vo2maxRatio = alpineBody.State.EffectiveVo2maxWatts.W().ToDisplayDouble()
            / seaBody.State.EffectiveVo2maxWatts.W().ToDisplayDouble();
        double criticalPowerRatio = alpineBody.State.CriticalPowerWatts(hour).W().ToDisplayDouble()
            / seaBody.State.CriticalPowerWatts(hour).W().ToDisplayDouble();
        Assert.InRange(vo2maxRatio, 0.80, 0.86);
        Assert.InRange(criticalPowerRatio, 0.80, 0.86);

        // At matched submaximal wattage, acute hypoxic ventilatory drive + elevated relative %VO2max
        // drive significantly faster breathing and higher heart rate at 4,000 m.
        Assert.InRange(Math.Abs(alpineEffortWatts - seaEffortWatts), 0.0, 5.0);
        double seaBreathingPerMin = seaBody.State.Cardio.BreathingRateBreathsPerMin.BreathsPerMin().ToDisplayDouble();
        double alpineBreathingPerMin = alpineBody.State.Cardio.BreathingRateBreathsPerMin.BreathsPerMin().ToDisplayDouble();
        double seaHeartRateBpm = seaBody.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        double alpineHeartRateBpm = alpineBody.State.Cardio.HeartRateBpm.PerMin().ToDisplayDouble();
        Assert.True(alpineBreathingPerMin > seaBreathingPerMin + 4.0,
            $"Expected 4,000 m hypoxic breathing ({alpineBreathingPerMin:F1}/min) > sea level ({seaBreathingPerMin:F1}/min) at matched wattage.");
        Assert.True(alpineHeartRateBpm > seaHeartRateBpm + 4.0,
            $"Expected 4,000 m heart rate ({alpineHeartRateBpm:F1} bpm) > sea level ({seaHeartRateBpm:F1} bpm) at matched wattage.");

        // 2. Barometric pressure thermal scaling: thinner air at 4,000 m lowers forced convective heat transfer
        //    h_c ~ (P/P0)^0.55 while raising Lewis evaporative coefficient L_R ~ (P0/P).
        var coldSea = new Body();
        var coldAlpine = new Body();
        coldSea.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(0.5);
        coldAlpine.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(0.5);
        var coldWindSea = new EnvironmentState
        {
            AmbientTempC = TempC.C(0.0),
            WindSpeedMps = TestValues.Mps(8.0),
            RelativeHumidityFrac = Fraction.Of(0.50),
            ElevationAslMeters = Meter.Zero,
        };
        var coldWindAlpine = coldWindSea with { ElevationAslMeters = Meter.Create(4000.0) };
        coldSea.Perform(new Stand(), new SimContext { Environment = coldWindSea, HourOfDay = hour }, WorldHours.Hours(5.0 / 60.0));
        coldAlpine.Perform(new Stand(), new SimContext { Environment = coldWindAlpine, HourOfDay = hour }, WorldHours.Hours(5.0 / 60.0));
        double dryLossSeaWatts = coldSea.State.Thermal.LastDryHeatLossWatts.W().ToDisplayDouble();
        double dryLossAlpineWatts = coldAlpine.State.Thermal.LastDryHeatLossWatts.W().ToDisplayDouble();
        Assert.True(dryLossAlpineWatts < dryLossSeaWatts * 0.96,
            $"Expected lower dry convective loss in thinner 4,000 m air ({dryLossAlpineWatts:F1} W) vs sea level ({dryLossSeaWatts:F1} W).");

        // Warm humid sweat-limited regime (high relative humidity so evaporation is E_max-limited by Lewis coefficient L_R):
        var humidSea = new Body();
        var humidAlpine = new Body();
        humidSea.State.Thermal.CoreTempC = TempC.C(38.2);
        humidSea.State.Thermal.SkinTempC = TempC.C(35.5);
        humidAlpine.State.Thermal.CoreTempC = TempC.C(38.2);
        humidAlpine.State.Thermal.SkinTempC = TempC.C(35.5);
        humidSea.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(0.35);
        humidAlpine.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(0.35);
        var humidSeaEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(33.0),
            WindSpeedMps = TestValues.Mps(2.0),
            RelativeHumidityFrac = Fraction.Of(0.85),
            ElevationAslMeters = Meter.Zero,
        };
        var humidAlpineEnv = humidSeaEnv with { ElevationAslMeters = Meter.Create(4000.0) };
        humidSea.Perform(new Stand(), new SimContext { Environment = humidSeaEnv, HourOfDay = hour }, WorldHours.Hours(2.0 / 60.0));
        humidAlpine.Perform(new Stand(), new SimContext { Environment = humidAlpineEnv, HourOfDay = hour }, WorldHours.Hours(2.0 / 60.0));
        double evapSeaWatts = humidSea.State.Thermal.LastEvapHeatLossWatts.W().ToDisplayDouble();
        double evapAlpineWatts = humidAlpine.State.Thermal.LastEvapHeatLossWatts.W().ToDisplayDouble();
        Assert.True(evapAlpineWatts > evapSeaWatts * 1.15,
            $"Expected higher E_max evaporative cooling at 4,000 m via L_R ~ P0/P ({evapAlpineWatts:F1} W) vs sea level ({evapSeaWatts:F1} W).");
    }
}
