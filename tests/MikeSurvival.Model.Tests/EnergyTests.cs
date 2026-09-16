using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>Tests for the energy system. Anchors come from
/// first-principles identities of the published equations and from the
/// design's recorded reference results. The
/// suite checks every change to the model.</summary>
/// <summary>Tests for the energy system. Anchors come from
/// first-principles identities of the published equations and from the
/// design's recorded reference results. The
/// suite checks every change to the model.</summary>
internal static class Scenarios
{
    internal static Func<double, WorldClock, SimInputs> Rest()
        => (Secelapsed, worldClock) => new SimInputs();

    internal static Func<double, WorldClock, SimInputs> Walking(
        double PaceMps, double gradePct = 0.0, double loadKg = 0.0,
        string surface = "grass")
        => (Secelapsed, worldClock) => new SimInputs
        {
            SpeedMps = TestValues.Mps(PaceMps),
            GradePct = GradePct.Pct(gradePct),
            LoadKg = TestValues.Kg(loadKg),
            Surface = surface,
        };

    internal static Func<double, WorldClock, SimInputs> Sprinting()
        => (Secelapsed, worldClock) => new SimInputs
        {
            SpeedMps = TestValues.Mps(4.5),
            Surface = "grass",
        };
}

public class LocomotionTests
{
    [Fact]
    public void ReferenceWatts()
    {
        Assert.InRange(Energy.Vo2maxWatts.Value, 1170.4 - 1.0, 1170.4 + 1.0);
        Assert.InRange(Energy.CriticalPowerFreshWatts.Value, 819.3 - 1.0, 819.3 + 1.0);
        Assert.InRange(Energy.RestWatts.Value, 97.5 - 1.0, 97.5 + 1.0);
    }

    [Fact]
    public void Circadian()
    {
        Assert.InRange(BodyRhythm.Factor(HourOfDay.Hours(17.0)).Value, 1.05 - 0.001, 1.05 + 0.001);
        Assert.InRange(BodyRhythm.Factor(HourOfDay.Hours(5.0)).Value, 0.95 - 0.001, 0.95 + 0.001);
    }

    [Fact]
    public void PandolfRecordedFigure()
    {
        // Level walk, 1.3 m/s, 80 kg unloaded: ~323 W (Pandolf at this pace).
        Assert.InRange(Gait.WalkW(MassKg.From(Kilogram.Create(80.0)),
                TestValues.Kg(0.0), TestValues.Mps(1.3), GradePct.Pct(0.0)).Value,
            322.8 - 0.5, 322.8 + 0.5);
    }

