namespace MikeSurvival.Model.Tests;

/// <summary>Locomotion cost curves, sustainable pace bracketing, and low-glycogen pace taper.</summary>
public class LocomotionTests
{
    /// <summary>Verifies flat unloaded walking energy cost against Pandolf et al. (1977).</summary>
    [Fact]
    public void FlatUnloadedWalkEnergyCostMatchesPublishedBaseline()
    {
        // Level walk, 1.3 m/s, 80 kg unloaded: ~323 W (Pandolf at this pace).
        double walkWatts = Gait.WalkWatts(
            MassKg.Kg(80.0), TestValues.Kg(0.0), TestValues.Mps(1.3), GradePct.Pct(0.0)).W().ToDisplayDouble();
        Assert.InRange(walkWatts, 322.8 - 0.5, 322.8 + 0.5);
    }

    [Fact]
    public void CurveCrossover()
    {
        // The walk and run curves meet continuously near 2.4 m/s flat.
        double wattsWalk = Gait.WalkWatts(
            MassKg.Kg(80.0), TestValues.Kg(0.0), TestValues.Mps(2.4), GradePct.Pct(0.0)).W().ToDisplayDouble();
        double wattsRun = Gait.RunWatts(
            MassKg.Kg(80.0), TestValues.Kg(0.0), TestValues.Mps(2.4), GradePct.Pct(0.0)).W().ToDisplayDouble();
        Assert.InRange(wattsRun, wattsWalk - 1.0, wattsWalk + 1.0);

        // At the 1.8 m/s march pace the walk curve is still cheaper.
        double marchWalkWatts = Gait.WalkWatts(
            MassKg.Kg(80.0), TestValues.Kg(0.0), TestValues.Mps(1.8), GradePct.Pct(0.0)).W().ToDisplayDouble();
        double marchRunWatts = Gait.RunWatts(
            MassKg.Kg(80.0), TestValues.Kg(0.0), TestValues.Mps(1.8), GradePct.Pct(0.0)).W().ToDisplayDouble();
        Assert.True(marchWalkWatts < marchRunWatts);
    }

    [Fact]
    public void SpeedSustainableBracketsTheTargetGroupLine()
    {
        // The cap is solved against the named group's sustainable power limit,
        // bracketing that limit divided by the group's allocation share.
        double legsLimitWatts = Energy.GroupLimitWatts[GroupKind.Legs].W().ToDisplayDouble();
        SpeedMps capSpeedMps = BodyState.SustainablePaceMps(
            TestValues.Kg(0.0),
            GradePct.Pct(0.0),
            MuscleDamagePct.Zero,
            TerrainMultiplier.Factor(1.0),
            Energy.GroupLimitWatts[GroupKind.Legs],
            GroupKind.Legs);

        double atCapWatts = Gait.UsedWatts(
            TestValues.Kg(0.0), capSpeedMps, GradePct.Pct(0.0),
            MuscleDamagePct.Zero, TerrainMultiplier.Factor(1.0)).W().ToDisplayDouble();
        double aboveCapWatts = Gait.UsedWatts(
            TestValues.Kg(0.0),
            TestValues.Mps(capSpeedMps.Mps().ToDisplayDouble() + 0.01),
            GradePct.Pct(0.0),
            MuscleDamagePct.Zero,
            TerrainMultiplier.Factor(1.0)).W().ToDisplayDouble();

        Assert.True(0.85 * atCapWatts <= legsLimitWatts + 1e-6);
        Assert.True(0.85 * aboveCapWatts > legsLimitWatts);
    }

    [Fact]
    public void LowGlycogenTapersPaceSmoothlyBetween35And20Percent()
    {
        static double CreditedPaceMpsAt(double glycogenPct)
        {
            var body = new Body(new BodyState
            {
                GlycogenStorePct = GlycogenPct.Pct(glycogenPct),
            });
            PerformResult result = body.Perform(
                new Walk(TestValues.Mps(2.0), GradePct.Pct(0.0), LoadKg.Zero),
                new SimContext { HourOfDay = HourOfDay.Hours(12.0) },
                WorldHours.Hours(1.0 / 3600.0));
            return result.CreditedPaceMps.Mps().ToDisplayDouble();
        }

        double paceAt40PctMps = CreditedPaceMpsAt(40.0);
        double paceAt27_5PctMps = CreditedPaceMpsAt(27.5);
        double paceAt20PctMps = CreditedPaceMpsAt(20.0);

        Assert.InRange(paceAt40PctMps, 1.99, 2.01);
        Assert.InRange(paceAt27_5PctMps, 1.30, 1.40); // midpoint between 1.0 and 0.35 -> 0.675 * 2.0 = 1.35 m/s
        Assert.InRange(paceAt20PctMps, 0.69, 0.71);   // 0.35 * 2.0 = 0.70 m/s
        Assert.True(paceAt40PctMps > paceAt27_5PctMps && paceAt27_5PctMps > paceAt20PctMps);
    }
}

