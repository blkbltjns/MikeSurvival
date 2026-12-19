namespace MikeSurvival.Model.Tests;

/// <summary>Strength loss law, multi-pool recovery trajectories, pool saturation,
/// and published physiology anchors (Blacker 2010, Grenier 2012, Khassetarash 2022).</summary>
public class StrengthTests
{
    [Fact]
    public void StrengthLossIsMonotonicSuperlinearAndMatchesMarchAndMaximalAnchors()
    {
        // Light work is cheap never free (5% ~ 0.1/h); march demand 20% yields 7.68 slow / 8.45 total.
        double lossAt5PctPerHour = MuscleGroup.StrengthLossPctPerHour(DemandPct.Pct(5.0)).PerHour().ToDisplayDouble();
        double lossAt20PctPerHour = MuscleGroup.StrengthLossPctPerHour(DemandPct.Pct(20.0)).PerHour().ToDisplayDouble();
        double lossAt40PctPerHour = MuscleGroup.StrengthLossPctPerHour(DemandPct.Pct(40.0)).PerHour().ToDisplayDouble();
        Assert.InRange(lossAt5PctPerHour, 0.08, 0.12);
        Assert.InRange(lossAt20PctPerHour, 8.4, 8.5);
        Assert.InRange(MuscleGroup.StrengthYieldPctPerHour(DemandPct.Pct(20.0)).PerHour().ToDisplayDouble(), 7.6, 7.8);
        Assert.True(lossAt40PctPerHour > 2.5 * lossAt20PctPerHour, "Strength loss must be steeply superlinear.");

        // Maximal slow yield anchors at 1200 pts/h (accrual premium 3.5 + discrete mult -> 9240).
        Assert.InRange(MuscleGroup.StrengthYieldPctPerHour(DemandPct.Pct(100.0)).PerHour().ToDisplayDouble(), 1195.0, 1205.0);
        Assert.InRange(MuscleGroup.StrengthLossPctPerHour(DemandPct.Pct(100.0)).PerHour().ToDisplayDouble(), 9200.0, 9280.0);

        double previousRatePctPerHour = 0.0;
        for (double demandPct = 0.5; demandPct <= 100.0; demandPct += 1.0)
        {
            double ratePctPerHour = MuscleGroup.StrengthLossPctPerHour(DemandPct.Pct(demandPct)).PerHour().ToDisplayDouble();
            Assert.True(ratePctPerHour >= previousRatePctPerHour, $"Demand {demandPct:0}% cost less than step below it.");
            previousRatePctPerHour = ratePctPerHour;
        }
    }

    [Fact]
    public void DeepMaximalDeficitRecoversAlongThreePoolTrajectory()
    {
        // Intentional eccentric-bout three-pool parameterization vs Michaud (2024)
        // per design/energy-system-design.md.
        var bodyState = new BodyState();
        bodyState.Arms.ApplyStrengthLoss(PctPoints.Points(51.2), demandPct: DemandPct.Pct(100.0));

        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Advance(bodyState, worldClock, Scenarios.Rest(), 600.0, tickSeconds: 60.0);
        Assert.InRange(100.0 - bodyState.StrengthLevelArmsPct.Percent().ToDisplayDouble(), 39.3, 39.4);

        ScenarioRunner.Advance(bodyState, worldClock, Scenarios.Rest(), 3000.0, tickSeconds: 60.0);
        Assert.InRange(100.0 - bodyState.StrengthLevelArmsPct.Percent().ToDisplayDouble(), 27.9, 28.1);

        ScenarioRunner.Advance(bodyState, worldClock, Scenarios.Rest(), 23 * 3600.0, tickSeconds: 60.0);
        Assert.InRange(100.0 - bodyState.StrengthLevelArmsPct.Percent().ToDisplayDouble(), 14.4, 14.6);
    }

