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

    public static void WriteRow(
        StringBuilder lines,
        string timeLabel,
        string doing,
        double speedKmh,
        GlycogenPct glycogenPct,
        ReserveTankPct ceilingPct,
        MuscleDamagePct muscleDamagePct,
        ReserveTankPct legsPct,
        double legsWatts,
        PowerW legsLimitWatts,
        ReserveTankPct armsPct,
        double armsWatts,
        PowerW armsLimitWatts,
        ReserveTankPct backPct,
        double backWatts,
        PowerW backLimitWatts,
        StrengthPct strengthPct,
        int heldBackGroupCount)
    {
        string heldBackText = heldBackGroupCount > 0
            ? heldBackGroupCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "—";
        lines.AppendLine(FormattableString.Invariant(
            $"| {timeLabel} | {doing} | {speedKmh:0.0} | {glycogenPct.Percent():0.0} | {ceilingPct.Percent():0.0} | {muscleDamagePct.Percent():0.0} | {legsPct.Percent():0.0} | {WattsAgainstLimit(legsWatts, legsLimitWatts)} | {armsPct.Percent():0.0} | {WattsAgainstLimit(armsWatts, armsLimitWatts)} | {backPct.Percent():0.0} | {WattsAgainstLimit(backWatts, backLimitWatts)} | {strengthPct.Percent():0.0} | {heldBackText} |"));
    }

    public static string WattsAgainstLimit(double watts, PowerW liveLimitWatts)
    {
        double limitWatts = liveLimitWatts.W().ToDisplayDouble();
        string mark = watts > limitWatts ? "!" : "";
        return FormattableString.Invariant($"{watts:0}/{limitWatts:0}{mark}");
    }
}
