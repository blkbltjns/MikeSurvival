using System.Globalization;
using MikeSurvival.BodyBench;
using MikeSurvival.Model;

namespace MikeSurvival.Bench.Tests;

/// <summary>The exports and the watch: the timeline and diary table formats,
/// the note that rides into the diary while provably touching nothing, and
/// the watch rows on their grid.</summary>
public class ExportTests
{
    private const string TimelineHeader =
        "| Time | Doing | km/h | Glycogen% | Refill cap % | Muscle damage % | " +
        "Legs % | Legs W of limit | Arms % | Arms W of limit | " +
        "Back % | Back W of limit | Strength % | Held back |";
    private const string DiaryHeader =
        "| Time | Terrain | Load | Pace | Distance | Food | Legs |";

    private static Executor MarchingExecutor(string Tag)
    {
        var Executor = BenchTestBase.NewExecutor(Tag);
        Executor.Execute("reset");
        Executor.Execute("pack 16");
        Executor.Execute("march 6.48");
        Executor.Execute("tick 1min");
        return Executor;
    }

    private static string ReadExport(Executor Executor, string Name)
        => File.ReadAllText(Path.Combine(Executor.ArtifactsDir, $"{Name}.md"));

    private static string[] ExportLines(string Text)
        => Text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

    [Fact]
    public void TheTimelineExportUsesTheExistingTableFormat()
    {
        var Executor = MarchingExecutor("export-timeline");
        Executor.Execute("ff 4h");
        Report Exported = Executor.Execute("export timeline bench-smoke");
        Assert.False(Exported.Error);
        Assert.NotNull(Exported.Path);
        Assert.True(File.Exists(Exported.Path));

        string Text = ReadExport(Executor, "bench-smoke");
        string[] Lines = ExportLines(Text);
        Assert.Contains(TimelineHeader, Lines);
        // The 4-hour march row: the timeline's own 10:00 figures — 6.5 km/h
        // credited, the legs at 505 W against their 819 W limit, strength
        // 70.4 from the march's demand.
        string FirstRow = Lines.First(L =>
            L.StartsWith("| 06:00–10:00", StringComparison.Ordinal));
        Assert.Contains("| marching |", FirstRow);
        Assert.Contains(" 6.5 |", FirstRow);
        Assert.Contains("505/819", FirstRow);
        Assert.Contains(" 70.4 |", FirstRow);
        Assert.Contains(" 33.6 |", FirstRow);
    }

    [Fact]
    public void TheDiaryExportUsesTheExistingTableFormat()
    {
        var Executor = MarchingExecutor("export-diary");
        Executor.Execute("note breakfast 700 kcal");
        Executor.Execute("ff 1h");
        Executor.Execute("export diary training-day");
        string Text = ReadExport(Executor, "training-day");
        string[] Lines = ExportLines(Text);
        Assert.Contains(DiaryHeader, Lines);
        string Row = Lines.First(L => L.StartsWith("| 06:00", StringComparison.Ordinal));
        Assert.Contains("breakfast 700 kcal", Row);
        Assert.Contains("16 kg", Row);
        Assert.Contains("6.5 km/h", Row);
    }

    [Fact]
    public void ANoteProducesDiaryTextAndProvablyNoModelChange()
    {
        var Executor = MarchingExecutor("note-no-effect");
        var Before = string.Join(";",
            Executor.Session.Body.ToDictionary()
                .Select(P => $"{P.Key}={P.Value}"));
        double ClockBefore = Executor.Session.Clock.HourOfDay.Value;
        Report Noted = Executor.Execute("note water stop at the spring");
        Assert.False(Noted.Error);
        var After = string.Join(";",
            Executor.Session.Body.ToDictionary()
                .Select(P => $"{P.Key}={P.Value}"));
        Assert.Equal(Before, After);
        Assert.Equal(ClockBefore, Executor.Session.Clock.HourOfDay.Value, 9);

        Executor.Execute("ff 30m");
        Executor.Execute("export diary noted");
        string Row = ReadExport(Executor, "noted").Split('\n')
            .First(L => L.StartsWith("| 06:00", StringComparison.Ordinal));
        Assert.Contains("water stop at the spring", Row);
    }