    [Fact]
    public void CurveCrossover()
    {
        // The walk and run curves meet continuously near 2.4 m/s flat.
        // Extrapolation regime: 2.4 m/s sits beyond Pandolf's validated
        // envelope (paper data 0.2-1.0 m/s with 32-50 kg loads; commonly
        // quoted to ~1.67 m/s, 40 kg, grades 0-10%), so this pins the
        // crossover's shape, not a validated prediction.
        double Wattswalk = Gait.WalkW(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), TestValues.Mps(2.4), GradePct.Pct(0.0)).Value;
        double Wattsrun = Gait.RunW(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), TestValues.Mps(2.4), GradePct.Pct(0.0)).Value;
        Assert.InRange(Wattsrun, Wattswalk - 1.0, Wattswalk + 1.0);
        // At the envelope's edge — the 1.8 m/s march — the walk curve is
        // still the cheaper.
        Assert.True(Gait.WalkW(MassKg.From(Kilogram.Create(80.0)),
                TestValues.Kg(0.0), TestValues.Mps(1.8), GradePct.Pct(0.0)).Value
            < Gait.RunW(MassKg.From(Kilogram.Create(80.0)),
                TestValues.Kg(0.0), TestValues.Mps(1.8), GradePct.Pct(0.0)).Value);
    }

    [Fact]
    public void RestFloor()
    {
        double wattsRest = BodyState.EffortW(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), TestValues.Mps(0.0), GradePct.Pct(0.0), TerrainFraction.Fraction(1.0),
            EimdPct.Pct(0.0)).Value;
        Assert.InRange(wattsRest, Energy.RestWatts.Value - 0.001,
            Energy.RestWatts.Value + 0.001);
    }

    [Fact]
    public void TerrainSpeedCap()
    {
        // Forest caps pace at 4.5 m/s: a 5.0 m/s demand uses 4.5 m/s.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(5.0, surface: "forest"), 1.0);
        var (TerrainFrac, MpsmaxSpeed) = Energy.Surfaces["forest"];
        PowerW wattsExpected = Gait.CostW(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), MpsmaxSpeed,
            GradePct.Pct(0.0), TerrainFrac: TerrainFrac);
        Assert.InRange(MpsmaxSpeed.Value, 4.5 - 0.001, 4.5 + 0.001);
        Assert.InRange(samples[0].Snap.EffortWatts.Value,
            wattsExpected.Value - 0.5, wattsExpected.Value + 0.5);
        Assert.InRange(samples[0].Snap.SpeedMps.Value,
            MpsmaxSpeed.Value - 0.001, MpsmaxSpeed.Value + 0.001);
    }

    [Fact]
    public void TerrainScalesOnlyTheMovementTerm()
    {
        // The published equation puts the terrain factor on the movement
        // term; the standing term and the load term are terrain-independent.
        // At 1.3 m/s unloaded the movement term is 1.5*80*1.3^2 = 202.8 W, so
        // doubling the terrain factor must add 202.8 W and nothing else.
        double wattsFlat = Gait.WalkW(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), TestValues.Mps(1.3), GradePct.Pct(0.0)).Value;
        double wattsRough = Gait.WalkW(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0), TestValues.Mps(1.3), GradePct.Pct(0.0),
            TerrainFrac: TerrainFraction.Fraction(2.0)).Value;
        double wattsMovement = 80.0 * 1.5 * 1.3 * 1.3;
        Assert.InRange(wattsRough - wattsFlat,
            wattsMovement - 0.001, wattsMovement + 0.001);

        // With load, the load term counts once, not scaled: at speed 0
        // the whole cost is standing plus load, and terrain cannot touch it.
        double wattsStill = Gait.WalkW(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(20.0), TestValues.Mps(0.0), GradePct.Pct(0.0),
            TerrainFrac: TerrainFraction.Fraction(2.5)).Value;
        double wattsStandingLoad = 1.5 * 80.0 + 2.0 * 100.0 * 0.0625;
        Assert.InRange(wattsStill,
            wattsStandingLoad - 0.001, wattsStandingLoad + 0.001);
    }

    [Fact]
    public void LadderRate()
    {
        // 8.0-MET ladder climb at reference body: ~780 W (8.0 METs x 3.5
        // ml/kg/min x 20.9 kJ/L through the watts conversion).
        Assert.InRange(Gait.LadderW(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0)).Value, 780.3 - 1.0, 780.3 + 1.0);
    }

    [Fact]
    public void SpeedSustainableBracketsTheTargetGroupLine()
    {
        // The cap is solved against the named group's line, so it brackets
        // that line divided by the group's share of the effort.
        double legsLineWatts = Energy.GroupLimitWatts[GroupKind.Legs].Value;
        SpeedMps SpeedMps = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0),
            Energy.GroupLimitWatts[GroupKind.Legs], GroupKind.Legs);
        Assert.True(0.85 * Gait.UsedW(TestValues.Kg(0.0), SpeedMps,
                GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0)).Value
            <= legsLineWatts + 1e-6);
        Assert.True(0.85 * Gait.UsedW(TestValues.Kg(0.0),
                TestValues.Mps(SpeedMps.Value + 0.01), GradePct.Pct(0.0),
                EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0)).Value
            > legsLineWatts);
    }
}

