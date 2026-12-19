namespace MikeSurvival.Model.Tests;

/// <summary>
/// The 1D world: step-grid delivery invariance, exact boundary and event landing,
/// route transitions, and sleep time dilation / thermal wake interrupts.
/// </summary>
public class WorldTests
{
    private static Route FlatRoute(double lengthMeters) => new(new List<Stretch>
    {
        new(Meter.Create(lengthMeters), GradePct.Pct(0.0), "road"),
    });

    /// <summary>100 m of flat road, then a long 8% rise.</summary>
    private static Route Rise() => new(new List<Stretch>
    {
        new(Meter.Create(100.0), GradePct.Pct(0.0), "road"),
        new(Meter.Create(160.0), GradePct.Pct(8.0), "gravel"),
    });

    private static World WalkingWorld(Route route, double paceMps = 1.4)
    {
        var world = new World(route);
        world.SetIntent(new Locomotion(TestValues.Mps(paceMps), 1, LoadKg.Zero));
        return world;
    }

    [Fact]
    public void TheSameWorldTimeLandsTheSameStateHoweverItIsDelivered()
    {
        // Three worlds, the same 600.25 world seconds, delivered in three
        // frame granularities. The step grid belongs to the world, so frames
        // cannot move it: the state must land the same in all three.
        var coarseWorld = WalkingWorld(FlatRoute(10_000.0));
        coarseWorld.Advance(Second.Create(600.25));

        var halfSecondWorld = WalkingWorld(FlatRoute(10_000.0));
        for (int i = 0; i < 1200; i++) halfSecondWorld.Advance(Second.Create(0.5));
        halfSecondWorld.Advance(Second.Create(0.25));

        var quarterSecondWorld = WalkingWorld(FlatRoute(10_000.0));
        for (int i = 0; i < 2401; i++) quarterSecondWorld.Advance(Second.Create(0.25));

        foreach (World other in new[] { halfSecondWorld, quarterSecondWorld })
        {
            Assert.Equal(
                coarseWorld.State.ElapsedSeconds.Seconds().ToDisplayDouble(),
                other.State.ElapsedSeconds.Seconds().ToDisplayDouble(),
                9);
            Assert.Equal(
                coarseWorld.State.PendingSeconds.Seconds().ToDisplayDouble(),
                other.State.PendingSeconds.Seconds().ToDisplayDouble(),
                9);
            Assert.Equal(
                coarseWorld.State.OdometerMeters.Meters().ToDisplayDouble(),
                other.State.OdometerMeters.Meters().ToDisplayDouble(),
                6);
            Assert.Equal(
                coarseWorld.Body.State.GlycogenStorePct.Percent().ToDisplayDouble(),
                other.Body.State.GlycogenStorePct.Percent().ToDisplayDouble(),
                9);
            Assert.Equal(
                coarseWorld.Body.State.ReserveLegsPct.Percent().ToDisplayDouble(),
                other.Body.State.ReserveLegsPct.Percent().ToDisplayDouble(),
                9);
            Assert.Equal(
                coarseWorld.Body.State.StrengthLevelLegsPct.Percent().ToDisplayDouble(),
                other.Body.State.StrengthLevelLegsPct.Percent().ToDisplayDouble(),
                9);
        }
    }

    [Fact]
    public void AGradeBoundaryIsAdvancedAtItsExactInstant()
    {
        World world = WalkingWorld(Rise());
        world.Advance(Second.Create(100.0));

        // 100 m at 1.4 m/s is 71.4286 s: neither a whole minute nor a frame
        // multiple, so only a step shortened to land on the event can advance it.
        WorldEvent changeEvent = world.Events
            .Single(e => e.What.StartsWith("the ground becomes", StringComparison.Ordinal));
        Assert.Equal(100.0 / 1.4, changeEvent.AtSeconds.Seconds().ToDisplayDouble(), 6);
        Assert.Equal("the ground becomes gravel at +8%", changeEvent.What);
    }

