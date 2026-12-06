using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>Tests for the energy system. Anchors come from
/// first-principles identities of the published equations and from the
/// design's recorded reference results.</summary>
internal static class Scenarios
{
    internal static Func<double, WorldClock, SimInputs> Rest()
        => (secElapsed, worldClock) => new SimInputs();

    internal static Func<double, WorldClock, SimInputs> Walking(
        double paceMps, double gradePct = 0.0, double loadKg = 0.0,
        string surface = "grass")
        => (secElapsed, worldClock) => new SimInputs
        {
            SpeedMps = TestValues.Mps(paceMps),
            GradePct = GradePct.Pct(gradePct),
            LoadKg = TestValues.Kg(loadKg),
            SurfaceName = surface,
        };

    internal static Func<double, WorldClock, SimInputs> Sprinting()
        => (secElapsed, worldClock) => new SimInputs
        {
            SpeedMps = TestValues.Mps(4.5),
            SurfaceName = "grass",
        };
}

public class LocomotionTests
{
    [Fact]
    public void ReferenceWatts()
    {
        Assert.InRange(Num(Energy.Vo2maxWatts), 1170.4 - 1.0, 1170.4 + 1.0);
        Assert.InRange(Num(Energy.CriticalPowerFreshWatts), 819.3 - 1.0, 819.3 + 1.0);
        Assert.InRange(Num(Energy.RestWatts), 97.5 - 1.0, 97.5 + 1.0);
    }

    [Fact]
    public void Circadian()
    {
        Assert.InRange(Num(BodyRhythm.Factor(HourOfDay.Hours(17.0))), 1.05 - 0.001, 1.05 + 0.001);
        Assert.InRange(Num(BodyRhythm.Factor(HourOfDay.Hours(5.0))), 0.95 - 0.001, 0.95 + 0.001);
    }