public class ReserveTests
{
    [Fact]
    public void SprintDrain()
    {
        // Max sprint, flat, 12:00: effort 1416 W, critical power ~829.9 W. The
        // legs take 85% of the effort, 1203.6 W, against their own line —
        // critical power at the current hour, 829.9 W at noon — leaving a
        // 373.7 W surplus over the legs' 13 kJ tank, which is 2.875 %/s of it.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Sprinting(), 15.0);
        Assert.InRange(samples[0].Snap.EffortWatts.Value, 1416.0 - 1.0, 1416.0 + 1.0);
        Assert.InRange(samples[0].Snap.CriticalPowerWatts.Value,
            829.9 - 1.0, 829.9 + 1.0);

        double legsWatts = 0.85 * samples[0].Snap.EffortWatts.Value;
        double legsLineWatts = bodyState.GroupLimitWattsNow(
            GroupKind.Legs, HourOfDay.Hours(12.0)).Value;
        double pctPerSec = 100.0 * (legsWatts - legsLineWatts) / 13000.0;
        Assert.InRange(pctPerSec, 2.86, 2.89);

        // The tank drains at that rate all the way down: fifteen seconds takes
        // it from the full tank of 100 to about 56.9.
        Assert.InRange(bodyState.ReserveLegsPct.Value,
            100.0 - pctPerSec * 15.0 - 0.1, 100.0 - pctPerSec * 15.0 + 0.1);
        Assert.False(bodyState.ExhaustedLegs);

        // The other two tanks never paid anything; they ride the store's
        // falling ceiling down the fraction of a point the sprint's burn
        // costs (≈99.6 at 15 s).
        Assert.InRange(bodyState.ReserveArmsPct.Value, 99.4, 100.0);
        Assert.InRange(bodyState.ReserveBackPct.Value, 99.4, 100.0);

        // At 5 s the legs have lost five seconds' drain and the un-drained
        // tanks sit at the store's ceiling, ≈99.86: mean ≈95.1.
        Assert.InRange(samples.At(5.0).Snap.ReservePct.Value,
            (100.0 - pctPerSec * 5.0 + 99.86 + 99.86) / 3.0 - 0.15,
            (100.0 - pctPerSec * 5.0 + 99.86 + 99.86) / 3.0 + 0.15);
    }

    [Fact]
    public void SprintBottomsTheLegsAndTheCapHolds()
    {
        // Kept at a sprint, the legs reach the 2% floor at about half a minute.
        // There the pace cap drops the demand to the fastest sub-line pace —
        // 2.97 m/s instead of 4.5 — and the tank refills while moving, which
        // releases the flag at 10% and lets the sprint start again. The tank
        // therefore cycles between the floor and the release point.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Sprinting(), 90.0);

        Assert.All(samples, s =>
        {
            // The tank never passes its ceiling and never goes below the floor.
            Assert.InRange(s.Snap.ReservePerGroupPct[(int)GroupKind.Legs].Value,
                Energy.ExhaustionEntryPct.Value - 0.01,
                100.01);
            // Exhausted means capped: the demand drops below the 4.5 m/s asked
            // for, and the legs' share of it stays at their limit.
            if (s.Snap.Exhausted)
                Assert.True(s.Snap.SpeedMps.Value < 4.5);
        });

        // It did reach the floor, and the other two groups never did.
        Assert.Contains(samples, s => s.Snap.Exhausted);
        Assert.False(bodyState.ExhaustedArms);
        Assert.False(bodyState.ExhaustedBack);
    }

