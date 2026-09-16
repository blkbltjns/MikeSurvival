using MikeSurvival.BodyBench;
using MikeSurvival.Model;

namespace MikeSurvival.Bench.Tests;

/// <summary>Snapshots and forks: a snapshot restores exactly (world-frozen,
/// like the model's own persistence), and a fork leaves the past frozen while
/// the clone runs on.</summary>
public class SnapshotTests
{
    private static Executor CreateStatefulExecutor(string Tag)
    {
        var Executor = BenchTestBase.NewExecutor(Tag);
        Executor.Execute("reset");
        Executor.Execute("pack 16");
        Executor.Execute("march 6.48");
        Executor.Execute("tick 1min");
        Executor.Execute("ff 2h");
        Executor.Execute("set glycogen 50");
        Executor.Execute("set legs 40");
        Executor.Execute("set eimd 4");
        Executor.Execute("set strength arms 80");
        return Executor;
    }

    [Fact]
    public void ASnapshotRestoresExactly()
    {
        var Executor = CreateStatefulExecutor("snap-rt");
        Report Snapped = Executor.Execute("snap before-lunch");
        Assert.False(Snapped.Error);

        var Fields = Snapshots.Capture(Executor.Session);
        var Fresh = new BenchSession();
        Snapshots.Restore(Fresh, Fields);

        Assert.Equal(
            string.Join(";", Executor.Session.Body.ToDictionary()
                .Select(P => $"{P.Key}={P.Value}")),
            string.Join(";", Fresh.Body.ToDictionary()
                .Select(P => $"{P.Key}={P.Value}")));
        Assert.Equal(Executor.Session.Clock.HourOfDay.Value, Fresh.Clock.HourOfDay.Value, 9);
        Assert.Equal(Executor.Session.DistanceKmTotal,
            Fresh.DistanceKmTotal, 9);
        Assert.Equal(Executor.Session.ElapsedHours, Fresh.ElapsedHours, 9);
        Assert.Equal(Executor.Session.Intent.PackKg, Fresh.Intent.PackKg, 9);
        Assert.Equal(Executor.Session.Intent.UseMarchAct,
            Fresh.Intent.UseMarchAct);
        Assert.Equal(Executor.Session.TickSec, Fresh.TickSec, 9);
    }

    [Fact]
    public void ASnapshotFileRoundTrips()
    {
        var Executor = CreateStatefulExecutor("snap-file");
        Executor.Execute("snap on-file");
        string File = Path.Combine(Executor.ArtifactsDirectory, "snaps",
            "on-file.txt");
        Assert.True(System.IO.File.Exists(File));

        var Loaded = Snapshots.LoadFile(File);
        var Fresh = new BenchSession();
        Snapshots.Restore(Fresh, Loaded);
        var Direct = new BenchSession();
        Snapshots.Restore(Direct, Snapshots.Capture(Executor.Session));

        Assert.Equal(
            string.Join(";", Direct.Body.ToDictionary()
                .Select(P => $"{P.Key}={P.Value}")),
            string.Join(";", Fresh.Body.ToDictionary()
                .Select(P => $"{P.Key}={P.Value}")));
    }

    [Fact]
    public void ALoadedSnapshotContinuesWhereItLeft()
    {
        // Restore and keep marching: the loaded session is the same run, not
        // a fresh start: the clock, the totals, and the intent all continue.
        var Executor = CreateStatefulExecutor("snap-load");
        Executor.Execute("snap mid");
        Executor.Execute("reset");

        Report Loaded = Executor.Execute("load mid");
        Assert.False(Loaded.Error);
        Assert.Equal("08:00",
            PlainWords.FormatClockTime(Executor.Session.Clock.HourOfDay));
        Assert.Equal(2.0, Executor.Session.ElapsedHours, 6);

        Executor.Execute("ff 1h");
        Assert.InRange(Executor.Session.DistanceKmTotal, 18.5, 20.5);
    }

    [Fact]
    public void ForkIsolationMarchingInOneSessionLeavesTheOtherFrozen()
    {
        var Executor = CreateStatefulExecutor("fork-iso");
        Executor.Execute("snap pre-fork");
        double ForkGlycogen = Executor.Session.Body.GlycogenStorePct.Value;
        Executor.Execute("fork pre-fork as b");
        Assert.Equal("b", Executor.ActiveName);

        // Back to the original; march on. The clone must not move.
        Executor.Execute("use main");
        Executor.Execute("ff 2h");
        Assert.True(Executor.Session.Body.GlycogenStorePct.Value < ForkGlycogen,
            "the original session must keep marching past the fork.");

        BenchSession Clone = Executor.Sessions["b"];
        Assert.Equal(ForkGlycogen, Clone.Body.GlycogenStorePct.Value, 9);

        // Now run the clone; both move, each on its own history. The clone
        // continues the snapshot's timeline: it was taken at 2 h, so its
        // history runs on from there.
        Executor.Execute("use b");
        Executor.Execute("ff 1h");
        Assert.True(Executor.Session.Body.GlycogenStorePct.Value < ForkGlycogen,
            "the clone must run on from the fork under its own steam.");
        Assert.Equal(3.0, Clone.History[^1].ElapsedHours, 6);
        Assert.Equal(4.0,
            Executor.Sessions["main"].History[^1].ElapsedHours, 6);
    }

    [Fact]
    public void ASnapshotWithTheOldIntentKeysStillRestores()
    {
        // Snapshots written before the bench. prefix carried intent. keys;
        // those files must still load.
        var Executor = CreateStatefulExecutor("snap-oldkeys");
        var Fields = Snapshots.Capture(Executor.Session);
        var Old = new SortedDictionary<string, string>();
        foreach (var Pair in Fields)
            Old[Pair.Key.StartsWith("bench.", StringComparison.Ordinal)
                ? "intent." + Pair.Key["bench.".Length..] : Pair.Key] =
                Pair.Value;
        var Fresh = new BenchSession();
        Snapshots.Restore(Fresh, Old);

        Assert.Equal(Executor.Session.Intent.PackKg, Fresh.Intent.PackKg, 9);
        Assert.Equal(Executor.Session.Intent.UseMarchAct,
            Fresh.Intent.UseMarchAct);
        Assert.Equal(Executor.Session.Clock.HourOfDay.Value,
            Fresh.Clock.HourOfDay.Value, 9);
        Assert.Equal(Executor.Session.ElapsedHours, Fresh.ElapsedHours, 9);
    }

    [Fact]
    public void ResetGivesAFreshBodyAndZeroedTotals()
    {
        var Executor = CreateStatefulExecutor("reset");
        Executor.Execute("reset");
        Assert.Equal(100.0, Executor.Session.Body.GlycogenStorePct.Value, 9);
        Assert.Equal(0.0, Executor.Session.Body.EimdPct.Value, 9);
        Assert.Equal(100.0, Executor.Session.Body.ReserveLegsPct.Value, 9);
        Assert.Equal(100.0, Executor.Session.Body.StrengthLevelLegsPct.Value, 9);
        Assert.Equal(6.0, Executor.Session.Clock.HourOfDay.Value, 9);
        Assert.Equal(0.0, Executor.Session.DistanceKmTotal, 9);
        Assert.Equal(0.0, Executor.Session.ElapsedHours, 9);
        Assert.Equal(1, Executor.Session.Day);
    }
}
