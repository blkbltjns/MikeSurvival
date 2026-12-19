namespace MikeSurvival.Model.Tests;

/// <summary>Step-size invariance checks and short-sleep anti-exploit pins for the
/// body integrator across 1 s, 5 s, 15 s, 60 s, 600 s, and multi-hour steps.</summary>
public class StepInvarianceTests
{
    [Fact]
    public void GlycogenRefillIsStepSizeInvariant()
    {
        double RunAtStep(double stepSeconds)
        {
            var body = new Body(new BodyState
            {
                GlycogenStorePct = GlycogenPct.Pct(30.0),
            });
            var ctx = new SimContext
            {
                Sleeping = true,
                FoodFraction = FoodFraction.Full,
                HourOfDay = HourOfDay.Hours(23.0),
            };
            int steps = (int)Math.Round(4.0 * 3600.0 / stepSeconds);
            WorldHours dt = WorldHours.Hours(stepSeconds / 3600.0);
            for (int i = 0; i < steps; i++)
                body.Perform(new Stand(), ctx, dt);
            return body.State.GlycogenStorePct.Percent().ToDisplayDouble();
        }

        double at1sPct = RunAtStep(1.0);
        double at60sPct = RunAtStep(60.0);
        double at600sPct = RunAtStep(600.0);

        Assert.InRange(Math.Abs(at1sPct - at60sPct), 0.0, 1e-6);
        Assert.InRange(Math.Abs(at60sPct - at600sPct), 0.0, 1e-6);
    }

    [Fact]
    public void OneSecondOfSleepDoesNotSnapTankOrEraseDayFatigue()
    {
        var body = new Body(new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(5.0),
            WalkedSinceSleepHours = WorldHours.Hours(10.0),
        });
        var sleepCtx = new SimContext
        {
            Sleeping = true,
            HourOfDay = HourOfDay.Hours(23.0),
        };

        // One second of sleep must not teleport the reserve to 100% or wipe 10 h walked.
        body.Perform(new Stand(), sleepCtx, WorldHours.Hours(1.0 / 3600.0));
        Assert.True(body.State.ReserveLegsPct.Percent().ToDisplayDouble() < 10.0,
            $"1 s sleep snapped reserve to {body.State.ReserveLegsPct}.");
        Assert.True(body.State.WalkedSinceSleepHours.Hours().ToDisplayDouble() > 9.9,
            $"1 s sleep wiped walked hours to {body.State.WalkedSinceSleepHours}.");

