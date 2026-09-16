using MikeSurvival.BodyBench;

namespace MikeSurvival.Bench.Tests;

/// <summary>The parser table: every verb parses; typos, bad numbers, and
/// out-of-range values produce the plain-words errors, never exceptions.</summary>
public class ParserTests
{
    private static SimCommand Parsed(string Line)
    {
        (SimCommand? Command, List<string>? Error) = CommandParser.Parse(Line);
        Assert.Null(Error);
        Assert.NotNull(Command);
        return Command!;
    }

    private static List<string> Rejected(string Line)
    {
        (SimCommand? Command, List<string>? Error) = CommandParser.Parse(Line);
        Assert.Null(Command);
        Assert.NotNull(Error);
        return Error!;
    }

    [Fact]
    public void EveryDriveVerbParses()
    {
        Assert.IsType<SimCommand.Stand>(Parsed("stand"));
        Assert.Equal(6.5 / 3.6, ((SimCommand.Walk)Parsed("walk 6.5")).Kmh / 3.6, 9);
        Assert.Equal(1.8, ((SimCommand.March)Parsed("march 6.48")).Kmh / 3.6, 9);
        Assert.Equal(4.0 / 3.6, ((SimCommand.Pace)Parsed("pace 4")).Kmh / 3.6, 9);
        Assert.Equal(16.0, ((SimCommand.Pack)Parsed("pack 16")).Kg, 9);
        Assert.True(((SimCommand.Carry)Parsed("carry on")).On);
        Assert.False(((SimCommand.Carry)Parsed("carry off")).On);
        Assert.Equal(8.0, ((SimCommand.Grade)Parsed("grade 8")).Pct, 9);
        Assert.Equal(8.0, ((SimCommand.Grade)Parsed("up 8")).Pct, 9);
        Assert.Equal(-15.0, ((SimCommand.Grade)Parsed("down 15")).Pct, 9);
        Assert.Equal("sand", ((SimCommand.Terrain)Parsed("terrain sand")).Name);
        Assert.True(((SimCommand.Ladder)Parsed("ladder on")).On);
        Assert.True(((SimCommand.Fight)Parsed("fight on")).On);
        Assert.IsType<SimCommand.Jump>(Parsed("jump"));
        Assert.True(((SimCommand.Fed)Parsed("fed")).On);
        Assert.False(((SimCommand.Fed)Parsed("starve")).On);
        Assert.Equal(3.0, ((SimCommand.Clock)Parsed("clock 03:00")).HourOfDay, 9);
        Assert.IsType<SimCommand.Wake>(Parsed("wake"));
        Assert.IsType<SimCommand.Stop>(Parsed("stop"));
        Assert.IsType<SimCommand.Reset>(Parsed("reset"));
        Assert.IsType<SimCommand.State>(Parsed("state"));
        Assert.IsType<SimCommand.Snaps>(Parsed("snaps"));
        Assert.IsType<SimCommand.Sessions>(Parsed("sessions"));
        Assert.IsType<SimCommand.Hist>(Parsed("history"));
        Assert.IsType<SimCommand.Hist>(Parsed("hist"));
        Assert.IsType<SimCommand.Again>(Parsed("again"));
        Assert.IsType<SimCommand.Quit>(Parsed("quit"));
    }

    [Fact]
    public void DurationsParseInHoursMinutesAndBoth()
    {
        Assert.Equal(2.0, ((SimCommand.FastForward)Parsed("ff 2h")).Hours, 9);
        Assert.Equal(0.5, ((SimCommand.FastForward)Parsed("ff 30m")).Hours, 9);
        Assert.Equal(1.5, ((SimCommand.FastForward)Parsed("ff 1h30m")).Hours, 9);
        SleepSpec.ForHours Sleep = (SleepSpec.ForHours)
            ((SimCommand.Sleep)Parsed("sleep 8h")).Spec;
        Assert.Equal(8.0, Sleep.Hours, 9);
        SleepSpec.UntilHour Until = (SleepSpec.UntilHour)
            ((SimCommand.Sleep)Parsed("sleep until 06:00")).Spec;
        Assert.Equal(6.0, Until.HourOfDay, 9);
        Assert.Equal(8.0, ((SleepSpec.ForHours)
            ((SimCommand.Sleep)Parsed("sleep")).Spec).Hours, 9);
    }

