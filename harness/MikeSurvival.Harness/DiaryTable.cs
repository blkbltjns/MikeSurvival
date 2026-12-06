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

    public static void WriteHourRow(StringBuilder lines, string timeLabel, string terrain,
        LoadKg PackKg, double DistanceKm, double movingMinutes, string food,
        string legs, string note = "")
    {
        double paceKmh = movingMinutes > 0
            ? DistanceKm / (movingMinutes / 60.0) : 0.0;
        string distanceText = movingMinutes > 0
            ? $"{DistanceKm:0.00} km" : $"{DistanceKm:0.0} km";
        lines.AppendLine($"| {timeLabel} | {terrain} | {PackKg:0} kg | " +
                         $"{(movingMinutes > 0 ? $"{paceKmh:0.0} km/h" : "—")} | " +
                         $"{distanceText} " +
                         $"| {food} | {legs}{(note.Length > 0 ? $"; {note}" : "")} |");
    }

    public static void WriteSleepRow(StringBuilder lines, string fromLabel,
        string toLabel, string legs)
    {
        lines.AppendLine($"| {fromLabel}–{toLabel} | slept | " +
                         $"— | — | — | — | {legs} |");
    }

    public static string FoodFor(string Meal, int HourOfBlock)
        => HourOfBlock == 0 ? Meal : "—";
}
