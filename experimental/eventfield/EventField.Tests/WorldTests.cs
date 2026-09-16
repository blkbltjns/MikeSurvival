using EventField;

namespace EventField.Tests;

/// <summary>The calendar world: pieces, reads, visibility, and the brain's
/// act chain. Expected values are derived from the laws in Equations.cs;
/// asserts go through the unit types' comparison operators.</summary>
public class WorldTests
{
    private static Map DemoMap() => new([
        new Stretch(Meter.Create(3_000), SlopePct.Pct(0), Surface.Forest),
        new Stretch(Meter.Create(2_000), SlopePct.Pct(12), Surface.Rock),
        new Stretch(Meter.Create(5_000), SlopePct.Pct(0), Surface.Forest),
    ]);

    /// <summary>A world whose bear is parked far away: acts in, then Begin
    /// opens the first act.</summary>
    private static World NewWorld(params Act[] acts) =>
        NewWorldWith(BodyState.Fresh, acts);

    private static World NewWorldWith(BodyState body, params Act[] acts)
    {
        var world = new World
        {
            Map = DemoMap(),
            SightRadiusMeters = Meter.Create(150),
            BearCachePosition = Meter.Create(7_500),
            BearSpeed = SpeedMps.Mps(0.0),
        };
        foreach (var act in acts)
            world.Brain.Enqueue(act);
        world.Begin(Hour.Create(7), WorldState.Start(Hour.Create(7)),
            body, Meter.Zero);
        return world;
    }

    private static DurationHours FlatWalk(Meter meters, double fatiguePct) =>
        meters / MetersPerHour.From(
            Equations.WalkingSpeedMps(SlopePct.Pct(0), FatiguePct.Pct(fatiguePct)));

    [Fact]
    public void WalkAct_CrossesBothBoundaries_AndEndsAtGoal()
    {
        var world = NewWorld(new WalkAct(Meter.Create(6_000)));
        world.AdvanceTo(Hour.Create(12));

        // Piecewise: 3 km flat fresh, 2 km rock at Tobler(12%) slowed by the
        // fatigue carried in, 1 km flat slowed by the fatigue accumulated.
        DurationHours t1 = Meter.Create(3_000) / MetersPerHour.From(Ceiling);
        FatiguePct fatigue1 = Equations.FatigueAfterWalking(
            FatiguePct.Pct(0), Ceiling, t1);
        DurationHours t2 = Meter.Create(2_000) / MetersPerHour.From(
            Equations.WalkingSpeedMps(SlopePct.Pct(12), fatigue1));
        FatiguePct fatigue2 = Equations.FatigueAfterWalking(
            fatigue1,
            Equations.WalkingSpeedMps(SlopePct.Pct(12), fatigue1),
            t2);
        DurationHours t3 = Meter.Create(1_000) / MetersPerHour.From(
            Equations.WalkingSpeedMps(SlopePct.Pct(0), fatigue2));

        Assert.True(world.PieceStartClock
            == Hour.Create(7) + t1 + t2 + t3);
        Assert.True(world.PieceStartTotalMeters == Meter.Create(6_000));
        Assert.Equal(2, world.PieceWorld.StretchIndex);
        Assert.True(world.PieceWorld.OffsetMeters == Meter.Create(1_000));
        Assert.Contains(world.Log, l => l.Contains("reaches the walk goal"));
        Assert.DoesNotContain(world.Log, l => l.Contains("arrives at town"));
    }

    [Fact]
    public void Reads_AreExactInsideThePiece()
    {
        var world = NewWorld(new WalkAct(Meter.Create(10_000)));
        world.AdvanceTo(Hour.Create(7.5));

        // Half an hour on the flat at 1.4 m/s: 2,520 m, 191.2 kcal.
        Assert.True(world.ReadTotalWalkedAt(Hour.Create(7.5)) == Meter.Create(2_520));
        Assert.True(world.ReadFuelAt(Hour.Create(7.5))
            == FuelPct.Pct(100.0 - 191.2 / 8_000.0 * 100.0));
        Assert.True(world.ReadFatigueAt(Hour.Create(7.5)) == FatiguePct.Pct(3.0));
    }

    [Fact]
    public void RestAct_FromTired_DecaysToTarget_OnTheTau()
    {
        var world = NewWorldWith(
            new BodyState(FuelPct.Pct(50), HungerRating.Rating(0), FatiguePct.Pct(80)),
            new RestAct(FatiguePct.Pct(40), DurationHours.Hours(12)));
        world.AdvanceTo(Hour.Create(20));

        // 80% -> 40% on the 4 h tau: t = 4·ln 2.
        DurationHours decay = Equations.FatigueRecoveryTau
            * -Fraction.Log(Fraction.Of(0.5));
        Assert.True(world.PieceStartClock == Hour.Create(7) + decay);
        Assert.True(world.PieceBody.FatiguePercent == FatiguePct.Pct(40.0));
    }

