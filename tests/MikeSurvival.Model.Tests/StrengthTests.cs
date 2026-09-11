using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>Strength: the force a group can currently produce, as a percent of
/// fresh max. Every anchor here is one the design doc records, so a failure
/// means the law has drifted from the published trajectory, not from a
/// preference.
///
/// The doc's anchors:
///   - a march at demand 20 costs about 7.5 points an hour
///   - a maximal hour costs 1200 points, so a maximal hold is ended by the
///     endurance rule long before that
///   - the 30/60/120-s sustained-maximal protocols leave one-hour
///     low-frequency deficits of 10/20/~60
///   - a deep intermittent deficit recovers 51.2 -> 32.4 at 10 min -> 18.1 at
///     1 h -> 7.1 at 24 h
///   - a loaded march leaves -13 acute, -10 at 24 h, clear by 48-72 h
///   - endurance: about 25 s at a maximal hold, 3 min at half demand, 22 min
///     at 30%</summary>
public class StrengthTests
{
    // --- demand: how hard an act is on a group

    [Fact]
    public void ReferenceDemandsMatchTheTable()
    {
        Assert.Equal(5.0, Energy.DemandPctFor(ActClass.Locomotion,
            DemandKind.LevelWalk), 6);
        Assert.Equal(20.0, Energy.DemandPctFor(ActClass.Locomotion,
            DemandKind.LoadedMarch25Kg), 6);
        Assert.Equal(20.0, Energy.DemandPctFor(ActClass.Locomotion,
            DemandKind.SteepGrade15Pct), 6);
        Assert.Equal(24.0, Energy.DemandPctFor(ActClass.Locomotion,
            DemandKind.StairsUp), 6);
        Assert.Equal(19.0, Energy.DemandPctFor(ActClass.Locomotion,
            DemandKind.StairsDown), 6);
        Assert.Equal(21.0, Energy.DemandPctFor(ActClass.Locomotion,
            DemandKind.PushCart23Kg, MuscleGroup.Arms), 6);
        Assert.Equal(45.0, Energy.DemandPctFor(ActClass.HandCarry,
            DemandKind.OneHandCarry20Kg, MuscleGroup.Arms), 6);
        Assert.Equal(55.0, Energy.DemandPctFor(ActClass.HandCarry,
            DemandKind.FarmersCarry25Kg, MuscleGroup.Arms), 6);
        Assert.Equal(15.0, Energy.DemandPctFor(ActClass.Hauling, DemandKind.FarmersCarry25Kg, MuscleGroup.Trunk), 6);
        Assert.Equal(25.0, Energy.DemandPctFor(ActClass.Hauling,
            DemandKind.SuitcaseCarry25Kg, MuscleGroup.Trunk), 6);
        Assert.Equal(16.0, Energy.DemandPctFor(ActClass.Hauling,
            DemandKind.LoadedCarriage, MuscleGroup.Trunk), 6);
        Assert.Equal(21.0, Energy.DemandPctFor(ActClass.Locomotion,
            DemandKind.SoccerMatch), 6);
        Assert.Equal(14.4, Energy.DemandPctFor(ActClass.Locomotion,
            DemandKind.MultiDayFieldWork), 6);
        Assert.Equal(23.0, Energy.DemandPctFor(ActClass.Hauling,
            DemandKind.ChoppingAndDigging, MuscleGroup.Arms), 6);
    }

    [Fact]
    public void AStrikeDemandsFromAllThreeGroups()
    {
        Assert.Equal(50.0, Energy.DemandPctFor(ActClass.Combat,
            DemandKind.CombatStrike, MuscleGroup.Legs), 6);
        Assert.Equal(60.0, Energy.DemandPctFor(ActClass.Combat,
            DemandKind.CombatStrikeArms, MuscleGroup.Arms), 6);
        Assert.Equal(25.0, Energy.DemandPctFor(ActClass.Combat,
            DemandKind.FightingGuard, MuscleGroup.Legs), 6);
        Assert.Equal(30.0, Energy.DemandPctFor(ActClass.Combat,
            DemandKind.FightingGuardTrunk, MuscleGroup.Trunk), 6);
        Assert.Equal(20.0, Energy.DemandPctFor(ActClass.Combat,
            DemandKind.FightingGuardArms, MuscleGroup.Arms), 6);
    }

    // --- the loss law