        // Eight hours of sleep refills the reserve to ceiling and clears walked hours.
        BodyTestHelpers.StepMinutes(body, new Stand(), sleepCtx, 8 * 60);
        Assert.True(body.State.ReserveLegsPct.Percent().ToDisplayDouble() > 99.9);
        Assert.Equal(WorldHours.Zero, body.State.WalkedSinceSleepHours);
    }

    [Fact]
    public void ExhaustedUphillWalkingIsStepSizeInvariantAndNeverFreezesToZero()
    {
        (double DistanceMeters, double MinSpeedMps) RunExhausted(double stepSeconds)
        {
            var body = new Body(new BodyState { ReserveLegsPct = ReserveTankPct.Pct(2.0) });
            var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0), SurfaceName = "dirt" };
            var walk = new Walk(TestValues.Mps(2.0), GradePct.Pct(10.0), LoadKg.Zero);
            int steps = (int)Math.Round(180.0 / stepSeconds);
            double distanceMeters = 0.0;
            double minSpeedMps = double.PositiveInfinity;
            WorldHours dt = WorldHours.Hours(stepSeconds / 3600.0);
            for (int i = 0; i < steps; i++)
            {
                PerformResult result = body.Perform(walk, ctx, dt);
                double speedMps = result.CreditedPaceMps.Mps().ToDisplayDouble();
                minSpeedMps = Math.Min(minSpeedMps, speedMps);
                distanceMeters += speedMps * stepSeconds;
            }
            return (distanceMeters, minSpeedMps);
        }

        var fine = RunExhausted(1.0);
        var coarse = RunExhausted(15.0);

        Assert.True(fine.MinSpeedMps > 0.5, $"Exhausted uphill pace froze to {fine.MinSpeedMps:0.000} m/s.");
        Assert.True(coarse.MinSpeedMps > 0.5, $"Exhausted uphill pace froze to {coarse.MinSpeedMps:0.000} m/s.");
        double relativeDiff = Math.Abs(fine.DistanceMeters - coarse.DistanceMeters) / Math.Max(1.0, fine.DistanceMeters);
        Assert.True(relativeDiff < 0.05,
            $"Exhausted uphill distance diverged across step sizes: 1 s={fine.DistanceMeters:0.0} m vs 15 s={coarse.DistanceMeters:0.0} m ({relativeDiff * 100.0:0.1}%).");
    }

    [Fact]
    public void MidStepStomachEmptyingIsStepSizeInvariantAtRestAndDuringExercise()
    {
        // Resting mid-step stomach emptying (200 kcal carbohydrate empties in 50 min during 8 h sleep).
        (double MusclePct, double LiverG) RunSleep(double stepHours)
        {
            var state = new BodyState { GlycogenStorePct = GlycogenPct.Pct(20.0) };
            state.Nutrition.LiverGlycogenMassG = MassG.G(50.0);
            var body = new Body(state);
            body.Perform(new EatMeal(EnergyKcal.Kcal(200.0), EnergyKcal.Zero, EnergyKcal.Zero,
                VolumeL.Zero, MassKg.Zero));
            var ctx = new SimContext
            {
                FoodFraction = FoodFraction.Fraction(0.0),
                Sleeping = true,
                HourOfDay = HourOfDay.Hours(23.0),
            };
            int steps = (int)Math.Round(8.0 / stepHours);
            WorldHours dt = WorldHours.Hours(stepHours);
            for (int i = 0; i < steps; i++)
                body.Perform(new Stand(), ctx, dt);
            return (state.GlycogenStorePct.Percent().ToDisplayDouble(),
                state.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble());
        }

        var sleepCoarse = RunSleep(8.0);
        var sleepFine = RunSleep(1.0 / 60.0);
        Assert.InRange(Math.Abs(sleepCoarse.MusclePct - sleepFine.MusclePct), 0.0, 0.25);
        Assert.InRange(Math.Abs(sleepCoarse.LiverG - sleepFine.LiverG), 0.0, 0.5);

        // Exercise mid-step stomach emptying: 240 kcal pure carbohydrate empties mid-step (~1 h)
        // inside a 3 h moderate hike, so coarse 1.5 h steps must match fine 1 min steps on both
        // muscle and liver glycogen without smearing absorbed carbs past stomach emptying.
        (double MusclePct, double LiverG, EnergyKcal StomachCarbKcal) RunExerciseEmptying(double stepHours)
        {
            var body = new Body();
            body.Perform(new EatMeal(EnergyKcal.Kcal(240.0), EnergyKcal.Zero, EnergyKcal.Zero,
                VolumeL.Zero, MassKg.Zero));
            var ctx = new SimContext
            {
                FoodFraction = FoodFraction.Fraction(0.0),
                HourOfDay = HourOfDay.Hours(12.0),
                SurfaceName = "road",
            };
            var hike = new Walk(TestValues.Mps(1.6), GradePct.Pct(2.0), LoadKg.Zero);
            int steps = (int)Math.Round(3.0 / stepHours);
            WorldHours dt = WorldHours.Hours(stepHours);
            for (int i = 0; i < steps; i++)
                body.Perform(hike, ctx, dt);
            return (body.State.GlycogenStorePct.Percent().ToDisplayDouble(),
                body.State.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble(),
                body.State.Nutrition.StomachCarbKcal);
        }

        var exerciseCoarse = RunExerciseEmptying(1.5);
        var exerciseFine = RunExerciseEmptying(1.0 / 60.0);
        Assert.Equal(EnergyKcal.Zero, exerciseCoarse.StomachCarbKcal);
        Assert.Equal(EnergyKcal.Zero, exerciseFine.StomachCarbKcal);
        Assert.InRange(Math.Abs(exerciseCoarse.MusclePct - exerciseFine.MusclePct), 0.0, 0.5);
        Assert.InRange(Math.Abs(exerciseCoarse.LiverG - exerciseFine.LiverG), 0.0, 1.0);

        // Continuously absorbing 60 g/h pure carbohydrate during a 3 h moderate hike spares hepatic glycogenolysis (Gonzalez 2016).
        var fedBody = new Body();
        fedBody.Perform(new EatMeal(EnergyKcal.Kcal(1000.0), EnergyKcal.Zero, EnergyKcal.Zero,
            VolumeL.Zero, MassKg.Zero));
        var fedCtx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            HourOfDay = HourOfDay.Hours(12.0),
            SurfaceName = "road",
        };
        BodyTestHelpers.StepMinutes(fedBody, new Walk(TestValues.Mps(1.6), GradePct.Pct(2.0), LoadKg.Zero), fedCtx, 180);
        Assert.True(fedBody.State.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble() >= 98.0,
            $"Exogenous carbohydrate during exercise failed to spare liver glycogen: {fedBody.State.Nutrition.LiverGlycogenMassG}.");
    }

    [Fact]
    public void DirectPerformSprintAcrossExhaustionIsStepSizeInvariant()
    {
        double RunSprint(double stepSeconds)
        {
            var body = new Body();
            var ctx = new SimContext { HourOfDay = HourOfDay.Hours(11.0), SurfaceName = "grass" };
            var sprint = new Walk(TestValues.Mps(5.0), GradePct.Pct(0.0), LoadKg.Zero);
            int steps = (int)Math.Round(600.0 / stepSeconds);
            double distanceMeters = 0.0;
            WorldHours dt = WorldHours.Hours(stepSeconds / 3600.0);
            for (int i = 0; i < steps; i++)
            {
                PerformResult result = body.Perform(sprint, ctx, dt);
                distanceMeters += result.CreditedPaceMps.Mps().ToDisplayDouble() * stepSeconds;
            }
            return distanceMeters;
        }

        double at1sMeters = RunSprint(1.0);
        double at60sMeters = RunSprint(60.0);
        double at600sMeters = RunSprint(600.0);
        Assert.InRange(Math.Abs(at1sMeters - at60sMeters) / at1sMeters, 0.0, 0.02);
        Assert.InRange(Math.Abs(at1sMeters - at600sMeters) / at1sMeters, 0.0, 0.02);
    }

    [Fact]
    public void ZeroCarbGluconeogenesisLiverCeilingIsStepSizeInvariantAcrossCrossing()
    {
        double RunZeroCarb(double stepHours)
        {
            var body = new Body();
            body.State.Nutrition.LiverGlycogenMassG = MassG.G(100.0);
            body.Perform(new EatMeal(EnergyKcal.Zero, EnergyKcal.Kcal(900.0), EnergyKcal.Kcal(900.0),
                VolumeL.Zero, MassKg.Zero));
            var ctx = new SimContext { FoodFraction = FoodFraction.Fraction(0.0), HourOfDay = HourOfDay.Hours(12.0) };
            int steps = (int)Math.Round(10.0 / stepHours);
            WorldHours dt = WorldHours.Hours(stepHours);
            for (int i = 0; i < steps; i++)
                body.Perform(new Stand(), ctx, dt);
            return body.State.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble();
        }

        double fineLiverG = RunZeroCarb(1.0 / 60.0);
        double coarseLiverG = RunZeroCarb(10.0);
        Assert.InRange(fineLiverG, 64.5, 65.5);
        Assert.InRange(Math.Abs(fineLiverG - coarseLiverG), 0.0, 0.1);
    }

    [Fact]
    public void VitalsSubsystemsAreStepSizeInvariant()
    {
        BodyState RunAtStep(double stepSeconds)
        {
            var body = new Body();
            body.Perform(new Eat(EnergyKcal.Kcal(600.0)));
            body.Perform(new Drink(VolumeL.L(0.6), MassKg.Kg(0.0004)));
            var warmEnv = new EnvironmentState
            {
                AmbientTempC = TempC.C(28.0),
                WindSpeedMps = TestValues.Mps(1.5),
                RelativeHumidityFrac = Fraction.Of(0.55),
            };
            var walk = new Walk(TestValues.Mps(1.3), GradePct.Pct(2.0), LoadKg.Zero);
            SimContext ctx = BodyTestHelpers.SurvivalContext(warmEnv);
            int steps = (int)Math.Round(2.0 * 3600.0 / stepSeconds);
            WorldHours dt = WorldHours.Hours(stepSeconds / 3600.0);
            for (int i = 0; i < steps; i++)
                body.Perform(walk, ctx, dt);
            return body.State;
        }

        BodyState at5s = RunAtStep(5.0);
        BodyState at60s = RunAtStep(60.0);

        Assert.InRange(Math.Abs((at5s.Thermal.CoreTempC - at60s.Thermal.CoreTempC).ToDisplayDouble()), 0.0, 0.03);
        Assert.InRange(Math.Abs((at5s.Thermal.SkinTempC - at60s.Thermal.SkinTempC).ToDisplayDouble()), 0.0, 0.05);
        Assert.InRange(Math.Abs((at5s.Hydration.TotalBodyWaterL - at60s.Hydration.TotalBodyWaterL).Liters().ToDisplayDouble()), 0.0, 0.02);
        Assert.InRange(Math.Abs(at5s.Nutrition.FatMassKg.Kg().ToDisplayDouble() - at60s.Nutrition.FatMassKg.Kg().ToDisplayDouble()), 0.0, 0.002);
        Assert.InRange(Math.Abs(at5s.Cardio.HeartRateBpm.PerMin().ToDisplayDouble() - at60s.Cardio.HeartRateBpm.PerMin().ToDisplayDouble()), 0.0, 0.5);
    }
}