    [Fact]
    public void SleepAct_WakesAtThePlannedHour()
    {
        var world = NewWorld(
            new SleepAct(DurationHours.Hours(8), HungerRating.Rating(8)));
        world.AdvanceTo(Hour.Create(20));

        Assert.True(world.PieceStartClock == Hour.Create(15.0));
        Assert.Contains(world.Log, l => l.Contains("wakes at the planned hour"));
    }

    [Fact]
    public void Brain_ChainsActs_InOrder()
    {
        var world = NewWorld(
            new SleepAct(DurationHours.Hours(2), HungerRating.Rating(8)),
            new WalkAct(Meter.Create(1_000)));
        world.AdvanceTo(Hour.Create(12));

        Assert.True(world.PieceStartClock
            == Hour.Create(9.0) + FlatWalk(Meter.Create(1_000), 0.0));
        // The brain is out of acts: the world rests on.
        Assert.Equal(Mode.Resting, world.Mode);
        Assert.Contains(world.Log, l => l.Contains("wakes at the planned hour"));
        Assert.Contains(world.Log, l => l.Contains("reaches the walk goal"));
    }

    [Fact]
    public void Bear_SightFiresOnce_AndStopsTheBear()
    {
        var world = NewWorld(new WalkAct(Meter.Create(2_000)));
        world.BearSpeed = SpeedMps.Mps(1.0);
        world.AdvanceTo(Hour.Create(9));

        Assert.True(world.BearInSight);
        Assert.Single(world.Log.FindAll(l => l.Contains("the bear comes into sight")));

        // The 2,000 m goal ends the walk before any boundary; the survivor
        // then rests, and the approaching bear alone closes the remaining
        // 5,350 m to the 150 m radius.
        DurationHours expected =
            DurationHours.Hours((7_500.0 - 2_000.0 - 150.0) / 3_600.0);
        Assert.True(world.PieceStartClock == Hour.Create(7) + expected);

        // The bear halted: its read is frozen from the sight instant on.
        Meter sightBear = Meter.Create(7_500.0)
            - MetersPerHour.From(SpeedMps.Mps(1.0)) * expected;
        Assert.True(world.ReadBearPositionAt(Hour.Create(9)) == sightBear);
        Assert.True(world.ReadBearPositionAt(Hour.Create(12)) == sightBear);
    }

    [Fact]
    public void LateArrival_LandsWhenItLands()
    {
        var world = NewWorld(new WalkAct(Meter.Create(10_000)));
        world.LateArrivalAt = Hour.Create(8.2);
        world.LateArrivalWhat = "a wolf howls (late)";
        world.AdvanceTo(Hour.Create(9));

        Assert.Contains(world.Log, l => l.Contains("a wolf howls"));
        Assert.True(world.LateArrivalDone);
    }

    // ---------- frames: reads at 60 fps never touch the state ----------

    [Fact]
    public void Reads_ArePure_Idempotent_AndCoherentWithTheCache()
    {
        var world = NewWorld(new WalkAct(Meter.Create(6_000)));
        world.AdvanceTo(Hour.Create(7.5));

        int events = world.EventsProcessed;
        var log = world.Log.ToList();
        Hour clock = world.PieceStartClock;
        Meter total = world.PieceStartTotalMeters;

        // A read at the current clock is the committed cache, exactly.
        Assert.True(world.ReadTotalWalkedAt(clock) == world.PieceStartTotalMeters);
        Assert.True(world.ReadFuelAt(clock) == world.PieceBody.FuelPercent);
        Assert.True(world.ReadFatigueAt(clock) == world.PieceBody.FatiguePercent);
        Assert.True(world.ReadHungerAt(clock) == world.PieceBody.HungerLevel);

        // Sixty frames over the same instant: every read returns the same
        // values and nothing moves.
        for (int frame = 0; frame < 60; frame++)
        {
            var first = (world.ReadTotalWalkedAt(clock), world.ReadFuelAt(clock),
                world.ReadFatigueAt(clock), world.ReadHungerAt(clock),
                world.ReadPositionAt(clock), world.ReadCameraAt(clock));
            var second = (world.ReadTotalWalkedAt(clock), world.ReadFuelAt(clock),
                world.ReadFatigueAt(clock), world.ReadHungerAt(clock),
                world.ReadPositionAt(clock), world.ReadCameraAt(clock));
            Assert.True(first == second);
        }

        Assert.True(world.PieceStartClock == clock);
        Assert.True(world.PieceStartTotalMeters == total);
        Assert.Equal(events, world.EventsProcessed);
        Assert.Equal(log, world.Log);
    }