    [Fact]
    public void TheSleepRowRendersAsSlept()
    {
        // The march stops for camp before the evening: sixteen straight
        // marching hours would run the legs' strength under the march's
        // demand, and the march refuses at initiation — the advance holds
        // until the intent changes. Four marching hours, then camp to 22:00.
        var Executor = MarchingExecutor("export-sleep");
        Executor.Execute("ff 4h");
        Executor.Execute("stand");
        Executor.Execute("ff 12h");
        Executor.Execute("sleep 8h");
        Executor.Execute("export diary with-night");
        string[] Lines = ExportLines(ReadExport(Executor, "with-night"));
        Assert.Contains(Lines, L => L.StartsWith("| 22:00–06:00 | slept |",
            StringComparison.Ordinal));
    }

    [Fact]
    public void WatchRowsLandOnTheirGridAndMatchTheirHeader()
    {
        var Executor = MarchingExecutor("watch");
        Executor.Execute("watch every 15m");
        Report Advanced = Executor.Execute("ff 1h");
        var Rows = Advanced.Lines.Where(L =>
            System.Text.RegularExpressions.Regex.IsMatch(L,
                @"^\d\d:\d\d\s")).ToList();
        Assert.Equal(4, Rows.Count);
        string Header = BenchSession.WatchHeader();
        Assert.Equal(Header.Split("  ", StringSplitOptions.RemoveEmptyEntries).Length,
            Rows[0].Split("  ", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.StartsWith("06:15", Rows[0]);
        Assert.StartsWith("07:00", Rows[3]);
        Assert.Contains("marching", Rows[0]);
        Assert.Contains("505/819", Rows[0]);
    }

    [Fact]
    public void ExportsRefuseNamesThatCannotBeWritten()
    {
        var Executor = MarchingExecutor("export-name");
        Report Bad = Executor.Execute("export timeline ../escape");
        Assert.True(Bad.Error);
        Assert.Contains("isn't a name", Bad.Lines[0]);
    }

    [Fact]
    public void CanMarchReadsWhatTheBodyCanStillDo()
    {
        var Executor = MarchingExecutor("could");
        Executor.Execute("ff 4h");
        // The march asked for is beyond what the drained legs support —
        // the answer says what the legs can hold and refuses the rest.
        Report Can = Executor.Execute("could march 6.48");
        Assert.False(Can.Error);
        Assert.Contains("6.5 km/h", Can.Lines[0]);
        Assert.Contains("is the most your legs can hold", Can.Lines[0]);
        Assert.Contains("no —", Can.Lines[0]);

        // A pace inside the limit: yes, and the tank holds.
        Report Easy = Executor.Execute("could march 2");
        Assert.Contains("yes", Easy.Lines[0]);
        Assert.Contains("the tank holds", Easy.Lines[0]);

        Report CanCarry = Executor.Execute("could carry");
        Assert.Contains("kg in one hand", CanCarry.Lines[0]);
        Assert.Equal(44.0, double.Parse(
            CanCarry.Lines[0].Split("carry ")[1].Split(' ')[0],
            CultureInfo.InvariantCulture), 6);
    }

    [Fact]
    public void TheStateDumpSpeaksThePlainScreen()
    {
        var Executor = MarchingExecutor("state");
        Executor.Execute("ff 2h");
        string Dump = Executor.Session.StateDump();
        string[] Lines = Dump.Split('\n');
        Assert.StartsWith("08:00, day 1 — marching, 16 kg pack, road, flat",
            Lines[0]);
        Assert.Contains("you asked for 6.5 km/h", Lines[0]);
        Assert.Contains("pace    6.5 km/h (uncapped)", Lines[1]);
        Assert.Contains("walked so far 13.0 km", Lines[1]);
        Assert.Contains("glycogen 66.8% — fed", Lines[2]);
        Assert.Contains("the legs can refill to 66.8%", Lines[2]);
        Assert.Contains("legs", Lines[6]);
        Assert.Contains("505 /   819 W", Lines[6]);
        Assert.Contains("none — nothing is limiting you",
            Lines[10]);
        Assert.Contains("you can still carry 44 kg in one hand", Lines[11]);
    }
}