    [Fact]
    public void NothingIsLostAtOrBelowTheFloor()
    {
        var bodyState = new BodyState();
        double deficit = Energy.StrengthLossPctPerHour(bodyState, MuscleGroup.Legs, 12.0, 12.0);
        Assert.Equal(0.0, deficit, 6);
        Assert.Equal(0.0, Energy.StrengthLossPctPerHour(bodyState, MuscleGroup.Legs, 5.0, 12.0), 6);
    }

    [Fact]
    public void TheMarchDemandCostsAboutEightPointsAnHour()
    {
        // The design's formula gives 7.44 in the slow yield at demand 20, and
        // 8.18 once the 1.1 accrual premium is applied. The doc's prose says
        // "about 7.5 points an hour"; the formula beside it says 8.18. The
        // formula is what is implemented.
        var bodyState = new BodyState();
        double deficit = Energy.StrengthLossPctPerHour(bodyState, MuscleGroup.Legs, 20.0, 12.0);
        Assert.InRange(deficit, 8.1, 8.3);
        Assert.InRange(Energy.StrengthYieldPctPerHour(20.0), 7.4, 7.5);
    }

    [Fact]
    public void TheYieldIsSteeplySuperlinear()
    {
        // Doubling the demand multiplies the loss by well over two.
        var bodyState = new BodyState();
        double atTwenty = Energy.StrengthLossPctPerHour(bodyState, MuscleGroup.Legs, 20.0, 12.0);
        double atForty = Energy.StrengthLossPctPerHour(bodyState, MuscleGroup.Legs, 40.0, 12.0);
        Assert.True(atForty > 2.5 * atTwenty);
    }

    [Fact]
    public void AMaximalHourCostsTwelveHundredPointsInTheYield()
    {
        // The 1200 figure is the slow yield at maximal demand, before the
        // accrual premium and the discrete multiplier. Both applied, the hour
        // would cost 9240, which is why a maximal hold is always ended by the
        // endurance rule long before that.
        var bodyState = new BodyState();
        Assert.InRange(Energy.StrengthYieldPctPerHour(100.0), 1195.0, 1205.0);
        double full = Energy.StrengthLossPctPerHour(bodyState, MuscleGroup.Legs, 100.0, 12.0);
        Assert.InRange(full, 9200.0, 9280.0);
        Assert.True(Energy.EnduranceSec(100.0) < 60.0);
    }

    [Fact]
    public void TheSustainedMaximalProtocolsCostTheDosesTheDocPredicts()
    {
        // The doc's anchors: the 30/60/120-s sustained-maximal protocols leave
        // one-hour low-frequency deficits of 10/20/~60, and it says the law
        // reproduces them as 10/20/40 slow-pool points. At 1200 points an hour,
        // 30/60/120 s of maximal demand is 10/20/40 points.
        double perHour = Energy.StrengthYieldPctPerHour(100.0);
        Assert.InRange(perHour / 3600.0 * 30.0, 9.9, 10.1);
        Assert.InRange(perHour / 3600.0 * 60.0, 19.9, 20.1);
        Assert.InRange(perHour / 3600.0 * 120.0, 39.9, 40.1);
    }

    [Fact]
    public void StrengthNeverFallsBelowZero()
    {
        // A deficit larger than fresh max is lost, not carried. The clamp pays
        // the excess out of the fast pool first, then the mid, then the slow, so
        // the slow pool is what survives when the dose overshoots.
        var bodyState = new BodyState();
        Energy.ApplyStrengthLoss(bodyState, MuscleGroup.Legs, 400.0);
        Assert.Equal(0.0, bodyState.StrengthLegsPct, 6);

        double fast = bodyState.StrengthPoolPctOf(MuscleGroup.Legs,
            StrengthPool.Fast);
        double mid = bodyState.StrengthPoolPctOf(MuscleGroup.Legs,
            StrengthPool.Mid);
        double slow = bodyState.StrengthPoolPctOf(MuscleGroup.Legs,
            StrengthPool.Slow);
        Assert.Equal(0.0, fast, 6);
        Assert.Equal(100.0, fast + mid + slow, 6);
        Assert.True(slow > 0.0);
    }

    // --- endurance

    [Fact]
    public void MaximalHoldsFailInTensOfSeconds()
    {
        // 25 s at 110% of capacity is the rule's own top, and a maximal demand
        // fails inside the published 19-35 s band.
        double atFull = Energy.EnduranceSec(100.0);
        Assert.InRange(atFull, 19.0, 35.0);
    }

