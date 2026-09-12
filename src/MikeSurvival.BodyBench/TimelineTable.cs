using System.Text;
using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>The fifteen-minute timeline table format: what the body is doing
/// and what state it is in, one row per sample. The load columns are each
/// group's share of the work actually performed in watts against its own
/// fresh sustainable line, averaged over the sample window; a line marked !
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
        lines.AppendLine("| Time | Doing | km/h | Glycogen% | Ceiling% | EIMD% | " +
                         "Legs% | Legs load W/line | Arms% | Arms load W/line | " +
                         "Trunk% | Trunk load W/line | Strength% | Capped |");
        lines.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
    }

    /// <summary>One sample row: the clock label, the act, the pace, the fuel
    /// store and damage behind the tanks' ceiling, each group's tank and load,
    /// the legs' strength, and how many groups are capped.</summary>
    public static void Row(StringBuilder lines, string timeLabel, string doing,
        double SpeedKmh, double GlycogenPct, double CeilingPct, double EimdPct,
        double LegsPct, double LegsWatts, double ArmsPct, double ArmsWatts,
        double TrunkPct, double TrunkWatts, double StrengthPct, int CappedCount)
    {
        lines.AppendLine($"| {timeLabel} | {doing} | " +
                         $"{SpeedKmh:0.0} | " +
                         $"{GlycogenPct:0.0} | " +
                         $"{CeilingPct:0.0} | " +
                         $"{EimdPct:0.0} | " +
                         $"{LegsPct:0.0} | " +
                         $"{WattsAgainstLine(LegsWatts, MuscleGroup.Legs)} | " +
                         $"{ArmsPct:0.0} | " +
                         $"{WattsAgainstLine(ArmsWatts, MuscleGroup.Arms)} | " +
                         $"{TrunkPct:0.0} | " +
                         $"{WattsAgainstLine(TrunkWatts, MuscleGroup.Trunk)} | " +
                         $"{StrengthPct:0.0} | " +
                         $"{(CappedCount > 0 ? CappedCount.ToString() : "—")} |");
    }

    /// <summary>A group's load as its watts against its own sustainable line, with
    /// the line marked when the group is drawing on its tank.</summary>
    public static string WattsAgainstLine(double Watts, MuscleGroup Group)
    {
        double LineWatts = Energy.GroupLineWatts[Group].Value;
        string Mark = Watts > LineWatts ? "!" : "";
        return $"{Watts:0}/{LineWatts:0}{Mark}";
    }
}
