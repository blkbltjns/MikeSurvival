using System;
using System.Collections.Generic;
using MikeSurvival.Model;
using Xunit;
using static MikeSurvival.Model.Tests.TestNums;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Hard physical invariants, conservation laws, monotonicity guarantees, and
/// survival-regime checks across locomotion, metabolism, thermoregulation,
/// hydration, and cardiorespiratory subsystems.
/// </summary>
public class PhysicsInvariantsTests
{
    // --- locomotion & stamina invariants

    [Fact]
    public void DownhillCostNeverDropsBelowStandingAndSnowNeverCheaperThanDirt()
    {
        var mass = Energy.MassKg;
        var snow = Energy.Surfaces["snow"].TerrainFrac;
        var dirt = Energy.Surfaces["dirt"].TerrainFrac;

        foreach (double load in new[] { 0.0, 15.0, 25.0 })
        {
            var pack = LoadKg.From(Kilogram.Create(load));
            double standingW = Num(Gait.StandingCarryWatts(mass, pack));

            foreach (double grade in new[] { -20.0, -15.0, -10.0, -5.0, 0.0, 5.0, 10.0, 15.0, 20.0 })
            {
                double dirtW = Num(Gait.CostWatts(mass, pack, SpeedMps.Mps(Fraction.Of(1.2)),
                    GradePct.Pct(grade), Fraction.One, EimdPct.Zero, dirt));
                double snowW = Num(Gait.CostWatts(mass, pack, SpeedMps.Mps(Fraction.Of(1.2)),
                    GradePct.Pct(grade), Fraction.One, EimdPct.Zero, snow));

                Assert.True(dirtW >= standingW - 1e-6,
                    $"Dirt cost {dirtW:0.0} W fell below standing {standingW:0.0} W at {grade}% / {load} kg");
                Assert.True(snowW > dirtW,
                    $"Snow ({snowW:0.0} W) was not costlier than dirt ({dirtW:0.0} W) at {grade}% / {load} kg");
            }
        }
    }

    [Fact]
    public void AddingGradeOrPackNeverReducesLegOrBackStrengthLoss()
    {
        double RunLegLoss(double gradePct, double packKg)
        {
            var body = new Body();
            var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "road" };
            var walk = new Walk(SpeedMps.Mps(Fraction.Of(1.1)), GradePct.Pct(gradePct),
                LoadKg.From(Kilogram.Create(packKg)));
            for (int m = 0; m < 30; m++)
                body.Perform(walk, ctx, WorldHours.Hours(1.0 / 60.0));
            return 100.0 - Num(body.State.StrengthLevelLegsPct);
        }

