using System.Collections.Generic;
using MikeSurvival.Model;
using MikeSurvival.WalkSim;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// The dev walk's read model: it must say what the world and the body say,
/// put the effort's watts where the act the world billed puts them, show the
/// ground the route has underfoot, and surface a refusal. It is a read, so it
/// is rebuilt per frame and never advances the world.
/// </summary>
public class WorldReadoutTests
{
    private static Route flatRoute(double meters) => new(new List<Stretch>
    {
        new(Meter.Create(meters), GradePct.Pct(0.0), "road"),
    });

    private static Route Rise() => new(new List<Stretch>
    {
        new(Meter.Create(100.0), GradePct.Pct(0.0), "road"),
        new(Meter.Create(400.0), GradePct.Pct(8.0), "gravel"),
    });

    private static LoadKg Can => LoadKg.From(Kilogram.Create(20.0));

    private static World walkingWorld(Route route, double paceMps = 1.4,
        LoadKg? carryKg = null)
    {
        var world = new World(route);
        world.SetIntent(new Locomotion(TestValues.Mps(paceMps), 1,
            carryKg ?? LoadKg.Zero));
        return world;
    }

    [Fact]
    public void TheReadoutSaysWhatTheWorldAndTheBodySay()
    {
        World world = walkingWorld(Rise());
        world.Advance(Second.Create(120.0));
        WorldReadout readout = WorldReadout.Read(world, LoadKg.Zero);

        Assert.Equal(world.PositionMeters.Value, readout.PositionMeters, 6);
        Assert.Equal(world.ElevationMeters.Value, readout.ElevationMeters, 6);
        Assert.Equal(world.SurfaceName, readout.SurfaceName);
        Assert.Equal(world.CreditedSpeedMps.Value * 3.6, readout.CreditedPaceKmh, 6);
        Assert.Equal(world.HourOfDay.Value, ParseClock(readout.ClockTime), 6);
        Assert.Equal(world.Body.State.GlycogenStorePct.Value,
            readout.GlycogenPct, 6);
        Assert.Equal(world.Body.State.ReserveLegsPct.Value, readout.LegsPct, 6);
        Assert.Equal(world.Body.State.StrengthLevelLegsPct.Value,
            readout.LegsStrengthPct, 6);
        Assert.Equal(world.CurrentActivity.Describe(), readout.CurrentActivityText);
        Assert.Equal(world.RefusalReason, readout.RefusalReason);
    }

    [Fact]
    public void TheReadoutChangesNothing()
    {
        World world = walkingWorld(Rise());
        world.Advance(Second.Create(90.0));
        double elapsedSec = world.State.ElapsedSeconds.Value;
        double positionMeters = world.State.PositionMeters.Value;
        double glycogenPct = world.Body.State.GlycogenStorePct.Value;
        for (int i = 0; i < 50; i++) WorldReadout.Read(world, Can);
        Assert.Equal(elapsedSec, world.State.ElapsedSeconds.Value, 9);
        Assert.Equal(positionMeters, world.State.PositionMeters.Value, 9);
        Assert.Equal(glycogenPct, world.Body.State.GlycogenStorePct.Value, 9);
    }

    [Fact]
    public void TheLoadsSplitByTheActTheWorldBilled()
    {
        // The same walk, with and without the 20 kg one-hand can: carrying
        // bills the carry on the arms, so the arms' share of the effort must
        // be larger, and the legs still carry the walking.
        World free = walkingWorld(flatRoute(5_000.0));
        World loaded = walkingWorld(flatRoute(5_000.0), 1.4, Can);
        free.Advance(Second.Create(120.0));
        loaded.Advance(Second.Create(120.0));
        WorldReadout freeRead = WorldReadout.Read(free, LoadKg.Zero);
        WorldReadout loadedRead = WorldReadout.Read(loaded, Can);

        Assert.True(loadedRead.ArmsWatts > freeRead.ArmsWatts,
            $"carrying put {loadedRead.ArmsWatts:0.#} W on the arms against " +
            $"{freeRead.ArmsWatts:0.#} W free");
        Assert.True(loadedRead.LegsWatts > 0.0, "walking still bills the legs");
        Assert.True(loadedRead.Carrying);
        Assert.False(freeRead.Carrying);
    }

    [Fact]
    public void TheGroundUnderfootIsTheRouteS()
    {
        World world = walkingWorld(Rise());
        // 100 m is the boundary, 130 m is 30 m up the 8% rise.
        world.Advance(Second.Create(100.0));
        WorldReadout onRise = WorldReadout.Read(world,
            LoadKg.Zero);
        Assert.True(onRise.PositionMeters > 100.0,
            $"expected to be past the boundary, at {onRise.PositionMeters:0} m");
        Assert.Equal("gravel", onRise.SurfaceName);
        Assert.Equal(8.0, onRise.LiveGradePct, 6);

        // Walking back down the same ground bills the grade the other way.
        world.SetIntent(new Locomotion(TestValues.Mps(1.4), -1, LoadKg.Zero));
        world.Advance(Second.Create(30.0));
        WorldReadout back = WorldReadout.Read(world, LoadKg.Zero);
        Assert.Equal(-8.0, back.LiveGradePct, 6);
    }

    [Fact]
    public void ARefusalShowsUpInTheReadout()
    {
        // A body whose legs have no strength left cannot take the steep
        // row at all: the act is refused at initiation, the world bills
        // standing, and the readout must carry the reason while the clock
        // keeps running.
        var steepRoute = new Route(new List<Stretch>
        {
            new(Meter.Create(50_000.0), GradePct.Pct(20.0), "gravel"),
        });
        var bodyState = new BodyState();
        foreach (StrengthPool pool in new[]
        {
            StrengthPool.Fast, StrengthPool.Middle, StrengthPool.Slow,
        })
            bodyState.SetStrengthPoolPct(GroupKind.Legs, pool, PctPoints.Zero);
        bodyState.StrengthPctOf(GroupKind.Legs, StrengthPct.Pct(0.0));
        var world = new World(steepRoute, bodyState, new WorldState(),
            new WorldClock(HourOfDay.Hours(6.0)));
        world.SetIntent(new Locomotion(TestValues.Mps(1.4), 1, LoadKg.Zero));

        world.Advance(Second.Create(180.0));
        Assert.True(world.RefusalReason.Length > 0,
            "a legless body cannot take the steep row");
        Assert.Contains("not strong enough yet", world.RefusalReason);
        Assert.Equal(180.0, world.State.ElapsedSeconds.Value, 6);
        Assert.Equal(0.0, world.State.OdometerMeters.Value, 6);

        WorldReadout readout = WorldReadout.Read(world, LoadKg.Zero);
        Assert.Equal(world.RefusalReason, readout.RefusalReason);
    }

    /// <summary>The "HH:MM" clock label as hours, for comparing with the
    /// world's own phase.</summary>
    private static double ParseClock(string clock)
    {
        string[] parts = clock.Split(':');
        return double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture)
            + double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) / 60.0;
    }
}
