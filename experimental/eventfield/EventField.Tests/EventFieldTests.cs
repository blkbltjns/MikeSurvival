using EventField;

namespace EventField.Tests;

/// <summary>Expected values are derived by hand from the laws in
/// Equations.cs. All asserts go through the unit types' own comparison
/// operators, which round before deciding.</summary>
public class EventFieldTests
{
    private static Map FlatMap(double totalMeters, double slopePercent = 0.0) =>
        new([new Stretch(Meter.Create(totalMeters), SlopePct.Pct(slopePercent), Surface.Forest)]);

    private static readonly SpeedMps Ceiling = Equations.WalkingCeiling;

    private static MetersPerHour WalkRate(SlopePct slope, FatiguePct fatigue) =>
        MetersPerHour.From(Equations.WalkingSpeedMps(slope, fatigue));

    // ---------- the laws ----------

    [Fact]
    public void Tobler_OnFlat_GivesSixKmh()
    {
        Assert.True(SpeedMps.Mps(6.0 / 3.6)
            == Equations.ToblerSpeedMps(SlopePct.Pct(0.0)));
    }

    [Fact]
    public void WalkingSpeed_OnFlatFresh_IsCappedAtCeiling()
    {
        Assert.True(Ceiling
            == Equations.WalkingSpeedMps(SlopePct.Pct(0.0), FatiguePct.Pct(0.0)));
    }

    [Fact]
    public void WalkingSpeed_OnSteepGround_FollowsTobler()
    {
        double expected = 6.0 * Math.Exp(-3.5 * 0.15) / 3.6;
        Assert.True(SpeedMps.Mps(expected)
            == Equations.WalkingSpeedMps(SlopePct.Pct(15.0), FatiguePct.Pct(0.0)));
    }

    [Fact]
    public void WalkingSpeed_AtFullFatigue_IsHalved()
    {
        Assert.True(Ceiling * Fraction.Of(0.5)
            == Equations.WalkingSpeedMps(SlopePct.Pct(0.0), FatiguePct.Pct(100.0)));
    }

    [Fact]
    public void Fatigue_Recovery_IsExponential()
    {
        // 8 h on the 4 h tau: 80 · e^(−2).
        Assert.True(FatiguePct.Pct(80.0 * Math.Exp(-2.0))
            == Equations.FatigueAfterResting(FatiguePct.Pct(80.0), DurationHours.Hours(8.0)));
    }

    // ---------- single-piece walks: one event, one closed-form landing ----------

    [Fact]
    public void Walk_DistanceGoal_LandsExactlyOnGoal()
    {
        var result = Simulation.Walk(FlatMap(10_000), WorldState.Start(Hour.Create(0)),
            BodyState.Fresh, new WalkGoal(DistanceMeters: Meter.Create(1_000)));

        Assert.True(result.DistanceMeters == Meter.Create(1_000));
        Assert.Equal(WalkStopReason.GoalDistanceReached, result.Reason);
        // One piece, linear: 1000 m at 1.4 m/s.
        Assert.True(result.DurationHours
            == DurationHours.Hours(1_000.0 / (1.4 * 3_600.0)));
    }

    [Fact]
    public void Walk_DurationGoal_LandsExactlyOnGoal()
    {
        var result = Simulation.Walk(FlatMap(10_000), WorldState.Start(Hour.Create(0)),
            BodyState.Fresh, new WalkGoal(DurationHours: DurationHours.Hours(2.0)));

        Assert.True(result.DurationHours == DurationHours.Hours(2.0));
        Assert.Equal(WalkStopReason.GoalDurationReached, result.Reason);
        // Two pieces: the boundary kink at 10,000 m re-derives speed from the
        // fatigue that flowed across it.
        DurationHours t1 = DurationHours.Hours(10_000.0 / (1.4 * 3_600.0));
        FatiguePct fatigueAtKink =
            FatiguePct.Pct(6.0) * (t1 / DurationHours.Hours(1.0));
        Meter expectedMeters = Meter.Create(10_000)
            + WalkRate(SlopePct.Pct(0.0), fatigueAtKink)
                * (DurationHours.Hours(2.0) - t1);
        Assert.True(result.DistanceMeters == expectedMeters);
    }