    [Fact]
    public void FrameStepping_At60Fps_ProducesTheIdenticalWorld()
    {
        // The same span, twice: one batch advance, and one advance per
        // frame with a full camera read between frames. Reads are pure, so
        // frame density cannot change where the world lands or what logged.
        var batch = NewWorld(new WalkAct(Meter.Create(6_000)));
        batch.AdvanceTo(Hour.Create(12));

        var stepped = NewWorld(new WalkAct(Meter.Create(6_000)));
        double dt = 1.0 / (60.0 * 3600.0);
        for (double t = 7.0 + dt; t <= 12.0; t += dt)
        {
            Hour now = Hour.Create(t);
            _ = stepped.ReadCameraAt(now);
            stepped.AdvanceTo(now);
        }
        stepped.AdvanceTo(Hour.Create(12));

        Assert.True(stepped.PieceStartClock == batch.PieceStartClock);
        Assert.True(stepped.PieceStartTotalMeters == batch.PieceStartTotalMeters);
        Assert.Equal(batch.PieceBody, stepped.PieceBody);
        Assert.Equal(batch.PieceWorld, stepped.PieceWorld);
        Assert.Equal(batch.Log, stepped.Log);
        Assert.Equal(batch.EventsProcessed, stepped.EventsProcessed);
    }

    [Fact]
    public void Reads_MoveContinuously_BetweenEvents()
    {
        // Frame to frame, the read advances by at most two frames' motion —
        // through stretch boundaries and through the act switch to resting.
        // One frame can freeze at the piece's horizon (a read never
        // projects past the next event), and the world resumes from that
        // event within the next frame, so the catch-up adds one more.
        var world = NewWorld(new WalkAct(Meter.Create(6_000)));
        double dt = 1.0 / (60.0 * 3600.0);
        Meter maxFrameStep = MetersPerHour.From(Ceiling)
            * (DurationHours.Hours(dt) + DurationHours.Hours(dt));

        Meter previous = world.ReadTotalWalkedAt(Hour.Create(7.0));
        for (double t = 7.0 + dt; t <= 9.0; t += dt)
        {
            Hour now = Hour.Create(t);
            Meter current = world.ReadTotalWalkedAt(now);
            Assert.True(previous <= current, $"monotone t={t} prev={previous} cur={current}");
            Assert.True(current - previous <= maxFrameStep, $"step t={t} gap={current - previous}");
            previous = current;
            world.AdvanceTo(now);
        }

        // The walk ended and the world rests on, mid-frames.
        Assert.Equal(Mode.Resting, world.Mode);
        Assert.Single(world.Log.FindAll(l => l.Contains("reaches the walk goal")));
    }

    [Fact]
    public void Interrupt_LandsNow_ReplacesTheBrain()
    {
        var world = NewWorld(new WalkAct(Meter.Create(6_000)));
        world.AdvanceTo(Hour.Create(7.5));
        Meter walked = world.ReadTotalWalkedAt(Hour.Create(7.5));

        // The decision lands at the read instant: the walk piece is
        // committed up to there, then the world rests on.
        world.Interrupt(Hour.Create(7.5), new StopAct());

        Assert.Equal(Mode.Resting, world.Mode);
        Assert.True(world.PieceStartClock == Hour.Create(7.5));
        Assert.True(world.ReadTotalWalkedAt(Hour.Create(7.5)) == walked);
        Assert.True(world.ActDistanceLeft is null);
        Assert.Contains(world.Log, l => l.Contains("the survivor decides"));

        // Half an hour later the survivor has not moved.
        world.AdvanceTo(Hour.Create(8.0));
        Assert.True(world.ReadTotalWalkedAt(Hour.Create(8.0)) == walked,
            $"walked={walked} read={world.ReadTotalWalkedAt(Hour.Create(8.0))} clock={world.PieceStartClock} mode={world.Mode}");
    }

