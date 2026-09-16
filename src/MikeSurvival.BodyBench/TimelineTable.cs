using System.Text;
using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>The fifteen-minute timeline table format: one row per sample of
/// what the body is doing and what state it is in. The load columns are each
/// group's share of the work actually performed in watts against its own
/// fresh sustainable limit, averaged over the sample window; a line marked !
/// means the group was drawing on its tank. Reserves are a percent of that
/// group's own full tank, so the three are not comparable to each other.</summary>
public static class TimelineTable
{
    /// <summary>Opens a timeline table: the heading and the column names.</summary>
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

    /// <summary>One sample row: the clock label, the act, the pace, the fuel
    /// store, the refill cap, the damage, each group's tank and load,
    /// the legs' strength, and how many groups are exhausted or holding a
    /// pace cap.</summary>
    public static void WriteRow(StringBuilder lines, string timeLabel, string doing,
        double SpeedKmh, double GlycogenPct, double CeilingPct, double EimdPct,
        double LegsPct, double LegsWatts, double ArmsPct, double ArmsWatts,
        double BackPct, double BackWatts, double StrengthPct, int cappedGroupCount)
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

    /// <summary>A group's load as its watts against its own sustainable limit, with
    /// the line marked when the group is drawing on its tank.</summary>
    public static string WattsAgainstLimit(double Watts, GroupKind Group)
    {
        double LineWatts = Energy.GroupLimitWatts[Group].Value;
        string Mark = Watts > LineWatts ? "!" : "";
        return $"{Watts:0}/{LineWatts:0}{Mark}";
    }
}
