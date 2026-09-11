using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>Tests for the energy system. Anchors come from
/// the validated source model's recorded results (stamina-model-v2.md section 9)
/// and from first-principles identities of the published equations. The
/// suite checks every change to the model.</summary>
public static class Scenarios
{
    public static Func<double, WorldClock, SimInputs> Rest()
        => (Secelapsed, worldClock) => new SimInputs();

    public static Func<double, WorldClock, SimInputs> Walking(
        double SpeedMps, double Pctgrade = 0.0, double Kgload = 0.0,
        string surface = "grass")
        => (Secelapsed, worldClock) => new SimInputs
        {
            SpeedMps = SpeedMps,
            GradePct = Pctgrade,
            LoadKg = Kgload,
            Surface = surface,
        };

    public static Func<double, WorldClock, SimInputs> Sprinting()
        => (Secelapsed, worldClock) => new SimInputs
        {
            SpeedMps = 4.5,
            Surface = "grass",
        };
}

public class LocomotionTests
{
    [Fact]
    public void ReferenceWatts()
    {
        Assert.InRange(Energy.WattsVo2max, 1170.4 - 1.0, 1170.4 + 1.0);
        Assert.InRange(Energy.WattsCriticalPowerFresh, 819.3 - 1.0, 819.3 + 1.0);
        Assert.InRange(Energy.WattsRest, 117.0 - 1.0, 117.0 + 1.0);
    }

    [Fact]
    public void Circadian()
    {
        Assert.InRange(Energy.Circadian(17.0), 1.05 - 0.001, 1.05 + 0.001);
        Assert.InRange(Energy.Circadian(5.0), 0.95 - 0.001, 0.95 + 0.001);
    }

    [Fact]
    public void PandolfAnchor()
    {
        // Level walk, 1.3 m/s, 80 kg unloaded: ~323 W (spec section 6.4 anchor).
        Assert.InRange(Energy.PandolfW(80.0, 0.0, 1.3, 0.0),
            322.8 - 0.5, 322.8 + 0.5);
    }

    [Fact]
    public void CurveCrossover()
    {
        // The walk and run curves meet continuously near 2.4 m/s flat.
        double Wattswalk = Energy.PandolfW(80.0, 0.0, 2.4, 0.0);
        double Wattsrun = Energy.RunW(80.0, 0.0, 2.4, 0.0);
        Assert.InRange(Wattsrun, Wattswalk - 1.0, Wattswalk + 1.0);
    }

    [Fact]
    public void RestFloor()
    {
        double wattsRest = Energy.EffortW(80.0, 0.0, 0.0, 0.0, 1.0, 0.0);
        Assert.InRange(wattsRest, Energy.WattsRest - 0.001,
            Energy.WattsRest + 0.001);
    }

    [Fact]
    public void TerrainSpeedCap()
    {
        // Forest caps pace at 4.5 m/s: a 5.0 m/s demand uses 4.5 m/s.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(12.0);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(5.0, surface: "forest"), 1.0);
        var (TerrainFrac, MpsmaxSpeed) = Energy.Surfaces["forest"];
        double wattsExpected = Energy.LocomotionWatts(80.0, 0.0, MpsmaxSpeed,
            0.0, TerrainFrac: TerrainFrac);
        Assert.InRange(MpsmaxSpeed, 4.5 - 0.001, 4.5 + 0.001);
        Assert.InRange(samples[0].Snap.WattsEffort,
            wattsExpected - 0.5, wattsExpected + 0.5);
        Assert.InRange(samples[0].Snap.SpeedMps,
            MpsmaxSpeed - 0.001, MpsmaxSpeed + 0.001);
    }

