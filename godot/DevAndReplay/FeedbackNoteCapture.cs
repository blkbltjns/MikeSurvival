#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>
/// Captures a viewport screenshot plus world-state snapshot and appends developer feedback notes
/// into <c>notes/feedback.md</c> via <see cref="ScreenshotNoteDialog"/> (Ctrl+S / F9).
/// </summary>
internal sealed class FeedbackNoteCapture : IDisposable
{
    private sealed class NoteSnapshot
    {
        public string TimestampHeading = "";
        public string ShotName = "";
        public double XMeters;
        public double ZMeters;
        public double ElevationAslMeters;
        public double LocalElevationMeters;
        public string CellText = "";
        public string SurfaceName = "";
        public double GradePct;
        public float YawDegrees;
        public float PitchDegrees;
        public int DayNumber;
        public string ClockTime = "";
        public string WeatherDesc = "";
    }

    private readonly ScreenshotNoteDialog _dialog;
    private Image? _pendingShotImage;
    private NoteSnapshot? _pendingSnapshot;

    public bool IsCaptureInProgress { get; private set; }
    public bool IsDialogOpen => _dialog.IsOpen;
    public bool PausedBeforeNote { get; private set; }

    public FeedbackNoteCapture(ScreenshotNoteDialog dialog)
    {
        _dialog = dialog;
    }

    public async Task BeginCaptureAsync(
        Node host,
        Func<bool> isQuitting,
        WorldReadout readout,
        Meter projectedX,
        Meter projectedZ,
        float yawRad,
        float pitchRad,
        string weatherDescription,
        bool currentlyPaused,
        Action<bool> setPaused,
        Action unlockMouse,
        Action<string> showNotice,
        Action onDialogFinished)
    {
        IsCaptureInProgress = true;
        PausedBeforeNote = currentlyPaused;
        try
        {
            CellCoord cell = CellCoord.FromWorld(projectedX, projectedZ);
            DateTime now = DateTime.Now;
            var snap = new NoteSnapshot
            {
                TimestampHeading = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                ShotName = $"shot_{now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.jpg",
                XMeters = readout.PositionXMeters,
                ZMeters = readout.PositionZMeters,
                ElevationAslMeters = readout.ElevationAslMeters,
                LocalElevationMeters = readout.ElevationMeters,
                CellText = $"({cell.CellX}, {cell.CellZ})",
                SurfaceName = readout.SurfaceName,
                GradePct = readout.LiveGradePct,
                YawDegrees = Mathf.Wrap(Mathf.RadToDeg(yawRad), -180f, 180f),
                PitchDegrees = Mathf.RadToDeg(pitchRad),
                DayNumber = readout.DayNumber,
                ClockTime = readout.ClockTime,
                WeatherDesc = weatherDescription,
            };

            await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            if (isQuitting() || !GodotObject.IsInstanceValid(host))
                return;

            Image? img = host.GetViewport()?.GetTexture()?.GetImage();
            if (img == null)
            {
                GD.PushWarning("[Main] FeedbackNoteCapture skipped: viewport image was null.");
                return;
            }
            int width = img.GetWidth();
            int height = img.GetHeight();
            if (width > 1280)
            {
                int newHeight = Math.Max(1, (int)Math.Round(height * (1280.0 / width)));
                img.Resize(1280, newHeight, Image.Interpolation.Lanczos);
            }

            _pendingShotImage?.Dispose();
            _pendingShotImage = img;
            _pendingSnapshot = snap;
            setPaused(true);
            unlockMouse();

            double elevAslFt = DisplayUnits.MetersToFeet(snap.ElevationAslMeters);
            string contextSummary = DisplayUnits.Inv(
                $"({DisplayUnits.MetersToFeet(snap.XMeters):0}, {DisplayUnits.MetersToFeet(snap.ZMeters):0}) ft · {elevAslFt:N0} ft elev · {snap.SurfaceName} · yaw {snap.YawDegrees:0.0}° · {snap.ShotName}");
            _dialog.Open(
                contextSummary,
                noteText => SavePendingNote(noteText, setPaused, showNotice, onDialogFinished),
                () => CancelPendingNote(setPaused, showNotice, onDialogFinished));
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Main] FeedbackNoteCapture failed: {ex.Message}");
        }
        finally
        {
            IsCaptureInProgress = false;
        }
    }

    private void SavePendingNote(
        string noteText,
        Action<bool> setPaused,
        Action<string> showNotice,
        Action onDialogFinished)
    {
        Image? img = _pendingShotImage;
        NoteSnapshot? snap = _pendingSnapshot;
        _pendingShotImage = null;
        _pendingSnapshot = null;

        try
        {
            if (img != null && snap != null)
            {
                string notesDir = Path.GetFullPath(
                    Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "notes"));
                Directory.CreateDirectory(notesDir);

                string shotFullPath = Path.Combine(notesDir, snap.ShotName);
                Error saveErr = img.SaveJpg(shotFullPath, 0.86f);

                string rawNote = string.IsNullOrWhiteSpace(noteText) ? "(no comment)" : noteText.Trim();
                string[] noteLines = rawNote.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

                var sb = new StringBuilder();
                sb.AppendLine($"## {snap.TimestampHeading}");
                sb.AppendLine($"- **Screenshot:** `notes/{snap.ShotName}`");
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"- **Location:** `({snap.XMeters:0.0}, {snap.ZMeters:0.0}) m`, `{snap.ElevationAslMeters:0.0} m` elev ASL (`{snap.LocalElevationMeters:0.0} m` local), cell `{snap.CellText}`, surface `{snap.SurfaceName}`, grade `{snap.GradePct:+0.0;-0.0;0.0}%`"));
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"- **Camera:** yaw `{snap.YawDegrees:0.0} deg`, pitch `{snap.PitchDegrees:0.0} deg`, Day {snap.DayNumber} `{snap.ClockTime}`, weather `{snap.WeatherDesc}`"));
                sb.AppendLine("- **Note:**");
                foreach (string line in noteLines)
                    sb.AppendLine($"  > {line}");
                sb.AppendLine();

                string feedbackPath = Path.Combine(notesDir, "feedback.md");
                File.AppendAllText(feedbackPath, sb.ToString(), Encoding.UTF8);

                showNotice(saveErr == Error.Ok
                    ? $"saved note + shot -> notes/{snap.ShotName}"
                    : $"note saved (shot err {saveErr}) -> notes/{snap.ShotName}");
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Main] Failed to save screenshot note: {ex.Message}");
            showNotice("failed to save screenshot note");
        }
        finally
        {
            img?.Dispose();
            FinishDialog(setPaused, onDialogFinished);
        }
    }

    private void CancelPendingNote(Action<bool> setPaused, Action<string> showNotice, Action onDialogFinished)
    {
        _pendingShotImage?.Dispose();
        _pendingShotImage = null;
        _pendingSnapshot = null;
        showNotice("screenshot note cancelled");
        FinishDialog(setPaused, onDialogFinished);
    }

    private void FinishDialog(Action<bool> setPaused, Action onDialogFinished)
    {
        setPaused(PausedBeforeNote);
        _dialog.Close();
        onDialogFinished();
    }

    public void Dispose()
    {
        _pendingShotImage?.Dispose();
        _pendingShotImage = null;
        _pendingSnapshot = null;
    }
}
