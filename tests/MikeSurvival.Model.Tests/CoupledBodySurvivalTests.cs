namespace MikeSurvival.Model.Tests;

/// <summary>
/// Coupled multi-hour end-to-end physiology system-invariant tests exercising
/// real interacting subsystems (locomotion, thermoregulation, clothing moisture,
/// hydration/sodium, nutrition/Forbes-Hall, EIMD, muscle pools, and sleep).
/// </summary>
public class CoupledBodySurvivalTests
{
    private static bool IsFinite(IFormattable quantity) => double.IsFinite(Num(quantity));

    [Fact]
    public void SweatInducedWettingDuringColdClimb_CausesFasterAfterdropHypothermiaAndGripLossAtRest()
    {
        var wetClimber = new Body();
        wetClimber.State.Clothing.DryInsulationClo = Fraction.Of(2.2);
        wetClimber.State.Clothing.WaterproofFrac = Fraction.Of(0.85);
        wetClimber.State.Clothing.WindproofFrac = Fraction.Of(0.85);
        wetClimber.State.Clothing.WetnessFrac = Fraction.Zero;

        var climbEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(-5.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(0.2)),
            RelativeHumidityFrac = Fraction.Of(0.65),
            SolarRadiationWPerM2 = Fraction.Zero,
            PrecipitationFrac = Fraction.Zero,
        };
        var climbCtx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            AmbientHydration = false,
            Environment = climbEnv,
            SurfaceName = "dirt",
            HourOfDay = HourOfDay.Hours(10.0),
        };
        var uphillMarch = new March(
            SpeedMps.Mps(Fraction.Of(1.4)),
            GradePct.Pct(12.0),
            LoadKg.From(Kilogram.Create(20.0)));

        double startCoreC = Num(wetClimber.State.Thermal.CoreTempC);
        for (int m = 0; m < 90; m++)
        {
            PerformResult step = wetClimber.Perform(uphillMarch, climbCtx, WorldHours.Hours(1.0 / 60.0));
            Assert.True(step.Performed);
        }

        double postClimbCoreC = Num(wetClimber.State.Thermal.CoreTempC);
        double postClimbWetness = Num(wetClimber.State.Clothing.WetnessFrac);
        Assert.True(postClimbCoreC > startCoreC + 0.5,
            $"Heavy cold uphill march should raise core temp from {startCoreC:0.00} C, got {postClimbCoreC:0.00} C");
        Assert.True(postClimbWetness > 0.15,
            $"Low-breathability shell during heavy climb with zero precip must accumulate sweat > 0.15, got {postClimbWetness:0.000}");

        // Dry control starts the exposed rest in an identical dry winter shell at the same post-climb body state.
        var dryControl = new Body(wetClimber.State.Clone());
        dryControl.State.Clothing.WetnessFrac = Fraction.Zero;

        var exposedRestEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(-15.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(8.0)),
            RelativeHumidityFrac = Fraction.Of(0.65),
            SolarRadiationWPerM2 = Fraction.Zero,
            PrecipitationFrac = Fraction.Zero,
        };
        var restCtx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            AmbientHydration = false,
            Environment = exposedRestEnv,
            HourOfDay = HourOfDay.Hours(11.5),
        };

        double wetPeakShiverW = 0.0;
        double dryPeakShiverW = 0.0;
        for (int m = 0; m < 120; m++)
        {
            wetClimber.Perform(new Stand(), restCtx, WorldHours.Hours(1.0 / 60.0));
            dryControl.Perform(new Stand(), restCtx, WorldHours.Hours(1.0 / 60.0));
            wetPeakShiverW = Math.Max(wetPeakShiverW, Num(wetClimber.State.Thermal.LastShiveringWatts));
            dryPeakShiverW = Math.Max(dryPeakShiverW, Num(dryControl.State.Thermal.LastShiveringWatts));
        }

        double wetEndCoreC = Num(wetClimber.State.Thermal.CoreTempC);
        double dryEndCoreC = Num(dryControl.State.Thermal.CoreTempC);
        double wetDropC = postClimbCoreC - wetEndCoreC;
        double dryDropC = postClimbCoreC - dryEndCoreC;

        Assert.True(wetDropC > dryDropC && wetEndCoreC < dryEndCoreC,
            $"Sweat-wetted shell must cool core strictly faster than dry control: wet {postClimbCoreC:0.00}->{wetEndCoreC:0.00} C vs dry {postClimbCoreC:0.00}->{dryEndCoreC:0.00} C");
        Assert.True(wetPeakShiverW > dryPeakShiverW && wetPeakShiverW > 50.0,
            $"Sweat-wetted shell must drive harder shivering: wet peak {wetPeakShiverW:0.0} W vs dry {dryPeakShiverW:0.0} W");

        double coldGrip = Num(wetClimber.State.Thermal.ColdGripMultiplier());
        Assert.True(coldGrip < 1.0, $"Cold exposure must reduce grip multiplier < 1.0, got {coldGrip:0.000}");
        Assert.True(Num(wetClimber.State.HeaviestOneHandCarryKg) < Num(Energy.FreshOneHandCarryMaxKg));

        // Heavy 20 kg hand carry (45% MVC) is refused once cold grip drops below 0.45.
        if (coldGrip < 0.45)
        {
            PerformResult carryAttempt = wetClimber.Perform(
                new HandCarry(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0), LoadKg.From(Kilogram.Create(20.0))),
                restCtx, WorldHours.Hours(1.0 / 60.0));
            Assert.False(carryAttempt.Performed);
        }
        else
        {
            double maxCarryKg = Num(wetClimber.State.HeaviestOneHandCarryKg);
            PerformResult heavyAttempt = wetClimber.Perform(
                new HandCarry(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0), LoadKg.From(Kilogram.Create(maxCarryKg + 0.5))),
                restCtx, WorldHours.Hours(1.0 / 60.0));
            Assert.False(heavyAttempt.Performed);
        }

        Assert.True(IsFinite(wetClimber.State.Thermal.CoreTempC) && IsFinite(wetClimber.State.Thermal.SkinTempC));
    }

    [Fact]
    public void HotDehydratedMarchVsPlainWater_ProducesHyperthermiaHyponatremiaAndMonotonicPaceDrop()
    {
        var hotEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(36.0),
            RelativeHumidityFrac = Fraction.Of(0.40),
            SolarRadiationWPerM2 = Fraction.Of(650.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(1.5)),
            PrecipitationFrac = Fraction.Zero,
        };
        var march = new Walk(SpeedMps.Mps(Fraction.Of(1.4)), GradePct.Pct(2.0), LoadKg.From(Kilogram.Create(15.0)));

        var unhydrated = new Body();
        var plainWater = new Body();
        unhydrated.State.Clothing.DryInsulationClo = Fraction.Of(1.15);
        plainWater.State.Clothing.DryInsulationClo = Fraction.Of(1.15);
        // Both start fed and eat a midday carb snack so 6 h heat/hydration test is not masked by starvation bonk.
        var preMarchMeal = new EatMeal(
            EnergyKcal.Kcal(Fraction.Of(1400.0)),
            EnergyKcal.Kcal(Fraction.Of(300.0)),
            EnergyKcal.Kcal(Fraction.Of(200.0)),
            VolumeL.Zero, MassKg.Zero);
        unhydrated.Perform(preMarchMeal);
        plainWater.Perform(preMarchMeal);

        double initialPaceUnhydrated = 0.0;
        var hourlyPacesUnhydrated = new List<double>();
        double uPeakCoreC = 0.0;
        for (int h = 0; h < 6; h++)
        {
            if (h == 3)
            {
                var snack = new EatMeal(EnergyKcal.Kcal(Fraction.Of(800.0)), EnergyKcal.Zero, EnergyKcal.Zero, VolumeL.Zero, MassKg.Zero);
                unhydrated.Perform(snack);
                plainWater.Perform(snack);
            }
            for (int m = 0; m < 60; m++)
            {
                if (m % 30 == 0)
                    Assert.True(plainWater.Perform(new Drink(VolumeL.L(0.4))).Performed);

                var ctx = new SimContext
                {
                    FoodFraction = FoodFraction.Fraction(0.0),
                    AmbientHydration = false,
                    Environment = hotEnv,
                    SurfaceName = "dirt",
                    HourOfDay = HourOfDay.Hours(10.0 + h + m / 60.0),
                };
                PerformResult uRes = unhydrated.Perform(march, ctx, WorldHours.Hours(1.0 / 60.0));
                PerformResult wRes = plainWater.Perform(march, ctx, WorldHours.Hours(1.0 / 60.0));
                Assert.True(uRes.Performed && wRes.Performed);
                if (h == 0 && m == 0) initialPaceUnhydrated = Num(uRes.CreditedPaceMps);
                uPeakCoreC = Math.Max(uPeakCoreC, Num(unhydrated.State.Thermal.CoreTempC));
                if (m == 59)
                    hourlyPacesUnhydrated.Add(Num(uRes.CreditedPaceMps));
            }
        }

        double uDehyPct = Num(unhydrated.State.Hydration.DehydrationPct);
        double uCoreC = Num(unhydrated.State.Thermal.CoreTempC);
        double uHrBpm = Num(unhydrated.State.Cardio.HeartRateBpm);
        double uTunnel = Num(unhydrated.State.Cardio.TunnelVisionFrac);
        BodyStatus uStatus = unhydrated.GetStatus();

        Assert.True(uDehyPct >= 5.0, $"Expected unhydrated dehydration >= 5%, got {uDehyPct:0.00}%");
        Assert.True(uPeakCoreC > 38.5, $"Expected unhydrated peak core temp > 38.5 C, got {uPeakCoreC:0.00} C");
        Assert.True(uHrBpm > 135.0, $"Expected unhydrated HR > 135 bpm, got {uHrBpm:0.0}");
        Assert.True(uTunnel > 0.0, $"Expected tunnel vision > 0, got {uTunnel:0.000}");
        Assert.True(uStatus.VitalStatus >= VitalStatus.Strained, $"Expected Strained+, got {uStatus.VitalStatus}");

        // Credited pace drops across the march as thermal/dehydration strain mounts.
        Assert.True(hourlyPacesUnhydrated[^1] < initialPaceUnhydrated && hourlyPacesUnhydrated[^1] < hourlyPacesUnhydrated[0],
            $"Unhydrated credited pace should fall over 6 h hot march: init={initialPaceUnhydrated:0.000}, h1={hourlyPacesUnhydrated[0]:0.000}, end={hourlyPacesUnhydrated[^1]:0.000}");
        Assert.True(hourlyPacesUnhydrated[^1] < 1.30,
            $"Unhydrated credited pace should drop well below asked 1.4 m/s, got {hourlyPacesUnhydrated[^1]:0.000}");

        double wDehyPct = Num(plainWater.State.Hydration.DehydrationPct);
        double wCoreC = Num(plainWater.State.Thermal.CoreTempC);
        double wHrBpm = Num(plainWater.State.Cardio.HeartRateBpm);
        double wNaMmolL = Num(plainWater.State.Hydration.PlasmaSodiumMmolL);
        double uNaMmolL = Num(unhydrated.State.Hydration.PlasmaSodiumMmolL);

        Assert.True(wDehyPct < 3.0, $"Plain-water replacement should stay < 3% dehydrated, got {wDehyPct:0.00}%");
        Assert.True(wCoreC < uCoreC, $"Plain-water core ({wCoreC:0.00} C) should stay below unhydrated ({uCoreC:0.00} C)");
        Assert.True(wHrBpm < uHrBpm, $"Plain-water HR ({wHrBpm:0.0} bpm) should stay below unhydrated ({uHrBpm:0.0} bpm)");
        // With 40 mmol/L sweat Na and 0.8 L/h plain water over 6 h, TBW conservation dilutes Na below baseline (140) and far below unhydrated hypernatremia.
        Assert.True(wNaMmolL < 139.5 && wNaMmolL < uNaMmolL - 4.0,
            $"Plain water without salt during heavy sweat should dilute plasma Na below baseline & unhydrated: water={wNaMmolL:0.00} vs unhydrated={uNaMmolL:0.00} mmol/L");

        Assert.True(IsFinite(unhydrated.State.Thermal.CoreTempC) && IsFinite(unhydrated.State.Cardio.HeartRateBpm)
            && IsFinite(unhydrated.State.Hydration.PlasmaSodiumMmolL) && IsFinite(plainWater.State.Hydration.PlasmaSodiumMmolL));
    }

    [Fact]
    public void ThreeDayStarvationAndLoadedMountainCircuit_FollowsForbesHallAndEimdEndStateBounds()
    {
        var body = new Body();
        double startFatKg = Num(body.State.Nutrition.FatMassKg);
        double startLeanKg = Num(body.State.Nutrition.LeanMassKg);
        double startMassKg = Num(body.State.BodyMassKg);
        double startVo2W = Num(body.State.FreshVo2maxWatts);
        double startBmrW = Num(body.State.Nutrition.BasalWatts(false));

        var pack = LoadKg.From(Kilogram.Create(18.0));
        var climb = new March(SpeedMps.Mps(Fraction.Of(0.65)), GradePct.Pct(3.0), pack);
        var descent = new March(SpeedMps.Mps(Fraction.Of(2.0)), GradePct.Pct(-14.0), pack);

        SimContext Ctx(double hour, bool sleeping = false) => new()
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            AmbientHydration = false,
            Sleeping = sleeping,
            SurfaceName = "dirt",
            HourOfDay = HourOfDay.Hours(hour % 24.0),
        };

        double freshDescentPace = Num(body.Perform(descent, Ctx(6.0), WorldHours.Hours(1.0 / 60.0)).CreditedPaceMps);
        // Reset back to exact fresh state for the 72 h circuit.
        body = new Body();

        double maxPostDescentEimdPct = 0.0;
        for (int day = 0; day < 3; day++)
        {
            // 4 h loaded climb (06:00-10:00)
            for (int m = 0; m < 240; m++)
                Assert.True(body.Perform(climb, Ctx(6.0 + m / 60.0), WorldHours.Hours(1.0 / 60.0)).Performed);

            // 2 h steep descent (10:00-12:00)
            for (int m = 0; m < 120; m++)
                Assert.True(body.Perform(descent, Ctx(10.0 + m / 60.0), WorldHours.Hours(1.0 / 60.0)).Performed);
            double postDescEimd = Num(body.State.EimdPct);
            maxPostDescentEimdPct = Math.Max(maxPostDescentEimdPct, postDescEimd);
            Assert.True(postDescEimd > 15.0,
                $"Downhill legs on day {day + 1} must accrue EimdPct > 15%, got {postDescEimd:0.0}%");

            // Midday small ration (500 kcal, 1.5 L water, 1 g Na split across stomach limit) + 10 h camp rest
            Assert.True(body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(500.0)))).Performed);
            Assert.True(body.Perform(new Drink(VolumeL.L(0.75), MassKg.From(Kilogram.Create(0.0005)))).Performed);
            for (int m = 0; m < 60; m++)
                body.Perform(new Stand(), Ctx(12.0 + m / 60.0), WorldHours.Hours(1.0 / 60.0));
            Assert.True(body.Perform(new Drink(VolumeL.L(0.75), MassKg.From(Kilogram.Create(0.0005)))).Performed);
            for (int m = 0; m < 9 * 60; m++)
                body.Perform(new Stand(), Ctx(13.0 + m / 60.0), WorldHours.Hours(1.0 / 60.0));

            Assert.True(Num(body.State.WalkedHoursSinceSleep) > 5.0);

            // 8 h sleep (22:00-06:00)
            for (int m = 0; m < 480; m++)
                body.Perform(new Stand(), Ctx(22.0 + m / 60.0, sleeping: true), WorldHours.Hours(1.0 / 60.0));

            Assert.Equal(WorldHours.Zero, body.State.WalkedHoursSinceSleep);
            Assert.Equal(0.0, Num(body.State.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Fast)), 3);
            Assert.Equal(0.0, Num(body.State.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Middle)), 3);
            Assert.True(Num(body.State.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Slow)) > 0.5,
                $"Slow structural deficit should persist after 8 h sleep on day {day + 1}");
        }

        double endLiverG = Num(body.State.Nutrition.LiverGlycogenMassG);
        double endFatKg = Num(body.State.Nutrition.FatMassKg);
        double endLeanKg = Num(body.State.Nutrition.LeanMassKg);
        double endMassKg = Num(body.State.BodyMassKg);
        double endVo2W = Num(body.State.FreshVo2maxWatts);
        double endBmrW = Num(body.State.Nutrition.BasalWatts(false));
        double endEimdPct = Num(body.State.EimdPct);

        Assert.True(endLiverG < 15.0, $"Expected liver glycogen < 15 g after 72 h deficit circuit, got {endLiverG:0.0} g");
        Assert.True(endFatKg < startFatKg, $"Expected FatMassKg drop: {startFatKg:0.000} -> {endFatKg:0.000}");
        Assert.True(endLeanKg < startLeanKg, $"Expected LeanMassKg drop: {startLeanKg:0.000} -> {endLeanKg:0.000}");
        Assert.True(endMassKg < startMassKg, $"Expected BodyMassKg drop: {startMassKg:0.000} -> {endMassKg:0.000}");
        Assert.True(endVo2W < startVo2W, $"Expected FreshVo2maxWatts drop: {startVo2W:0.0} -> {endVo2W:0.0}");
        Assert.True(endBmrW < startBmrW, $"Expected BasalWatts drop: {startBmrW:0.0} -> {endBmrW:0.0}");
        Assert.True(maxPostDescentEimdPct > 15.0 && endEimdPct > 10.0,
            $"Expected post-descent EimdPct > 15% and 72 h residual > 10%, got peak={maxPostDescentEimdPct:0.0}%, end={endEimdPct:0.0}%");

        double damagedSustainablePace = Num(BodyState.SustainablePaceMps(
            body.State.BodyMassKg, pack, GradePct.Pct(-14.0), body.State.EimdPct,
            BodyState.LookupSurface("dirt").TerrainFrac,
            body.State.GroupLimitWattsNow(GroupKind.Legs, HourOfDay.Hours(6.0)),
            GroupKind.Legs));
        double freshSustainablePace = Num(BodyState.SustainablePaceMps(
            Energy.MassKg, pack, GradePct.Pct(-14.0), EimdPct.Zero,
            BodyState.LookupSurface("dirt").TerrainFrac,
            new BodyState().GroupLimitWattsNow(GroupKind.Legs, HourOfDay.Hours(6.0)),
            GroupKind.Legs));
        Assert.True(damagedSustainablePace < freshSustainablePace,
            $"EIMD + lean/glycogen loss must cut sustainable pace: {damagedSustainablePace:0.000} vs {freshSustainablePace:0.000} m/s");
        Assert.True(freshDescentPace > 0.0);

        Assert.True(IsFinite(body.State.Thermal.CoreTempC));
        Assert.True(IsFinite(body.State.Hydration.TotalBodyWaterL));
        Assert.True(IsFinite(body.State.Hydration.PlasmaSodiumMmolL));
        Assert.True(IsFinite(body.State.Cardio.HeartRateBpm));
        Assert.True(IsFinite(body.State.Cardio.BreathingRateBpm));
        Assert.True(IsFinite(body.State.GlycogenStorePct));
        Assert.InRange(Num(body.State.Thermal.CoreTempC), 32.0, 40.5);
        Assert.InRange(Num(body.State.Cardio.HeartRateBpm), 35.0, 190.0);
    }

    [Fact]
    public void HighAltitudeBarometricHypoxia_ReducesAerobicCapacityElevatesBreathingAndScalesThermalTransfer()
    {
        // 1. Acute hypobaric hypoxia at 4,000 m ASL vs sea level (Fulco et al. 1998; Wehrlin & Hallén 2006; West 2012).
        var seaEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(10.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(4.0)),
            RelativeHumidityFrac = Fraction.Of(0.45),
            SolarRadiationWPerM2 = Fraction.Zero,
            ElevationAslMeters = Meter.Zero,
        };
        var alpineEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(10.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(4.0)),
            RelativeHumidityFrac = Fraction.Of(0.45),
            SolarRadiationWPerM2 = Fraction.Zero,
            ElevationAslMeters = Meter.Create(4000.0),
        };

        // ISA hypsometry auto-derives ~61.6 kPa at 4,000 m ASL vs 101.325 kPa at sea level.
        Assert.InRange(Num(seaEnv.StationPressureKpa), 101.0, 101.5);
        Assert.InRange(Num(alpineEnv.StationPressureKpa), 60.5, 63.0);

        var seaBody = new Body();
        var alpineBody = new Body();
        var climb = new March(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(6.0), LoadKg.From(Kilogram.Create(10.0)));
        var hour = HourOfDay.Hours(11.0);

        double seaEffortW = 0.0;
        double alpineEffortW = 0.0;
        for (int m = 0; m < 15; m++)
        {
            PerformResult seaRes = seaBody.Perform(climb, new SimContext
            {
                Environment = seaEnv,
                SurfaceName = "dirt",
                HourOfDay = hour,
            }, WorldHours.Hours(1.0 / 60.0));
            PerformResult alpineRes = alpineBody.Perform(climb, new SimContext
            {
                Environment = alpineEnv,
                SurfaceName = "dirt",
                HourOfDay = hour,
            }, WorldHours.Hours(1.0 / 60.0));
            Assert.True(seaRes.Performed && alpineRes.Performed);
            seaEffortW = Num(seaRes.Tick!.EffortWatts);
            alpineEffortW = Num(alpineRes.Tick!.EffortWatts);
        }

        // VO2max & CriticalPower drop ~16.25% at 4,000 m ASL (15–20% published acute hypoxia range).
        double vo2Ratio = Num(alpineBody.State.EffectiveVo2maxWatts) / Num(seaBody.State.EffectiveVo2maxWatts);
        double cpRatio = Num(alpineBody.State.CriticalPowerWatts(hour)) / Num(seaBody.State.CriticalPowerWatts(hour));
        Assert.InRange(vo2Ratio, 0.80, 0.86);
        Assert.InRange(cpRatio, 0.80, 0.86);

        // At matched submaximal wattage, acute hypoxic ventilatory drive + elevated relative %VO2max
        // drive significantly faster breathing and higher heart rate at 4,000 m.
        Assert.InRange(Math.Abs(alpineEffortW - seaEffortW), 0.0, 5.0);
        double seaBreath = Num(seaBody.State.Cardio.BreathingRateBpm);
        double alpineBreath = Num(alpineBody.State.Cardio.BreathingRateBpm);
        double seaHr = Num(seaBody.State.Cardio.HeartRateBpm);
        double alpineHr = Num(alpineBody.State.Cardio.HeartRateBpm);
        Assert.True(alpineBreath > seaBreath + 4.0,
            $"Expected 4,000 m hypoxic breathing ({alpineBreath:F1} bpm) > sea level ({seaBreath:F1} bpm) at matched wattage.");
        Assert.True(alpineHr > seaHr + 4.0,
            $"Expected 4,000 m HR ({alpineHr:F1} bpm) > sea level ({seaHr:F1} bpm) at matched wattage.");

        // 2. Barometric pressure thermal scaling: thinner air at 4,000 m lowers forced convective heat transfer
        //    h_c ~ (P/P0)^0.55 while raising Lewis evaporative coefficient L_R ~ (P0/P).
        var coldSea = new Body();
        var coldAlpine = new Body();
        coldSea.State.Clothing.DryInsulationClo = Fraction.Of(0.5);
        coldAlpine.State.Clothing.DryInsulationClo = Fraction.Of(0.5);
        var coldWindSea = new EnvironmentState
        {
            AmbientTempC = TempC.C(0.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(8.0)),
            RelativeHumidityFrac = Fraction.Of(0.50),
            ElevationAslMeters = Meter.Zero,
        };
        var coldWindAlpine = coldWindSea with { ElevationAslMeters = Meter.Create(4000.0) };
        coldSea.Perform(new Stand(), new SimContext { Environment = coldWindSea, HourOfDay = hour }, WorldHours.Hours(5.0 / 60.0));
        coldAlpine.Perform(new Stand(), new SimContext { Environment = coldWindAlpine, HourOfDay = hour }, WorldHours.Hours(5.0 / 60.0));
        double dryLossSeaW = Num(coldSea.State.Thermal.LastDryHeatLossWatts);
        double dryLossAlpineW = Num(coldAlpine.State.Thermal.LastDryHeatLossWatts);
        Assert.True(dryLossAlpineW < dryLossSeaW * 0.96,
            $"Expected lower dry convective loss in thinner 4,000 m air ({dryLossAlpineW:F1} W) vs sea level ({dryLossSeaW:F1} W).");

        // Warm humid sweat-limited regime (high RH so evaporation is E_max-limited by Lewis coefficient L_R):
        var humidSea = new Body();
        var humidAlpine = new Body();
        humidSea.State.Thermal.CoreTempC = TempC.C(38.2);
        humidSea.State.Thermal.SkinTempC = TempC.C(35.5);
        humidAlpine.State.Thermal.CoreTempC = TempC.C(38.2);
        humidAlpine.State.Thermal.SkinTempC = TempC.C(35.5);
        humidSea.State.Clothing.DryInsulationClo = Fraction.Of(0.35);
        humidAlpine.State.Clothing.DryInsulationClo = Fraction.Of(0.35);
        var humidSeaEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(33.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(2.0)),
            RelativeHumidityFrac = Fraction.Of(0.85),
            ElevationAslMeters = Meter.Zero,
        };
        var humidAlpineEnv = humidSeaEnv with { ElevationAslMeters = Meter.Create(4000.0) };
        humidSea.Perform(new Stand(), new SimContext { Environment = humidSeaEnv, HourOfDay = hour }, WorldHours.Hours(2.0 / 60.0));
        humidAlpine.Perform(new Stand(), new SimContext { Environment = humidAlpineEnv, HourOfDay = hour }, WorldHours.Hours(2.0 / 60.0));
        double evapSeaW = Num(humidSea.State.Thermal.LastEvapHeatLossWatts);
        double evapAlpineW = Num(humidAlpine.State.Thermal.LastEvapHeatLossWatts);
        Assert.True(evapAlpineW > evapSeaW * 1.15,
            $"Expected higher E_max evaporative cooling at 4,000 m via L_R ~ P0/P ({evapAlpineW:F1} W) vs sea level ({evapSeaW:F1} W).");
    }
}
