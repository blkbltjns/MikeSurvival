using MikeSurvival.BodyBench;

namespace MikeSurvival.Bench.Tests;

/// <summary>Compare and A/B: two sessions side by side on the shared
/// 15-minute grid, deterministic to the digit, and refusing sessions that
/// stepped at different ticks.</summary>
public class CompareTests
{
    private static (Executor A, Executor B) TwoSessions(string Tag,
        string TickA = "tick 1min", string TickB = "tick 1min")
    {
        var A = BenchTestBase.NewExecutor($"{Tag}-a");
        A.Execute("reset");
        A.Execute("pack 16");
        A.Execute("march 6.48");
        A.Execute(TickA);
        A.Execute("ff 2h");

        var B = BenchTestBase.NewExecutor($"{Tag}-b");
        B.Execute("reset");
        B.Execute("pack 16");
        B.Execute("march 6.48");
        B.Execute(TickB);
        B.Execute("ff 2h");
        return (A, B);
    }

    [Fact]
    public void SameScriptsTwiceGiveIdenticalDeltas()
    {
        // Determinism: the same two runs compared twice must print the same
        // table and the same closing delta, to the digit.
        (Executor A, Executor B) = TwoSessions("cmp-det");
        (List<string> Lines1, string Summary1) = Compare.Run(A.Session,
            B.Session);
        (List<string> Lines2, string Summary2) = Compare.Run(A.Session,
            B.Session);
        Assert.Equal(Lines1, Lines2);
        Assert.Equal(Summary1, Summary2);

        (Executor A2, Executor B2) = TwoSessions("cmp-det2");
        (List<string> Lines3, string Summary3) = Compare.Run(A2.Session,
            B2.Session);
        Assert.Equal(Lines1, Lines3);
        Assert.Equal(Summary1, Summary3);
    }

    [Fact]
    public void TheGridSamplesEveryFifteenMinutes()
    {
        (Executor A, Executor B) = TwoSessions("cmp-grid");
        (List<string> Lines, string Summary) = Compare.Run(A.Session,
            B.Session);
        // 2 h shared, 0.25 h grid: 8 grid rows plus the header. The grid runs
        // 06:15 to 08:00; the summary comes back separately.
        Assert.Equal(9, Lines.Count);
        Assert.Equal("07:45",
            Lines[^2].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]);
        Assert.StartsWith("08:00",
            Lines[^1].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]);
        Assert.Contains("after 2.0 h of world time", Summary);
        Assert.Contains("legs strength", Summary);
    }

    [Fact]
    public void AMismatchedTickIsRefused()
    {
        (Executor A, Executor B) = TwoSessions("cmp-tick",
            TickA: "tick 1s", TickB: "tick 1min");
        Assert.NotNull(Compare.ExplainTickMismatch(A.Session, B.Session));

        // Through the command layer, the refusal is a plain error line.
        var Executor = BenchTestBase.NewExecutor("cmp-tick-cmd");
        Executor.Execute($"snap s");
        Executor.Execute("fork s as b");
        Executor.Execute("tick 1s");
        Executor.Execute("use b");
        Executor.Execute("tick 1min");
        Report Compared = Executor.Execute("compare main b");
        Assert.True(Compared.Error);
        Assert.Contains("different ticks", Compared.Lines[0]);
    }

    [Fact]
    public void AChoiceSandTerrainShowsInTheDelta()
    {
        // The comparison's purpose: one input changes, the delta says what
        // it cost. Sand at the same march pace costs distance and fuel.
        var Road = BenchTestBase.NewExecutor("cmp-sand-a");
        Road.Execute("reset");
        Road.Execute("pack 16");
        Road.Execute("march 6.48");
        Road.Execute("tick 1min");
        Road.Execute("ff 2h");

        var Sand = BenchTestBase.NewExecutor("cmp-sand-b");
        Sand.Execute("reset");
        Sand.Execute("pack 16");
        Sand.Execute("terrain sand");
        Sand.Execute("march 6.48");
        Sand.Execute("tick 1min");
        Sand.Execute("ff 2h");

        (List<string> Lines, string Summary) = Compare.Run(Road.Session,
            Sand.Session);
        Assert.Contains("km", Summary);
        double RoadKm = Road.Session.DistanceKmTotal;
        double SandKm = Sand.Session.DistanceKmTotal;
        Assert.True(SandKm < RoadKm - 1.0,
            $"sand covered {SandKm:0.0} km against the road's {RoadKm:0.0} " +
            "at the same pace — the delta must show the cost.");
    }
}
