using System.Text;
using MikeSurvival.Model;

namespace MikeSurvival.Harness;

/// <summary>The day-diary table format: one row per hour block, columns for
/// terrain, load, pace, distance, food, and the graded capability report.</summary>
public static class DiaryTable
{
    public static void OpenTable(StringBuilder lines)
    {
        lines.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
        lines.AppendLine("|---|---|---|---|---|---|---|");
    }

    public static void WriteHourRow(
        StringBuilder lines,
        string timeLabel,
        string terrain,
        LoadKg packLoadKg,
        double distanceKm,
        double movingMinutes,
        string food,
        string legs,
        string note = "")
    {
        double paceKmh = movingMinutes > 0.0
            ? distanceKm / (movingMinutes / 60.0)
            : 0.0;
        string distanceText = movingMinutes > 0.0
            ? FormattableString.Invariant($"{distanceKm:0.00} km")
            : FormattableString.Invariant($"{distanceKm:0.0} km");
        string paceText = movingMinutes > 0.0
            ? FormattableString.Invariant($"{paceKmh:0.0} km/h")
            : "—";
        string suffix = note.Length > 0 ? $"; {note}" : "";
        lines.AppendLine(FormattableString.Invariant(
            $"| {timeLabel} | {terrain} | {packLoadKg.Kg():0} kg | {paceText} | {distanceText} | {food} | {legs}{suffix} |"));
    }

    public static void WriteSleepRow(
        StringBuilder lines,
        string fromLabel,
        string toLabel,
        string legs)
    {
        lines.AppendLine($"| {fromLabel}–{toLabel} | slept | — | — | — | — | {legs} |");
    }
}