    [Fact]
    public void FergusonRefillFromEmpty()
    {
        // From fully drained tanks, rest refill follows the published
        // biphasic curve toward the full tank — the same measured fractions
        // of the deficit the fit was pinned with, ≈29.3 / 54.6 / 76.5 at
        // 1/4/10 min of a full tank. (Movement can never fully drain a tank
        // — the exhaustion cap stops the drain at the threshold — so the
        // empty state is constructed.)
        var bodyState = new BodyState { ReservePct = ReserveTankPct.Pct(0.0), Exhausted = true };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Rest(), 600.0);
        Assert.InRange(samples.At(60.0).Snap.ReservePct.Value, 29.3 - 0.5, 29.3 + 0.5);
        Assert.InRange(samples.At(240.0).Snap.ReservePct.Value, 54.6 - 0.5, 54.6 + 0.5);
        Assert.InRange(samples.At(600.0).Snap.ReservePct.Value, 76.5 - 0.5, 76.5 + 0.5);
    }

    [Fact]
    public void ExhaustionBeginsAndEnds()
    {
        // At the entry threshold the exhaustion flag caps pace at the fastest
        // sub-CP speed (riding exactly that line is a steady state — no drain,
        // no refill); below it, refill runs while moving and the flag
        // releases at 10%.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 35.0);
        Assert.True(bodyState.Exhausted);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(3.0), 5.0);
        Assert.All(samples, s =>
        {
            // Capped at the pace the drained group's own line supports: the
            // legs' 85% share of the effort sits at their limit, and the pace
            // is under the 3.0 m/s that was asked for.
            double legsShareWatts = 0.85 * s.Snap.EffortWatts.Value;
            double legsLineWatts = bodyState.GroupLimitWattsNow(
                GroupKind.Legs, HourOfDay.Hours(s.HourOfDay)).Value;
            Assert.True(legsShareWatts <= legsLineWatts + 1.0);
            Assert.True(s.Snap.SpeedMps.Value < 3.0);
        });
        Assert.True(samples[0].Snap.Exhausted);
        // Ease to a genuinely sub-CP pace: refill runs while the flag stays
        // set, and the flag clears only at 10%.
        bodyState.ReservePct = ReserveTankPct.Pct(5.0);
        bodyState.Exhausted = true;
        var samples2 = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(2.0), 60.0);
        // Past the 2% entry threshold and still flagged: that is the gap the
        // release threshold exists to create.
        double tankAtOneMinPct = samples2.At(1.0).Snap.ReservePct.Value;
        Assert.True(tankAtOneMinPct > Energy.ExhaustionEntryPct.Value);
        Assert.True(samples2.At(1.0).Snap.Exhausted);
        Assert.False(samples2[^1].Snap.Exhausted);
    }

    [Fact]
    public void RunningOutOfFuelSlowsAndSparesReserve()
    {
        // Glycogen at or below the out-of-fuel floor: pace shuffles to 35%, surplus
        // is zeroed — the reserve is never drained further. The ceiling
        // falls to the out-of-fuel floor and the reserve eases down toward it.
        var bodyState = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(15.0),
            ReservePct = ReserveTankPct.Pct(40.0),
        };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(3.0), 10.0);
        PowerW wattsExpected = Gait.WalkW(MassKg.From(Kilogram.Create(80.0)),
            TestValues.Kg(0.0),
            TestValues.Mps((Fraction.Of(3.0) * Energy.SlowFrac).Value), GradePct.Pct(0.0));
        Assert.InRange(samples[0].Snap.EffortWatts.Value,
            wattsExpected.Value - 1.0, wattsExpected.Value + 1.0);
        Assert.InRange(samples[0].Snap.CeilingPct.Value, 20.0 - 0.01, 20.0 + 0.01);
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
        // Easing down at 0.1 %/world-clock second: 40 -> 39.0 after 10 s.
        Assert.InRange(bodyState.ReservePct.Value, 39.0 - 0.05, 39.0 + 0.05);
    }

    [Fact]
    public void StarvedRefillMatchesFedRate()
    {
        // Refill is oxidative — starvation does not slow
        // reserve rest recovery; the recorded anchor (~76.5 of the full
        // tank at 10 min) holds starved exactly as fed.
        var bodyState = new BodyState { ReservePct = ReserveTankPct.Pct(0.0), Exhausted = true };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock,
            (Secelapsed, clock) => new SimInputs
            {
                EnergyFrac = FoodFraction.Fraction(0.0),
            }, 600.0);
        Assert.InRange(bodyState.ReservePct.Value, 76.5 - 0.5, 76.5 + 0.5);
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
        Assert.InRange(samples[0].Snap.EffortWatts.Value,
            Gait.WalkW(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(0.0),
                TestValues.Mps(1.3), GradePct.Pct(0.0)).Value - 0.5,
            Gait.WalkW(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(0.0),
                TestValues.Mps(1.3), GradePct.Pct(0.0)).Value + 0.5);
    }

    [Fact]
    public void UnstampedTodIsCircadianNeutral()
    {
        // The default hour (11:00) has circadian factor exactly 1.0: an
        // unstamped tick reads critical power at the fresh anchor with no
        // bias.
        Assert.InRange(BodyRhythm.Factor(HourOfDay.Hours(11.0)).Value, 1.0 - 1e-9, 1.0 + 1e-9);
        var bodyState = new BodyState();
        var inp = new SimInputs { SpeedMps = TestValues.Mps(1.3) }; // HourOfDay left unstamped
        var snap = new Body(bodyState).TakeStep(inp, TestValues.StepHours(0.1 / 3600.0));
        Assert.InRange(snap.CriticalPowerWatts.Value,
            Energy.CriticalPowerFreshWatts.Value - 0.01,
            Energy.CriticalPowerFreshWatts.Value + 0.01);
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
        Assert.InRange(bodyState.ReserveLegsPct.Value, 45.0 - 0.001, 45.0 + 0.001);
        // The jump draws on the legs only.
        Assert.InRange(bodyState.ReserveArmsPct.Value, 50.0 - 0.001, 50.0 + 0.001);
        // A jump that would cross the exhaustion threshold is refused.
        bodyState.ReserveLegsPct = ReserveTankPct.Pct(5.0);
        Assert.False(TestValues.Jump(body).Performed);
        // Legs exhausted or out of fuel: refused.
        bodyState.ReserveLegsPct = ReserveTankPct.Pct(50.0);
        bodyState.ExhaustedLegs = true;
        Assert.False(TestValues.Jump(body).Performed);
        bodyState.ExhaustedLegs = false;
        bodyState.GlycogenStorePct = GlycogenPct.Pct(10.0);
        Assert.False(TestValues.Jump(body).Performed);
    }
}