    /// <summary>Verifies loaded march neuromuscular strength deficit and multi-day clearing against Blacker et al. (2010).</summary>
    [Fact]
    public void LoadedMarchStrengthDeficitTracksMultiDayRecoveryBandAndClears()
    {
        // Blacker 2010 (25 kg loaded march, 2 h): -13% acute, -10% at 24 h, cleared by 48-72 h.
        // Uses constant synthetic 20% force demand to isolate neuromuscular pool kinetics
        // independently of locomotion pace capping or circadian drift.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Advance(
            bodyState,
            worldClock,
            (_, _) => new SimInputs { DemandPct = DemandPct.Pct(20.0) },
            2 * 3600.0,
            tickSeconds: 60.0);
        // Cumulative elapsed: 2 h (end of march)
        Assert.InRange(100.0 - bodyState.StrengthLevelLegsPct.Percent().ToDisplayDouble(), 13.0, 16.0);

        // +22 h rest -> cumulative elapsed: 24 h
        ScenarioRunner.Advance(bodyState, worldClock, Scenarios.Rest(), 22 * 3600.0, tickSeconds: 60.0);
        Assert.InRange(100.0 - bodyState.StrengthLevelLegsPct.Percent().ToDisplayDouble(), 8.0, 9.5);

        // +24 h rest -> cumulative elapsed: 48 h
        ScenarioRunner.Advance(bodyState, worldClock, Scenarios.Rest(), 24 * 3600.0, tickSeconds: 60.0);
        double deficit48hPct = 100.0 - bodyState.StrengthLevelLegsPct.Percent().ToDisplayDouble();
        Assert.InRange(deficit48hPct, 4.0, 6.0);

        // +24 h rest -> cumulative elapsed: 72 h
        ScenarioRunner.Advance(bodyState, worldClock, Scenarios.Rest(), 24 * 3600.0, tickSeconds: 60.0);
        Assert.InRange(100.0 - bodyState.StrengthLevelLegsPct.Percent().ToDisplayDouble(), 2.0, 3.0);

