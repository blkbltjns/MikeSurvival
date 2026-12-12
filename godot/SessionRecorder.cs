using System;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>The walk session's timeline log: a row in the harness timeline's
/// column format every fifteen advanced world-clock minutes, plus the world's
/// position, elevation, surface, and actual grade. Written to the engine's
/// user logs directory. The L key appends a row on demand; the recorder reads
/// readouts only and never drives the world.</summary>
public sealed class SessionRecorder : IDisposable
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
            $"walk-session-{_started:yyyyMMdd-HHmmss}-{System.Environment.ProcessId}.md");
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
            "| Time | Doing | km/h | pos m | X m | Z m | elev ASL m | Terrain | Grade% | " +
            "HR bpm | Breath /min | Core °C | Air °C | Dehy % | Na mmol/L | Mass kg | " +
            "Glycogen% | Refill cap % | Muscle damage % | " +
            "Legs tank % | Legs W/limit | Arms tank % | Arms W/limit | " +
            "Back tank % | Back W/limit | Strength % | Held back |");
        _writer.WriteLine(
            "|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        Opened = true;
    }

    /// <summary>Writes one row off a fresh readout.</summary>
    public void Row(WorldReadout readout)
    {
        if (!Opened) return;
        _writer.WriteLine(
            $"| {readout.ClockTime} | {readout.CurrentActivityText} | " +
            $"{Fmt(readout.CreditedPaceKmh, "0.0")} | " +
            $"{Fmt(readout.PositionMeters, "0")} | " +
            $"{Fmt(readout.PositionXMeters, "0.#")} | " +
            $"{Fmt(readout.PositionZMeters, "0.#")} | " +
            $"{Fmt(readout.ElevationAslMeters, "0.#")} | " +
            $"{readout.SurfaceName} | " +
            $"{readout.ActualGradePct.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)} | " +
            $"{Fmt(readout.HeartRateBpm, "0")} | {Fmt(readout.BreathingRateBpm, "0")} | " +
            $"{Fmt(readout.CoreTempC, "0.0")} | {Fmt(readout.AmbientTempC, "0.0")} | " +
            $"{Fmt(readout.DehydrationPct, "0.0")} | {Fmt(readout.PlasmaSodiumMmolL, "0.#")} | " +
            $"{Fmt(readout.BodyMassKg, "0.0")} | " +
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

    public void Dispose() => Close();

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