    [Fact]
    public void TerrainScalesOnlyTheMovementTerm()
    {
        // The published equation puts the terrain factor on the movement
        // term; the standing term and the load term are terrain-independent.
        // At 1.3 m/s unloaded the movement term is 1.5*80*1.3^2 = 202.8 W, so
        // doubling the terrain factor must add 202.8 W and nothing else.
        double wattsFlat = Energy.PandolfW(80.0, 0.0, 1.3, 0.0);
        double wattsRough = Energy.PandolfW(80.0, 0.0, 1.3, 0.0,
            TerrainFrac: 2.0);
        double wattsMovement = 80.0 * 1.5 * 1.3 * 1.3;
        Assert.InRange(wattsRough - wattsFlat,
            wattsMovement - 0.001, wattsMovement + 0.001);

        // With load, the load term counts once, not scaled: at speed 0
        // the whole cost is standing plus load, and terrain cannot touch it.
        double wattsStill = Energy.PandolfW(80.0, 20.0, 0.0, 0.0,
            TerrainFrac: 2.5);
        double wattsStandingLoad = 1.5 * 80.0 + 2.0 * 100.0 * 0.0625;
        Assert.InRange(wattsStill,
            wattsStandingLoad - 0.001, wattsStandingLoad + 0.001);
    }

    [Fact]
    public void LadderRate()
    {
        // 8.0-MET ladder climb at reference body: ~780 W (spec section 6.5).
        Assert.InRange(Energy.LadderW(80.0, 0.0), 780.3 - 1.0, 780.3 + 1.0);
    }

    [Fact]
    public void SpeedSustainableBracketsCriticalPower()
    {
        double wattsCriticalPower = Energy.WattsCriticalPowerFresh;
        double SpeedMps = Energy.SpeedSustainableMps(0.0, 0.0, 0.0, 1.0,
            wattsCriticalPower);
        Assert.True(Energy.UsedW(0.0, SpeedMps, 0.0, 0.0, 1.0)
            <= wattsCriticalPower + 1e-9);
        Assert.True(Energy.UsedW(0.0, SpeedMps + 0.01, 0.0, 0.0, 1.0)
            > wattsCriticalPower);
    }
}

public class ReserveTests
{
    [Fact]
    public void SprintDrain()
    {
        // Max sprint, flat, 12:00: effort 1416 W, critical power ~829.9 W,
        // drain 2.931 %/s -> 64.8 / 41.4 / 12.1 at 12/20/30 s. The exhaustion
        // threshold holds the floor: the reserve bottoms at ~2%, never
        // drains to zero through movement — the pace cap engages first.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(12.0);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Sprinting(), 35.0);
        Assert.InRange(samples[0].Snap.WattsEffort, 1416.0 - 1.0, 1416.0 + 1.0);
        Assert.InRange(samples[0].Snap.WattsCriticalPower,
            829.9 - 1.0, 829.9 + 1.0);
        Assert.InRange(samples[0].Snap.ReservePct,
            100.0 - 0.29306 - 0.1, 100.0 - 0.29306 + 0.1);
        Assert.InRange(samples.At(12.0).Snap.ReservePct, 64.83 - 0.5, 64.83 + 0.5);
        Assert.InRange(samples.At(20.0).Snap.ReservePct, 41.39 - 0.5, 41.39 + 0.5);
        Assert.InRange(samples.At(30.0).Snap.ReservePct, 12.08 - 0.5, 12.08 + 0.5);
        double pctLowest = samples.Min(s => s.Snap.ReservePct);
        Assert.InRange(pctLowest, 1.5, 2.6);
    }

