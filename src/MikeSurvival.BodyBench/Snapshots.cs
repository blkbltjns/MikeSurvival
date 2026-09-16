using System.Globalization;
using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>Named snapshots of a session as plain key=value pairs: the
/// body's exact state, the clock, the bench state, the tick, and the totals.
/// A snapshot restores exactly; nothing recovers and nothing is re-derived.</summary>
public static class Snapshots
{
    /// <summary>Captures the session as key=value strings.</summary>
    public static SortedDictionary<string, string> Capture(BenchSession Session)
    {
        var Fields = new SortedDictionary<string, string>();
        foreach (var Pair in Session.Body.ToDictionary())
            Fields[$"body.{Pair.Key}"] = ValueText(Pair.Value);
        Fields["clock.hours"] = Dbl(Session.Clock.HourOfDay.Value);
        Fields["session.elapsedHours"] = Dbl(Session.ElapsedHours);
        Fields["session.distanceKm"] = Dbl(Session.DistanceKmTotal);
        Fields["session.tickSec"] = Dbl(Session.TickSec);
        Fields["session.watchOn"] = Session.WatchOn ? "true" : "false";
        Fields["session.watchIntervalHours"] = Dbl(Session.WatchIntervalHours);
        Fields["bench.paceMps"] = Dbl(Session.Intent.AskedPaceMps);
        Fields["bench.gradePct"] = Dbl(Session.Intent.GradePct);
        Fields["bench.packKg"] = Dbl(Session.Intent.PackKg);
        Fields["bench.carryOn"] = Session.Intent.CarryOn ? "true" : "false";
        Fields["bench.surface"] = Session.Intent.Surface;
        Fields["bench.ladderOn"] = Session.Intent.LadderOn ? "true" : "false";
        Fields["bench.fightOn"] = Session.Intent.FightOn ? "true" : "false";
        Fields["bench.fedOn"] = Session.Intent.FedOn ? "true" : "false";
        Fields["bench.fedFrac"] = Dbl(Session.Intent.FedFraction);
        Fields["bench.marchingAct"] = Session.Intent.UseMarchAct
            ? "true" : "false";
        return Fields;
    }

    /// <summary>Restores a captured snapshot into the session: the exact body
    /// state, clock, bench state, tick, and totals.</summary>
    public static void Restore(BenchSession Session,
        SortedDictionary<string, string> Fields)
    {
        var BodyFields = new System.Collections.Generic.Dictionary<string, object>();
        foreach (var Pair in Fields)
        {
            if (!Pair.Key.StartsWith("body.", StringComparison.Ordinal)) continue;
            string Key = Pair.Key["body.".Length..];
            string Text = Pair.Value;
            if (Text == "true" || Text == "false")
                BodyFields[Key] = Text == "true";
            else
                BodyFields[Key] = double.Parse(Text, CultureInfo.InvariantCulture);
        }
        var Body = BodyState.FromDictionary(BodyFields);
        var Clock = new WorldClock(HourOfDay.Hours(Dbl(Fields["clock.hours"])));
        var Intent = new BenchState
        {
            AskedPaceMps = Dbl(StateField(Fields, "paceMps")),
            GradePct = Dbl(StateField(Fields, "gradePct")),
            PackKg = Dbl(StateField(Fields, "packKg")),
            CarryOn = StateField(Fields, "carryOn") == "true",
            Surface = StateField(Fields, "surface"),
            LadderOn = StateField(Fields, "ladderOn") == "true",
            FightOn = StateField(Fields, "fightOn") == "true",
            FedOn = StateField(Fields, "fedOn") == "true",
            FedFraction = Fields.TryGetValue(StateKey(Fields, "fedFrac"),
                out string? Frac) ? Dbl(Frac) : 1.0,
            UseMarchAct = StateField(Fields, "marchingAct") == "true",
        };
        Session.RestoreState(Body, Clock, Intent,
            Dbl(Fields["session.elapsedHours"]),
            Dbl(Fields["session.distanceKm"]),
            Dbl(Fields["session.tickSec"]),
            Fields["session.watchOn"] == "true",
            Dbl(Fields["session.watchIntervalHours"]));
    }

    private static string ValueText(object Value) => Value switch
    {
        Fraction F => Dbl(F.Value),
        double D => Dbl(D),
        bool B => B ? "true" : "false",
        _ => Value.ToString() ?? "",
    };

    private static string Dbl(double Value)
        => Value.ToString("R", CultureInfo.InvariantCulture);

    private static double Dbl(string Text)
        => double.Parse(Text, CultureInfo.InvariantCulture);

    /// <summary>The bench-state key: reads the current "bench." prefix, with
    /// a fallback to the old "intent." prefix so existing snapshot files
    /// still load.</summary>
    private static string StateKey(
        SortedDictionary<string, string> Fields, string Name)
        => Fields.ContainsKey($"bench.{Name}") ? $"bench.{Name}" : $"intent.{Name}";

    private static string StateField(
        SortedDictionary<string, string> Fields, string Name)
        => Fields[StateKey(Fields, Name)];

    /// <summary>Writes the snapshot file: one key=value line, sorted.</summary>
    public static void SaveFile(string Path,
        SortedDictionary<string, string> Fields)
    {
        var Lines = new System.Text.StringBuilder();
        foreach (var Pair in Fields)
            Lines.Append(Pair.Key).Append('=').Append(Pair.Value)
                .AppendLine();
        System.IO.File.WriteAllText(Path, Lines.ToString());
    }

    /// <summary>Reads a snapshot file back.</summary>
    public static SortedDictionary<string, string> LoadFile(string Path)
    {
        var Fields = new SortedDictionary<string, string>();
        foreach (string Line in System.IO.File.ReadAllLines(Path))
        {
            int Eq = Line.IndexOf('=');
            if (Eq <= 0) continue;
            Fields[Line[..Eq]] = Line[(Eq + 1)..];
        }
        return Fields;
    }
}