public class GlycogenTests
{
    [Fact]
    public void SubcpWalkBurnsGlycogenNotReserve()
    {
        // 1.3 m/s flat walking is sub-CP: reserve never drained, glycogen
        // burns at the crossover rate (~0.92 % per hour). A tank below its
        // ceiling refills toward it while the store burns, so a tank at 87
        // rides up to the falling ceiling and ends at ≈99.07.
        var bodyState = new BodyState { ReservePct = ReserveTankPct.Pct(87.0) };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.3), 3600.0);
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
        Assert.InRange(bodyState.ReservePct.Value, 99.0, 99.15);
        Assert.InRange(bodyState.GlycogenStorePct.Value, 99.09 - 0.1, 99.09 + 0.1);
    }

    [Fact]
    public void SprintBurnsGlycogenAtVo2maxCap()
    {
        // Above VO2max the glycogen burn caps at the VO2max rate.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        double pctBefore = bodyState.GlycogenStorePct.Value;
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 10.0);
        double pctBurned = pctBefore - bodyState.GlycogenStorePct.Value;
        // 1170.4 W cap -> 16.78 kcal/min -> ~3.99 g/min CHO, 85% muscle
        // share -> ~1.69 %/min -> ~0.28 % per 10 s.
        Assert.InRange(pctBurned, 0.282 - 0.05, 0.282 + 0.05);
    }

    [Fact]
    public void RefuelNeedsFuelSupply()
    {
        // Awake eating refuels at 1.8 %/h x remaining fraction; with no
        // fuel supply there is no refuel.
        var bodyState = new BodyState { GlycogenStorePct = GlycogenPct.Pct(50.0) };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 60.0);
        Assert.True(bodyState.GlycogenStorePct.Value > 50.0);

        var bodyState2 = new BodyState { GlycogenStorePct = GlycogenPct.Pct(50.0) };
        var worldClock2 = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState2, worldClock2,
            (Secelapsed, clock) => new SimInputs { EnergyFrac = FoodFraction.Fraction(0.0) }, 60.0);
        Assert.InRange(bodyState2.GlycogenStorePct.Value, 50.0 - 0.001, 50.0 + 0.001);
    }
}