    [Fact]
    public void FergusonRefillFromEmpty()
    {
        // From a fully drained reserve, rest refill follows the published
        // biphasic curve — ~25.5 / 47.5 / 66.5 at 1/4/10 min. (Movement can
        // never fully drain the reserve — the exhaustion cap stops the
        // drain at the threshold — so the empty state is constructed.)
        var bodyState = new BodyState { ReservePct = 0.0, Exhausted = true };
        var worldClock = new WorldClock(12.0);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Rest(), 600.0);
        Assert.InRange(samples.At(60.0).Snap.ReservePct, 25.5 - 0.5, 25.5 + 0.5);
        Assert.InRange(samples.At(240.0).Snap.ReservePct, 47.5 - 0.5, 47.5 + 0.5);
        Assert.InRange(samples.At(600.0).Snap.ReservePct, 66.5 - 0.5, 66.5 + 0.5);
    }

    [Fact]
    public void ExhaustionLatchAndRelease()
    {
        // At the entry threshold the latch caps pace at the fastest sub-CP
        // speed (riding exactly that line is a steady state — no drain, no
        // refill); below it, refill runs while moving and the latch
        // releases at 10%.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(12.0);
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 35.0);
        Assert.True(bodyState.Exhausted);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(3.0), 10.0);
        Assert.All(samples, s =>
        {
            Assert.False(s.Snap.Drained);
            Assert.True(s.Snap.WattsEffort <= s.Snap.WattsCriticalPower + 0.5);
        });
        Assert.True(samples[0].Snap.Exhausted);
        // Ease to a genuinely sub-CP pace: refill runs, latch releases.
        bodyState.ReservePct = 5.0;
        bodyState.Exhausted = true;
        var samples2 = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(2.0), 60.0);
        Assert.False(samples2[^1].Snap.Exhausted);
    }

    [Fact]
    public void BonkShufflesAndSparesReserve()
    {
        // Glycogen at or below the bonk floor: pace shuffles to 35%, surplus
        // is zeroed — the reserve is never drained further. The ceiling
        // falls to the bonk floor and the reserve eases down toward it.
        var bodyState = new BodyState
        {
            GlycogenStorePct = 15.0,
            ReservePct = 40.0,
        };
        var worldClock = new WorldClock(12.0);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(3.0), 10.0);
        double wattsExpected = Energy.PandolfW(80.0, 0.0,
            3.0 * Energy.ShuffleFrac, 0.0);
        Assert.InRange(samples[0].Snap.WattsEffort,
            wattsExpected - 1.0, wattsExpected + 1.0);
        Assert.InRange(samples[0].Snap.CeilingPct, 20.0 - 0.01, 20.0 + 0.01);
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
        // Easing down at 0.1 %/game-second: 40 -> 39.0 after 10 s.
        Assert.InRange(bodyState.ReservePct, 39.0 - 0.05, 39.0 + 0.05);
    }

    [Fact]
    public void StarvedRefillMatchesFedRate()
    {
        // Spec section 9: refill is oxidative — starvation does not slow
        // reserve rest recovery; the recorded anchor (~66.5 at 10 min)
        // holds starved exactly as fed.
        var bodyState = new BodyState { ReservePct = 0.0, Exhausted = true };
        var worldClock = new WorldClock(12.0);
        ScenarioRunner.Run(bodyState, worldClock,
            (Secelapsed, clock) => new SimInputs
            {
                EnergyFrac = 0.0,
                ThirstFrac = 0.0,
            }, 600.0);
        Assert.InRange(bodyState.ReservePct, 66.5 - 0.5, 66.5 + 0.5);
    }

    [Fact]
    public void UnknownSurfaceUsesNeutralFactor()
    {
        // An unmapped surface name falls back to the neutral terrain factor
        // (1.0) instead of throwing.
        var bodyState = new BodyState { ReservePct = 87.0 };
        var worldClock = new WorldClock(12.0);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.3, surface: "tarmac"), 1.0);
        Assert.InRange(samples[0].Snap.WattsEffort,
            Energy.PandolfW(80.0, 0.0, 1.3, 0.0) - 0.5,
            Energy.PandolfW(80.0, 0.0, 1.3, 0.0) + 0.5);
    }

    [Fact]
    public void UnstampedTodIsCircadianNeutral()
    {
        // The default hour (11:00) has circadian factor exactly 1.0: an
        // unstamped tick reads critical power at the fresh anchor with no
        // bias.
        Assert.InRange(Energy.Circadian(11.0), 1.0 - 1e-9, 1.0 + 1e-9);
        var bodyState = new BodyState();
        var inp = new SimInputs { SpeedMps = 1.3 }; // TodHours left unstamped
        var snap = bodyState.Step(inp, 0.1 / 3600.0);
        Assert.InRange(snap.WattsCriticalPower,
            Energy.WattsCriticalPowerFresh - 0.01,
            Energy.WattsCriticalPowerFresh + 0.01);
    }

    [Fact]
    public void JumpRules()
    {
        var bodyState = new BodyState { ReservePct = 50.0 };
        Assert.True(bodyState.Jump());
        Assert.InRange(bodyState.ReservePct, 45.0 - 0.001, 45.0 + 0.001);
        // A jump that would cross the exhaustion threshold is refused.
        bodyState.ReservePct = 5.0;
        Assert.False(bodyState.Jump());
        // Exhausted or bonked: refused.
        bodyState.ReservePct = 50.0;
        bodyState.Exhausted = true;
        Assert.False(bodyState.Jump());
        bodyState.Exhausted = false;
        bodyState.GlycogenStorePct = 10.0;
        Assert.False(bodyState.Jump());
    }
}

