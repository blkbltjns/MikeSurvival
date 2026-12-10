namespace MikeSurvival.Model.Tests;

/// <summary>Strength loss law, Rohmert endurance curve, multi-pool recovery trajectories,
/// and published physiology anchors (Blacker 2010, Grenier 2012, Khassetarash 2022).</summary>
public class StrengthTests
{
    [Fact]
    public void StrengthLossIsMonotonicSuperlinearAndMatchesMarchAndMaximalAnchors()
    {
        // Light work is cheap never free (5% ~ 0.1/h); march demand 20% yields 7.68 slow / 8.45 total.
        double lossAt5 = Num(MuscleGroup.StrengthLossPctPerHour(DemandPct.Pct(5.0)));
        double lossAt20 = Num(MuscleGroup.StrengthLossPctPerHour(DemandPct.Pct(20.0)));
        double lossAt40 = Num(MuscleGroup.StrengthLossPctPerHour(DemandPct.Pct(40.0)));
        Assert.InRange(lossAt5, 0.08, 0.12);
        Assert.InRange(lossAt20, 8.4, 8.5);
        Assert.InRange(Num(MuscleGroup.StrengthYieldPctPerHour(DemandPct.Pct(20.0))), 7.6, 7.8);
        Assert.True(lossAt40 > 2.5 * lossAt20, "Strength loss must be steeply superlinear.");

        // Maximal slow yield anchors at 1200 pts/h (accrual premium 3.5 + discrete mult -> 9240).
        Assert.InRange(Num(MuscleGroup.StrengthYieldPctPerHour(DemandPct.Pct(100.0))), 1195.0, 1205.0);
        Assert.InRange(Num(MuscleGroup.StrengthLossPctPerHour(DemandPct.Pct(100.0))), 9200.0, 9280.0);

        double previous = 0.0;
        for (double demand = 0.5; demand <= 100.0; demand += 1.0)
        {
            double rate = Num(MuscleGroup.StrengthLossPctPerHour(DemandPct.Pct(demand)));
            Assert.True(rate >= previous, $"Demand {demand:0} cost less than step below it.");
            previous = rate;
        }
    }

    [Fact]
    public void EnduranceFollowsRohmertCurveAndIsUnboundedAtFloor()
    {
        Assert.InRange(Num(MuscleGroup.EnduranceSec(RelativeDemandPct.Pct(100.0))), 19.0, 35.0);
        Assert.InRange(Num(MuscleGroup.EnduranceSec(RelativeDemandPct.Pct(52.0))), 179.99, 180.01);
        Assert.InRange(Num(MuscleGroup.EnduranceSec(RelativeDemandPct.Pct(30.0))), 1300.0, 1345.0);
        Assert.Equal(double.PositiveInfinity, Num(MuscleGroup.EnduranceSec(RelativeDemandPct.Pct(12.0))));
        Assert.Equal(double.PositiveInfinity, Num(MuscleGroup.EnduranceSec(RelativeDemandPct.Pct(8.0))));
    }

    [Fact]
    public void TheDeepIntermittentDeficitRecoversOnTheMeasuredTrajectory()
    {
        var bodyState = new BodyState();
        bodyState.Arms.ApplyStrengthLoss(PctPoints.Points(51.2), DemandPct: DemandPct.Pct(100.0));

        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 600.0);
        Assert.InRange(100.0 - Num(bodyState.StrengthLevelArmsPct), 39.3, 39.4);

        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 3000.0);
        Assert.InRange(100.0 - Num(bodyState.StrengthLevelArmsPct), 27.9, 28.1);

        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 23 * 3600.0);
        Assert.InRange(100.0 - Num(bodyState.StrengthLevelArmsPct), 14.4, 14.6);
    }

    [Fact]
    public void TheMarchesDeficitTracksBlacker2010BandAndClears()
    {
        // Blacker 2010: -13% acute, -10% at 24 h, cleared by 48-72 h.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock,
            (secElapsed, clock) => new SimInputs { DemandPct = DemandPct.Pct(20.0) },
            2 * 3600.0, tickSec: 60.0);
        Assert.InRange(100.0 - Num(bodyState.StrengthLevelLegsPct), 13.0, 16.0);

        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 22 * 3600.0, tickSec: 60.0);
        Assert.InRange(100.0 - Num(bodyState.StrengthLevelLegsPct), 8.0, 9.5);

        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 48 * 3600.0, tickSec: 60.0);
        Assert.InRange(100.0 - Num(bodyState.StrengthLevelLegsPct), 2.0, 3.0);
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 24 * 3600.0, tickSec: 60.0);
        Assert.InRange(100.0 - Num(bodyState.StrengthLevelLegsPct), 0.0, 2.0);
    }

    [Fact]
    public void AFieldWorkDayCostsTheGrenier2012Anchor()
    {
        // Grenier 2012: -10% strength over a 21-h field mission.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(6.0));
        DemandPct demand = Demand.PercentFor(DemandKind.MultiDayFieldWork);
        ScenarioRunner.Run(bodyState, worldClock,
            (secElapsed, clock) => new SimInputs
            {
                DemandPerGroupPct = (demand, DemandPct.Pct(0.0), DemandPct.Pct(0.0)),
            }, 21 * 3600.0, tickSec: 60.0);
        Assert.InRange(100.0 - Num(bodyState.StrengthLevelLegsPct), 9.0, 11.0);
    }

    [Fact]
    public void AHardBoutFollowsKhassetarash2022RecoveryCourse()
    {
        // Khassetarash et al. 2022: -16.5% acute, still reduced at 48 h, resolved by 72 h.
        var bodyState = new BodyState();
        bodyState.Legs.ApplyStrengthLoss(PctPoints.Points(16.5), DemandPct: DemandPct.Pct(100.0));
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 48 * 3600.0, tickSec: 60.0);
        Assert.InRange(100.0 - Num(bodyState.StrengthLevelLegsPct), 1.5, 4.0);
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 24 * 3600.0, tickSec: 60.0);
        Assert.InRange(100.0 - Num(bodyState.StrengthLevelLegsPct), 0.0, 2.0);
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 72 * 3600.0, tickSec: 60.0);
        Assert.InRange(100.0 - Num(bodyState.StrengthLevelLegsPct), 0.0, 1.0);
    }
}