    [Fact]
    public void Walk_HungerTarget_LandsExactlyOnTarget()
    {
        // Fuel 50% → hunger rate 0.6/h frozen for the whole piece (the only
        // event is the hunger crossing itself): target 5 from 0 at 5/0.6 h.
        var result = Simulation.Walk(FlatMap(100_000), WorldState.Start(Hour.Create(0)),
            new BodyState(FuelPct.Pct(50.0), HungerRating.Rating(0.0), FatiguePct.Pct(0.0)),
            new WalkGoal(HungerTarget: HungerRating.Rating(5.0)));

        Assert.True(result.Body.HungerLevel == HungerRating.Rating(5.0));
        Assert.True(result.DurationHours == DurationHours.Hours(5.0 / 0.6));
        Assert.Equal(WalkStopReason.HungerTargetReached, result.Reason);
    }

    [Fact]
    public void Walk_FuelFloor_StopsWithEmptyStore()
    {
        // Full store, flat: drain 382.4 kcal/h = 4.78%/h → floor at 20.9203 h.
        var result = Simulation.Walk(FlatMap(1_000_000), WorldState.Start(Hour.Create(0)),
            BodyState.Fresh, new WalkGoal());

        Assert.True(result.Body.FuelPercent == FuelPct.Pct(0.0));
        Assert.True(result.DurationHours
            == DurationHours.Hours(100.0 / (382.4 / 8_000.0 * 100.0)));
        Assert.Equal(WalkStopReason.FuelFloorReached, result.Reason);
    }

    // ---------- state after the move ----------

    [Fact]
    public void Walk_OneHourFlat_DrainsTheStoreExactly()
    {
        var result = Simulation.Walk(FlatMap(10_000), WorldState.Start(Hour.Create(0)),
            BodyState.Fresh, new WalkGoal(DurationHours: DurationHours.Hours(1.0)));

        Assert.True(result.Body.FuelPercent
            == FuelPct.Pct(100.0 - 382.4 / 8_000.0 * 100.0));
        // Fatigue rises 6%/h at the ceiling.
        Assert.True(result.Body.FatiguePercent == FatiguePct.Pct(6.0));
        // Hunger rate frozen at rate(100%) = 0 for the piece.
        Assert.True(result.Body.HungerLevel == HungerRating.Rating(0.0));
    }

    // ---------- multi-piece walks: boundaries re-seed, events re-solve ----------

    [Fact]
    public void Walk_AcrossStretchBoundary_SplitsTimeBySlope()
    {
        // 500 m flat (1.4 m/s) then 15% slope; goal 800 m. The second
        // piece's speed re-derives from the fatigue that flowed across the
        // boundary kink.
        var map = new Map([
            new Stretch(Meter.Create(500.0), SlopePct.Pct(0.0), Surface.Forest),
            new Stretch(Meter.Create(500.0), SlopePct.Pct(15.0), Surface.Rock),
        ]);
        var result = Simulation.Walk(map, WorldState.Start(Hour.Create(0)),
            BodyState.Fresh, new WalkGoal(DistanceMeters: Meter.Create(800.0)));

        DurationHours t1 = DurationHours.Hours(500.0 / (1.4 * 3_600.0));
        FatiguePct fatigueAtKink =
            FatiguePct.Pct(6.0) * (t1 / DurationHours.Hours(1.0));
        DurationHours expectedHours = t1
            + Meter.Create(300) / WalkRate(SlopePct.Pct(15.0), fatigueAtKink);

        Assert.True(result.DistanceMeters == Meter.Create(800.0));
        Assert.True(result.DurationHours == expectedHours);
        // Landed in the second stretch, 300 m into it.
        Assert.Equal(1, result.World.StretchIndex);
        Assert.True(result.World.OffsetMeters == Meter.Create(300.0));
    }

