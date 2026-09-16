using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// The world: the route underfoot, the step the body is billed in, the events
/// that land between steps, and the reads that never advance anything.
///
/// These tests assert what the world must do — the same world time leaves the
/// same state however a frame delivers it, a boundary is billed at its exact
/// instant, position moves at the pace the body was credited, a refusal bills
/// standing while the clock keeps running — not a captured set of numbers.
/// </summary>
public class WorldTests
{
    private static Route Flat(double Meters) => new(new List<Stretch>
    {
        new(Meter.Create(Meters), GradePct.Pct(0.0), "road"),
    });

    /// <summary>100 m of flat road, then a long 8% rise.</summary>
    private static Route Rise() => new(new List<Stretch>
    {
        new(Meter.Create(100.0), GradePct.Pct(0.0), "road"),
        new(Meter.Create(160.0), GradePct.Pct(8.0), "gravel"),
    });

    private static World Walking(Route Route, double PaceMps = 1.4, int Direction = 1)
    {
        var World = new World(Route);
        World.SetIntent(new Locomotion(TestValues.Mps(PaceMps), Direction,
            LoadKg.Zero));
        return World;
    }

    [Fact]
    public void TheSameWorldTimeLandsTheSameStateHoweverItIsDelivered()
    {
        // Three worlds, the same 600.25 world seconds, delivered in three
        // frame granularities. The step grid belongs to the world, so frames
        // cannot move it: the state must land the same in all three.
        var Coarse = Walking(Flat(10_000.0));
        Coarse.Advance(Second.Create(600.25));

        var HalfSecond = Walking(Flat(10_000.0));
        for (int i = 0; i < 1200; i++) HalfSecond.Advance(Second.Create(0.5));
        HalfSecond.Advance(Second.Create(0.25));

        var QuarterSecond = Walking(Flat(10_000.0));
        for (int i = 0; i < 2401; i++) QuarterSecond.Advance(Second.Create(0.25));

        foreach (World Other in new[] { HalfSecond, QuarterSecond })
        {
            Assert.Equal(Coarse.State.ElapsedSeconds.Value,
                Other.State.ElapsedSeconds.Value, 9);
            Assert.Equal(Coarse.State.PendingSeconds.Value,
                Other.State.PendingSeconds.Value, 9);
            Assert.Equal(Coarse.State.OdometerMeters.Value,
                Other.State.OdometerMeters.Value, 6);
            Assert.Equal(Coarse.Body.State.GlycogenStorePct.Value,
                Other.Body.State.GlycogenStorePct.Value, 9);
            Assert.Equal(Coarse.Body.State.ReserveLegsPct.Value,
                Other.Body.State.ReserveLegsPct.Value, 9);
            Assert.Equal(Coarse.Body.State.StrengthLevelLegsPct.Value,
                Other.Body.State.StrengthLevelLegsPct.Value, 9);
        }
    }

    [Fact]
    public void TheGridIsSixtyWorldSecondsAndTheRestStaysPending()
    {
        World world = Walking(Flat(10_000.0));
        for (int i = 0; i < 90; i++) world.Advance(Second.Create(1.0));

        // One whole step billed, half a step left pending — and the body is
        // credited 1.4 m/s on the flat, so the billed position is a minute of
        // walking while the read projects the pending half minute.
        Assert.Equal(60.0, world.State.ElapsedSeconds.Value, 9);
        Assert.Equal(30.0, world.State.PendingSeconds.Value, 9);
        Assert.Equal(1.4 * 60.0, world.State.PositionMeters.Value, 6);
        Assert.Equal(1.4 * 90.0, world.PositionMeters.Value, 6);
        // The odometer is the distance actually billed, so it stands at the
        // step while the read projects the pending half minute ahead of it.
        Assert.Equal(1.4 * 60.0, world.State.OdometerMeters.Value, 6);
    }

    [Fact]
    public void AnIntentLandsAtTheInstantItIsGiven()
    {
        World world = Walking(Flat(10_000.0));
        for (int i = 0; i < 30; i++) world.Advance(Second.Create(1.0));
        Assert.Equal(0.0, world.State.ElapsedSeconds.Value, 9);

        // The decision bills the frame's own half minute at the old activity
        // before the new one opens — it does not wait for the next step.
        world.SetIntent(new Idling(LoadKg.Zero));
        Assert.Equal(30.0, world.State.ElapsedSeconds.Value, 9);
        Assert.Equal(0.0, world.State.PendingSeconds.Value, 9);
        Assert.Equal(1.4 * 30.0, world.State.PositionMeters.Value, 6);
        Assert.Equal("standing", world.CurrentActivity.Describe());
        Assert.Contains(world.Events, e => e.What == "begins: standing");
    }

