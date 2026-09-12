using System.Text;
using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>The day-diary table format: one row per hour block, columns for
/// terrain, load, pace, distance, food, and the graded capability report. The
/// Legs column is the capability at the END of the hour (what the character
/// can do now). Distance is that hour's own distance; a day's total is stated
/// in the row that closes the day.</summary>
public static class DiaryTable
{
    /// <summary>Opens a diary table: the column names and their divider.</summary>
    public static void OpenTable(StringBuilder lines)
    {
        lines.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
        lines.AppendLine("|---|---|---|---|---|---|---|");
    }

    /// <summary>One rendered hour: aggregated observable facts only.</summary>
    public static void Hour(StringBuilder lines, string timeLabel, string terrain,
        double LoadKg, double DistanceKm, double movingMinutes, string food,
        string legs, string note = "")
    {
        double paceKmh = movingMinutes > 0
            ? DistanceKm / (movingMinutes / 60.0) : 0.0;
        string distanceText = movingMinutes > 0
            ? $"{DistanceKm:0.00} km" : $"{DistanceKm:0.0} km";
        lines.AppendLine($"| {timeLabel} | {terrain} | {LoadKg:0} kg | " +
                         $"{(movingMinutes > 0 ? $"{paceKmh:0.0} km/h" : "—")} | " +
                         $"{distanceText} " +
                         $"| {food} | {legs}{(note.Length > 0 ? $"; {note}" : "")} |");
    }

    /// <summary>The night's row: slept, no load or pace figures, and the wake
    /// strength band — one felt statement, the same band the next morning's
    /// row opens with. Nothing follows it: a second quantity on the line
    /// reads as a claim about the legs that can contradict the band.</summary>
    public static void SleepRow(StringBuilder lines, string fromLabel,
        string toLabel, string legs)
    {
        lines.AppendLine($"| {fromLabel}–{toLabel} | slept | " +
                         $"— | — | — | — | {legs} |");
    }

    /// <summary>The food cell for one hour of a block the meal was packed
    /// into: the meal shows on its hour, the first of the block, and the
    /// hours after read as an em-dash — a repeated meal text on every row
    /// reads as a claim the character ate it four times.</summary>
    public static string FoodFor(string Meal, int HourOfBlock)
        => HourOfBlock == 0 ? Meal : "—";
}