/// <summary>Anaerobic reserve refill kinetics (Ferguson et al. 2010).</summary>
public class ReserveTests
{
    /// <summary>Verifies biphasic anaerobic reserve refill from empty against Ferguson et al. (2010).</summary>
    [Fact]
    public void AnaerobicReserveBiphasicRefillFromEmptyMatchesRecoveryCurve()
    {
        // Rest refill from a fully drained reserve: ~29.3 / 54.6 / 76.5% at 1 / 4 / 10 min.
        // Unchanged when FoodFrac = 0 while working-muscle glycogen stores remain full
        // (true glycogen depletion lowers the reserve refill ceiling).
        var bodyState = new BodyState { ReservePct = ReserveTankPct.Pct(0.0) };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 600.0);
        Assert.InRange(samples.At(60.0).Snapshot.ReservePct.Percent().ToDisplayDouble(), 29.3 - 0.5, 29.3 + 0.5);
        Assert.InRange(samples.At(240.0).Snapshot.ReservePct.Percent().ToDisplayDouble(), 54.6 - 0.5, 54.6 + 0.5);
        Assert.InRange(samples.At(600.0).Snapshot.ReservePct.Percent().ToDisplayDouble(), 76.5 - 0.5, 76.5 + 0.5);

        var fastedUnfedState = new BodyState { ReservePct = ReserveTankPct.Pct(0.0) };
        ScenarioRunner.Advance(
            fastedUnfedState,
            new WorldClock(HourOfDay.Hours(12.0)),
            (_, _) => new SimInputs { FoodFrac = FoodFraction.Fraction(0.0) },
            600.0);
        Assert.InRange(fastedUnfedState.ReservePct.Percent().ToDisplayDouble(), 76.5 - 0.5, 76.5 + 0.5);
    }
}

/// <summary>Downhill eccentric muscle damage accrual and repeated-bout damping.</summary>
public class MuscleDamageTests
{
    [Fact]
    public void DownhillAccrualScalesWithSteepness()
    {
        var steepFourHourState = new BodyState();
        ScenarioRunner.Advance(
            steepFourHourState,
            new WorldClock(HourOfDay.Hours(12.0)),
            Scenarios.Walking(1.3, gradePct: -15.0),
            4 * 3600.0,
            tickSeconds: 60.0);
        double steepFourHourPct = steepFourHourState.MuscleDamagePct.Percent().ToDisplayDouble();
        Assert.InRange(steepFourHourPct, 30.0, 34.0);

        // Matched-duration (1 h) comparison: steep -15% grade accrues far more damage than gentle -5% grade.
        var steepOneHourState = new BodyState();
        ScenarioRunner.Advance(
            steepOneHourState,
            new WorldClock(HourOfDay.Hours(12.0)),
            Scenarios.Walking(1.3, gradePct: -15.0),
            3600.0,
            tickSeconds: 60.0);
        var gentleOneHourState = new BodyState();
        ScenarioRunner.Advance(
            gentleOneHourState,
            new WorldClock(HourOfDay.Hours(12.0)),
            Scenarios.Walking(1.3, gradePct: -5.0),
            3600.0,
            tickSeconds: 60.0);

        double steepOneHourPct = steepOneHourState.MuscleDamagePct.Percent().ToDisplayDouble();
        double gentleOneHourPct = gentleOneHourState.MuscleDamagePct.Percent().ToDisplayDouble();
        Assert.InRange(gentleOneHourPct, 0.01, 5.0);
        Assert.True(steepOneHourPct > gentleOneHourPct * 2.5,
            $"Steep -15% 1 h damage ({steepOneHourPct:0.00}%) should greatly exceed gentle -5% ({gentleOneHourPct:0.00}%).");
    }

    [Fact]
    public void DownhillMuscleDamageRepeatedBoutDampingUsesPercentScale()
    {
        var fresh = new Body(new BodyState { MuscleDamagePct = MuscleDamagePct.Zero });
        var damaged = new Body(new BodyState { MuscleDamagePct = MuscleDamagePct.Pct(50.0) });
        var walk = new Walk(TestValues.Mps(1.3), GradePct.Pct(-15.0), LoadKg.Zero);
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0) };

        fresh.Perform(walk, ctx, WorldHours.Hours(1.0 / 60.0));
        damaged.Perform(walk, ctx, WorldHours.Hours(1.0 / 60.0));

        double freshGainPct = fresh.State.MuscleDamagePct.Percent().ToDisplayDouble();
        // Decay over 1 min is tiny (~0.05%), so damaged net gain should be ~75% of fresh.
        double damagedGainPct = damaged.State.MuscleDamagePct.Percent().ToDisplayDouble()
            - 50.0 * Math.Exp(-(1.0 / 60.0) / Energy.MuscleDamageTauHours.Hours().ToDisplayDouble());
        double ratio = damagedGainPct / freshGainPct;
        Assert.InRange(ratio, 0.70, 0.80);
    }
}