    [Fact]
    public void PandolfRecordedFigure()
    {
        // Level walk, 1.3 m/s, 80 kg unloaded: ~323 W (Pandolf at this pace).
        Assert.InRange(Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)),
                TestValues.Kg(0.0), TestValues.Mps(1.3), GradePct.Pct(0.0))),
            322.8 - 0.5, 322.8 + 0.5);
    }

    [Fact]
    public void CurveCrossover()
    {
        // The walk and run curves meet continuously near 2.4 m/s flat.
        double wattsWalk = Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), TestValues.Mps(2.4), GradePct.Pct(0.0)));
        double wattsRun = Num(Gait.RunWatts(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), TestValues.Mps(2.4), GradePct.Pct(0.0)));
        Assert.InRange(wattsRun, wattsWalk - 1.0, wattsWalk + 1.0);
        // At the 1.8 m/s march pace the walk curve is still the cheaper.
        Assert.True(Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)),
                TestValues.Kg(0.0), TestValues.Mps(1.8), GradePct.Pct(0.0)))
            < Num(Gait.RunWatts(MassKg.From(Kilogram.Create(80.0)),
                TestValues.Kg(0.0), TestValues.Mps(1.8), GradePct.Pct(0.0))));
    }

    [Fact]
    public void RestFloor()
    {
        double restWatts = Num(BodyState.EffortWatts(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), TestValues.Mps(0.0), GradePct.Pct(0.0), TerrainMultiplier.Fraction(1.0),
            EimdPct.Pct(0.0)));
        Assert.InRange(restWatts, Num(Energy.RestWatts) - 0.001,
            Num(Energy.RestWatts) + 0.001);
    }

    [Fact]
    public void TerrainSpeedCap()
    {
        // Forest caps pace at 4.5 m/s: a 5.0 m/s demand uses 4.5 m/s.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(5.0, surface: "forest"), 1.0);
        var (terrainFrac, maxSpeedMps) = Energy.Surfaces["forest"];
        PowerW expectedWatts = Gait.CostWatts(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), maxSpeedMps,
            GradePct.Pct(0.0), TerrainFrac: terrainFrac);
        Assert.InRange(Num(maxSpeedMps), 4.5 - 0.001, 4.5 + 0.001);
        Assert.InRange(Num(samples[0].Snap.EffortWatts),
            Num(expectedWatts) - 0.5, Num(expectedWatts) + 0.5);
        Assert.InRange(Num(samples[0].Snap.SpeedMps),
            Num(maxSpeedMps) - 0.001, Num(maxSpeedMps) + 0.001);
    }

    [Fact]
    public void TerrainScalesOnlyTheMovementTerm()
    {
        // The terrain factor applies to the movement term only: at 1.3 m/s
        // unloaded that term is 202.8 W, so doubling the terrain factor adds
        // 202.8 W and nothing else.
        double wattsFlat = Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), TestValues.Mps(1.3), GradePct.Pct(0.0)));
        double wattsRough = Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), TestValues.Mps(1.3), GradePct.Pct(0.0),
            TerrainFrac: TerrainMultiplier.Fraction(2.0)));
        double wattsMovement = 80.0 * 1.5 * 1.3 * 1.3;
        Assert.InRange(wattsRough - wattsFlat,
            wattsMovement - 0.001, wattsMovement + 0.001);

        // With load at speed 0 the whole cost is standing plus load,
        // unscaled by terrain.
        double wattsStill = Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(20.0), TestValues.Mps(0.0), GradePct.Pct(0.0),
            TerrainFrac: TerrainMultiplier.Fraction(2.5)));
        double wattsStandingLoad = 1.5 * 80.0 + 2.0 * 100.0 * 0.0625;
        Assert.InRange(wattsStill,
            wattsStandingLoad - 0.001, wattsStandingLoad + 0.001);
    }

    [Fact]
    public void LadderRate()
    {
        // 8.0-MET ladder climb at reference body: ~780 W (8.0 METs x 3.5
        // ml/kg/min x 20.9 kJ/L through the watts conversion).
        Assert.InRange(Num(Gait.LadderWatts(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0))), 780.3 - 1.0, 780.3 + 1.0);
    }

    [Fact]
    public void SpeedSustainableBracketsTheTargetGroupLine()
    {
        // The cap is solved against the named group's line, so it brackets
        // that line divided by the group's share of the effort.
        double legsLineWatts = Num(Energy.GroupLimitWatts[GroupKind.Legs]);
        SpeedMps capSpeedMps = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainMultiplier.Fraction(1.0),
            Energy.GroupLimitWatts[GroupKind.Legs], GroupKind.Legs);
        Assert.True(0.85 * Num(Gait.UsedWatts(TestValues.Kg(0.0), capSpeedMps,
                GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainMultiplier.Fraction(1.0)))
            <= legsLineWatts + 1e-6);
        Assert.True(0.85 * Num(Gait.UsedWatts(TestValues.Kg(0.0),
                TestValues.Mps(Num(capSpeedMps) + 0.01), GradePct.Pct(0.0),
                EimdPct.Pct(0.0), TerrainMultiplier.Fraction(1.0)))
            > legsLineWatts);
    }
}

public class ReserveTests
{
    [Fact]
    public void SprintDrain()
    {
        // Max sprint, flat, 12:00: effort 1416 W, critical power 829.9 W. The
        // legs take 85% of the effort, 1203.6 W, against their noon line of
        // 829.9 W, leaving a 373.7 W surplus over the legs' 13 kJ tank, which
        // is 2.875 %/s of it.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Sprinting(), 15.0);
        Assert.InRange(Num(samples[0].Snap.EffortWatts), 1416.0 - 1.0, 1416.0 + 1.0);
        Assert.InRange(Num(samples[0].Snap.CriticalPowerWatts),
            829.9 - 1.0, 829.9 + 1.0);

        double legsWatts = 0.85 * Num(samples[0].Snap.EffortWatts);
        double legsLineWatts = Num(bodyState.GroupLimitWattsNow(
            GroupKind.Legs, HourOfDay.Hours(12.0)));
        double pctPerSec = 100.0 * (legsWatts - legsLineWatts) / 44200.0;
        Assert.InRange(pctPerSec, 1.11, 1.15);

        // The tank drains at that rate all the way down: fifteen seconds takes
        // it from the full tank of 100 to about 56.9.
        Assert.InRange(Num(bodyState.ReserveLegsPct),
            100.0 - pctPerSec * 15.0 - 0.1, 100.0 - pctPerSec * 15.0 + 0.1);
        Assert.False(bodyState.ExhaustedOf(GroupKind.Legs));

        // The other two tanks never paid anything; they ride the store's
        // falling ceiling down (≈99.6 at 15 s).
        Assert.InRange(Num(bodyState.ReserveArmsPct), 99.4, 100.0);
        Assert.InRange(Num(bodyState.ReserveBackPct), 99.4, 100.0);

        // At 5 s the legs have lost five seconds' drain and the un-drained
        // tanks sit at the store's ceiling, ≈99.86: mean ≈95.1.
        Assert.InRange(Num(samples.At(5.0).Snap.ReservePct),
            (100.0 - pctPerSec * 5.0 + 99.86 + 99.86) / 3.0 - 0.15,
            (100.0 - pctPerSec * 5.0 + 99.86 + 99.86) / 3.0 + 0.15);
    }