    [Fact]
    public void AGradeBoundaryIsBilledAtItsExactInstant()
    {
        World world = Walking(Rise());
        world.Advance(Second.Create(100.0));

        // 100 m at 1.4 m/s is 71.4286 s: neither a whole minute nor a frame
        // multiple, so only a step shortened to land on the event can bill it.
        WorldEvent Change = world.Events
            .Single(e => e.What.StartsWith("the ground becomes"));
        Assert.Equal(100.0 / 1.4, Change.At.Value, 6);
        Assert.Equal("the ground becomes gravel at +8%", Change.What);
    }

    [Fact]
    public void ClimbingTheRiseCostsMoreThanTheSameWalkOnTheFlat()
    {
        World Routed = Walking(Rise());
        World FlatWorld = Walking(Flat(10_000.0));
        Routed.Advance(Second.Create(100.0));
        FlatWorld.Advance(Second.Create(100.0));

        // The same 100 s: 71.4 s of flat and 28.6 s climbing 100 m to 140 m.
        Assert.True(Routed.Body.State.GlycogenStorePct.Value
                < FlatWorld.Body.State.GlycogenStorePct.Value,
            $"climbing burned {Routed.Body.State.GlycogenStorePct.Value:0.0000} " +
            $"against flat {FlatWorld.Body.State.GlycogenStorePct.Value:0.0000}");
        // The boundary is 100 m along: a metre short of it there is one metre
        // of flat left, and the rise's own length beyond it.
        Assert.Equal(1.0, Routed.Route.DistanceToStretchEdge(
            Meter.Create(99.0), 1).Value, 6);
        Assert.Equal(160.0, Routed.Route.DistanceToStretchEdge(
            Meter.Create(100.0), 1).Value, 6);
    }

    [Fact]
    public void PositionMovesAtTheCreditedPaceNotTheAskedOne()
    {
        // 2.4 m/s asked up a 20% grade: the body cannot hold it, so the pace
        // it credits is what moves the survivor, and the odometer must fall
        // short of the pace that was asked for.
        var Route = new Route(new List<Stretch>
        {
            new(Meter.Create(50_000.0), GradePct.Pct(20.0), "gravel"),
        });
        World world = Walking(Route, 2.4);
        for (int i = 0; i < 600; i++) world.Advance(Second.Create(1.0));

        Assert.True(world.CreditedSpeedMps.Value < 2.4,
            $"the climb must cap the pace, credited {world.CreditedSpeedMps.Value}");
        Assert.True(world.State.OdometerMeters.Value > 0.0);
        Assert.True(world.State.OdometerMeters.Value < 2.4 * 600.0,
            $"odometer {world.State.OdometerMeters.Value:0.0} m against the " +
            $"{2.4 * 600.0:0.0} m asked for");
        // One direction, so the odometer and the position are the same figure.
        Assert.Equal(world.State.OdometerMeters.Value,
            world.State.PositionMeters.Value, 6);
    }

    [Fact]
    public void ReadsDoNotAdvanceAnything()
    {
        World world = Walking(Rise());
        world.Advance(Second.Create(95.0));
        string Before = Fingerprint(world);
        for (int i = 0; i < 200; i++)
        {
            _ = world.PositionMeters;
            _ = world.ElevationMeters;
            _ = world.SurfaceName;
            _ = world.DistanceToRouteEndMeters;
            _ = world.HourOfDay;
            _ = world.LastTick;
            _ = world.AtRouteEnd;
            _ = world.CreditedSpeedMps;
        }
        Assert.Equal(Before, Fingerprint(world));
    }

