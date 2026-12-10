namespace MikeSurvival.Model.Tests;

/// <summary>
/// The world: step-grid delivery invariance, exact boundary and event landing,
/// and sleep time dilation.
/// </summary>
public class WorldTests
{
    private static Route flatRoute(double meters) => new(new List<Stretch>
    {
        new(Meter.Create(meters), GradePct.Pct(0.0), "road"),
    });

    /// <summary>100 m of flat road, then a long 8% rise.</summary>
    private static Route Rise() => new(new List<Stretch>
    {
        new(Meter.Create(100.0), GradePct.Pct(0.0), "road"),
        new(Meter.Create(160.0), GradePct.Pct(8.0), "gravel"),
    });

    private static World walkingWorld(Route route, double paceMps = 1.4, int direction = 1)
    {
        var world = new World(route);
        world.SetIntent(new Locomotion(TestValues.Mps(paceMps), direction,
            LoadKg.Zero));
        return world;
    }

    [Fact]
    public void TheSameWorldTimeLandsTheSameStateHoweverItIsDelivered()
    {
        // Three worlds, the same 600.25 world seconds, delivered in three
        // frame granularities. The step grid belongs to the world, so frames
        // cannot move it: the state must land the same in all three.
        var coarseWorld = walkingWorld(flatRoute(10_000.0));
        coarseWorld.Advance(Second.Create(600.25));

        var halfSecondWorld = walkingWorld(flatRoute(10_000.0));
        for (int i = 0; i < 1200; i++) halfSecondWorld.Advance(Second.Create(0.5));
        halfSecondWorld.Advance(Second.Create(0.25));

        var quarterSecondWorld = walkingWorld(flatRoute(10_000.0));
        for (int i = 0; i < 2401; i++) quarterSecondWorld.Advance(Second.Create(0.25));

        foreach (World other in new[] { halfSecondWorld, quarterSecondWorld })
        {
            Assert.Equal(Num(coarseWorld.State.ElapsedSeconds),
                Num(other.State.ElapsedSeconds), 9);
            Assert.Equal(Num(coarseWorld.State.PendingSeconds),
                Num(other.State.PendingSeconds), 9);
            Assert.Equal(Num(coarseWorld.State.OdometerMeters),
                Num(other.State.OdometerMeters), 6);
            Assert.Equal(Num(coarseWorld.Body.State.GlycogenStorePct),
                Num(other.Body.State.GlycogenStorePct), 9);
            Assert.Equal(Num(coarseWorld.Body.State.ReserveLegsPct),
                Num(other.Body.State.ReserveLegsPct), 9);
            Assert.Equal(Num(coarseWorld.Body.State.StrengthLevelLegsPct),
                Num(other.Body.State.StrengthLevelLegsPct), 9);
        }
    }

    [Fact]
    public void AGradeBoundaryIsAdvancedAtItsExactInstant()
    {
        World world = walkingWorld(Rise());
        world.Advance(Second.Create(100.0));

        // 100 m at 1.4 m/s is 71.4286 s: neither a whole minute nor a frame
        // multiple, so only a step shortened to land on the event can advance it.
        WorldEvent changeEvent = world.Events
            .Single(e => e.What.StartsWith("the ground becomes", System.StringComparison.Ordinal));
        Assert.Equal(100.0 / 1.4, Num(changeEvent.At), 6);
        Assert.Equal("the ground becomes gravel at +8%", changeEvent.What);
    }