    [Fact]
    public void StepsTicksAndWatchParse()
    {
        Assert.Equal(1, ((SimCommand.StepTicks)Parsed("step")).Count);
        Assert.Equal(4, ((SimCommand.StepTicks)Parsed("step 4")).Count);
        Assert.Equal(1, ((SimCommand.Tick)Parsed("tick 1s")).Seconds);
        Assert.Equal(60, ((SimCommand.Tick)Parsed("tick 1min")).Seconds);
        SimCommand.Watch Watch = (SimCommand.Watch)Parsed("watch every 15m");
        Assert.True(Watch.On);
        Assert.Equal(0.25, Watch.IntervalHours, 9);
        Assert.False(((SimCommand.Watch)Parsed("watch off")).On);
        Assert.Equal(1.0, ((SimCommand.Play)Parsed("play")).Multiplier, 9);
        Assert.Equal(2.0, ((SimCommand.Play)Parsed("play 2")).Multiplier, 9);
    }

    [Fact]
    public void SetPerturbationsParse()
    {
        Assert.Equal(BenchGroup.Arms,
            ((SimCommand.SetReserve)Parsed("set arms 30")).Group);
        Assert.Null(((SimCommand.SetReserve)Parsed("set tanks 30")).Group);
        Assert.Equal(40.0, ((SimCommand.SetGlycogen)Parsed("set glycogen 40")).Pct, 9);
        Assert.Equal(0.0, ((SimCommand.SetEimd)Parsed("set eimd 0")).Pct, 9);
        Assert.Equal((BenchGroup.Back, 60.0),
            (((SimCommand.SetStrength)Parsed("set strength back 60")).Group,
             ((SimCommand.SetStrength)Parsed("set strength back 60")).Pct));
    }

    [Fact]
    public void InspectAndSessionVerbsParse()
    {
        Assert.Equal(6.5, ((CouldQuery.MarchAtKmh)
            ((SimCommand.Could)Parsed("could march 6.5")).Query).Kmh, 9);
        Assert.IsType<CouldQuery.Carry>(((SimCommand.Could)Parsed("could carry")).Query);
        Assert.IsType<CouldQuery.Jump>(((SimCommand.Could)Parsed("could jump")).Query);
        Assert.Equal(10, ((SimCommand.Log)Parsed("log 10")).Count);
        Assert.Null(((SimCommand.Log)Parsed("log")).Count);
        Assert.Equal((ExportKind.Timeline, "bench-smoke"),
            (((SimCommand.Export)Parsed("export timeline bench-smoke")).Kind,
             ((SimCommand.Export)Parsed("export timeline bench-smoke")).Name));
        Assert.Equal("before-lunch", ((SimCommand.Snap)Parsed("snap before-lunch")).Name);
        Assert.Equal(("pre", "b"),
            (((SimCommand.Fork)Parsed("fork pre as b")).SnapName,
             ((SimCommand.Fork)Parsed("fork pre as b")).AsSession));
        Assert.Null(((SimCommand.Fork)Parsed("fork pre")).AsSession);
        Assert.Equal(("a", "b"),
            (((SimCommand.Compare)Parsed("compare a b")).A,
             ((SimCommand.Compare)Parsed("compare a b")).B));
        Assert.Equal(("road.bench", "sand.bench", "fresh"),
            (((SimCommand.AToBCompare)Parsed("a-b road.bench vs sand.bench from fresh")).ScriptA,
             ((SimCommand.AToBCompare)Parsed("a-b road.bench vs sand.bench from fresh")).ScriptB,
             ((SimCommand.AToBCompare)Parsed("a-b road.bench vs sand.bench from fresh")).SnapName));
        Assert.Equal("march-day", ((SimCommand.Run)Parsed("run march-day")).NameOrPath);
        Assert.Equal("descent-test", ((SimCommand.Save)Parsed("save descent-test")).Name);
        Assert.Null(((SimCommand.Help)Parsed("help")).Verb);
        Assert.Equal("march", ((SimCommand.Help)Parsed("help march")).Verb);
    }