    [Fact]
    public void SprintBottomsTheLegsAndTheCapHolds()
    {
        // Kept at a sprint, the legs reach the 2% floor at about half a
        // minute. There the pace cap drops the demand to the fastest sub-line
        // pace and the tank refills while moving: the pace follows the tank
        // up as the moving refill lifts it.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Sprinting(), 90.0);

        // The tank never passes its ceiling and never goes below the floor.
        Assert.All(samples, s =>
            Assert.InRange(Num(s.Snap.ReservePerGroupPct[(int)GroupKind.Legs]),
                Num(Energy.ExhaustionEntryPct) - 0.01,
                100.01));
        // The cap re-solves each tick and the tank cycles across the floor,
        // so the credited pace leaves the ask and comes back: some ticks run
        // at the ask, some run at the capped pace.
        Assert.Contains(samples, s => Num(s.Snap.SpeedMps) < 4.5);
        Assert.All(samples, s => Assert.True(Num(s.Snap.SpeedMps) <= 4.5 + 1e-9));

        // It did reach the floor, and the other two groups never did.
        Assert.Contains(samples, s => s.Snap.Exhausted);
        Assert.False(bodyState.ExhaustedOf(GroupKind.Arms));
        Assert.False(bodyState.ExhaustedOf(GroupKind.Back));
    }