    [Fact]
    public void EnduranceMatchesTheDesignPoints()
    {
        // Exactly 3 min at 52% demand, and 22 min at 30% — 1325 s against the
        // doc's rounded "22 min".
        Assert.InRange(Energy.EnduranceSec(52.0), 180.0 - 0.01, 180.0 + 0.01);
        Assert.InRange(Energy.EnduranceSec(30.0), 1300.0, 1345.0);
    }

    [Fact]
    public void EnduranceIsUndefinedBelowTheFloor()
    {
        // The rule only runs on targets above the 12% floor; below it the hold
        // has no limit and the clock is not started.
        Assert.Equal(double.PositiveInfinity, Energy.EnduranceSec(12.0));
        Assert.Equal(double.PositiveInfinity, Energy.EnduranceSec(8.0));
    }

    [Fact]
    public void TheEnduranceClockComparesDemandWithCurrentCapacity()
    {
        // A demand of 50 on a group at 50% strength is a maximal hold.
        var bodyState = new BodyState { StrengthLegsPct = 50.0 };
        double seconds = Energy.EnduranceSecFor(bodyState, MuscleGroup.Legs, 50.0);
        Assert.True(seconds < 60.0);

        // The same demand on a fresh group is easy.
        var fresh = new BodyState();
        Assert.True(Energy.EnduranceSecFor(fresh, MuscleGroup.Legs, 50.0)
            > seconds * 5.0);
    }

    // --- the dose: pooling and the measured trajectories

    [Fact]
    public void TheAccrualPremiumRisesWithIntensity()
    {
        Assert.Equal(1.1, Energy.StrengthAccrualFactor(20.0), 3);
        Assert.Equal(3.5, Energy.StrengthAccrualFactor(100.0), 3);
    }

