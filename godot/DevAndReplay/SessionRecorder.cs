#nullable enable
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

    private StreamWriter? _writer;
    private DateTime _started;

    /// <summary>Opens the session file in the engine's user logs directory and
    /// writes the table header.</summary>
    public void Open()
    {
        if (Opened) return;
        _started = DateTime.Now;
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
            "| Time | Activity | Speed km/h | Distance m | X m | Z m | Elevation ASL m | Surface | Grade % | " +
            "Heart rate bpm | Breathing /min | Core temp °C | Air temp °C | Dehydration % | Sodium mmol/L | Body mass kg | " +
            "Glycogen % | Legs reserve cap % | Muscle damage % | " +
            "Legs reserve % | Legs W/limit | Arms reserve % | Arms W/limit | " +
            "Back reserve % | Back W/limit | Leg strength % | Exhausted groups |");
        _writer.WriteLine(
            "|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        Opened = true;
    }

    /// <summary>Writes one row off a fresh readout.</summary>
    public void Row(WorldReadout readout)
    {
        if (!Opened || _writer is null) return;
        _writer.WriteLine(
            $"| {readout.ClockTime} | {readout.CurrentActivityText} | " +
            $"{Fmt(readout.CreditedSpeedMps * 3.6, "0.0")} | " +
            $"{Fmt(readout.OdometerMeters, "0")} | " +
            $"{Fmt(readout.PositionXMeters, "0.#")} | " +
            $"{Fmt(readout.PositionZMeters, "0.#")} | " +
            $"{Fmt(readout.ElevationAslMeters, "0.#")} | " +
            $"{readout.SurfaceName} | " +
            $"{readout.ActualGradePct.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)} | " +
            $"{Fmt(readout.HeartRateBpm, "0")} | {Fmt(readout.BreathingRateBreathsPerMin, "0")} | " +
            $"{Fmt(readout.CoreTempC, "0.0")} | {Fmt(readout.AmbientTempC, "0.0")} | " +
            $"{Fmt(readout.DehydrationPct, "0.0")} | {Fmt(readout.BloodSodiumMmolPerLiter, "0.#")} | " +
            $"{Fmt(readout.BodyMassKg, "0.0")} | " +
            $"{Fmt(readout.MuscleGlycogenPct, "0.0")} | {Fmt(readout.LegsReserveCapPct, "0.0")} | " +
            $"{Fmt(readout.MuscleDamagePct, "0.0")} | " +
            $"{Fmt(readout.LegsReservePct, "0.0")} | " +
            $"{LoadCell(readout.LegsEffortWatts, readout.LegsLimitWatts)} | " +
            $"{Fmt(readout.ArmsReservePct, "0.0")} | " +
            $"{LoadCell(readout.ArmsEffortWatts, readout.ArmsLimitWatts)} | " +
            $"{Fmt(readout.BackReservePct, "0.0")} | " +
            $"{LoadCell(readout.BackEffortWatts, readout.BackLimitWatts)} | " +
            $"{Fmt(readout.LegsStrengthPct, "0.0")} | " +
            $"{(readout.ExhaustedMuscleGroupCount > 0 ? readout.ExhaustedMuscleGroupCount.ToString(CultureInfo.InvariantCulture) : "—")} |");
    }

    /// <summary>Appends and flushes a row on demand (L key).</summary>
    public void WriteNow(WorldReadout readout) => Row(readout);

    /// <summary>Closes the file cleanly on quit.</summary>
    public void Close()
    {
        if (!Opened) return;
        Opened = false;
        if (_writer is not null)
        {
            _writer.WriteLine();
            _writer.WriteLine(
                $"# closed {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            _writer.Flush();
            _writer.Dispose();
            _writer = null;
        }
    }

    public void Dispose() => Close();

    /// <summary>A group's load as its watts against its own sustainable limit,
    /// with the line marked when the group is drawing on its reserve.</summary>
    private static string LoadCell(double watts, double limitWatts)
        => $"{watts.ToString("0", CultureInfo.InvariantCulture)}/" +
           $"{limitWatts.ToString("0", CultureInfo.InvariantCulture)}" +
           (watts > limitWatts ? "!" : "");

    private static string Fmt(double value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);
}