    [Fact]
    public void Walk_Backward_CrossesBoundaries_AndBurnsTheGoal()
    {
        var map = new Map([
            new Stretch(Meter.Create(500), SlopePct.Pct(0), Surface.Forest),
            new Stretch(Meter.Create(300), SlopePct.Pct(0), Surface.Road),
        ]);
        var world = new World
        {
            Map = map,
            SightRadiusMeters = Meter.Create(150),
            BearCachePosition = Meter.Create(7_500),
            BearSpeed = SpeedMps.Mps(0.0),
        };
        world.Brain.Enqueue(new WalkAct(Meter.Create(700)));
        world.Begin(Hour.Create(7), WorldState.Start(Hour.Create(7)), BodyState.Fresh,
            Meter.Zero);
        world.AdvanceTo(Hour.Create(8));           // 700 m out, on the road
        Assert.Equal(1, world.PieceWorld.StretchIndex);

        world.Interrupt(Hour.Create(8), new WalkAct(Meter.Create(400), -1));
        world.AdvanceTo(Hour.Create(9));

        // Back across the boundary: 700 m out, 400 m back, 300 m in. The
        // pace is the fatigued one, re-derived at the boundary — bounded
        // between ceiling pace and half of it, since the rest before the
        // decision decayed most of the fatigue away.
        Assert.Equal(0, world.PieceWorld.StretchIndex);
        Assert.True(world.PieceWorld.OffsetMeters == Meter.Create(300));

        DurationHours back = world.PieceStartClock - Hour.Create(8.0);
        Assert.True(back >= Meter.Create(400) / MetersPerHour.From(Ceiling));
        Assert.True(back <= Meter.Create(800) / MetersPerHour.From(Ceiling));
        Assert.Contains(world.Log,
            l => l.Contains("reaches the start of the Road stretch"));
    }

    [Fact]
    public void Walk_Backward_AtTheRoadsStart_EndsImmediately()
    {
        // Already at the road's start: there is nowhere to walk back to,
        // so the act settles at the instant it opens.
        var world = NewWorld(new WalkAct(Meter.Create(300), -1));
        world.AdvanceTo(Hour.Create(9));

        Assert.True(world.PieceWorld.OffsetMeters == Meter.Zero);
        Assert.True(world.PieceStartClock == Hour.Create(7.0));
        Assert.Contains(world.Log, l => l.Contains("reaches the road's start"));
        Assert.Equal(Mode.Resting, world.Mode);
    }

    [Fact]
    public void Walk_ToTown_OnAFarGoal_ArrivesAsAnEvent()
    {
        // The bear is parked behind the road: no sight event splits a piece,
        // so the arrival chain is the clean piecewise one.
        var world = new World
        {
            Map = DemoMap(),
            SightRadiusMeters = Meter.Create(150),
            BearCachePosition = Meter.Zero - Meter.Create(5_000),
            BearSpeed = SpeedMps.Mps(0.0),
        };
        world.Brain.Enqueue(new WalkAct(Meter.Create(50_000)));
        world.Begin(Hour.Create(7), WorldState.Start(Hour.Create(7)), BodyState.Fresh,
            Meter.Zero);

        world.AdvanceTo(Hour.Create(12));

        // The town event fired before the far goal did: the same piecewise
        // chain the forward test uses, with the last piece running to town.
        DurationHours t1 = Meter.Create(3_000) / MetersPerHour.From(Ceiling);
        FatiguePct fatigue1 = Equations.FatigueAfterWalking(
            FatiguePct.Pct(0), Ceiling, t1);
        SpeedMps speed2 = Equations.WalkingSpeedMps(SlopePct.Pct(12), fatigue1);
        DurationHours t2 = Meter.Create(2_000) / MetersPerHour.From(speed2);
        FatiguePct fatigue2 = Equations.FatigueAfterWalking(fatigue1, speed2, t2);
        DurationHours t3 = Meter.Create(5_000) / MetersPerHour.From(
            Equations.WalkingSpeedMps(SlopePct.Pct(0), fatigue2));

        Assert.True(world.PieceStartClock == Hour.Create(7) + t1 + t2 + t3,
            $"clock={world.PieceStartClock} chain={t1}+{t2}+{t3} log={string.Join(" | ", world.Log)}");
        Assert.Contains(world.Log, l => l.Contains("arrives at town"));
        Assert.True(world.PieceStartTotalMeters == Meter.Create(10_000));
        Assert.Equal(Mode.Resting, world.Mode);
    }

    [Fact]
    public void Terrain_ElevationFollowsTheSlopes()
    {
        var map = DemoMap();
        Assert.True(map.ElevationAt(Meter.Create(2_000)) == Meter.Zero);
        Assert.True(map.ElevationAt(Meter.Create(5_000)) == Meter.Create(240));
        Assert.True(map.ElevationAt(Meter.Create(10_000)) == Meter.Create(240));
    }

    private static SpeedMps Ceiling => Equations.WalkingCeiling;
}