    [Fact]
    public void AnArrivalEndsTheWalkAndTheWorldRestsOn()
    {
        World world = Walking(Flat(100.0));
        world.Advance(Second.Create(200.0));

        Assert.True(world.AtRouteEnd);
        Assert.Equal(100.0, world.State.PositionMeters.Value, 6);
        Assert.True(world.PositionMeters.Value <= 100.0, "a read never runs past the route");
        Assert.Contains(world.Events, e => e.What == "reaches the end of the route");
        Assert.Equal("standing", world.CurrentActivity.Describe());

        // Nothing queued: the world rests on, which bills time and nothing else.
        double Odometer = world.State.OdometerMeters.Value;
        double Elapsed = world.State.ElapsedSeconds.Value;
        world.Advance(Second.Create(600.0));
        Assert.Equal(Odometer, world.State.OdometerMeters.Value, 6);
        Assert.True(world.State.ElapsedSeconds.Value > Elapsed,
            "standing still bills time");
    }

    [Fact]
    public void TheQueueOpensInOrder()
    {
        World world = new(Flat(60.0));
        world.SetIntent(new Locomotion(TestValues.Mps(1.4), 1, LoadKg.Zero));
        world.Enqueue(new Idling(TestValues.Kg(20.0)));
        world.Advance(Second.Create(300.0));

        int Arrival = IndexOf(world, "reaches the end of the route");
        int Next = IndexOf(world, "begins: standing, holding 20 kg");
        Assert.True(Arrival >= 0, "the walk must arrive");
        Assert.True(Next > Arrival,
            $"the queued activity opens after the arrival (arrival {Arrival}, next {Next})");
        Assert.Equal("standing, holding 20 kg", world.CurrentActivity.Describe());
    }

    [Fact]
    public void TheOdometerCountsBothDirections()
    {
        World world = Walking(Flat(1_000.0));
        world.Advance(Second.Create(60.0));
        double On = world.State.OdometerMeters.Value;
        Assert.Equal(1.4 * 60.0, On, 6);

        world.SetIntent(new Locomotion(TestValues.Mps(1.4), -1, LoadKg.Zero));
        world.Advance(Second.Create(60.0));
        Assert.Equal(2.0 * On, world.State.OdometerMeters.Value, 6);
        Assert.Equal(0.0, world.State.PositionMeters.Value, 6);
        Assert.Contains(world.Events, e => e.What == "reaches the end of the route");
    }

