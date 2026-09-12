using System;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>The walk session's own timeline log: every fifteen sim-minutes a
/// row in the harness timeline's column format — time, doing, pace, fuel,
/// ceiling, damage, each group's tank against its sustainable line, the legs'
/// strength, capped groups — plus the grade the model was billed, written to
/// the engine's user logs directory. Outside the repository by construction.
/// The L key appends a row on demand for a right-now capture, and the file
/// closes cleanly on quit. The recorder reads snapshots only; it never drives
/// the simulation.</summary>
public sealed class SessionRecorder
{
    private const int SampleMinutes = 15;

    public bool Opened { get; private set; }

    private StreamWriter _writer;
    private int _minutesSinceRow;
    private readonly DateTime _started = DateTime.Now;

    /// <summary>Opens the session file in the engine's user logs directory and
    /// writes the table header. Godot flushes its own logs there; the session
    /// log keeps them company.</summary>
    public void Open()
    {
        if (Opened) return;
        string dirPath = Path.Combine(OS.GetUserDataDir(), "logs");
        Directory.CreateDirectory(dirPath);
        string filePath = Path.Combine(dirPath,
            $"walk-session-{_started:yyyyMMdd-HHmmss}.md");
        _writer = new StreamWriter(filePath, append: false,
            new UTF8Encoding(false))
        {
            AutoFlush = true,
            NewLine = "\n",
        };
        _writer.WriteLine(
            $"# Walk session — started {_started:yyyy-MM-dd HH:mm:ss}");
        _writer.WriteLine();
        _writer.WriteLine(
            "| Time | Doing | km/h | Glycogen% | Ceiling% | EIMD% | " +
            "Legs% | Legs load W/line | Arms% | Arms load W/line | " +
            "Trunk% | Trunk load W/line | Strength% | Capped | Grade% |");
        _writer.WriteLine(
            "|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        Opened = true;
    }

    /// <summary>Counts one billed minute and writes a row when the sample
    /// window closes, straight off the step's fresh read model.</summary>
    public void OnStepped(SimSnapshot snap)
    {
        if (!Opened) return;
        if (++_minutesSinceRow < SampleMinutes) return;
        _minutesSinceRow = 0;
        Row(snap, "");
    }

    /// <summary>The L key's right-now capture: a row on demand, marked, and
    /// flushed straight to disk.</summary>
    public void DumpNow(SimSnapshot snap) => Row(snap, " (L)");

    /// <summary>Closes the file cleanly on quit.</summary>
    public void Close()
    {
        if (!Opened) return;
        Opened = false;
        _writer.WriteLine();
        _writer.WriteLine(
            $"# closed {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        _writer.Flush();
        _writer.Dispose();
        _writer = null;
    }

    /// <summary>One timeline row straight off the read model, the harness
    /// timeline's own columns plus the grade the model was billed.</summary>
    private void Row(SimSnapshot s, string note)
    {
        if (!Opened) return;
        _writer.WriteLine(
            $"| {s.ClockTime}{note} | {s.Doing} | {Fmt(s.SpeedKph, "0.0")} | " +
            $"{Fmt(s.GlycogenPct, "0.0")} | {Fmt(s.CeilingPct, "0.0")} | " +
            $"{Fmt(s.EimdPct, "0.0")} | {Fmt(s.LegsPct, "0.0")} | " +
            $"{LoadCell(s.LegsWatts, s.LegsLineWatts)} | " +
            $"{Fmt(s.ArmsPct, "0.0")} | {LoadCell(s.ArmsWatts, s.ArmsLineWatts)} | " +
            $"{Fmt(s.TrunkPct, "0.0")} | {LoadCell(s.TrunkWatts, s.TrunkLineWatts)} | " +
            $"{Fmt(s.StrengthPct, "0.0")} | " +
            $"{(s.CappedCount > 0 ? s.CappedCount.ToString(CultureInfo.InvariantCulture) : "—")} | " +
            $"{s.GradePct.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)} |");
    }

    /// <summary>A group's load as its watts against its own sustainable line,
    /// with the line marked when the group is drawing on its tank — the
    /// timeline's own cell format.</summary>
    private static string LoadCell(double watts, double lineWatts)
        => $"{watts.ToString("0", CultureInfo.InvariantCulture)}/" +
           $"{lineWatts.ToString("0", CultureInfo.InvariantCulture)}" +
           (watts > lineWatts ? "!" : "");

    /// <summary>Invariant-culture number formatting, the log's own terms.</summary>
    private static string Fmt(double value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);
}