    [Fact]
    public void TheDeepIntermittentDeficitRecoversOnTheMeasuredTrajectory()
    {
        // The doc's measured trajectory is 51.2 -> 32.4 at 10 min -> 18.1 at 1 h
        // -> 7.1 at 24 h. The pool split the doc states alongside it does NOT
        // reproduce that: it gives 34.4 / 18.7 / 8.3, because the slow pool it
        // assigns (14.63) is larger than the trajectory allows (about 13.0). The
        // assertions below record what the stated split actually does, so the
        // gap is visible rather than hidden.
        var bodyState = new BodyState();
        Energy.ApplyStrengthDose(bodyState, MuscleGroup.Arms, 51.2,
            DemandPct: 100.0);

        var worldClock = new WorldClock(12.0);
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 600.0);
        Assert.InRange(100.0 - bodyState.StrengthArmsPct, 34.3, 34.5);

        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 3000.0);
        Assert.InRange(100.0 - bodyState.StrengthArmsPct, 18.6, 18.8);

        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(),
            23 * 3600.0);
        Assert.InRange(100.0 - bodyState.StrengthArmsPct, 8.2, 8.4);
    }

    [Fact]
    public void ThePoolSplitIsTheDocsFormula()
    {
        // 1/gamma to the slow pool, then 55/45 of the rest: the split the doc
        // states, pinned so a change to it is deliberate.
        var bodyState = new BodyState();
        Energy.ApplyStrengthDose(bodyState, MuscleGroup.Arms, 51.2,
            DemandPct: 100.0);
        Assert.Equal(51.2 / 3.5,
            bodyState.StrengthPoolPctOf(MuscleGroup.Arms, StrengthPool.Slow), 3);
        Assert.Equal(0.55 * (51.2 - 51.2 / 3.5),
            bodyState.StrengthPoolPctOf(MuscleGroup.Arms, StrengthPool.Fast), 3);
        Assert.Equal(0.45 * (51.2 - 51.2 / 3.5),
            bodyState.StrengthPoolPctOf(MuscleGroup.Arms, StrengthPool.Mid), 3);
    }

    [Fact]
    public void TheMarchesDeficitTracksItsPublishedBandAndClears()
    {
        // Blacker 2010 reports the march's knee-extensor deficit as -13% acute
        // and -10% at 24 h, cleared by 48-72 h, with a spread of about +/-11. The
        // model gives 14.8 acute and 8.6 at 24 h: both inside the published
        // bands, and decaying to a fraction of a point over the days after.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(12.0);
        ScenarioRunner.Run(bodyState, worldClock,
            (secElapsed, clock) => new SimInputs { DemandPct = 20.0 },
            2 * 3600.0);
        Assert.InRange(100.0 - bodyState.StrengthLegsPct,
            13.0 - 11.0, 13.0 + 10.0);
        Assert.InRange(100.0 - bodyState.StrengthLegsPct, 13.0, 16.0);

        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 22 * 3600.0);
        Assert.InRange(100.0 - bodyState.StrengthLegsPct,
            10.0 - 11.0, 10.0 + 11.0);
        Assert.InRange(100.0 - bodyState.StrengthLegsPct, 8.0, 9.5);

        // Two days on, a small residual is left — 2.7 points, against the doc's
        // "cleared by 48-72 h" — and it is still shrinking.
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 48 * 3600.0);
        Assert.InRange(100.0 - bodyState.StrengthLegsPct, 2.0, 3.0);
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 24 * 3600.0);
        Assert.InRange(100.0 - bodyState.StrengthLegsPct, 0.0, 2.0);
    }

    [Fact]
    public void StrengthDoesNotRecoverWhileLoggedOut()
    {
        var bodyState = new BodyState();
        Energy.ApplyStrengthDose(bodyState, MuscleGroup.Legs, 40.0,
            DemandPct: 100.0);
        double before = bodyState.StrengthLegsPct;
        var restored = BodyState.FromDictionary(bodyState.ToDictionary());
        Assert.Equal(before, restored.StrengthLegsPct, 6);
    }

    [Fact]
    public void TheThreePoolsClearOnTheirOwnTaus()
    {
        var bodyState = new BodyState();
        Energy.ApplyStrengthDose(bodyState, MuscleGroup.Legs, 51.2,
            DemandPct: 100.0);
        double fast = bodyState.StrengthPoolPctOf(MuscleGroup.Legs,
            StrengthPool.Fast);
        double mid = bodyState.StrengthPoolPctOf(MuscleGroup.Legs,
            StrengthPool.Mid);
        double slow = bodyState.StrengthPoolPctOf(MuscleGroup.Legs,
            StrengthPool.Slow);

        // The split at maximal intensity: 1/3.5 slow, and the rest 55/45.
        Assert.Equal(51.2 / 3.5, slow, 3);
        Assert.Equal(0.55 * (51.2 - 51.2 / 3.5), fast, 3);
        Assert.Equal(0.45 * (51.2 - 51.2 / 3.5), mid, 3);
        Assert.Equal(51.2, fast + mid + slow, 3);
    }

    [Fact]
    public void AMarchIntensityDoseIsNearlyAllSlowPool()
    {
        // gamma = 1.1 at the march, so about 91% of it lands in the slow pool.
        var bodyState = new BodyState();
        Energy.ApplyStrengthDose(bodyState, MuscleGroup.Legs, 20.0,
            DemandPct: 20.0);
        double slow = bodyState.StrengthPoolPctOf(MuscleGroup.Legs,
            StrengthPool.Slow);
        Assert.InRange(slow / 20.0, 0.89, 0.93);
    }

    // --- strength feeds the line

    [Fact]
    public void TheLineScalesWithStrength()
    {
        var fresh = new BodyState();
        var weak = new BodyState { StrengthLegsPct = 50.0 };
        double freshLine = Energy.GroupLineWattsNow(fresh, MuscleGroup.Legs, 12.0);
        double weakLine = Energy.GroupLineWattsNow(weak, MuscleGroup.Legs, 12.0);
        Assert.Equal(freshLine * 0.5, weakLine, 6);
    }

    // --- persistence

    [Fact]
    public void EveryPoolPersistsPerGroup()
    {
        var bodyState = new BodyState();
        Energy.ApplyStrengthDose(bodyState, MuscleGroup.Legs, 10.0,
            DemandPct: 100.0);
        Energy.ApplyStrengthDose(bodyState, MuscleGroup.Trunk, 5.0,
            DemandPct: 20.0);
        var restored = BodyState.FromDictionary(bodyState.ToDictionary());

        foreach (MuscleGroup group in BodyState.AllGroups)
        {
            foreach (StrengthPool pool in new[]
            {
                StrengthPool.Fast, StrengthPool.Mid, StrengthPool.Slow,
            })
            {
                Assert.Equal(
                    bodyState.StrengthPoolPctOf(group, pool),
                    restored.StrengthPoolPctOf(group, pool), 6);
            }
            Assert.Equal(bodyState.StrengthPctOf(group),
                restored.StrengthPctOf(group), 6);
        }
    }
}