        // +24 h rest -> cumulative elapsed: 96 h
        ScenarioRunner.Advance(bodyState, worldClock, Scenarios.Rest(), 24 * 3600.0, tickSeconds: 60.0);
        Assert.InRange(100.0 - bodyState.StrengthLevelLegsPct.Percent().ToDisplayDouble(), 0.0, 2.0);
    }

    /// <summary>Verifies 21-hour loaded field mission leg strength loss against Grenier et al. (2012).</summary>
    [Fact]
    public void LongFieldWorkDayMatchesPublishedLegStrengthLoss()
    {
        // Grenier 2012: -10% strength over a 21-h field mission.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(6.0));
        DemandPct demand = Demand.PercentFor(DemandKind.MultiDayFieldWork);
        ScenarioRunner.Advance(
            bodyState,
            worldClock,
            (_, _) => new SimInputs
            {
                DemandPerGroupPct = (demand, DemandPct.Zero, DemandPct.Zero),
            },
            21 * 3600.0,
            tickSeconds: 60.0);
        Assert.InRange(100.0 - bodyState.StrengthLevelLegsPct.Percent().ToDisplayDouble(), 9.0, 11.0);
    }

    /// <summary>Verifies acute eccentric strength loss and 72-hour recovery course against Khassetarash et al. (2022).</summary>
    [Fact]
    public void HardEccentricBoutFollowsThreeDayStrengthRecoveryCourse()
    {
        // Khassetarash et al. 2022: -16.5% acute, still reduced at 48 h, resolved by 72 h.
        var bodyState = new BodyState();
        bodyState.Legs.ApplyStrengthLoss(PctPoints.Points(16.5), demandPct: DemandPct.Pct(100.0));
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Advance(bodyState, worldClock, Scenarios.Rest(), 48 * 3600.0, tickSeconds: 60.0);
        Assert.InRange(100.0 - bodyState.StrengthLevelLegsPct.Percent().ToDisplayDouble(), 1.5, 4.0);
        ScenarioRunner.Advance(bodyState, worldClock, Scenarios.Rest(), 24 * 3600.0, tickSeconds: 60.0);
        Assert.InRange(100.0 - bodyState.StrengthLevelLegsPct.Percent().ToDisplayDouble(), 0.0, 2.0);
        ScenarioRunner.Advance(bodyState, worldClock, Scenarios.Rest(), 72 * 3600.0, tickSeconds: 60.0);
        Assert.InRange(100.0 - bodyState.StrengthLevelLegsPct.Percent().ToDisplayDouble(), 0.0, 1.0);
    }

    [Fact]
    public void StrengthPoolSaturation_TrimsNewlyAddedSlowDoseFirstPreservingPriorSlowAndAcuteFast()
    {
        // 1. ApplyStrengthLoss saturation: pre-existing Slow fatigue survives while newly added Slow dose is trimmed first.
        var applyState = new BodyState();
        applyState.Legs.ApplyStrengthLoss(PctPoints.Points(40.0), demandPct: DemandPct.Pct(20.0));
        ScenarioRunner.Advance(applyState, new WorldClock(HourOfDay.Hours(12.0)), Scenarios.Rest(), 4 * 3600.0, tickSeconds: 60.0);

        double priorSlowApplyPct = applyState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Slow).Points().ToDisplayDouble();
        Assert.InRange(priorSlowApplyPct, 30.0, 38.0);

        // Partial Slow trim: 90% loss at 100% demand adds 45% Slow, 24.75% Fast, 20.25% Mid.
        // Excess (~23%) is absorbed entirely by the newly added Slow dose while Fast & Mid stay intact.
        applyState.Legs.ApplyStrengthLoss(PctPoints.Points(90.0), demandPct: DemandPct.Pct(100.0));

        double fastAfterApplyPct = applyState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Fast).Points().ToDisplayDouble();
        double midAfterApplyPct = applyState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Middle).Points().ToDisplayDouble();
        double slowAfterApplyPct = applyState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Slow).Points().ToDisplayDouble();

        Assert.Equal(100.0, fastAfterApplyPct + midAfterApplyPct + slowAfterApplyPct, 6);
        Assert.True(slowAfterApplyPct > priorSlowApplyPct && slowAfterApplyPct < priorSlowApplyPct + 45.0,
            $"Expected newly added Slow dose partially trimmed, got {slowAfterApplyPct:F2}%");
        Assert.True(fastAfterApplyPct > 24.0,
            $"Expected acute Fast fatigue preserved (> 24%), got {fastAfterApplyPct:F2}%");

        // Full new-Slow trim: a further 80% loss trims all newly added Slow back to the prior Slow floor,
        // then trims Middle, while still preserving acute Fast fatigue.
        double slowBeforeSecondPct = slowAfterApplyPct;
        applyState.Legs.ApplyStrengthLoss(PctPoints.Points(80.0), demandPct: DemandPct.Pct(100.0));
        double fastAfterSecondPct = applyState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Fast).Points().ToDisplayDouble();
        double midAfterSecondPct = applyState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Middle).Points().ToDisplayDouble();
        double slowAfterSecondPct = applyState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Slow).Points().ToDisplayDouble();
        Assert.Equal(100.0, fastAfterSecondPct + midAfterSecondPct + slowAfterSecondPct, 6);
        Assert.Equal(slowBeforeSecondPct, slowAfterSecondPct, 6);
        Assert.True(fastAfterSecondPct > 20.0,
            $"Expected acute Fast fatigue still preserved (> 20%), got {fastAfterSecondPct:F2}%");

        // 2. StepStrength saturation (fed): preserves decayed prior Slow, trims new Slow first, preserves acute Fast.
        var stepState = new BodyState();
        stepState.Legs.ApplyStrengthLoss(PctPoints.Points(40.0), demandPct: DemandPct.Pct(20.0));
        ScenarioRunner.Advance(stepState, new WorldClock(HourOfDay.Hours(12.0)), Scenarios.Rest(), 4 * 3600.0, tickSeconds: 60.0);

        double priorSlowStepPct = stepState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Slow).Points().ToDisplayDouble();
        double dtHours = 0.015;
        double slowTauHours = Energy.StrengthSlowTauSec.ToHours().Hours().ToDisplayDouble();
        double expectedDecayedSlowPct = priorSlowStepPct * Math.Exp(-dtHours / slowTauHours);

        stepState.Legs.StepStrength(
            DemandPct.Pct(95.0),
            WorldHours.Hours(dtHours),
            RateScaleFraction.Fraction(1.0));

        double fastAfterStepPct = stepState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Fast).Points().ToDisplayDouble();
        double midAfterStepPct = stepState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Middle).Points().ToDisplayDouble();
        double slowAfterStepPct = stepState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Slow).Points().ToDisplayDouble();

        Assert.Equal(100.0, fastAfterStepPct + midAfterStepPct + slowAfterStepPct, 6);
        Assert.True(slowAfterStepPct >= expectedDecayedSlowPct - 1e-6,
            $"Expected pre-existing decayed Slow ({expectedDecayedSlowPct:F3}%) preserved, got {slowAfterStepPct:F3}%");
        Assert.True(fastAfterStepPct > 24.0,
            $"Expected acute Fast fatigue preserved in StepStrength (> 24%), got {fastAfterStepPct:F2}%");

        // Second saturated StepStrength from 100% deficit: excess trims the full newly added Slow dose,
        // leaving Slow equal to the exact decayed pre-existing Slow floor while acute Fast remains > 20%.
        double expectedSecondDecayedSlowPct = slowAfterStepPct * Math.Exp(-dtHours / slowTauHours);
        stepState.Legs.StepStrength(
            DemandPct.Pct(95.0),
            WorldHours.Hours(dtHours),
            RateScaleFraction.Fraction(1.0));

        double fastAfterSecondStepPct = stepState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Fast).Points().ToDisplayDouble();
        double midAfterSecondStepPct = stepState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Middle).Points().ToDisplayDouble();
        double slowAfterSecondStepPct = stepState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Slow).Points().ToDisplayDouble();

        Assert.Equal(100.0, fastAfterSecondStepPct + midAfterSecondStepPct + slowAfterSecondStepPct, 6);
        Assert.Equal(expectedSecondDecayedSlowPct, slowAfterSecondStepPct, 5);
        Assert.True(fastAfterSecondStepPct > 20.0,
            $"Expected acute Fast fatigue still preserved after second saturated step (> 20%), got {fastAfterSecondStepPct:F2}%");

        // 3. Out-of-fuel (RateScaleFraction.Zero) StepStrength saturation: preserves pre-existing Slow
        // verbatim (zero slow-pool recovery) while trimming newly added Slow first.
        var outOfFuelState = new BodyState();
        outOfFuelState.Legs.ApplyStrengthLoss(PctPoints.Points(40.0), demandPct: DemandPct.Pct(20.0));
        ScenarioRunner.Advance(outOfFuelState, new WorldClock(HourOfDay.Hours(12.0)), Scenarios.Rest(), 4 * 3600.0, tickSeconds: 60.0);
        double priorSlowUnfueledPct = outOfFuelState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Slow).Points().ToDisplayDouble();
        outOfFuelState.Legs.ApplyStrengthLoss(PctPoints.Points(90.0), demandPct: DemandPct.Pct(100.0));
        double saturatedSlowBeforeZeroFuelPct = outOfFuelState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Slow).Points().ToDisplayDouble();

        outOfFuelState.Legs.StepStrength(
            DemandPct.Pct(95.0),
            WorldHours.Hours(dtHours),
            RateScaleFraction.Zero);

        double fastUnfueledPct = outOfFuelState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Fast).Points().ToDisplayDouble();
        double midUnfueledPct = outOfFuelState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Middle).Points().ToDisplayDouble();
        double slowUnfueledPct = outOfFuelState.StrengthPoolPctOf(GroupKind.Legs, StrengthPool.Slow).Points().ToDisplayDouble();

        Assert.Equal(100.0, fastUnfueledPct + midUnfueledPct + slowUnfueledPct, 6);
        Assert.Equal(saturatedSlowBeforeZeroFuelPct, slowUnfueledPct, 6);
        Assert.True(slowUnfueledPct >= priorSlowUnfueledPct);
        Assert.True(fastUnfueledPct > 20.0,
            $"Expected out-of-fuel saturated step to preserve acute Fast fatigue (> 20%), got {fastUnfueledPct:F2}%");
    }
}