public class GlycogenTests
{
    [Fact]
    public void SubcpWalkBurnsGlycogenNotReserve()
    {
        // 1.3 m/s flat walking is sub-CP: reserve untouched, glycogen
        // burns at the crossover rate (~0.92 % per hour).
        var bodyState = new BodyState { ReservePct = 87.0 };
        var worldClock = new WorldClock(12.0);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.3), 3600.0);
        Assert.InRange(bodyState.ReservePct, 87.0 - 0.01, 87.0 + 0.01);
        Assert.InRange(bodyState.GlycogenStorePct, 99.09 - 0.1, 99.09 + 0.1);
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
    }

    [Fact]
    public void SprintBurnsGlycogenAtVo2maxCap()
    {
        // Above VO2max the glycogen burn caps at the VO2max rate.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(12.0);
        double pctBefore = bodyState.GlycogenStorePct;
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 10.0);
        double pctBurned = pctBefore - bodyState.GlycogenStorePct;
        // 1170.4 W cap -> 16.78 kcal/min -> ~3.99 g/min CHO, 85% muscle
        // share -> ~1.69 %/min -> ~0.28 % per 10 s.
        Assert.InRange(pctBurned, 0.282 - 0.05, 0.282 + 0.05);
    }

    [Fact]
    public void RefuelNeedsFuelSupply()
    {
        // Awake eating refuels at 1.8 %/h x remaining fraction; with no
        // fuel supply there is no refuel.
        var bodyState = new BodyState { GlycogenStorePct = 50.0 };
        var worldClock = new WorldClock(12.0);
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 60.0);
        Assert.True(bodyState.GlycogenStorePct > 50.0);

        var bodyState2 = new BodyState { GlycogenStorePct = 50.0 };
        var worldClock2 = new WorldClock(12.0);
        ScenarioRunner.Run(bodyState2, worldClock2,
            (Secelapsed, clock) => new SimInputs { EnergyFrac = 0.0 }, 60.0);
        Assert.InRange(bodyState2.GlycogenStorePct, 50.0 - 0.001, 50.0 + 0.001);
    }
}

public class MuscleDamageTests
{
    [Fact]
    public void DownhillOnlyAccrual()
    {
        var bodyState = new BodyState();
        var worldClock = new WorldClock(12.0);
        ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.3, Pctgrade: -15.0), 4 * 3600.0, dt: 1.0);
        Assert.True(bodyState.EimdPct > 30.0 && bodyState.EimdPct < 34.0);

        // Above the -6% threshold nothing accrues.
        var bodyState2 = new BodyState();
        var worldClock2 = new WorldClock(12.0);
        ScenarioRunner.Run(bodyState2, worldClock2,
            Scenarios.Walking(1.3, Pctgrade: -5.0), 3600.0, dt: 1.0);
        Assert.Equal(0.0, bodyState2.EimdPct, precision: 9);
    }

    [Fact]
    public void DecayTau()
    {
        // 32 h tau: after 4 days of game time, 95% of the damage is healed.
        var bodyState = new BodyState { EimdPct = 40.0 };
        var worldClock = new WorldClock(12.0);
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(),
            4 * 24 * 3600.0, dt: 600.0);
        Assert.True(bodyState.EimdPct < 2.5);
    }
}