    [Fact]
    public void Walk_HungerTarget_AfterBoundaries_StillLandsOnTarget()
    {
        // A long flat-then-flat map forces several boundary re-seeds before
        // the hunger crossing arrives; the landing is still exact because
        // the projection and the update use the same piecewise rate.
        var map = new Map([
            new Stretch(Meter.Create(2_000.0), SlopePct.Pct(0.0), Surface.Forest),
            new Stretch(Meter.Create(2_000.0), SlopePct.Pct(0.0), Surface.Road),
            new Stretch(Meter.Create(50_000.0), SlopePct.Pct(0.0), Surface.Forest),
        ]);
        var result = Simulation.Walk(map, WorldState.Start(Hour.Create(0)),
            new BodyState(FuelPct.Pct(50.0), HungerRating.Rating(0.0), FatiguePct.Pct(0.0)),
            new WalkGoal(HungerTarget: HungerRating.Rating(5.0)));

        Assert.True(result.Body.HungerLevel == HungerRating.Rating(5.0));
        Assert.Equal(WalkStopReason.HungerTargetReached, result.Reason);
    }

    [Fact]
    public void Walk_EarliestEventWins_DistanceBeforeHunger()
    {
        // Hunger crossing at 5/0.6 = 8.33 h, distance goal 1,000 m at
        // 1.4 m/s = 0.198 h — distance must win.
        var result = Simulation.Walk(FlatMap(100_000), WorldState.Start(Hour.Create(0)),
            new BodyState(FuelPct.Pct(50.0), HungerRating.Rating(0.0), FatiguePct.Pct(0.0)),
            new WalkGoal(DistanceMeters: Meter.Create(1_000), HungerTarget: HungerRating.Rating(5.0)));

        Assert.Equal(WalkStopReason.GoalDistanceReached, result.Reason);
        Assert.True(result.DistanceMeters == Meter.Create(1_000));
        Assert.True(result.Body.HungerLevel < HungerRating.Rating(5.0));
    }

    // ---------- the cursor ----------

    [Fact]
    public void Advance_CrossesStretches_AndClampsAtTown()
    {
        var map = new Map([
            new Stretch(Meter.Create(500.0), SlopePct.Pct(0.0), Surface.Forest),
            new Stretch(Meter.Create(300.0), SlopePct.Pct(0.0), Surface.Road),
        ]);

        var mid = Simulation.Advance(map, WorldState.Start(Hour.Create(0)),
            Meter.Create(700.0), DurationHours.Hours(0.5));
        Assert.Equal(1, mid.StretchIndex);
        Assert.True(mid.OffsetMeters == Meter.Create(200.0));

        var past = Simulation.Advance(map, WorldState.Start(Hour.Create(0)),
            Meter.Create(5_000.0), DurationHours.Hours(2.0));
        Assert.Equal(1, past.StretchIndex);
        Assert.True(past.OffsetMeters == Meter.Create(300.0));
    }

    // ---------- resting ----------

    [Fact]
    public void Rest_RecoversFatigue_AndBurnsRestingMetabolism()
    {
        var (world, body) = Simulation.Rest(WorldState.Start(Hour.Create(0)),
            new BodyState(FuelPct.Pct(50.0), HungerRating.Rating(2.0), FatiguePct.Pct(80.0)),
            DurationHours.Hours(8.0));

        Assert.True(world.ClockHours == Hour.Create(8.0));
        Assert.True(body.FatiguePercent == FatiguePct.Pct(80.0 * Math.Exp(-2.0)));
        // Resting metabolism 80 kcal/h over 8 h = 640 kcal = 8% of the store.
        Assert.True(body.FuelPercent
            == FuelPct.Pct(50.0 - 80.0 * 8.0 / 8_000.0 * 100.0));
    }
}
