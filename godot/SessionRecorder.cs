using System;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>The walk session's own timeline log: every fifteen billed
/// world-clock minutes a row in the harness timeline's column format — time,
/// doing, pace, fuel, ceiling, damage, each group's tank against its
/// sustainable limit, the legs' strength, capped groups — plus the world's own
/// columns: where the survivor is, how high the ground has taken them, what
/// the surface is, and the grade the body was billed. Written to the engine's
/// user logs directory, outside the repository by construction.
///
/// The L key appends a row on demand for a right-now capture, and the file
/// closes cleanly on quit. The recorder reads readouts only; it never drives
/// the world.</summary>
public sealed class SessionRecorder
{
    public bool Opened { get; private set; }

    private StreamWriter _writer;
    private readonly DateTime _started = DateTime.Now;

    /// <summary>Opens the session file in the engine's user logs directory and
    /// writes the table header.</summary>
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
            "| Time | Doing | km/h | km along | height m | Terrain | Grade% | " +
            "Glycogen% | Refill cap % | Muscle damage % | " +
            "Legs tank % | Legs effort W | Legs limit W | Arms tank % | " +
            "Arms effort W | Arms limit W | Back tank % | Back effort W | " +
            "Back limit W | Strength % | Held back |");
        _writer.WriteLine(
            "|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        Opened = true;
    }

    /// <summary>Writes one row off a fresh readout.</summary>
    public void Row(WorldReadout readout)
    {
        if (!Opened) return;
        _writer.WriteLine(
            $"| {readout.ClockTime} | {readout.Doing} | " +
            $"{Fmt(readout.CreditedPaceKmh, "0.0")} | " +
            $"{Fmt(readout.PositionMeters, "0")} | " +
            $"{Fmt(readout.ElevationMeters, "0.#")} | " +
            $"{readout.SurfaceName} | " +
            $"{readout.BilledGradePct.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)} | " +
            $"{Fmt(readout.GlycogenPct, "0.0")} | {Fmt(readout.CeilingPct, "0.0")} | " +
            $"{Fmt(readout.EimdPct, "0.0")} | " +
            $"{Fmt(readout.LegsPct, "0.0")} | " +
            $"{LoadCell(readout.LegsWatts, readout.LegsLimitWatts)} | " +
            $"{Fmt(readout.ArmsPct, "0.0")} | " +
            $"{LoadCell(readout.ArmsWatts, readout.ArmsLimitWatts)} | " +
            $"{Fmt(readout.BackPct, "0.0")} | " +
            $"{LoadCell(readout.BackWatts, readout.BackLimitWatts)} | " +
            $"{Fmt(readout.LegsStrengthPct, "0.0")} | " +
            $"{(readout.CappedCount > 0 ? readout.CappedCount.ToString(CultureInfo.InvariantCulture) : "—")} |");
    }

    /// <summary>The L key's right-now capture, marked and flushed.</summary>
    public void WriteNow(WorldReadout readout) => Row(readout);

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

    /// <summary>A group's load as its watts against its own sustainable limit,
    /// with the line marked when the group is drawing on its tank.</summary>
    private static string LoadCell(double watts, double limitWatts)
        => $"{watts.ToString("0", CultureInfo.InvariantCulture)}/" +
           $"{limitWatts.ToString("0", CultureInfo.InvariantCulture)}" +
           (watts > limitWatts ? "!" : "");

    /// <summary>Invariant-culture number formatting, the log's own terms.</summary>
    private static string Fmt(double value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);
}