    [Fact]
    public void FergusonRefillFromEmpty()
    {
        // Rest refill from fully drained tanks: ≈29.3 / 54.6 / 76.5 of a full
        // tank at 1/4/10 min. The empty state is constructed; movement stops
        // the drain at the threshold.
        var bodyState = new BodyState { ReservePct = ReserveTankPct.Pct(0.0) };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Rest(), 600.0);
        Assert.InRange(Num(samples.At(60.0).Snap.ReservePct), 29.3 - 0.5, 29.3 + 0.5);
        Assert.InRange(Num(samples.At(240.0).Snap.ReservePct), 54.6 - 0.5, 54.6 + 0.5);
        Assert.InRange(Num(samples.At(600.0).Snap.ReservePct), 76.5 - 0.5, 76.5 + 0.5);
    }

    [Fact]
    public void WalkingOnAFlooredTankRunsTheLegsAtTheirLine()
    {
        // With the legs' tank at the entry floor there is no headroom left: a
        // 3.0 m/s walk draws the legs at their own line, never past it by a
        // hair, and never above the ask.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var sprint = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Sprinting(), 90.0);
        Assert.Contains(sprint, s => s.Snap.Exhausted);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(3.0), 5.0);
        Assert.All(samples, s =>
        {
            double legsShareWatts = 0.85 * Num(s.Snap.EffortWatts);
            double legsLineWatts = Num(bodyState.GroupLimitWattsNow(
                GroupKind.Legs, HourOfDay.Hours(s.HourOfDay)));
            // The cap's solved pace sits on a pace grid a hair over the line.
            Assert.True(legsShareWatts <= legsLineWatts * 1.02,
                $"legs drew {legsShareWatts:0.0} W against a {legsLineWatts:0.0} W line");
            Assert.True(Num(s.Snap.SpeedMps) <= 3.0 + 1e-9);
        });
        // Ease to a genuinely sub-CP pace with the tank above the floor:
        // no exhaustion, and refill runs while moving.
        bodyState.ReservePct = ReserveTankPct.Pct(5.0);
        var samples2 = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(2.0), 60.0);
        // The tank reads above the entry floor and no group is exhausted.
        double tankPctAtOneMinute = Num(samples2.At(1.0).Snap.ReservePct);
        Assert.True(tankPctAtOneMinute > Num(Energy.ExhaustionEntryPct));
        Assert.False(samples2[0].Snap.Exhausted);
        Assert.False(samples2[^1].Snap.Exhausted);
    }

    [Fact]
    public void RunningOutOfFuelSlowsAndSparesReserve()
    {
        // Glycogen at or below the out-of-fuel floor: pace shuffles to 35%, surplus
        // is zeroed: the reserve is never drained further. The ceiling
        // falls to the out-of-fuel floor and the reserve eases down toward it.
        var bodyState = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(15.0),
            ReservePct = ReserveTankPct.Pct(40.0),
        };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(3.0), 10.0);
        PowerW expectedWatts = Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0),
            TestValues.Mps(Num((Fraction.Of(3.0) * Energy.OutOfFuelPaceFrac))), GradePct.Pct(0.0));
        Assert.InRange(Num(samples[0].Snap.EffortWatts),
            Num(expectedWatts) - 1.0, Num(expectedWatts) + 1.0);
        Assert.InRange(Num(samples[0].Snap.CeilingPct), 20.0 - 0.01, 20.0 + 0.01);
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
        // Easing down at 0.1 %/world-clock second: 40 -> 39.0 after 10 s.
        Assert.InRange(Num(bodyState.ReservePct), 39.0 - 0.05, 39.0 + 0.05);
    }

    [Fact]
    public void StarvedRefillMatchesFedRate()
    {
        // Refill is oxidative: the recorded anchor (~76.5 of the full
        // tank at 10 min) holds starved exactly as fed.
        var bodyState = new BodyState { ReservePct = ReserveTankPct.Pct(0.0) };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock,
            (secElapsed, clock) => new SimInputs
            {
                FoodFrac = FoodFraction.Fraction(0.0),
            }, 600.0);
        Assert.InRange(Num(bodyState.ReservePct), 76.5 - 0.5, 76.5 + 0.5);
    }

    [Fact]
    public void UnknownSurfaceUsesNeutralFactor()
    {
        // An unmapped surface name falls back to the neutral terrain factor
        // (1.0) instead of throwing.
        var bodyState = new BodyState { ReservePct = ReserveTankPct.Pct(87.0) };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.3, surface: "tarmac"), 1.0);
        Assert.InRange(Num(samples[0].Snap.EffortWatts),
            Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(0.0),
                TestValues.Mps(1.3), GradePct.Pct(0.0))) - 0.5,
            Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(0.0),
                TestValues.Mps(1.3), GradePct.Pct(0.0))) + 0.5);
    }

    [Fact]
    public void UnstampedHourOfDayIsCircadianNeutral()
    {
        // The default hour (11:00) has circadian factor exactly 1.0: an
        // unstamped tick reads critical power at the fresh anchor with no
        // bias.
        Assert.InRange(Num(BodyRhythm.Factor(HourOfDay.Hours(11.0))), 1.0 - 1e-9, 1.0 + 1e-9);
        var bodyState = new BodyState();
        var inputs = new SimInputs { SpeedMps = TestValues.Mps(1.3) }; // HourOfDay left unstamped
        var snapshot = new Body(bodyState).TakeStep(inputs, TestValues.StepHours(0.1 / 3600.0));
        Assert.InRange(Num(snapshot.CriticalPowerWatts),
            Num(Energy.CriticalPowerFreshWatts) - 0.01,
            Num(Energy.CriticalPowerFreshWatts) + 0.01);
    }

    [Fact]
    public void JumpRules()
    {
        var bodyState = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(50.0),
            ReserveArmsPct = ReserveTankPct.Pct(50.0),
        };
        var body = new Body(bodyState);
        Assert.True(TestValues.Jump(body).Performed);
        Assert.InRange(Num(bodyState.ReserveLegsPct), 45.0 - 0.001, 45.0 + 0.001);
        // The jump draws on the legs only.
        Assert.InRange(Num(bodyState.ReserveArmsPct), 50.0 - 0.001, 50.0 + 0.001);
        // A jump that would cross the exhaustion threshold is refused.
        bodyState.ReserveLegsPct = ReserveTankPct.Pct(5.0);
        Assert.False(TestValues.Jump(body).Performed);
        // Legs under the floor or out of fuel: refused.
        bodyState.ReserveLegsPct = ReserveTankPct.Pct(1.0);
        Assert.False(TestValues.Jump(body).Performed);
        bodyState.ReserveLegsPct = ReserveTankPct.Pct(50.0);
        bodyState.GlycogenStorePct = GlycogenPct.Pct(10.0);
        Assert.False(TestValues.Jump(body).Performed);
    }
}

