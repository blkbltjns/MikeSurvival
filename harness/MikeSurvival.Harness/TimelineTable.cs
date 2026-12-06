using System.Text;
using MikeSurvival.Model;

namespace MikeSurvival.Harness;

/// <summary>The fifteen-minute timeline table format: one row per sample of
/// what the body is doing and what state it is in.</summary>
public static class TimelineTable
{
    public static void OpenTable(StringBuilder lines, string title)
    {
        lines.AppendLine();
        lines.AppendLine($"**{title}**");
        lines.AppendLine();
        lines.AppendLine("| Time | Doing | km/h | Glycogen% | Refill cap % | Muscle damage % | " +
                         "Legs % | Legs W of limit | Arms % | Arms W of limit | " +
                         "Back % | Back W of limit | Strength % | Held back |");
        lines.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
    }

    public static void WriteRow(StringBuilder lines, string timeLabel, string doing,
        double SpeedKmh, GlycogenPct GlycogenPct, ReserveTankPct CeilingPct, EimdPct EimdPct,
        ReserveTankPct LegsPct, double LegsWatts, ReserveTankPct ArmsPct, double ArmsWatts,
        ReserveTankPct BackPct, double BackWatts, StrengthPct StrengthPct, int cappedGroupCount)
    {
        lines.AppendLine($"| {timeLabel} | {doing} | " +
                         $"{SpeedKmh:0.0} | " +
                         $"{GlycogenPct:0.0} | " +
                         $"{CeilingPct:0.0} | " +
                         $"{EimdPct:0.0} | " +
                         $"{LegsPct:0.0} | " +
                         $"{WattsAgainstLimit(LegsWatts, GroupKind.Legs)} | " +
                         $"{ArmsPct:0.0} | " +
                         $"{WattsAgainstLimit(ArmsWatts, GroupKind.Arms)} | " +
                         $"{BackPct:0.0} | " +
                         $"{WattsAgainstLimit(BackWatts, GroupKind.Back)} | " +
                         $"{StrengthPct:0.0} | " +
                         $"{(cappedGroupCount > 0 ? cappedGroupCount.ToString() : "—")} |");
    }

    public static string WattsAgainstLimit(double Watts, GroupKind Group)
    {
        Fraction LineWatts = Energy.GroupLimitWatts[Group].W();
        string Mark = Fraction.Of(Watts) > LineWatts ? "!" : "";
        return $"{Watts:0}/{LineWatts:0}{Mark}";
    }
}
