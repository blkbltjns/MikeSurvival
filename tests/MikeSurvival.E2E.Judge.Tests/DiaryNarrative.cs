using System.Text.RegularExpressions;

namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>The survivor's felt-experience rendering of the day logs: what
/// they did and how they felt, with the simulator's internal meters kept
/// out of what the naive-reader judge reads. What the person did stays
/// (paces, distances, loads, food); how the body felt stays in their own
/// words. Carried-away: the heaviest-carry figure, the act inventory, the
/// refusal bookkeeping, and the pace-cap mechanism sentence — the felt
/// state those represent is rendered in plain words instead.</summary>
public static partial class DiaryNarrative
{
    private static readonly Regex RecoveryMechanism = new(
        ", and the body pays for it: overnight recovery[^.]*\\.",
        RegexOptions.Compiled);

    private const string CapMechanism =
        "capped — the pace cap holds while the legs refill; " +
        "it lifts when you stop";

    private const string CapFelt = "legs worn out — heavy and slow";

    /// <summary>The narrative rendering of the day logs (the diaries file
    /// with its header block already cut off).</summary>
    public static string FromDayLogs(string dayLogs)
    {
        var lines = dayLogs.Replace("\r\n", "\n").Split('\n');
        var rendered = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            if (line.StartsWith('|'))
                rendered.Add(RenderTableLine(line));
            else
                rendered.Add(RecoveryMechanism.Replace(line, "."));
        }
        return string.Join("\n", rendered);
    }

    /// <summary>The felt column is the row's last content cell; the header
    /// row renames it to the plain-words column title. The divider row
    /// passes through untouched.</summary>
    private static string RenderTableLine(string line)
    {
        var cells = line.Split('|');
        if (cells.Length > 1 && cells[1].Trim() == "---")
            return line;
        for (int i = cells.Length - 2; i > 0; i--)
        {
            var cell = cells[i].Trim();
            if (cell.Length == 0)
                continue;
            cells[i] = cell == "Legs"
                ? " How they felt "
                : " " + RenderFeltCell(cell) + " ";
            break;
        }
        return string.Join("|", cells);
    }

    /// <summary>One Legs cell, felt words only: the pace-cap mechanism
    /// sentence becomes the plain state it represents; the carry figure,
    /// the act inventory, and the refusal bookkeeping are dropped.</summary>
    private static string RenderFeltCell(string cell)
    {
        var text = cell.Replace(CapMechanism, CapFelt);
        var felt = text.Split(';')
            .Select(part => part.Trim())
            .Where(part => part.Length > 0)
            .Where(part => !part.StartsWith(
                "heaviest one-hand carry", StringComparison.Ordinal))
            .Where(part => part != "every reported act available")
            .Where(part => !part.StartsWith(
                "refused for force", StringComparison.Ordinal));
        var kept = string.Join("; ", felt);
        return kept.Length > 0 ? kept : "—";
    }
}