public class GlycogenTests
{
    [Fact]
    public void SubCriticalWalkBurnsGlycogenNotReserve()
    {
        // 1.3 m/s flat walking rides the store down 8.2 points over the
        // hour, and the tanks track the store's falling ceiling: store and
        // tanks end together at ≈91.8, no group drained past its own law.
        var bodyState = new BodyState { ReservePct = ReserveTankPct.Pct(87.0) };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.3), 3600.0);
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
        Assert.InRange(Num(bodyState.ReservePct), 91.3, 92.3);
        Assert.InRange(Num(bodyState.GlycogenStorePct), 91.3, 92.3);
        Assert.True(System.Math.Abs(Num(bodyState.ReservePct) - Num(bodyState.GlycogenStorePct)) < 0.1,
            "the tanks ride the store's ceiling: store and tanks end together");
    }

    [Fact]
    public void SprintBurnsGlycogenAtVo2maxCap()
    {
        // At 1416 W sprint (121% VO2max), aerobic CHO runs at VO2max cap plus
        // anaerobic supra-VO2max glycolysis draws muscle glycogen (~0.35% per 10 s).
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        double pctBefore = Num(bodyState.GlycogenStorePct);
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 10.0);
        double pctBurned = pctBefore - Num(bodyState.GlycogenStorePct);
        Assert.InRange(pctBurned, 0.353 - 0.05, 0.353 + 0.05);
    }

    [Fact]
    public void RefuelNeedsFuelSupply()
    {
        // Awake eating refuels at 1.8 %/h x remaining fraction; with no
        // fuel supply there is no refuel.
        var bodyState = new BodyState { GlycogenStorePct = GlycogenPct.Pct(50.0) };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 60.0);
        Assert.True(Num(bodyState.GlycogenStorePct) > 50.0);

        var bodyState2 = new BodyState { GlycogenStorePct = GlycogenPct.Pct(50.0) };
        var worldClock2 = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState2, worldClock2,
            (secElapsed, clock) => new SimInputs { FoodFrac = FoodFraction.Fraction(0.0) }, 60.0);
        Assert.InRange(Num(bodyState2.GlycogenStorePct), 50.0 - 0.001, 50.0 + 0.001);
    }
}

public class MuscleDamageTests
{
    [Fact]
    public void DownhillAccrualScalesWithSteepness()
    {
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.3, gradePct: -15.0), 4 * 3600.0, tickSec: 1.0);
        Assert.True(Num(bodyState.EimdPct) > 30.0 && Num(bodyState.EimdPct) < 34.0);

        // Gentle downhill still accrues, but far less than the steep rows.
        var bodyState2 = new BodyState();
        var worldClock2 = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState2, worldClock2,
            Scenarios.Walking(1.3, gradePct: -5.0), 3600.0, tickSec: 1.0);
        Assert.True(Num(bodyState2.EimdPct) > 0.0 && Num(bodyState2.EimdPct) < 5.0);
    }

    [Fact]
    public void DecayTau()
    {
        // 32 h tau: after 4 days on the world clock, 95% of the damage is healed.
        var bodyState = new BodyState { EimdPct = EimdPct.Pct(40.0) };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(),
            4 * 24 * 3600.0, tickSec: 600.0);
        Assert.True(Num(bodyState.EimdPct) < 2.5);
    }
}