    [Fact]
    public void SleepDilatesRealTimeAndWakesOnTheHourExactly()
    {
        var State = new WorldState { HourOfDay = HourOfDay.Hours(23.0) };
        var world = new World(Flat(1_000.0), new BodyState(), State,
            new WorldClock(HourOfDay.Hours(23.0)));
        world.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Zero));

        // Asleep, one real minute is twenty world minutes.
        world.Advance(Second.Create(60.0));
        Assert.Equal(1_200.0, world.State.ElapsedSeconds.Value, 9);

        // Seven world hours later it wakes on 06:00 exactly and rests on.
        for (int i = 0; i < 400
            && !world.Events.Any(e => e.What == "asleep until 06:00 is over"); i++)
            world.Advance(Second.Create(60.0));

        Assert.Contains(world.Events, e => e.What == "asleep until 06:00 is over");
        Assert.Equal(6.0, world.HourOfDay.Value, 6);
        Assert.Equal(6.0, world.State.HourOfDay.Value, 6);
        Assert.Equal(7.0 * 3_600.0, world.State.ElapsedSeconds.Value, 6);
        Assert.Equal("standing", world.CurrentActivity.Describe());
    }

    [Fact]
    public void ARestingEndIsTheBodySOwnState()
    {
        // A rest that ends on the legs' tank, not on the clock: the world
        // must end it when the tank is back, and not before.
        World walk = Walking(Flat(10_000.0), 2.4);
        walk.Advance(Second.Create(600.0));
        double Drained = walk.Body.State.ReserveLegsPct.Value;
        walk.SetIntent(new RestingUntil(GroupKind.Legs, ReserveTankPct.Pct(60.0)));

        for (int i = 0; i < 600
            && walk.CurrentActivity is RestingUntil; i++)
            walk.Advance(Second.Create(60.0));

        Assert.IsNotType<RestingUntil>(walk.CurrentActivity);
        Assert.True(walk.Body.State.ReserveLegsPct.Value >= 60.0,
            $"the rest ended at {walk.Body.State.ReserveLegsPct.Value:0.0}% " +
            $"from {Drained:0.0}%");
        Assert.Contains(walk.Events, e => e.What.Contains("is over"));
    }

    [Fact]
    public void TheFuelStoreEventLandsExactlyOnTheOutOfFuelFloor()
    {
        // A long fast march up a steady grade: the store burns at a rate the
        // piece holds still, so the out-of-fuel floor is one division away and the
        // step is cut there — not at the next grid line. The grade is not
        // flat on purpose: at 2.4 m/s on the flat the burn is 48%/h, which
        // puts the floor on a grid line and the cut would be the grid.
        var Route = new Route(new List<Stretch>
        {
            new(Meter.Create(200_000.0), GradePct.Pct(4.0), "road"),
        });
        World world = Walking(Route, 2.4);
        for (int i = 0; i < 20_000
            && !world.Events.Any(e => e.What.Contains("runs out")); i++)
            world.Advance(Second.Create(10.0));

        WorldEvent OutOfFuel = world.Events
            .First(e => e.What.Contains("runs out"));
        Assert.True(OffGrid(OutOfFuel.At),
            $"the event must land between grid lines, landed at {OutOfFuel.At.Value}s");
        Assert.True(world.Body.State.GlycogenStorePct.Value
                <= Energy.OutOfFuelFloorPct.Value + 0.05,
            $"the store must be at the floor, not past it: " +
            $"{world.Body.State.GlycogenStorePct.Value:0.000} against " +
            $"{Energy.OutOfFuelFloorPct.Value:0.0}");

        // Past the floor the pace shuffles: the turnover is the point.
        world.Advance(Second.Create(60.0));
        Assert.True(world.CreditedSpeedMps.Value < 2.4,
            $"running out of fuel must slow the pace, credited " +
            $"{world.CreditedSpeedMps.Value}");
    }

    [Fact]
    public void TheExhaustionEventLandsExactlyOnTheTankLine()
    {
        // A steep fast march drains the legs at a rate the piece holds still:
        // the tank's line is one division away, and the step is cut there so
        // the exhaustion latch and its pace cap turn over on the instant.
        var Route = new Route(new List<Stretch>
        {
            new(Meter.Create(200_000.0), GradePct.Pct(15.0), "gravel"),
        });
        World world = Walking(Route, 2.4);
        for (int i = 0; i < 20_000
            && !world.Events.Any(e => e.What.Contains("empty mark")); i++)
            world.Advance(Second.Create(10.0));

        WorldEvent Line = world.Events
            .First(e => e.What.Contains("empty mark"));
        Assert.True(OffGrid(Line.At),
            $"the event must land between grid lines, landed at {Line.At.Value}s " +
            $"(the legs are at {world.Body.State.ReserveLegsPct.Value:0.000} " +
            $"against a line of {Energy.ExhaustionEntryPct.Value:0.0})");

        // The tank is floored at its line by its own law, so no amount of
        // overshoot can draw it lower — and the cap is armed from then on.
        Assert.True(world.Body.State.ReserveLegsPct.Value
                >= Energy.ExhaustionEntryPct.Value - 0.05,
            $"the tank cannot be drawn below its line: " +
            $"{world.Body.State.ReserveLegsPct.Value:0.000}");

        // The latch arms the pace cap, and the body paces itself down.
        world.Advance(Second.Create(60.0));
        Assert.True(world.CreditedSpeedMps.Value < 2.4,
            $"the cap must hold the pace down, credited " +
            $"{world.CreditedSpeedMps.Value}");
    }

    /// <summary>Whether an instant fell between the step grid's lines — the
    /// evidence that an event, not the grid, decided it.</summary>
    private static bool OffGrid(WorldSeconds At)
    {
        double Into = At.Value % 60.0;
        return Into > 1e-3 && Into < 60.0 - 1e-3;
    }

    private static int IndexOf(World world, string What)
    {
        for (int i = 0; i < world.Events.Count; i++)
            if (world.Events[i].What == What) return i;
        return -1;
    }

    /// <summary>Every state figure a read could conceivably touch, so a read
    /// that advanced anything would show up.</summary>
    private static string Fingerprint(World world) => string.Format(
        CultureInfo.InvariantCulture,
        "{0:0.000000000}|{1:0.000000000}|{2:0.000000000}|{3:0.000000000}|" +
        "{4:0.000000000}|{5:0.000000000}|{6:0.000000000}|{7:0.000000000}",
        world.State.ElapsedSeconds.Value, world.State.PendingSeconds.Value,
        world.State.PositionMeters.Value, world.State.OdometerMeters.Value,
        world.State.HourOfDay.Value, world.Body.State.GlycogenStorePct.Value,
        world.Body.State.ReserveLegsPct.Value, world.Body.State.EimdPct.Value);
}