    [Fact]
    public void SleepDilatesRealTimeAndWakesOnTheHourExactly()
    {
        var state = new WorldState { HourOfDay = HourOfDay.Hours(23.0) };
        var world = new World(flatRoute(1_000.0), new BodyState(), state,
            new WorldClock(HourOfDay.Hours(23.0)));
        world.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Zero));

        // Asleep, one real minute is twenty world minutes.
        world.Advance(Second.Create(60.0));
        Assert.Equal(1_200.0, Num(world.State.ElapsedSeconds), 9);

        // Seven world hours later it wakes on 06:00 exactly and rests on.
        for (int i = 0; i < 400
            && !world.Events.Any(e => e.What == "asleep until 06:00 is over"); i++)
            world.Advance(Second.Create(60.0));

        Assert.Contains(world.Events, e => e.What == "asleep until 06:00 is over");
        Assert.Equal(6.0, Num(world.HourOfDay), 6);
        Assert.Equal(6.0, Num(world.State.HourOfDay), 6);
        Assert.Equal(7.0 * 3_600.0, Num(world.State.ElapsedSeconds), 6);
        Assert.Equal("standing", world.CurrentActivity.Describe());
    }

    [Fact]
    public void TheFuelStoreEventLandsExactlyOnTheOutOfFuelFloor()
    {
        // A long fast march up a steady grade: the store burns at a rate the
        // piece holds still, so the out-of-fuel floor is one division away and the
        // step is cut there, not at the next grid line. The grade is not
        // flat on purpose: at 2.4 m/s on the flat the burn is 48%/h, which
        // puts the floor on a grid line and the cut would be the grid.
        var route = new Route(new List<Stretch>
        {
            new(Meter.Create(200_000.0), GradePct.Pct(4.0), "road"),
        });
        World world = walkingWorld(route, 2.4);
        for (int i = 0; i < 20_000
            && !world.Events.Any(e => e.What.Contains("runs out")); i++)
            world.Advance(Second.Create(10.0));

        WorldEvent outOfFuelEvent = world.Events
            .First(e => e.What.Contains("runs out"));
        Assert.True(OffStepGrid(outOfFuelEvent.At),
            $"the event must land between grid lines, landed at {Num(outOfFuelEvent.At)}s");
        Assert.True(Num(world.Body.State.GlycogenStorePct)
                <= Num(Energy.OutOfFuelFloorPct) + 0.05,
            $"the store must be at the floor, not past it: " +
            $"{Num(world.Body.State.GlycogenStorePct):0.000} against " +
            $"{Num(Energy.OutOfFuelFloorPct):0.0}");

        // Past the floor the pace shuffles: the turnover is the point.
        world.Advance(Second.Create(60.0));
        Assert.True(Num(world.CreditedSpeedMps) < 2.4,
            $"running out of fuel must slow the pace, credited " +
            $"{Num(world.CreditedSpeedMps)}");
    }

    [Fact]
    public void TheExhaustionEventLandsExactlyOnTheTankLine()
    {
        // A steep fast march drains the legs at a rate the piece holds still:
        // the tank's line is one division away, and the step is cut there so
        // the exhaustion latch and its pace cap turn over on the instant.
        var route = new Route(new List<Stretch>
        {
            new(Meter.Create(200_000.0), GradePct.Pct(15.0), "gravel"),
        });
        World world = walkingWorld(route, 2.4);
        for (int i = 0; i < 20_000
            && !world.Events.Any(e => e.What.Contains("empty mark")); i++)
            world.Advance(Second.Create(10.0));

        WorldEvent lineEvent = world.Events
            .First(e => e.What.Contains("empty mark"));
        Assert.True(OffStepGrid(lineEvent.At),
            $"the event must land between grid lines, landed at {Num(lineEvent.At)}s " +
            $"(the legs are at {Num(world.Body.State.ReserveLegsPct):0.000} " +
            $"against a line of {Num(Energy.ExhaustionEntryPct):0.0})");

        // The tank is floored at its line by its own law, so no amount of
        // overshoot can draw it lower, and the cap is armed from then on.
        Assert.True(Num(world.Body.State.ReserveLegsPct)
                >= Num(Energy.ExhaustionEntryPct) - 0.05,
            $"the tank cannot be drawn below its line: " +
            $"{Num(world.Body.State.ReserveLegsPct):0.000}");

        // The latch arms the pace cap, and the body paces itself down.
        world.Advance(Second.Create(60.0));
        Assert.True(Num(world.CreditedSpeedMps) < 2.4,
            $"the cap must hold the pace down, credited " +
            $"{Num(world.CreditedSpeedMps)}");
    }

    /// <summary>Whether an instant fell between the step grid's lines: the
    /// evidence that an event, not the grid, decided it.</summary>
    private static bool OffStepGrid(WorldSeconds at)
    {
        double into = Num(at) % 60.0;
        return into > 1e-3 && into < 60.0 - 1e-3;
    }
}