public class CeilingTests
{
    [Fact]
    public void CeilingFormula()
    {
        var bodyState = new BodyState
        {
            GlycogenStorePct = 50.0,
            EimdPct = 0.0,
        };
        Assert.InRange(Energy.CeilingPct(bodyState, 87.0),
            50.0 - 0.001, 50.0 + 0.001);
        bodyState.EimdPct = 20.0; // damage multiplier 0.9
        Assert.InRange(Energy.CeilingPct(bodyState, 87.0),
            45.0 - 0.001, 45.0 + 0.001);
        bodyState.GlycogenStorePct = 10.0;
        bodyState.EimdPct = 0.0;   // floored at the bonk floor
        Assert.InRange(Energy.CeilingPct(bodyState, 87.0),
            20.0 - 0.001, 20.0 + 0.001);
        bodyState.GlycogenStorePct = 100.0; // capped by max capacity
        Assert.InRange(Energy.CeilingPct(bodyState, 87.0),
            87.0 - 0.001, 87.0 + 0.001);
    }

    [Fact]
    public void CriticalPowerDamageModulation()
    {
        // Damage cuts critical power (-0.4 per eimd point).
        var bodyState = new BodyState();
        double wattsFresh = Energy.WattsCriticalPower(bodyState, 12.0);
        bodyState.EimdPct = 50.0;
        double wattsDamaged = Energy.WattsCriticalPower(bodyState, 12.0);
        Assert.InRange(wattsDamaged,
            wattsFresh * 0.8 - 0.5, wattsFresh * 0.8 + 0.5);
    }
}

public class ClockTests
{
    [Fact]
    public void OneToOneAwake()
    {
        var worldClock = new WorldClock(6.0);
        double ElapsedHours = worldClock.Advance(3600.0);
        Assert.InRange(ElapsedHours, 1.0 - 1e-9, 1.0 + 1e-9);
        Assert.InRange(worldClock.DayHours, 7.0 - 1e-9, 7.0 + 1e-9);
    }

    [Fact]
    public void SleepDilation()
    {
        var worldClock = new WorldClock(6.0);
        double ElapsedHours = worldClock.Advance(360.0, sleeping: true);
        Assert.InRange(ElapsedHours, 2.0 - 1e-9, 2.0 + 1e-9);
    }

    [Fact]
    public void Wrap()
    {
        var worldClock = new WorldClock(23.5);
        worldClock.Advance(3600.0);
        Assert.InRange(worldClock.DayHours, 0.5 - 1e-9, 0.5 + 1e-9);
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
            ReservePct = 31.4159,
            GlycogenStorePct = 72.3,
            EimdPct = 6.5,
            ReserveRefillFastPct = 2.0,
            ReserveRefillSlowPct = 9.1,
            Exhausted = true,
        };
        var restored = BodyState.FromDictionary(bodyState.ToDictionary());
        Assert.Equal(bodyState.ReservePct, restored.ReservePct);
        Assert.Equal(bodyState.GlycogenStorePct, restored.GlycogenStorePct);
        Assert.Equal(bodyState.EimdPct, restored.EimdPct);
        Assert.Equal(bodyState.ReserveRefillFastPct, restored.ReserveRefillFastPct);
        Assert.Equal(bodyState.ReserveRefillSlowPct, restored.ReserveRefillSlowPct);
        Assert.Equal(bodyState.Exhausted, restored.Exhausted);
    }
}