    [Fact]
    public void ATypoSpeaksPlainlyAndSuggestsCloseCommands()
    {
        List<string> Near = Rejected("walkk");
        Assert.StartsWith("I don't know \"walkk\"", Near[0]);
        Assert.Contains("Close commands:", Near[0]);
        Assert.Contains("walk", Near[0]);
        Assert.Equal("Type \"help\" for the full list.", Near[1]);

        List<string> Far = Rejected("sprints");
        Assert.StartsWith("I don't know \"sprints\"", Far[0]);
        Assert.Equal("Type \"help\" for the full list.", Far[1]);
    }

    [Fact]
    public void ABadSpeedSpeaksPlainly()
    {
        List<string> Lines = Rejected("walk abc");
        Assert.Equal(
            "\"abc\" isn't a speed. A speed is a number in km/h, like \"walk 6.5\".",
            Lines[0]);
    }

    [Fact]
    public void AnOutOfRangeTankRefusesAndSuggestsTheNearestEnd()
    {
        Assert.Equal(
            "A tank reads 0 to 100. 120 is above full — nothing changed; " +
            "did you mean 100?",
            Rejected("set arms 120")[0]);
        Assert.Equal(
            "A tank reads 0 to 100. -5 is below empty — nothing changed; " +
            "did you mean 0?",
            Rejected("set arms -5")[0]);
    }

    [Fact]
    public void BackwardTimeIsRefusedWithTheWayBack()
    {
        List<string> Lines = Rejected("ff -2h");
        Assert.Equal(
            "Time only moves forward here. To go back, load a snapshot: " +
            "\"load <name>\".",
            Lines[0]);
    }

    [Fact]
    public void BadDurationsAndClocksSpeakPlainly()
    {
        Assert.Contains("isn't a duration", Rejected("ff abc")[0]);
        Assert.Contains("isn't a duration", Rejected("ff 2x")[0]);
        Assert.Contains("isn't a clock time", Rejected("clock noon")[0]);
        Assert.Equal("A clock time runs 00:00 to 23:59.",
            Rejected("clock 25:00")[0]);
    }

    [Fact]
    public void UnknownTerrainNamesEveryTerrain()
    {
        List<string> Lines = Rejected("terrain swamp");
        Assert.Contains("No terrain called \"swamp\"", Lines[0]);
        Assert.Contains("grass, dirt, rock, stone, gravel, forest, snow, " +
            "ice, sand, mud", Lines[1]);
    }

    [Fact]
    public void TickRefusesAnythingButItsTwoSettings()
    {
        Assert.Contains("The tick is 1s or 1min", Rejected("tick 5s")[0]);
        Assert.Contains("The tick is 1s or 1min", Rejected("tick 1hour")[0]);
    }

    [Fact]
    public void BlankLinesAndCommentsParseToNothing()
    {
        Assert.Null(CommandParser.Parse("").Command);
        Assert.Null(CommandParser.Parse("   ").Command);
        Assert.Null(CommandParser.Parse("# a comment").Command);
    }

    [Fact]
    public void MalformedCommandsNeverThrow()
    {
        foreach (string Line in new[]
        {
            "walk", "march", "pack", "carry", "carry maybe", "sleep until",
            "ff", "step zero", "set", "set knee 50", "set legs abc",
            "could", "could swim 6", "export", "export sideways x", "ab a b",
            "a-b a vs b", "fork", "compare", "help a b", "terrain",
        })
        {
            (SimCommand? Command, List<string>? Error) = CommandParser.Parse(Line);
            Assert.Null(Command);
            Assert.NotNull(Error);
            Assert.NotEmpty(Error);
        }
    }
}
