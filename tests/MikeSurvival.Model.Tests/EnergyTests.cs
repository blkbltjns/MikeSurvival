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
    public void FergusonRefillFromEmpty()
    {
        // Rest refill from fully drained tanks: ≈29.3 / 54.6 / 76.5 of a full
        // tank at 1/4/10 min, holding identically whether fed or starved.
        var bodyState = new BodyState { ReservePct = ReserveTankPct.Pct(0.0) };
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Rest(), 600.0);
        Assert.InRange(Num(samples.At(60.0).Snap.ReservePct), 29.3 - 0.5, 29.3 + 0.5);
        Assert.InRange(Num(samples.At(240.0).Snap.ReservePct), 54.6 - 0.5, 54.6 + 0.5);
        Assert.InRange(Num(samples.At(600.0).Snap.ReservePct), 76.5 - 0.5, 76.5 + 0.5);

        var starvedState = new BodyState { ReservePct = ReserveTankPct.Pct(0.0) };
        ScenarioRunner.Run(starvedState, new WorldClock(HourOfDay.Hours(12.0)),
            (secElapsed, clock) => new SimInputs { FoodFrac = FoodFraction.Fraction(0.0) }, 600.0);
        Assert.InRange(Num(starvedState.ReservePct), 76.5 - 0.5, 76.5 + 0.5);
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
}