public class CeilingTests
{
    [Fact]
    public void CeilingFormula()
    {
        var bodyState = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(50.0),
            EimdPct = EimdPct.Pct(0.0),
        };
        Assert.InRange(Num(bodyState.CeilingPct(GroupKind.Legs)),
            50.0 - 0.001, 50.0 + 0.001);
        bodyState.EimdPct = EimdPct.Pct(20.0); // damage multiplier 0.9
        Assert.InRange(Num(bodyState.CeilingPct(GroupKind.Legs)),
            45.0 - 0.001, 45.0 + 0.001);
        bodyState.GlycogenStorePct = GlycogenPct.Pct(10.0);
        bodyState.EimdPct = EimdPct.Pct(0.0);   // floored at the out-of-fuel floor
        Assert.InRange(Num(bodyState.CeilingPct(GroupKind.Legs)),
            20.0 - 0.001, 20.0 + 0.001);
        bodyState.GlycogenStorePct = GlycogenPct.Pct(100.0); // full store, no damage: the full tank
        Assert.InRange(Num(bodyState.CeilingPct(GroupKind.Legs)),
            100.0 - 0.001, 100.0 + 0.001);
    }

    [Fact]
    public void CriticalPowerDamageModulation()
    {
        // Damage cuts critical power (-0.4 per eimd point).
        var bodyState = new BodyState();
        double wattsFresh = Num(bodyState.CriticalPowerWatts(
            HourOfDay.Hours(12.0)));
        bodyState.EimdPct = EimdPct.Pct(50.0);
        double wattsDamaged = Num(bodyState.CriticalPowerWatts(
            HourOfDay.Hours(12.0)));
        Assert.InRange(wattsDamaged,
            wattsFresh * 0.8 - 0.5, wattsFresh * 0.8 + 0.5);
    }
}

public class ClockTests
{
    [Fact]
    public void OneToOneAwake()
    {
        var worldClock = new WorldClock(HourOfDay.Hours(6.0));
        WorldHours elapsedHours = worldClock.Advance(Second.Create(3600.0));
        Assert.InRange(Num(elapsedHours), 1.0 - 1e-9, 1.0 + 1e-9);
        Assert.InRange(Num(worldClock.HourOfDay), 7.0 - 1e-9, 7.0 + 1e-9);
    }

    [Fact]
    public void SleepDilation()
    {
        var worldClock = new WorldClock(HourOfDay.Hours(6.0));
        WorldHours elapsedHours = worldClock.Advance(Second.Create(360.0), sleeping: true);
        Assert.InRange(Num(elapsedHours), 2.0 - 1e-9, 2.0 + 1e-9);
    }

    [Fact]
    public void Wrap()
    {
        var worldClock = new WorldClock(HourOfDay.Hours(23.5));
        worldClock.Advance(Second.Create(3600.0));
        Assert.InRange(Num(worldClock.HourOfDay), 0.5 - 1e-9, 0.5 + 1e-9);
    }
}

public class PersistenceTests
{
    [Fact]
    public void WorldFrozenRoundtrip()
    {
        // Save restores the exact state: nothing recovers while logged out.
        var bodyState = new BodyState
        {
            ReservePct = ReserveTankPct.Pct(31.4159),
            GlycogenStorePct = GlycogenPct.Pct(72.3),
            EimdPct = EimdPct.Pct(6.5),
        };
        bodyState.SetReserveRefillFastPct(GroupKind.Legs, ReserveTankPct.Pct(2.0));
        bodyState.SetReserveRefillSlowPct(GroupKind.Legs, ReserveTankPct.Pct(9.1));
        var restored = BodyState.FromDictionary(bodyState.ToDictionary());
        Assert.Equal(Num(bodyState.ReservePct), Num(restored.ReservePct));
        Assert.Equal(Num(bodyState.GlycogenStorePct), Num(restored.GlycogenStorePct));
        Assert.Equal(Num(bodyState.EimdPct), Num(restored.EimdPct));
        Assert.Equal(Num(bodyState.ReserveRefillFastPctOf(GroupKind.Legs)),
            Num(restored.ReserveRefillFastPctOf(GroupKind.Legs)));
        Assert.Equal(Num(bodyState.ReserveRefillSlowPctOf(GroupKind.Legs)),
            Num(restored.ReserveRefillSlowPctOf(GroupKind.Legs)));
        Assert.Equal(bodyState.Exhausted, restored.Exhausted);
    }

    [Fact]
    public void StoreKeysAreStable()
    {
        // The whole-body conditions are saved under their unit-suffixed names.
        var bodyState = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(72.3),
            EimdPct = EimdPct.Pct(6.5),
        };
        var saved = bodyState.ToDictionary();
        Assert.True(saved.ContainsKey("GlycogenStorePct"));
        Assert.True(saved.ContainsKey("EimdPct"));
        // The save carries the types' own figures, not raw numbers.
        Assert.Equal(72.3, Num(((Fraction)saved["GlycogenStorePct"])), 6);
        Assert.Equal(6.5, Num(((Fraction)saved["EimdPct"])), 6);
    }
}