    [Fact]
    public void SleepDilatesRealTimeAndWakesOnTheHourExactly()
    {
        var state = new WorldState { HourOfDay = HourOfDay.Hours(23.0) };
        var world = new World(FlatRoute(1_000.0), new BodyState(), state,
            new WorldClock(HourOfDay.Hours(23.0)));
        world.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Zero));

        // Asleep, one real minute is twenty world minutes (1,200 world seconds).
        world.Advance(Second.Create(60.0));
        Assert.Equal(1_200.0, world.State.ElapsedSeconds.Seconds().ToDisplayDouble(), 9);

        // Advance with a non-divisor real frame delta (47 s) so the 06:00 wake event
        // lands mid-frame and leaves an undilated (1x) awake remainder rather than 20x-dilated time.
        double totalRealSeconds = 60.0;
        const double frameRealSeconds = 47.0;
        for (int i = 0; i < 400
            && !world.Events.Any(e => e.What == "asleep until 06:00 is over"); i++)
        {
            world.Advance(Second.Create(frameRealSeconds));
            totalRealSeconds += frameRealSeconds;
        }

        WorldEvent wakeEvent = world.Events.Single(e => e.What == "asleep until 06:00 is over");
        Assert.Equal(7.0 * 3_600.0, wakeEvent.AtSeconds.Seconds().ToDisplayDouble(), 6);

        // 7 world hours asleep consumes 7 * 3600 / 20 = 1,260 real seconds; any leftover
        // real seconds after waking advance 1:1 (undilated).
        double leftoverAwakeRealSeconds = totalRealSeconds - 1_260.0;
        Assert.True(leftoverAwakeRealSeconds > 1.0 && leftoverAwakeRealSeconds < frameRealSeconds,
            $"Expected mid-frame wake remainder in (1, {frameRealSeconds}) s, got {leftoverAwakeRealSeconds:0.00} s.");
        double expectedTotalWorldSeconds = 7.0 * 3_600.0 + leftoverAwakeRealSeconds;
        double actualTotalWorldSeconds = (world.State.ElapsedSeconds + world.State.PendingSeconds).Seconds().ToDisplayDouble();
        Assert.Equal(expectedTotalWorldSeconds, actualTotalWorldSeconds, 5);
        Assert.Equal("standing", world.CurrentActivity.Describe());
    }

    [Fact]
    public void TheFuelStoreEventLandsExactlyOnTheOutOfFuelFloor()
    {
        // A long fast march up a steady +4% grade: the glycogen burn rate stays constant across
        // the step, so the 20% out-of-fuel floor falls between grid lines and the step is cut there.
        var route = new Route(new List<Stretch>
        {
            new(Meter.Create(200_000.0), GradePct.Pct(4.0), "road"),
        });
        World world = WalkingWorld(route, 2.4);
        for (int i = 0; i < 20_000
            && !world.Events.Any(e => e.What.Contains("runs out")); i++)
            world.Advance(Second.Create(10.0));

        WorldEvent outOfFuelEvent = world.Events
            .First(e => e.What.Contains("runs out"));
        Assert.True(OffStepGrid(outOfFuelEvent.AtSeconds),
            $"The out-of-fuel event must land between grid lines, landed at {outOfFuelEvent.AtSeconds.Seconds().ToDisplayDouble()} s.");

        double floorPct = Energy.OutOfFuelFloorPct.Percent().ToDisplayDouble();
        Assert.InRange(
            world.Body.State.GlycogenStorePct.Percent().ToDisplayDouble(),
            floorPct - 0.05,
            floorPct + 0.05);

        // Past the out-of-fuel floor the pace slows immediately.
        world.Advance(Second.Create(60.0));
        Assert.True(world.CreditedSpeedMps.Mps().ToDisplayDouble() < 2.4,
            $"Running out of fuel must slow pace, credited {world.CreditedSpeedMps}.");
    }

    [Fact]
    public void TheExhaustionEventLandsExactlyOnTheTankLine()
    {
        // A steep fast march drains legs anaerobic reserve at a steady rate; the 2% exhaustion
        // floor falls between grid lines so the step is cut on the exact crossing instant.
        var route = new Route(new List<Stretch>
        {
            new(Meter.Create(200_000.0), GradePct.Pct(15.0), "gravel"),
        });
        World world = WalkingWorld(route, 2.4);
        for (int i = 0; i < 20_000
            && !world.Events.Any(e => e.What.Contains("empty mark")); i++)
            world.Advance(Second.Create(10.0));

        WorldEvent lineEvent = world.Events
            .First(e => e.What.Contains("empty mark"));
        Assert.True(OffStepGrid(lineEvent.AtSeconds),
            $"The exhaustion event must land between grid lines, landed at {lineEvent.AtSeconds.Seconds().ToDisplayDouble()} s " +
            $"(legs reserve {world.Body.State.ReserveLegsPct.Percent().ToDisplayDouble():0.000}% vs " +
            $"{Energy.ExhaustionEntryPct.Percent().ToDisplayDouble():0.0}%).");

        // The reserve is floored at 2% so no overshoot can draw it lower, and the pace cap arms immediately.
        Assert.True(
            world.Body.State.ReserveLegsPct.Percent().ToDisplayDouble()
            >= Energy.ExhaustionEntryPct.Percent().ToDisplayDouble() - 0.05,
            $"The reserve cannot drop below its exhaustion floor: {world.Body.State.ReserveLegsPct.Percent().ToDisplayDouble():0.000}%.");

        world.Advance(Second.Create(60.0));
        Assert.True(world.CreditedSpeedMps.Mps().ToDisplayDouble() < 2.4,
            $"The exhaustion cap must reduce pace, credited {world.CreditedSpeedMps}.");
    }

    [Fact]
    public void BackwardRouteTraversalCrossesStretchSeamsWithoutDeadlock()
    {
        var route = new Route(new List<Stretch>
        {
            new(Meter.Create(100.0), GradePct.Pct(0.0), "road"),
            new(Meter.Create(100.0), GradePct.Pct(8.0), "gravel"),
            new(Meter.Create(100.0), GradePct.Pct(12.0), "snow"),
        });

        var world = new World(route, WorldSeconds.Seconds(5.0));
        world.SetIntent(new Locomotion(TestValues.Mps(1.2), 1, LoadKg.Zero));
        for (int i = 0; i < 120 && !world.AtRouteEnd; i++)
            world.Advance(Second.Create(5.0));
        Assert.True(world.AtRouteEnd);
        Assert.Equal(300.0, world.State.PositionMeters.Meters().ToDisplayDouble(), 3);

        // Turn around and walk all the way back across both stretch seams (200 m and 100 m) to 0 m.
        world.SetIntent(new Locomotion(TestValues.Mps(1.2), -1, LoadKg.Zero));
        bool sawSnowDown = false;
        bool sawGravelDown = false;
        for (int i = 0; i < 120 && !world.AtRouteEnd; i++)
        {
            world.Advance(Second.Create(5.0));
            double positionMeters = world.State.PositionMeters.Meters().ToDisplayDouble();
            double gradePct = world.Route.GradeFacingPct(world.State.PositionMeters, -1).Percent().ToDisplayDouble();
            if (positionMeters > 210.0 && positionMeters < 290.0 && Math.Abs(gradePct - (-12.0)) < 0.1) sawSnowDown = true;
            if (positionMeters > 110.0 && positionMeters < 190.0 && Math.Abs(gradePct - (-8.0)) < 0.1) sawGravelDown = true;
        }

        Assert.True(world.AtRouteEnd, $"Backward walk stalled at {world.State.PositionMeters}.");
        Assert.Equal(0.0, world.State.PositionMeters.Meters().ToDisplayDouble(), 3);
        Assert.Equal(600.0, world.State.OdometerMeters.Meters().ToDisplayDouble(), 1);
        Assert.True(sawSnowDown && sawGravelDown);
    }

    [Fact]
    public void ThermalWakeInterruptPreservesExactClockSyncAndPendingTime()
    {
        var route = FlatRoute(1000.0);
        var coldEnv = new EnvironmentState
        {
            AmbientTempC = TempC.C(-15.0),
            WindSpeedMps = TestValues.Mps(8.0),
        };

        var bodyStateA = new BodyState();
        bodyStateA.Thermal.CoreTempC = TempC.C(35.6);
        bodyStateA.Thermal.SkinTempC = TempC.C(24.0);
        var worldA = new World(route, bodyStateA, new WorldState { HourOfDay = HourOfDay.Hours(0.0) },
            new WorldClock(HourOfDay.Hours(0.0))) { Environment = coldEnv };
        worldA.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Zero));
        worldA.Advance(Second.Create(180.0)); // 3 real s sleep (60 world s) -> wake -> 177 real s awake

        var bodyStateB = new BodyState();
        bodyStateB.Thermal.CoreTempC = TempC.C(35.6);
        bodyStateB.Thermal.SkinTempC = TempC.C(24.0);
        var worldB = new World(route, bodyStateB, new WorldState { HourOfDay = HourOfDay.Hours(0.0) },
            new WorldClock(HourOfDay.Hours(0.0))) { Environment = coldEnv };
        worldB.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Zero));
        worldB.Advance(Second.Create(3.0));
        worldB.Advance(Second.Create(177.0));

        Assert.IsType<Idling>(worldA.CurrentActivity);
        Assert.IsType<Idling>(worldB.CurrentActivity);
        Assert.Contains(worldA.Events, e =>
            e.What.Contains("woke up shivering", StringComparison.Ordinal)
            || e.What.Contains("woke up dangerously cold", StringComparison.Ordinal));
        Assert.Contains(worldB.Events, e =>
            e.What.Contains("woke up shivering", StringComparison.Ordinal)
            || e.What.Contains("woke up dangerously cold", StringComparison.Ordinal));
        Assert.Equal(worldA.HourOfDay, worldA.State.HourOfDay);

        double totalASeconds = (worldA.State.ElapsedSeconds + worldA.State.PendingSeconds).Seconds().ToDisplayDouble();
        double totalBSeconds = (worldB.State.ElapsedSeconds + worldB.State.PendingSeconds).Seconds().ToDisplayDouble();
        Assert.True(totalASeconds < 400.0,
            $"Thermal wake should transition out of 20x sleep dilation well below 3,600 world s, got {totalASeconds:0.0} s.");
        Assert.InRange(Math.Abs(totalASeconds - totalBSeconds), 0.0, 1.0);
        double clockSecondsA = worldA.HourOfDay.Hours().ToDisplayDouble() * 3600.0;
        Assert.InRange(Math.Abs(clockSecondsA - totalASeconds), 0.0, 1.0);
    }

    [Fact]
    public void WorldStretchTransitionNeverRubberBandsExhaustedSurvivor()
    {
        var route = new Route(new[]
        {
            new Stretch(Meter.Create(20.0), GradePct.Pct(0.0), "road"),
            new Stretch(Meter.Create(500.0), GradePct.Pct(15.0), "snow"),
        });
        var state = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(2.0) };
        var world = new World(route, state, new WorldState(), new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(60.0));
        world.SetIntent(new Locomotion(TestValues.Mps(5.0), +1, LoadKg.Zero, LoadKg.Kg(25.0)));
        world.Advance(Second.Create(15.0));
        double positionAfterCrossMeters = world.PositionMeters.Meters().ToDisplayDouble();
        Assert.True(world.CreditedSpeedMps.Mps().ToDisplayDouble() < 1.5,
            $"Exhausted stretch transition must not jump to uncapped 5 m/s, got {world.CreditedSpeedMps}.");
        world.Advance(Second.Create(60.0));
        Assert.True(world.PositionMeters.Meters().ToDisplayDouble() >= positionAfterCrossMeters,
            $"Position rubber-banded backward from {positionAfterCrossMeters:0.0} m to {world.PositionMeters}.");
    }

    [Fact]
    public void WorldRefusedLocomotionNearStretchEdgeNeverSpinsOrStrandsPendingTime()
    {
        var route = new Route(new[]
        {
            new Stretch(Meter.Create(10.0), GradePct.Pct(0.0), "road"),
            new Stretch(Meter.Create(100.0), GradePct.Pct(5.0), "dirt"),
        });
        var state = new BodyState();
        var worldState = new WorldState { PositionMeters = Meter.Create(9.9999) };
        var world = new World(route, state, worldState, new WorldClock(HourOfDay.Hours(11.0)), WorldSeconds.Seconds(60.0));
        // 35 kg one-hand carry is refused at 100% arms (HeaviestOneHandCarryKg = 26 kg).
        world.SetIntent(new Locomotion(TestValues.Mps(1.5), +1, LoadKg.Kg(35.0)));
        world.Advance(Second.Create(3600.0));
        Assert.True(world.State.PendingSeconds.Seconds().ToDisplayDouble() < 1.0,
            $"Refused locomotion near stretch edge spun out with {world.State.PendingSeconds} pending.");
        Assert.Equal(3600.0, world.State.ElapsedSeconds.Seconds().ToDisplayDouble(), 2);
    }

    [Fact]
    public void SleepingDropsCarryAndRecoversArms()
    {
        var sleepRoute = FlatRoute(500.0);
        var sleepState = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(85.0) };
        var sleepWorld = new World(sleepRoute, sleepState, new WorldState { HourOfDay = HourOfDay.Hours(22.0) },
            new WorldClock(HourOfDay.Hours(22.0)), WorldSeconds.Seconds(60.0));
        sleepWorld.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Kg(20.0)));

        // Advance 20 real minutes (6.67 world hours at 20x sleep dilation): still asleep, arms already > 95%.
        for (int i = 0; i < 20; i++)
            sleepWorld.Advance(Second.Create(60.0));
        Assert.IsType<SleepingUntil>(sleepWorld.CurrentActivity);
        Assert.True(sleepState.StrengthLevelArmsPct.Percent().ToDisplayDouble() > 95.0,
            $"Sleeping with HandCarryKg > 0 drained arms instead of recovering: {sleepState.StrengthLevelArmsPct}.");

        // Advance past 06:00 wake time: transitions to Idling with carry dropped to zero.
        for (int i = 0; i < 10; i++)
            sleepWorld.Advance(Second.Create(60.0));
        Assert.IsType<Idling>(sleepWorld.CurrentActivity);
        Assert.Equal(LoadKg.Zero, sleepWorld.CurrentActivity.HandCarryKg);
    }

    /// <summary>Whether an instant fell between the 60-second step grid's lines:
    /// evidence that an event cutoff, not the step grid, decided it.</summary>
    private static bool OffStepGrid(WorldSeconds atSeconds)
    {
        double intoSeconds = atSeconds.Seconds().ToDisplayDouble() % 60.0;
        return intoSeconds > 1e-3 && intoSeconds < 60.0 - 1e-3;
    }
}
