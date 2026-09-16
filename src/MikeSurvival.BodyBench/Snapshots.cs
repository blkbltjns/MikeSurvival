using System.Globalization;
using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>Named snapshots of a session: the body's exact state, the clock,
/// the intent, the tick, and the totals, as plain key=value pairs —
/// human-readable, diffable, no format dependencies. A snapshot restores
/// exactly: nothing recovers, nothing is re-derived.</summary>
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
        Fields["intent.speedMps"] = Dbl(Session.Intent.TargetSpeedMps);
        Fields["intent.gradePct"] = Dbl(Session.Intent.gradePct);
        Fields["intent.packKg"] = Dbl(Session.Intent.PackKg);
        Fields["intent.carryOn"] = Session.Intent.CarryOn ? "true" : "false";
        Fields["intent.surface"] = Session.Intent.Surface;
        Fields["intent.ladderOn"] = Session.Intent.LadderOn ? "true" : "false";
        Fields["intent.fightOn"] = Session.Intent.FightOn ? "true" : "false";
        Fields["intent.fedOn"] = Session.Intent.FedOn ? "true" : "false";
        Fields["intent.fedFrac"] = Dbl(Session.Intent.FedFraction);
        Fields["intent.marchingAct"] = Session.Intent.MarchingAct
            ? "true" : "false";
        return Fields;
    }

    /// <summary>Restores a captured snapshot into the session: the exact body
    /// state, clock, intent, tick, and totals.</summary>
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
        var Intent = new BenchIntent
        {
            TargetSpeedMps = Dbl(Fields["intent.speedMps"]),
            gradePct = Dbl(Fields["intent.gradePct"]),
            PackKg = Dbl(Fields["intent.packKg"]),
            CarryOn = Fields["intent.carryOn"] == "true",
            Surface = Fields["intent.surface"],
            LadderOn = Fields["intent.ladderOn"] == "true",
            FightOn = Fields["intent.fightOn"] == "true",
            FedOn = Fields["intent.fedOn"] == "true",
            FedFraction = Fields.TryGetValue("intent.fedFrac", out string? Frac)
                ? Dbl(Frac) : 1.0,
            MarchingAct = Fields["intent.marchingAct"] == "true",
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
        // The save carries the unit types' own numbers now; the bench prints
        // them round-trip exact, exactly as it printed raw doubles before.
        Fraction F => Dbl(F.Value),
        double D => Dbl(D),
        bool B => B ? "true" : "false",
        _ => Value.ToString() ?? "",
    };

    private static string Dbl(double Value)
        => Value.ToString("R", CultureInfo.InvariantCulture);

    private static double Dbl(string Text)
        => double.Parse(Text, CultureInfo.InvariantCulture);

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