public class MuscleDamageTests
{
    [Fact]
    public void DownhillOnlyAccrual()
    {
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.3, gradePct: -15.0), 4 * 3600.0, dt: 1.0);
        Assert.True(bodyState.EimdPct.Value > 30.0 && bodyState.EimdPct.Value < 34.0);

        // Above the -6% threshold nothing accrues.
        var bodyState2 = new BodyState();
        var worldClock2 = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState2, worldClock2,
            Scenarios.Walking(1.3, gradePct: -5.0), 3600.0, dt: 1.0);
        Assert.Equal(0.0, bodyState2.EimdPct.Value, precision: 9);
    }

    [Fact]
    public void DecayTau()
    {
        // 32 h tau: after 4 days on the world clock, 95% of the damage is healed.
        var bodyState = new BodyState { EimdPct = EimdPct.Pct(40.0) };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(),
            4 * 24 * 3600.0, dt: 600.0);
        Assert.True(bodyState.EimdPct.Value < 2.5);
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
        Assert.InRange(bodyState.CeilingPct(GroupKind.Legs).Value,
            50.0 - 0.001, 50.0 + 0.001);
        bodyState.EimdPct = EimdPct.Pct(20.0); // damage multiplier 0.9
        Assert.InRange(bodyState.CeilingPct(GroupKind.Legs).Value,
            45.0 - 0.001, 45.0 + 0.001);
        bodyState.GlycogenStorePct = GlycogenPct.Pct(10.0);
        bodyState.EimdPct = EimdPct.Pct(0.0);   // floored at the out-of-fuel floor
        Assert.InRange(bodyState.CeilingPct(GroupKind.Legs).Value,
            20.0 - 0.001, 20.0 + 0.001);
        bodyState.GlycogenStorePct = GlycogenPct.Pct(100.0); // full store, no damage: the full tank
        Assert.InRange(bodyState.CeilingPct(GroupKind.Legs).Value,
            100.0 - 0.001, 100.0 + 0.001);
    }

    [Fact]
    public void CriticalPowerDamageModulation()
    {
        // Damage cuts critical power (-0.4 per eimd point).
        var bodyState = new BodyState();
        double wattsFresh = bodyState.CriticalPowerWatts(
            HourOfDay.Hours(12.0)).Value;
        bodyState.EimdPct = EimdPct.Pct(50.0);
        double wattsDamaged = bodyState.CriticalPowerWatts(
            HourOfDay.Hours(12.0)).Value;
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
        WorldHours ElapsedHours = worldClock.Advance(Second.Create(3600.0));
        Assert.InRange(ElapsedHours.Value, 1.0 - 1e-9, 1.0 + 1e-9);
        Assert.InRange(worldClock.HourOfDay.Value, 7.0 - 1e-9, 7.0 + 1e-9);
    }

    [Fact]
    public void SleepDilation()
    {
        var worldClock = new WorldClock(HourOfDay.Hours(6.0));
        WorldHours ElapsedHours = worldClock.Advance(Second.Create(360.0), sleeping: true);
        Assert.InRange(ElapsedHours.Value, 2.0 - 1e-9, 2.0 + 1e-9);
    }

    [Fact]
    public void Wrap()
    {
        var worldClock = new WorldClock(HourOfDay.Hours(23.5));
        worldClock.Advance(Second.Create(3600.0));
        Assert.InRange(worldClock.HourOfDay.Value, 0.5 - 1e-9, 0.5 + 1e-9);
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
            Exhausted = true,
        };
        bodyState.ReserveRefillFastPctOf(GroupKind.Legs, ReserveTankPct.Pct(2.0));
        bodyState.ReserveRefillSlowPctOf(GroupKind.Legs, ReserveTankPct.Pct(9.1));
        var restored = BodyState.FromDictionary(bodyState.ToDictionary());
        Assert.Equal(bodyState.ReservePct.Value, restored.ReservePct.Value);
        Assert.Equal(bodyState.GlycogenStorePct.Value, restored.GlycogenStorePct.Value);
        Assert.Equal(bodyState.EimdPct.Value, restored.EimdPct.Value);
        Assert.Equal(bodyState.ReserveRefillFastPctOf(GroupKind.Legs).Value,
            restored.ReserveRefillFastPctOf(GroupKind.Legs).Value);
        Assert.Equal(bodyState.ReserveRefillSlowPctOf(GroupKind.Legs).Value,
            restored.ReserveRefillSlowPctOf(GroupKind.Legs).Value);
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
        // The save carries the types' own figures, so the reader takes the
        // figure back off the type rather than a raw number.
        Assert.Equal(72.3, ((Fraction)saved["GlycogenStorePct"]).Value, 6);
        Assert.Equal(6.5, ((Fraction)saved["EimdPct"]).Value, 6);
    }
}
