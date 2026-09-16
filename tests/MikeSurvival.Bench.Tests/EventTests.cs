using MikeSurvival.BodyBench;

namespace MikeSurvival.Bench.Tests;

/// <summary>The act log's derivation: the 2% latch fires once, the 10%
/// release fires, the cap clears on stopping, the out of fuel fires at the 20%
/// floor, the cross-group penalty arms, and a jump refuses with its reason —
/// each from public reads, each exactly once.</summary>
public class EventTests
{
    private static List<string> EventTexts(Executor Executor)
        => Executor.Session.Events.Select(E => E.Text).ToList();

    private static Executor DrainedExecutor(string Tag)
    {
        // A fast walk up an 8% rise: one world-clock minute spends most of
        // the legs' tank and crosses the 2% floor — the walk playground's
        // own drain case.
        var Executor = BenchTestBase.NewExecutor(Tag);
        Executor.Execute("reset");
        Executor.Execute("pack 16");
        Executor.Execute("grade 8");
        Executor.Execute("walk 8.64");
        Executor.Execute("tick 1min");
        Executor.Execute("ff 30m");
        return Executor;
    }

    [Fact]
    public void TheTwoPercentEmptyMarkFiresExactlyOnce()
    {
        var Executor = DrainedExecutor("event-latch");
        var Latches = EventTexts(Executor)
            .Where(T => T.Contains("crossed the 2%")).ToList();
        Assert.Single(Latches);
        Assert.Contains("legs'", Latches[0]);
        Assert.Contains("worn out", Latches[0]);
    }

    [Fact]
    public void TiredLegsHoldTheOtherGroupsWithACountdown()
    {
        var Executor = DrainedExecutor("event-coupling");
        var Armed = EventTexts(Executor)
            .Where(T => T.Contains("holding the other groups back")).ToList();
        Assert.Single(Armed);
        Assert.Contains("15 min", Armed[0]);
        Assert.Contains("arms", Armed[0]);
    }

    [Fact]
    public void TheHeldPaceCapLiftsOnStoppingAndRecoveryPastTen()
    {
        var Executor = DrainedExecutor("event-release");

        // Stop: the held pace cap clears on the first standing tick.
        Executor.Execute("stand");
        Executor.Execute("ff 2m");
        var Clears = EventTexts(Executor)
            .Where(T => T.Contains("the held pace cap lifts")).ToList();
        Assert.Single(Clears);

        // Keep standing: the tank refills past 10% and the flag lifts.
        Executor.Execute("ff 28m");
        var Releases = EventTexts(Executor)
            .Where(T => T.Contains("carry pace again")).ToList();
        Assert.Single(Releases);
        Assert.Contains("recovered past 10%", Releases[0]);
        Assert.False(Executor.Session.Body.ExhaustedOf(MikeSurvival.Model.GroupKind.Legs));
    }

    [Fact]
    public void RunningOutOfFuelFiresAtTheTwentyPercentFloor()
    {
        // Starving keeps the fall monotonic: fed, the refuel and the burn
        // wrestle at the floor and the crossing can repeat — a real boundary
        // cycle the log would honestly report. One clean crossing is what
        // this asserts.
        var Executor = BenchTestBase.NewExecutor("event-out-of-fuel");
        Executor.Execute("reset");
        Executor.Execute("pack 16");
        Executor.Execute("march 6.48");
        Executor.Execute("set glycogen 21");
        Executor.Execute("starve");
        Executor.Execute("tick 1min");
        Executor.Execute("ff 30m");

        var OutOfFuelEvents = EventTexts(Executor)
            .Where(T => T.Contains("out of fuel")).ToList();
        Assert.Single(OutOfFuelEvents);
        Assert.Contains("20% floor", OutOfFuelEvents[0]);
        Assert.True(Executor.Session.Body.GlycogenStorePct.Value <= 20.0);
        // And the credited pace is the slow walk, not the march asked for.
        Assert.True(Executor.Session.History[^1].SpeedKmh < 6.48 * 0.5,
            "running out of fuel must slow the pace.");
    }

    [Fact]
    public void AJumpRefusesWithItsReasonAndAFreshJumpLands()
    {
        // One tick of the uphill drain leaves the legs exhausted; the jump
        // refuses with the reason while the flag is still up.
        var Drained = BenchTestBase.NewExecutor("event-jump-no");
        Drained.Execute("reset");
        Drained.Execute("pack 16");
        Drained.Execute("grade 8");
        Drained.Execute("walk 8.64");
        Drained.Execute("tick 1min");
        // Two ticks: the first drains the tank past the 2% floor, the second
        // ticks the exhaustion gate over it.
        Drained.Execute("ff 2m");
        Assert.True(Drained.Session.Body.ExhaustedOf(MikeSurvival.Model.GroupKind.Legs),
            "the drain tick must leave the legs exhausted for the refusal.");
        Report Refused = Drained.Execute("jump");
        Assert.True(Refused.Error);
        Assert.StartsWith("no jump", Refused.Lines[0]);

        var Fresh = BenchTestBase.NewExecutor("event-jump-yes");
        Fresh.Execute("reset");
        Report Jumped = Fresh.Execute("jump");
        Assert.False(Jumped.Error);
        // The fresh body's legs sit full at 100; the jump takes 5.
        Assert.Equal(95.0, Fresh.Session.Body.ReserveLegsPct.Value, 6);
    }

    [Fact]
    public void ADescentsDamageBuildsAndIsSaid()
    {
        var Executor = BenchTestBase.NewExecutor("event-descent");
        Executor.Execute("reset");
        Executor.Execute("pack 20");
        Executor.Execute("down 15");
        Executor.Execute("walk 3.6");
        Executor.Execute("tick 1min");
        Executor.Execute("ff 2h");

        var Damage = EventTexts(Executor)
            .Where(T => T.Contains("muscle damage building")).ToList();
        Assert.NotEmpty(Damage);
        Assert.True(Executor.Session.Body.EimdPct.Value > 3.0,
            $"eimd at {Executor.Session.Body.EimdPct.Value:0.0} after two downhill " +
            "hours — the accrual must show.");
    }

    [Fact]
    public void EventsStampTheirClockLabel()
    {
        var Executor = DrainedExecutor("event-stamp");
        Assert.All(Executor.Session.Events, E =>
            Assert.Matches(@"^\d\d:\d\d$", E.TimeLabel));
    }
}