        double RunBackLoss(double packKg)
        {
            var body = new Body();
            var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "road" };
            var walk = new Walk(SpeedMps.Mps(Fraction.Of(1.1)), GradePct.Pct(5.0),
                LoadKg.From(Kilogram.Create(packKg)));
            for (int m = 0; m < 60; m++)
                body.Perform(walk, ctx, WorldHours.Hours(1.0 / 60.0));
            return 100.0 - Num(body.State.StrengthLevelBackPct);
        }

        double prevGradeLoss = -1.0;
        foreach (double g in new[] { 0.0, 5.0, 10.0, 15.0 })
        {
            double loss = RunLegLoss(g, 0.0);
            Assert.True(loss >= prevGradeLoss - 1e-6,
                $"Leg loss decreased at grade {g}%: {loss:0.000} < {prevGradeLoss:0.000}");
            prevGradeLoss = loss;
        }

        double prevPackLegLoss = -1.0;
        foreach (double p in new[] { 0.0, 5.0, 10.0, 15.0, 25.0 })
        {
            double loss = RunLegLoss(0.0, p);
            Assert.True(loss >= prevPackLegLoss - 1e-6,
                $"Leg loss decreased at pack {p} kg: {loss:0.000} < {prevPackLegLoss:0.000}");
            prevPackLegLoss = loss;
        }

        double prevPackBackLoss = -1.0;
        foreach (double p in new[] { 0.0, 10.0, 20.0, 25.0 })
        {
            double loss = RunBackLoss(p);
            Assert.True(loss >= prevPackBackLoss - 1e-6,
                $"Back loss decreased at pack {p} kg: {loss:0.000} < {prevPackBackLoss:0.000}");
            prevPackBackLoss = loss;
        }
    }

    [Fact]
    public void BonkingNeverIncreasesWalkingSpeed()
    {
        var fueledState = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(25.0),
            StrengthLevelLegsPct = StrengthPct.Pct(40.0),
        };
        var bonkedState = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(15.0),
            StrengthLevelLegsPct = StrengthPct.Pct(40.0),
        };

        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "dirt" };
        var walk = new Walk(SpeedMps.Mps(Fraction.Of(1.6)), GradePct.Pct(10.0),
            LoadKg.From(Kilogram.Create(15.0)));

        var fueledRes = new Body(fueledState).Perform(walk, ctx, WorldHours.Hours(1.0 / 60.0));
        var bonkedRes = new Body(bonkedState).Perform(walk, ctx, WorldHours.Hours(1.0 / 60.0));

        Assert.True(Num(bonkedRes.CreditedPaceMps) <= Num(fueledRes.CreditedPaceMps) + 1e-6,
            $"Bonked pace ({Num(bonkedRes.CreditedPaceMps):0.000} m/s) exceeded fueled pace ({Num(fueledRes.CreditedPaceMps):0.000} m/s)");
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
                WindSpeedMps = SpeedMps.Mps(Fraction.Of(2.0)),
                RelativeHumidityFrac = Fraction.Of(0.75),
                SolarRadiationWPerM2 = Fraction.Zero,
                PrecipitationFrac = Fraction.Zero,
            },
        };
        var march = new March(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(8.0),
            LoadKg.From(Kilogram.Create(25.0)));

        PerformResult first = body.Perform(march, ctx, WorldHours.Hours(1.0 / 60.0));
        Assert.True(first.Performed);
        double pctVo2 = Num(first.Tick!.EffortWatts) / Num(Energy.Vo2maxWatts) * 100.0;
        Assert.True(pctVo2 > 110.0,
            $"25 kg pack up +8% snow at 1.0 m/s should exceed 110% VO2max for baseline adult, got {pctVo2:0.0}%");
        Assert.True(first.Tick.DrainedBy[GroupKind.Legs]);

        for (int m = 1; m < 15; m++)
            body.Perform(march, ctx, WorldHours.Hours(1.0 / 60.0));

        Assert.True(Num(body.State.ReserveLegsPct) < 50.0,
            $"Legs reserve should drain sharply on uphill snow with 25 kg pack, got {body.State.ReserveLegsPct}");
        Assert.True(Num(body.State.StrengthLevelLegsPct) < 98.5);
        Assert.True(Num(body.State.StrengthLevelBackPct) < 99.6);
    }

    [Fact]
    public void ExhaustedUphillWalkingIsStepSizeInvariantAndNeverFreezesToZero()
    {
        (double distM, double minSpd) RunExhausted(double stepSec)
        {
            var state = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(2.0) };
            var body = new Body(state);
            var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "dirt" };
            var walk = new Walk(SpeedMps.Mps(Fraction.Of(2.0)), GradePct.Pct(10.0), LoadKg.Zero);
            int steps = (int)Math.Round(180.0 / stepSec);
            double dist = 0.0;
            double minSpeed = double.PositiveInfinity;
            for (int i = 0; i < steps; i++)
            {
                var r = body.Perform(walk, ctx, WorldHours.Hours(stepSec / 3600.0));
                double spd = Num(r.CreditedPaceMps);
                minSpeed = Math.Min(minSpeed, spd);
                dist += spd * stepSec;
            }
            return (dist, minSpeed);
        }

        var fine = RunExhausted(1.0);
        var coarse = RunExhausted(15.0);

        Assert.True(fine.minSpd > 0.5, $"Exhausted uphill pace froze to {fine.minSpd:0.000} m/s");
        Assert.True(coarse.minSpd > 0.5, $"Exhausted uphill pace froze to {coarse.minSpd:0.000} m/s");
        double relDiff = Math.Abs(fine.distM - coarse.distM) / Math.Max(1.0, fine.distM);
        Assert.True(relDiff < 0.05,
            $"Exhausted uphill distance diverged across step sizes: 1s={fine.distM:0.0} m vs 15s={coarse.distM:0.0} m ({relDiff * 100:0.1}%)");
    }

    [Fact]
    public void BackwardRouteTraversalCrossesStretchSeamsWithoutDeadlock()
    {
        var route = new Route(new List<Stretch>
        {
            new(Meter.Create(100.0), GradePct.Pct(0.0), "road"),
            new(Meter.Create(100.0), GradePct.Pct(8.0), "gravel"),
            new(Meter.Create(100.0), GradePct.Pct(12.0), "snow"),
        });

        var world = new World(route, WorldSeconds.Seconds(5.0));
        world.SetIntent(new Locomotion(SpeedMps.Mps(Fraction.Of(1.2)), 1, LoadKg.Zero));
        for (int i = 0; i < 120 && !world.AtRouteEnd; i++)
            world.Advance(Second.Create(5.0));
        Assert.True(world.AtRouteEnd);
        Assert.Equal(300.0, Num(world.State.PositionMeters), 3);

        // Turn around and walk all the way back across both stretch seams (200 m and 100 m) to 0 m.
        world.SetIntent(new Locomotion(SpeedMps.Mps(Fraction.Of(1.2)), -1, LoadKg.Zero));
        bool sawSnowDown = false;
        bool sawGravelDown = false;
        for (int i = 0; i < 120 && !world.AtRouteEnd; i++)
        {
            world.Advance(Second.Create(5.0));
            double pos = Num(world.State.PositionMeters);
            double grade = Num(world.Route.GradeFacing(world.State.PositionMeters, -1));
            if (pos > 210.0 && pos < 290.0 && Math.Abs(grade - (-12.0)) < 0.1) sawSnowDown = true;
            if (pos > 110.0 && pos < 190.0 && Math.Abs(grade - (-8.0)) < 0.1) sawGravelDown = true;
        }

        Assert.True(world.AtRouteEnd, $"Backward walk stalled at {world.State.PositionMeters}");
        Assert.Equal(0.0, Num(world.State.PositionMeters), 3);
        Assert.Equal(600.0, Num(world.State.OdometerMeters), 1);
        Assert.True(sawSnowDown && sawGravelDown);
    }

    // --- nutrition & metabolism invariants

    [Fact]
    public void PureFatMealProducesZeroMuscleGlycogenGain()
    {
        var body = new Body(new BodyState { GlycogenStorePct = GlycogenPct.Pct(40.0) });
        body.Perform(new EatMeal(EnergyKcal.Zero, EnergyKcal.Kcal(Fraction.Of(600.0)),
            EnergyKcal.Zero, VolumeL.Zero, MassKg.Zero));
        var ctx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            HourOfDay = HourOfDay.Hours(12.0),
        };
        for (int m = 0; m < 240; m++)
            body.Perform(new Stand(), ctx, WorldHours.Hours(1.0 / 60.0));

        Assert.Equal(40.0, Num(body.State.GlycogenStorePct), 4);
    }

    [Fact]
    public void FastedSprintNeverGainsBodyFat()
    {
        var body = new Body();
        double startFat = Num(body.State.Nutrition.FatMassKg);
        var ctx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            HourOfDay = HourOfDay.Hours(12.0),
            SurfaceName = "road",
        };
        var fastWalk = new Walk(SpeedMps.Mps(Fraction.Of(3.2)), GradePct.Pct(4.0), LoadKg.Zero);
        for (int m = 0; m < 30; m++)
            body.Perform(fastWalk, ctx, WorldHours.Hours(1.0 / 60.0));

        double endFat = Num(body.State.Nutrition.FatMassKg);
        Assert.True(endFat < startFat,
            $"Fasted high-intensity effort must burn fat, not gain it: {startFat:0.0000} -> {endFat:0.0000} kg");
    }

    [Fact]
    public void EmptyStomachStillAllowsAcuteStrengthRecovery()
    {
        var body = new Body();
        body.State.GroupFor(GroupKind.Legs).ApplyStrengthLoss(
            PctPoints.Points(Fraction.Of(25.0)), DemandPct.Pct(85.0));
        double fatigued = Num(body.State.StrengthLevelLegsPct);

        var fastedCtx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            HourOfDay = HourOfDay.Hours(14.0),
        };
        for (int m = 0; m < 60; m++)
            body.Perform(new Stand(), fastedCtx, WorldHours.Hours(1.0 / 60.0));

        Assert.True(Num(body.State.StrengthLevelLegsPct) > fatigued + 5.0,
            $"Acute neuromuscular pools should recover even with empty stomach: {fatigued:0.0}% -> {body.State.StrengthLevelLegsPct}");
    }

    [Fact]
    public void StarvingLeanLossLowersAerobicCapacityAndBasalMetabolicRate()
    {
        var healthy = new BodyState();
        var wasted = new BodyState();
        wasted.Nutrition.LeanMassKg = MassKg.From(Kilogram.Create(54.0));
        var leanOnlyLoss = new BodyState();
        leanOnlyLoss.Nutrition.LeanMassKg = MassKg.From(Kilogram.Create(63.0));
        var fatOnlyLoss = new BodyState();
        fatOnlyLoss.Nutrition.FatMassKg = MassKg.From(Kilogram.Create(7.0));

        Assert.True(Num(wasted.FreshVo2maxWatts) < Num(healthy.FreshVo2maxWatts) * 0.85);
        Assert.True(Num(wasted.CriticalPowerWatts(HourOfDay.Hours(12.0)))
            < Num(healthy.CriticalPowerWatts(HourOfDay.Hours(12.0))) * 0.85);

        double baseBmr = Num(healthy.Nutrition.BasalWatts(false));
        double leanDrop = baseBmr - Num(leanOnlyLoss.Nutrition.BasalWatts(false));
        double fatDrop = baseBmr - Num(fatOnlyLoss.Nutrition.BasalWatts(false));
        Assert.True(leanDrop > fatDrop * 5.0,
            $"5 kg lean loss ({leanDrop:0.00} W) should cut BMR >5x more than 5 kg fat loss ({fatDrop:0.00} W)");
    }

    // --- thermal, hydration & cardio invariants

    [Fact]
    public void BonkedShiveringInThermalStepMatchesShiveringWattsNow()
    {
        var env = new EnvironmentState
        {
            AmbientTempC = TempC.C(0.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(3.0)),
            RelativeHumidityFrac = Fraction.Of(0.6),
            SolarRadiationWPerM2 = Fraction.Zero,
            PrecipitationFrac = Fraction.Zero,
        };
        var fueledThermal = new ThermalState { CoreTempC = TempC.C(35.0), SkinTempC = TempC.C(28.0) };
        var bonkedThermal = new ThermalState { CoreTempC = TempC.C(35.0), SkinTempC = TempC.C(28.0) };

        PowerW fueledNow = fueledThermal.ShiveringWattsNow(OutOfFuel: false);
        PowerW bonkedNow = bonkedThermal.ShiveringWattsNow(OutOfFuel: true);
        Assert.InRange(Num(bonkedNow) / Num(fueledNow), 0.54, 0.56);

        var fueledRes = fueledThermal.Step(PowerW.W(Fraction.Of(105.0)) + fueledNow, Fraction.Zero,
            fueledNow, PowerW.Zero, OutOfFuel: false, Energy.MassKg, SpeedMps.Zero, false,
            env, new ClothingState(), Fraction.One, null, WorldHours.Hours(1.0 / 60.0));
        var bonkedRes = bonkedThermal.Step(PowerW.W(Fraction.Of(105.0)) + bonkedNow, Fraction.Zero,
            bonkedNow, PowerW.Zero, OutOfFuel: true, Energy.MassKg, SpeedMps.Zero, false,
            env, new ClothingState(), Fraction.One, null, WorldHours.Hours(1.0 / 60.0));

        Assert.InRange(Num(bonkedRes.ShiveringWatts) / Num(fueledRes.ShiveringWatts), 0.53, 0.57);
    }

    [Fact]
    public void SevereHypothermiaFailsShiveringEvenWithExtremeColdSignal()
    {
        var failing = new ThermalState { CoreTempC = TempC.C(30.8), SkinTempC = TempC.C(20.0) };
        var stopped = new ThermalState { CoreTempC = TempC.C(30.4), SkinTempC = TempC.C(20.0) };

        Assert.True(Num(failing.ShiveringWattsNow(false)) < 70.0,
            $"Shivering at 30.8 °C should be failing (< 70 W), got {failing.ShiveringWattsNow(false)}");
        Assert.Equal(0.0, Num(stopped.ShiveringWattsNow(false)), 6);
    }

    [Fact]
    public void WetZeroDegreeGaleInducesHypothermiaWithinThreeHours()
    {
        var body = new Body();
        body.State.Clothing.WetnessFrac = Fraction.One;
        var gale = new EnvironmentState
        {
            AmbientTempC = TempC.C(0.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(10.0)),
            RelativeHumidityFrac = Fraction.Of(0.85),
            SolarRadiationWPerM2 = Fraction.Zero,
            PrecipitationFrac = Fraction.Of(0.8),
        };
        var ctx = new SimContext
        {
            Environment = gale,
            HourOfDay = HourOfDay.Hours(12.0),
        };
        for (int m = 0; m < 180; m++)
            body.Perform(new Stand(), ctx, WorldHours.Hours(1.0 / 60.0));

        Assert.True(Num(body.State.Thermal.CoreTempC) < 35.0,
            $"Soaked 0 °C 10 m/s gale must induce hypothermia (< 35.0 °C) within 3 h, got {body.State.Thermal.CoreTempC}");
    }

    [Fact]
    public void ClothingDryingRespectsThermodynamicsInFogAndSubZeroCold()
    {
        double WetnessAfterTwoHours(EnvironmentState env)
        {
            var body = new Body();
            body.State.Clothing.WetnessFrac = Fraction.One;
            var ctx = new SimContext { Environment = env, HourOfDay = HourOfDay.Hours(12.0) };
            for (int m = 0; m < 120; m++)
                body.Perform(new Stand(), ctx, WorldHours.Hours(1.0 / 60.0));
            return body.State.Clothing.WetnessFrac.ToDisplayDouble();
        }

        double fogWet = WetnessAfterTwoHours(new EnvironmentState
        {
            AmbientTempC = TempC.C(10.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(2.0)),
            RelativeHumidityFrac = Fraction.One,
            SolarRadiationWPerM2 = Fraction.Zero,
            PrecipitationFrac = Fraction.Zero,
        });
        double subZeroWet = WetnessAfterTwoHours(new EnvironmentState
        {
            AmbientTempC = TempC.C(-15.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(3.0)),
            RelativeHumidityFrac = Fraction.Of(0.60),
            SolarRadiationWPerM2 = Fraction.Zero,
            PrecipitationFrac = Fraction.Zero,
        });
        double warmDryWet = WetnessAfterTwoHours(new EnvironmentState
        {
            AmbientTempC = TempC.C(30.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(3.0)),
            RelativeHumidityFrac = Fraction.Of(0.30),
            SolarRadiationWPerM2 = Fraction.Zero,
            PrecipitationFrac = Fraction.Zero,
        });

        Assert.True(fogWet > 0.99, $"Soaked gear should not dry in 100% RH fog, got {fogWet:0.000}");
        Assert.True(subZeroWet > 0.96, $"Frozen gear at -15 °C should barely sublimate in 2 h, got {subZeroWet:0.000}");
        Assert.InRange(warmDryWet, 0.30, 0.70); // Wet-bulb psychrometric equilibrium: ~3.5-5 h full dry at 30 °C 30% RH.
    }

    [Fact]
    public void DehydratedHyponatremicBodyConservesUrineAndSodium()
    {
        var hyd = new HydrationState
        {
            TotalBodyWaterL = VolumeL.L(45.6), // 5% dehydrated from 48 L
            TotalSodiumMmol = Fraction.Of(45.6 * 132.0), // 132 mmol/L hyponatremic
        };
        double startTbw = hyd.TotalBodyWaterL.Litres().ToDisplayDouble();
        hyd.Step(VolumeL.Zero, VolumeL.Zero, VolumeL.Zero, VolumeL.Zero,
            AmbientHydration: false, WorldHours.Hours(1.0));
        double urineLostL = startTbw - hyd.TotalBodyWaterL.Litres().ToDisplayDouble();

        Assert.True(urineLostL < 0.05,
            $"5% dehydrated body must stay oliguric (< 0.05 L/h), got {urineLostL:0.000} L");
        Assert.True(hyd.PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble() >= 131.5,
            $"Renal sodium conservation should protect Na during oliguria, got {hyd.PlasmaSodiumMmolL}");
    }

    [Fact]
    public void HypernatremiaTriggersClinicalCriticalAndCollapsedStatuses()
    {
        var critical = new BodyState();
        critical.Hydration.TotalSodiumMmol = Fraction.Of(48.0 * 156.0);
        var (critStatus, critWarn) = critical.EvaluateVitals();
        Assert.Equal(VitalStatus.Critical, critStatus);
        Assert.Contains("hypernatremia", critWarn);
        Assert.True(critical.Hydration.HydrationPerformanceMultiplier().ToDisplayDouble() < 0.90);

        var collapsed = new BodyState();
        collapsed.Hydration.TotalSodiumMmol = Fraction.Of(48.0 * 163.0);
        var (colStatus, colWarn) = collapsed.EvaluateVitals();
        Assert.Equal(VitalStatus.Collapsed, colStatus);
        Assert.Contains("hypernatremia", colWarn);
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
        for (int m = 0; m < 30; m++)
            body.Perform(new Stand(), sleepCtx, WorldHours.Hours(1.0 / 60.0));

        Assert.True(Num(body.State.Cardio.HeartRateBpm) < 65.0,
            $"Sleeping HR at 25% glycogen should stay calm (< 65 bpm), got {body.State.Cardio.HeartRateBpm}");
        Assert.True(Num(body.State.Cardio.BreathingRateBpm) < 15.0,
            $"Sleeping breathing at 25% glycogen should stay calm (< 15/min), got {body.State.Cardio.BreathingRateBpm}");
    }

    [Fact]
    public void HeartRateHasNoDiscontinuityAtHypothermiaBoundaryAndRecoversRealistically()
    {
        var warmCardio = new CardioState();
        var coolCardio = new CardioState();
        for (int i = 0; i < 60; i++)
        {
            warmCardio.Step(PowerW.W(Fraction.Of(105.0)), PowerW.W(Fraction.Of(105.0)),
                Energy.Vo2maxWatts, false, TempC.C(35.6), Fraction.Zero,
                ConcentrationMmolL.MmolL(140.0), ReserveTankPct.Pct(100.0),
                ReserveTankPct.Pct(100.0), WorldHours.Zero, WorldHours.Hours(5.0 / 3600.0));
            coolCardio.Step(PowerW.W(Fraction.Of(105.0)), PowerW.W(Fraction.Of(105.0)),
                Energy.Vo2maxWatts, false, TempC.C(35.4), Fraction.Zero,
                ConcentrationMmolL.MmolL(140.0), ReserveTankPct.Pct(100.0),
                ReserveTankPct.Pct(100.0), WorldHours.Zero, WorldHours.Hours(5.0 / 3600.0));
        }
        Assert.True(Math.Abs(Num(warmCardio.HeartRateBpm) - Num(coolCardio.HeartRateBpm)) < 3.0,
            $"HR jumped across 35.5 °C: 35.6 °C={warmCardio.HeartRateBpm}, 35.4 °C={coolCardio.HeartRateBpm}");

        // Post-sprint 60 s heart-rate recovery (Imai 1994 / Cole 1999: ~15-35 bpm for baseline adult).
        var body = new Body();
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "road" };
        var sprint = new Walk(SpeedMps.Mps(Fraction.Of(4.2)), GradePct.Pct(4.0), LoadKg.Zero);
        for (int s = 0; s < 60; s++)
            body.Perform(sprint, ctx, WorldHours.Hours(1.0 / 3600.0));
        double peakHr = Num(body.State.Cardio.HeartRateBpm);
        for (int s = 0; s < 60; s++)
            body.Perform(new Stand(), ctx, WorldHours.Hours(1.0 / 3600.0));
        double hrr60 = peakHr - Num(body.State.Cardio.HeartRateBpm);
        Assert.InRange(hrr60, 14.0, 38.0);
    }

    // --- second-audit regression invariants

    [Fact]
    public void DryMealSodiumIsCountedExactlyOnce()
    {
        var body = new Body();
        body.Perform(new EatMeal(
            EnergyKcal.Kcal(Fraction.Of(200.0)),
            EnergyKcal.Kcal(Fraction.Of(100.0)),
            EnergyKcal.Kcal(Fraction.Of(100.0)),
            VolumeL.Zero,
            MassKg.From(Kilogram.Create(0.002)))); // 2.0 g Na = 86.96 mmol
        Assert.InRange(body.State.Hydration.GutSodiumMmol.ToDisplayDouble(), 86.5, 87.5);
    }

    [Fact]
    public void ShiveringAtRestDoesNotConjureCarbohydrateFromFat()
    {
        var state = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(50.0),
        };
        state.Nutrition.LiverGlycogenG = Fraction.Of(50.0);
        state.Thermal.CoreTempC = TempC.C(35.8);
        state.Thermal.SkinTempC = TempC.C(26.0);
        var body = new Body(state);
        body.Perform(new EatMeal(EnergyKcal.Kcal(Fraction.Of(20.0)), EnergyKcal.Zero, EnergyKcal.Zero,
            VolumeL.Zero, MassKg.Zero));
        double startTotalChoG = 100.0 + 50.0; // 100 g muscle + 50 g liver
        var coldCtx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            Sleeping = false,
            HourOfDay = HourOfDay.Hours(12.0),
            Environment = new EnvironmentState
            {
                AmbientTempC = TempC.C(2.0),
                WindSpeedMps = SpeedMps.Mps(Fraction.Of(3.0)),
            },
        };
        body.Perform(new Stand(), coldCtx, WorldHours.Hours(1.0));
        double endTotalChoG = Num(body.State.GlycogenStorePct) / 100.0 * Energy.GlycogenStoreG
            + body.State.Nutrition.LiverGlycogenG.ToDisplayDouble();
        // Ate only 5 g CHO while shivering hard: net CHO must fall, never rise.
        Assert.True(endTotalChoG < startTotalChoG,
            $"Shivering at rest conjured CHO out of fat: {startTotalChoG:0.0} g -> {endTotalChoG:0.0} g");
    }

    [Fact]
    public void SubCpWalkingNeverRecoversReserveFasterThanStandingStill()
    {
        var restState = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(2.0), GlycogenStorePct = GlycogenPct.Pct(90.0) };
        var walkState = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(2.0), GlycogenStorePct = GlycogenPct.Pct(90.0) };
        var restBody = new Body(restState);
        var walkBody = new Body(walkState);
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "road" };
        var easyWalk = new Walk(SpeedMps.Mps(Fraction.Of(1.2)), GradePct.Pct(0.0), LoadKg.Zero);

        for (int s = 0; s < 360; s++)
        {
            restBody.Perform(new Stand(), ctx, WorldHours.Hours(1.0 / 3600.0));
            walkBody.Perform(easyWalk, ctx, WorldHours.Hours(1.0 / 3600.0));
        }

        Assert.True(Num(walkState.ReserveLegsPct) < Num(restState.ReserveLegsPct),
            $"Sub-CP walking recovered W' faster than standing still: walk={walkState.ReserveLegsPct} vs rest={restState.ReserveLegsPct}");
    }

    [Fact]
    public void DehydratedVitalScaleNeverJumpsUpwardOnExhaustionOrBonk()
    {
        BodyState MakeDehydrated(double reservePct, double glycPct)
        {
            var s = new BodyState
            {
                ReserveLegsPct = ReserveTankPct.Pct(reservePct),
                GlycogenStorePct = GlycogenPct.Pct(glycPct),
            };
            s.Hydration.TotalBodyWaterL = VolumeL.L(43.2); // 6% dehydrated -> VitalPaceScale < 1
            return s;
        }

        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "grass" };
        var freshPace = new Body(MakeDehydrated(100.0, 100.0)).Perform(
            new Walk(SpeedMps.Mps(Fraction.Of(2.0)), GradePct.Pct(1.0), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 60.0));
        var exhPace = new Body(MakeDehydrated(2.0, 100.0)).Perform(
            new Walk(SpeedMps.Mps(Fraction.Of(2.0)), GradePct.Pct(1.0), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 60.0));
        Assert.True(Num(exhPace.CreditedPaceMps) <= Num(freshPace.CreditedPaceMps) + 1e-6,
            $"Exhaustion raised pace under dehydration: {exhPace.CreditedPaceMps} > {freshPace.CreditedPaceMps}");

        var nearBonk = new Body(MakeDehydrated(100.0, 20.1)).Perform(
            new Walk(SpeedMps.Mps(Fraction.Of(4.2)), GradePct.Pct(0.0), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 60.0));
        var bonked = new Body(MakeDehydrated(100.0, 20.0)).Perform(
            new Walk(SpeedMps.Mps(Fraction.Of(4.2)), GradePct.Pct(0.0), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 60.0));
        Assert.True(Num(bonked.CreditedPaceMps) <= Num(nearBonk.CreditedPaceMps) + 1e-6,
            $"Bonking raised pace under dehydration: {bonked.CreditedPaceMps} > {nearBonk.CreditedPaceMps}");
    }

    [Fact]
    public void GlycogenBelow20TaperNeverOvershoots5PctOrDumpsToLiver()
    {
        var singleStep = new GlycogenStore { StorePct = GlycogenPct.Pct(20.0) };
        var fineStep = new GlycogenStore { StorePct = GlycogenPct.Pct(20.0) };
        var rSingle = singleStep.Burn(PowerW.W(Fraction.Of(700.0)), Energy.Vo2maxWatts, WorldHours.Hours(1.0), Fraction.Zero);
        double fineHepatic = 0.0;
        for (int i = 0; i < 60; i++)
            fineHepatic += fineStep.Burn(PowerW.W(Fraction.Of(700.0)), Energy.Vo2maxWatts, WorldHours.Hours(1.0 / 60.0), Fraction.Zero)
                .HepaticPlasmaDemandG.ToDisplayDouble();

        Assert.True(Num(singleStep.StorePct) >= 5.0, $"1 h step overshot 5% floor: {singleStep.StorePct}");
        Assert.InRange(Math.Abs(Num(singleStep.StorePct) - Num(fineStep.StorePct)), 0.0, 0.05);
        Assert.InRange(rSingle.HepaticPlasmaDemandG.ToDisplayDouble(), fineHepatic - 0.5, fineHepatic + 0.5);
        // Plasma/hepatic demand at 700 W (60% VO2max) stays ~19 g/h (not dumped to ~70 g/h).
        Assert.True(rSingle.HepaticPlasmaDemandG.ToDisplayDouble() < 26.0);
    }

    [Fact]
    public void ThermalShellAlphaSaveRestoreConservesEnthalpy()
    {
        var coldEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(5.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(1.0)),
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

        Assert.InRange(Math.Abs(Num(continuous.State.Thermal.CoreTempC) - Num(roundTripped.State.Thermal.CoreTempC)), 0.0, 0.005);
        Assert.InRange(Math.Abs(Num(continuous.State.Thermal.SkinTempC) - Num(roundTripped.State.Thermal.SkinTempC)), 0.0, 0.01);
    }

    [Fact]
    public void WorldSleepWakeUndilatesLeftoverPendingTime()
    {
        var route = new Route(new List<Stretch> { new(Meter.Create(1000.0), GradePct.Pct(0.0), "road") });
        var stateA = new WorldState { HourOfDay = HourOfDay.Hours(5.9833333333) }; // 05:59
        var worldA = new World(route, new BodyState(), stateA, new WorldClock(stateA.HourOfDay));
        worldA.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Zero));
        worldA.Advance(Second.Create(60.0)); // 3 real s asleep (60 world s) + 57 real s awake (57 world s)

        var stateB = new WorldState { HourOfDay = HourOfDay.Hours(5.9833333333) };
        var worldB = new World(route, new BodyState(), stateB, new WorldClock(stateB.HourOfDay));
        worldB.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Zero));
        for (int i = 0; i < 60; i++)
            worldB.Advance(Second.Create(1.0));

        Assert.InRange(Math.Abs(Num(worldA.State.ElapsedSeconds + worldA.State.PendingSeconds)
            - Num(worldB.State.ElapsedSeconds + worldB.State.PendingSeconds)), 0.0, 1.0);
    }

    // --- third-audit regression invariants

    [Fact]
    public void ColdHandsHandCarryRefusesCleanlyWithoutThrowing()
    {
        var state = new BodyState();
        state.Thermal.SkinTempC = TempC.C(4.0); // ColdGrip = 0.40 -> 45% / 0.40 = 112.5%
        var body = new Body(state);
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "road" };

        PerformResult res = body.Perform(
            new HandCarry(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0),
                LoadKg.From(Kilogram.Create(20.0))), ctx, WorldHours.Hours(1.0 / 60.0));
        Assert.False(res.Performed);
        Assert.Contains("not strong enough", res.RefusalReason);
        Assert.False(state.CanPerformAct(ActKind.OneHandCarry));
    }

    [Fact]
    public void ImpossibleHeavyLoadsAreRefusedEvenWhenFresh()
    {
        var body = new Body();
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "road" };
        LoadKg huge = LoadKg.From(Kilogram.Create(1000.0));

        Assert.False(body.Perform(new Walk(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0), huge),
            ctx, WorldHours.Hours(1.0 / 60.0)).Performed);
        Assert.False(body.Perform(new HandCarry(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0), huge),
            ctx, WorldHours.Hours(1.0 / 60.0)).Performed);
        Assert.False(body.Perform(new Ladder(SpeedMps.Mps(Fraction.Of(0.2)), huge),
            ctx, WorldHours.Hours(1.0 / 60.0)).Performed);
    }

    [Fact]
    public void LowLiverGlycogenFuelCapHasNoStepCliffAt30Pct()
    {
        double PaceAt(double glycPct)
        {
            var s = new BodyState { GlycogenStorePct = GlycogenPct.Pct(glycPct) };
            s.Nutrition.LiverGlycogenG = Fraction.Of(4.0);
            var r = new Body(s).Perform(
                new Walk(SpeedMps.Mps(Fraction.Of(4.0)), GradePct.Pct(0.0), LoadKg.Zero),
                new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "grass" },
                WorldHours.Hours(1.0 / 60.0));
            return Num(r.CreditedPaceMps);
        }

        double above = PaceAt(30.1);
        double below = PaceAt(29.9);
        Assert.True(Math.Abs(above - below) < 0.15,
            $"Discontinuous cliff across 30% glycogen with low liver: 30.1%={above:0.000} vs 29.9%={below:0.000} m/s");
    }

    [Fact]
    public void ThermalWakeInterruptPreservesExactClockSyncAndPendingTime()
    {
        var route = new Route(new List<Stretch> { new(Meter.Create(1000.0), GradePct.Pct(0.0), "road") });
        var coldEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(-15.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(8.0)),
        };

        var bsA = new BodyState();
        bsA.Thermal.CoreTempC = TempC.C(35.6);
        bsA.Thermal.SkinTempC = TempC.C(24.0);
        var wA = new World(route, bsA, new WorldState { HourOfDay = HourOfDay.Hours(0.0) },
            new WorldClock(HourOfDay.Hours(0.0))) { Environment = coldEnv };
        wA.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Zero));
        wA.Advance(Second.Create(180.0)); // 3 real s sleep (60 world s) -> wake -> 177 real s awake

        var bsB = new BodyState();
        bsB.Thermal.CoreTempC = TempC.C(35.6);
        bsB.Thermal.SkinTempC = TempC.C(24.0);
        var wB = new World(route, bsB, new WorldState { HourOfDay = HourOfDay.Hours(0.0) },
            new WorldClock(HourOfDay.Hours(0.0))) { Environment = coldEnv };
        wB.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Zero));
        wB.Advance(Second.Create(3.0));
        wB.Advance(Second.Create(177.0));

        double totalA = Num(wA.State.ElapsedSeconds + wA.State.PendingSeconds);
        double totalB = Num(wB.State.ElapsedSeconds + wB.State.PendingSeconds);
        Assert.InRange(Math.Abs(totalA - totalB), 0.0, 1.0);
        double clockSecA = Num(wA.HourOfDay) * 3600.0;
        Assert.InRange(Math.Abs(clockSecA - totalA), 0.0, 1.0);
    }

    [Fact]
    public void HandCarryPaceCapIncludesHandGripWattsAndNeverOvershootsCp()
    {
        var body = new Body();
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "grass" };
        var res = body.Perform(
            new HandCarry(SpeedMps.Mps(Fraction.Of(2.0)), GradePct.Pct(0.0),
                LoadKg.From(Kilogram.Create(20.0))), ctx, WorldHours.Hours(1.0 / 60.0));

        Assert.True(res.Performed);
        PowerW[] split = BodyState.SplitWatts(res.Tick!.EffortWatts, ActClass.HandCarry);
        Assert.True(Num(split[(int)GroupKind.Back]) <= Num(body.State.GroupLimitWattsNow(GroupKind.Back, HourOfDay.Hours(11.0))) + 1.0);
        Assert.True(Num(split[(int)GroupKind.Arms]) <= Num(body.State.GroupLimitWattsNow(GroupKind.Arms, HourOfDay.Hours(11.0))) + 1.0);
    }

    [Fact]
    public void LadderZeroVerticalSpeedHasNoCostJump()
    {
        double atTiny = Num(Gait.LadderWatts(Energy.MassKg, LoadKg.From(Kilogram.Create(20.0)), SpeedMps.Mps(Fraction.Of(0.001))));
        double atZero = Num(Gait.LadderWatts(Energy.MassKg, LoadKg.From(Kilogram.Create(20.0)), SpeedMps.Zero));
        Assert.InRange(Math.Abs(atTiny - atZero), 0.0, 10.0);
    }

    [Fact]
    public void MidStepStomachEmptyingIsStepSizeInvariantAtRestAndDuringExercise()
    {
        // Resting mid-step stomach emptying (200 kcal carb empties in 50 min during 8 h sleep).
        (double muscle, double liver) RunSleep(double stepHours)
        {
            var s = new BodyState { GlycogenStorePct = GlycogenPct.Pct(20.0) };
            s.Nutrition.LiverGlycogenG = Fraction.Of(50.0);
            var b = new Body(s);
            b.Perform(new EatMeal(EnergyKcal.Kcal(Fraction.Of(200.0)), EnergyKcal.Zero, EnergyKcal.Zero,
                VolumeL.Zero, MassKg.Zero));
            var ctx = new SimContext { FoodFraction = FoodFraction.Fraction(0.0), Sleeping = true, HourOfDay = HourOfDay.Hours(23.0) };
            int steps = (int)Math.Round(8.0 / stepHours);
            for (int i = 0; i < steps; i++)
                b.Perform(new Stand(), ctx, WorldHours.Hours(stepHours));
            return (Num(s.GlycogenStorePct), s.Nutrition.LiverGlycogenG.ToDisplayDouble());
        }

        var sleepCoarse = RunSleep(8.0);
        var sleepFine = RunSleep(1.0 / 60.0);
        Assert.InRange(Math.Abs(sleepCoarse.muscle - sleepFine.muscle), 0.0, 0.25);
        Assert.InRange(Math.Abs(sleepCoarse.liver - sleepFine.liver), 0.0, 0.5);

        // Exogenous carbs during exercise spare hepatic glycogenolysis (Gonzalez 2016).
        var exBody = new Body();
        exBody.Perform(new EatMeal(EnergyKcal.Kcal(Fraction.Of(1000.0)), EnergyKcal.Zero, EnergyKcal.Zero,
            VolumeL.Zero, MassKg.Zero));
        var exCtx = new SimContext { FoodFraction = FoodFraction.Fraction(0.0), HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "road" };
        var hike = new Walk(SpeedMps.Mps(Fraction.Of(1.6)), GradePct.Pct(2.0), LoadKg.Zero);
        for (int m = 0; m < 180; m++)
            exBody.Perform(hike, exCtx, WorldHours.Hours(1.0 / 60.0));
        // Continuously absorbing 60 g/h pure CHO during 3 h moderate hike must spare liver (>= 98 g).
        Assert.True(exBody.State.Nutrition.LiverGlycogenG.ToDisplayDouble() >= 98.0,
            $"Exogenous CHO during exercise failed to spare liver glycogen: {exBody.State.Nutrition.LiverGlycogenG} g");
    }

    [Fact]
    public void Sub20PctGlycogenTaperExogenousSparingIsStepSizeInvariant()
    {
        double RunBurn(int steps)
        {
            var store = new GlycogenStore { StorePct = GlycogenPct.Pct(20.0) };
            double totalExoUsed = 0.0;
            double stepH = 1.0 / steps;
            double exoPerStep = 30.0 / steps;
            for (int i = 0; i < steps; i++)
            {
                var res = store.Burn(PowerW.W(Fraction.Of(700.0)), Energy.Vo2maxWatts,
                    WorldHours.Hours(Fraction.Of(stepH)), Fraction.Of(exoPerStep));
                totalExoUsed += res.ExogenousCarbUsedG.ToDisplayDouble();
            }
            return totalExoUsed;
        }

        double coarse = RunBurn(1);
        double fine = RunBurn(60);
        Assert.InRange(Math.Abs(coarse - fine), 0.0, 0.05);
    }

    [Fact]
    public void ZeroCarbProteinDietAndFastedBonkRestPreventPermanentBonkLock()
    {
        // Fasted bonked survivor resting 24 h escapes the 20% out-of-fuel floor via Cori/GNG.
        var fastState = new BodyState { GlycogenStorePct = GlycogenPct.Pct(20.0) };
        var fastBody = new Body(fastState);
        var restCtx = new SimContext { FoodFraction = FoodFraction.Fraction(0.0), HourOfDay = HourOfDay.Hours(12.0) };
        for (int h = 0; h < 24; h++)
            fastBody.Perform(new Stand(), restCtx, WorldHours.Hours(1.0));
        Assert.True(Num(fastState.GlycogenStorePct) > 22.0,
            $"Fasted bonked rest should slowly recover above 20% via Cori/GNG, got {fastState.GlycogenStorePct}");

        // Eucaloric zero-carb protein + fat diet maintains liver glycogen (> 35 g) over 48 h.
        var ketoState = new BodyState { GlycogenStorePct = GlycogenPct.Pct(20.0) };
        ketoState.Nutrition.LiverGlycogenG = Fraction.Of(40.0);
        var ketoBody = new Body(ketoState);
        for (int h = 0; h < 48; h++)
        {
            if (h % 8 == 0)
                ketoBody.Perform(new EatMeal(EnergyKcal.Zero,
                    EnergyKcal.Kcal(Fraction.Of(600.0)), EnergyKcal.Kcal(Fraction.Of(350.0)),
                    VolumeL.Zero, MassKg.Zero));
            ketoBody.Perform(new Stand(), restCtx, WorldHours.Hours(1.0));
        }
        Assert.True(ketoState.Nutrition.LiverGlycogenG.ToDisplayDouble() > 35.0,
            $"Zero-carb protein+fat diet should sustain liver glycogen via GNG, got {ketoState.Nutrition.LiverGlycogenG} g");
        Assert.True(Num(ketoState.GlycogenStorePct) > 35.0,
            $"Zero-carb protein+fat diet should restore muscle glycogen above 35%, got {ketoState.GlycogenStorePct}");
    }

    [Fact]
    public void OneHandCarryRefusalMatchesHeaviestCarryAndIsometricHoldMatchesRohmert()
    {
        var body = new Body();
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "road" };
        // Fresh HeaviestOneHandCarryKg is 26 kg: 25.5 kg succeeds, 26.5 kg is refused.
        Assert.True(body.Perform(new HandCarry(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0),
            LoadKg.From(Kilogram.Create(25.5)), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);
        Assert.False(body.Perform(new HandCarry(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0),
            LoadKg.From(Kilogram.Create(26.5)), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);

        // Standing 20 kg isometric hold fails in ~3-7 min (Rohmert ~4.85 min) without 42-h structural tears.
        var holdBody = new Body();
        int heldSec = 0;
        var hold = new HandCarry(SpeedMps.Zero, GradePct.Pct(0.0), LoadKg.From(Kilogram.Create(20.0)), LoadKg.Zero);
        for (int s = 0; s < 900; s++)
        {
            if (!holdBody.Perform(hold, ctx, WorldHours.Hours(1.0 / 3600.0)).Performed) break;
            heldSec++;
        }
        Assert.InRange(heldSec, 180, 420);
        Assert.True(Num(holdBody.State.StrengthPoolPctOf(GroupKind.Arms, StrengthPool.Slow)) < 15.0,
            $"Static isometric hold should not deposit heavy 42-h slow structural damage: {holdBody.State.StrengthPoolPctOf(GroupKind.Arms, StrengthPool.Slow)}");
    }

    [Fact]
    public void DirectPerformSprintAcrossExhaustionIsStepSizeInvariant()
    {
        double RunSprint(double stepSec)
        {
            var b = new Body();
            var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "grass" };
            var sprint = new Walk(SpeedMps.Mps(Fraction.Of(5.0)), GradePct.Pct(0.0), LoadKg.Zero);
            int steps = (int)Math.Round(600.0 / stepSec);
            double distM = 0.0;
            for (int i = 0; i < steps; i++)
            {
                var res = b.Perform(sprint, ctx, WorldHours.Hours(stepSec / 3600.0));
                distM += Num(res.CreditedPaceMps) * stepSec;
            }
            return distM;
        }

        double at1s = RunSprint(1.0);
        double at60s = RunSprint(60.0);
        double at600s = RunSprint(600.0);
        Assert.InRange(Math.Abs(at1s - at60s) / at1s, 0.0, 0.02);
        Assert.InRange(Math.Abs(at1s - at600s) / at1s, 0.0, 0.02);
    }

    [Fact]
    public void WorldStretchTransitionNeverRubberBandsExhaustedSurvivor()
    {
        var route = new Route(new[]
        {
            new Stretch(Meter.Create(20.0), GradePct.Pct(0.0), "road"),
            new Stretch(Meter.Create(500.0), GradePct.Pct(15.0), "snow"),
        });
        var state = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(2.0) };
        var world = new World(route, state, new WorldState(), new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(60.0));
        world.SetIntent(new Locomotion(SpeedMps.Mps(Fraction.Of(5.0)), +1, LoadKg.Zero, LoadKg.From(Kilogram.Create(25.0))));
        world.Advance(Second.Create(15.0));
        double posAfterCross = Num(world.PositionMeters);
        Assert.True(Num(world.CreditedSpeedMps) < 1.5,
            $"Exhausted stretch transition must not jump to uncapped 5 m/s, got {world.CreditedSpeedMps}");
        world.Advance(Second.Create(60.0));
        Assert.True(Num(world.PositionMeters) >= posAfterCross,
            $"Position rubber-banded backward from {posAfterCross:0.0} m to {world.PositionMeters}");
    }

    [Fact]
    public void WorldRefusedLocomotionNearStretchEdgeNeverSpinsOrStrandsPendingTime()
    {
        var route = new Route(new[]
        {
            new Stretch(Meter.Create(10.0), GradePct.Pct(0.0), "road"),
            new Stretch(Meter.Create(100.0), GradePct.Pct(5.0), "dirt"),
        });
        var state = new BodyState();
        var worldState = new WorldState { PositionMeters = Meter.Create(9.9999) };
        var world = new World(route, state, worldState, new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(60.0));
        // 35 kg one-hand carry is refused at 100% arms (HeaviestOneHandCarryKg = 26 kg).
        world.SetIntent(new Locomotion(SpeedMps.Mps(Fraction.Of(1.5)), +1, LoadKg.From(Kilogram.Create(35.0))));
        world.Advance(Second.Create(3600.0));
        Assert.True(Num(world.State.PendingSeconds) < 1.0,
            $"Refused locomotion near stretch edge spun out with {world.State.PendingSeconds} pending");
        Assert.Equal(3600.0, Num(world.State.ElapsedSeconds), 2);
    }

    [Fact]
    public void TinyHandCarryMassHasNoSprintOrBackExhaustionDiscontinuity()
    {
        var bare = new Body();
        var tiny = new Body();
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "grass" };
        for (int s = 0; s < 60; s++)
        {
            bare.Perform(new Walk(SpeedMps.Mps(Fraction.Of(5.0)), GradePct.Pct(0.0), LoadKg.Zero),
                ctx, WorldHours.Hours(1.0 / 3600.0));
            tiny.Perform(new HandCarry(SpeedMps.Mps(Fraction.Of(5.0)), GradePct.Pct(0.0),
                LoadKg.From(Kilogram.Create(0.01)), LoadKg.Zero),
                ctx, WorldHours.Hours(1.0 / 3600.0));
        }
        Assert.InRange(Math.Abs(Num(bare.State.ReserveLegsPct) - Num(tiny.State.ReserveLegsPct)), 0.0, 3.0);
        Assert.False(tiny.State.ExhaustedOf(GroupKind.Back),
            $"Holding 10 g should never exhaust Back during a 60 s sprint (Back W'={tiny.State.ReserveBackPct})");
    }

    [Fact]
    public void WalkingHandCarryRefusalMatchesStandingAndCanPerformActAndZeroArmsRefusesAnyWeight()
    {
        var halfState = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(50.0) };
        var halfBody = new Body(halfState);
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "road" };
        // At 50% arms, CanPerformAct(OneHandCarry), standing, and walking 20 kg carry all agree
        // (45% <= 50% allowed; 21 kg = 54.2% > 50% refused).
        Assert.True(halfState.CanPerformAct(ActKind.OneHandCarry));
        Assert.True(halfBody.Perform(new HandCarry(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0),
            LoadKg.From(Kilogram.Create(20.0)), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);
        Assert.True(halfBody.Perform(new HandCarry(SpeedMps.Zero, GradePct.Pct(0.0),
            LoadKg.From(Kilogram.Create(20.0)), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);
        Assert.False(halfBody.Perform(new HandCarry(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0),
            LoadKg.From(Kilogram.Create(21.5)), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);

        // At 0% arms, even 2 kg standing or walking must be refused (no 12% floor bypass).
        var zeroState = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(0.0) };
        var zeroBody = new Body(zeroState);
        Assert.False(zeroBody.Perform(new HandCarry(SpeedMps.Zero, GradePct.Pct(0.0),
            LoadKg.From(Kilogram.Create(2.0)), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);
        Assert.False(zeroBody.Perform(new HandCarry(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0),
            LoadKg.From(Kilogram.Create(2.0)), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);
    }

    [Fact]
    public void FedExerciseExogenousChoDoesNotDoubleBillBasalBrainGlucose()
    {
        // Walking ~350 W while absorbing 60 g/h pure CHO covers 100% of plasma glucose + sparing;
        // liver must remain near 100 g instead of losing 5 g/h to double-billed basal brain glucose.
        var body = new Body();
        body.Perform(new EatMeal(EnergyKcal.Kcal(Fraction.Of(600.0)), EnergyKcal.Zero, EnergyKcal.Zero,
            VolumeL.Zero, MassKg.Zero));
        var ctx = new SimContext { FoodFraction = FoodFraction.Fraction(0.0), HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "road" };
        var walk = new Walk(SpeedMps.Mps(Fraction.Of(1.4)), GradePct.Pct(0.0), LoadKg.Zero);
        for (int m = 0; m < 120; m++)
            body.Perform(walk, ctx, WorldHours.Hours(1.0 / 60.0));
        Assert.True(body.State.Nutrition.LiverGlycogenG.ToDisplayDouble() >= 99.0,
            $"Fed moderate walk double-billed basal brain glucose: liver dropped to {body.State.Nutrition.LiverGlycogenG} g");
    }

    [Fact]
    public void ZeroCarbGngLiverCeilingIsStepSizeInvariantAcrossCrossing()
    {
        double RunZeroCarb(double stepH)
        {
            var body = new Body();
            body.State.Nutrition.LiverGlycogenG = Fraction.Of(100.0);
            body.Perform(new EatMeal(EnergyKcal.Zero,
                EnergyKcal.Kcal(Fraction.Of(900.0)), EnergyKcal.Kcal(Fraction.Of(900.0)),
                VolumeL.Zero, MassKg.Zero));
            var ctx = new SimContext { FoodFraction = FoodFraction.Fraction(0.0), HourOfDay = HourOfDay.Hours(12.0) };
            int steps = (int)Math.Round(10.0 / stepH);
            for (int i = 0; i < steps; i++)
                body.Perform(new Stand(), ctx, WorldHours.Hours(stepH));
            return body.State.Nutrition.LiverGlycogenG.ToDisplayDouble();
        }

        double fine = RunZeroCarb(1.0 / 60.0);
        double coarse = RunZeroCarb(10.0);
        Assert.InRange(fine, 64.5, 65.5);
        Assert.InRange(Math.Abs(fine - coarse), 0.0, 0.1);
    }

    [Fact]
    public void Round6Invariants_FloorNanGuard_HepaticSynthCap_UpwardGngCrossing_CeilingEasing_NoCpChatter()
    {
        // C1: Demand right below 12.0% (11.999999999999998%) never throws NaN.
        var bodyNan = new Body();
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "road" };
        var resNan = bodyNan.Perform(new Walk(SpeedMps.Mps(Fraction.Of(1.4)), GradePct.Pct(0.0),
            LoadKg.From(Kilogram.Create(11.666666666666666))), ctx, WorldHours.Hours(1.0 / 60.0));
        Assert.True(resNan.Performed);

        // H1 (Nutrition): Pure carb hepatic synthesis at rest is capped at <= 10.5 g/h.
        var liverBody = new Body();
        liverBody.State.Nutrition.LiverGlycogenG = Fraction.Zero;
        liverBody.Perform(new EatMeal(EnergyKcal.Kcal(Fraction.Of(1000.0)), EnergyKcal.Zero, EnergyKcal.Zero,
            VolumeL.Zero, MassKg.Zero));
        liverBody.Perform(new Stand(), new SimContext { FoodFraction = FoodFraction.Fraction(0.0), HourOfDay = HourOfDay.Hours(12.0) },
            WorldHours.Hours(1.0));
        Assert.InRange(liverBody.State.Nutrition.LiverGlycogenG.ToDisplayDouble(), 8.0, 10.5);

        // H2 (Nutrition): Upward crossing through 65 g GNG cap is step-size invariant.
        double RunUpward(double stepH)
        {
            var b = new Body(new BodyState { GlycogenStorePct = GlycogenPct.Pct(100.0) });
            b.State.Nutrition.LiverGlycogenG = Fraction.Zero;
            b.Perform(new EatMeal(EnergyKcal.Kcal(Fraction.Of(600.0)),
                EnergyKcal.Kcal(Fraction.Of(400.0)), EnergyKcal.Kcal(Fraction.Of(600.0)),
                VolumeL.Zero, MassKg.Zero));
            var rctx = new SimContext { FoodFraction = FoodFraction.Fraction(0.0), HourOfDay = HourOfDay.Hours(12.0) };
            int n = (int)Math.Round(8.0 / stepH);
            for (int i = 0; i < n; i++)
                b.Perform(new Stand(), rctx, WorldHours.Hours(stepH));
            return b.State.Nutrition.LiverGlycogenG.ToDisplayDouble();
        }
        Assert.InRange(Math.Abs(RunUpward(1.0 / 60.0) - RunUpward(8.0)), 0.0, 0.25);

        // H1 (Locomotion): Single 1-h brisk march eases reserves down to post-burn ceiling.
        var ceilBody = new Body();
        ceilBody.Perform(new Walk(SpeedMps.Mps(Fraction.Of(1.6)), GradePct.Pct(5.0), LoadKg.From(Kilogram.Create(15.0))),
            ctx, WorldHours.Hours(1.0));
        Assert.True(Num(ceilBody.State.ReserveLegsPct) <= Num(ceilBody.State.CeilingPct(GroupKind.Legs)) + 0.01);

        // H2 (Locomotion): Continuous exhausted uphill snow march stays Exhausted == true (no CP chatter).
        var chatState = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(2.0) };
        var chatBody = new Body(chatState);
        var snowCtx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "snow" };
        var climb = new March(SpeedMps.Mps(Fraction.Of(1.5)), GradePct.Pct(15.0), LoadKg.From(Kilogram.Create(25.0)));
        for (int m = 0; m < 10; m++)
        {
            chatBody.Perform(climb, snowCtx, WorldHours.Hours(1.0 / 60.0));
            Assert.True(chatState.ExhaustedOf(GroupKind.Legs), $"Exhaustion chattered off on minute {m + 1}");
        }

        // H3 (Locomotion): Single 15-min rest tick decays coupling timer cleanly.
        var coupState = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(2.0) };
        coupState.Legs.SetCoupling(true, WorldMinutes.Minutes(Fraction.Of(15.0)));
        var coupBody = new Body(coupState);
        coupBody.Perform(new Stand(), ctx, WorldHours.Hours(15.0 / 60.0));
        Assert.False(coupState.Legs.CouplingArmed);

        // Round-7 H1: Sleeping while carrying an item sets it down and recovers arms cleanly.
        var sleepRoute = new Route(new[] { new Stretch(Meter.Create(500.0), GradePct.Pct(0.0), "road") });
        var sleepState = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(85.0) };
        var sleepWorld = new World(sleepRoute, sleepState, new WorldState(),
            new WorldClock(HourOfDay.Hours(22.0)), WorldSeconds.Seconds(60.0));
        sleepWorld.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.From(Kilogram.Create(20.0))));
        for (int i = 0; i < 80; i++)
            sleepWorld.Advance(Second.Create(60.0));
        Assert.True(Num(sleepState.StrengthLevelArmsPct) > 95.0,
            $"Sleeping with HandCarryKg > 0 drained arms instead of recovering: {sleepState.StrengthLevelArmsPct}");

        // Round-8 H2: HeaviestOneHandCarryKg matches Perform(HandCarry) refusal at every arm strength.
        foreach (double armPct in new[] { 0.0, 22.5, 45.0, 50.0, 75.0, 100.0 })
        {
            var st = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(armPct) };
            var bd = new Body(st);
            double maxKg = Num(st.HeaviestOneHandCarryKg);
            if (maxKg > 0.5)
                Assert.True(bd.Perform(new HandCarry(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0),
                    LoadKg.From(Kilogram.Create(maxKg - 0.2)), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);
            Assert.False(bd.Perform(new HandCarry(SpeedMps.Mps(Fraction.Of(1.0)), GradePct.Pct(0.0),
                LoadKg.From(Kilogram.Create(maxKg + 0.2)), LoadKg.Zero), ctx, WorldHours.Hours(1.0 / 3600.0)).Performed);
        }
    }
}
