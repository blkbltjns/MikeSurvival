using System.Text.RegularExpressions;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The rendered diary is the artefact the plausibility panel reads, so
/// its ledger has to hold together on its own: rows that tile the day without
/// overlap, a distance each row can account for at its stated pace, and day
/// totals that are the sum of the rows above them. A contradiction here reads
/// to a judge as a model fault when it is a rendering fault.</summary>
public class DiaryLedgerTests
{
    private static readonly string DiaryPath = Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "artifacts", "plausibility", "diaries.md");

    /// <summary>One parsed diary row: the clock span, the pace if it has one,
    /// and the kilometres the row covers.</summary>
    private sealed record Row(string Span, string Surface, double PaceKmh,
        double DistanceKm, bool Moves);

    /// <summary>One table: a day's rows plus any total that day states. One
    /// heading can hold several of these — the climb section holds two days.</summary>
    private sealed class Ledger
    {
        public List<Row> Rows { get; } = new();
        public double? StatedTotalKm { get; set; }
        public string ClosingLabel =>
            Rows.Count == 0 ? "?" : Rows[^1].Span;
    }

    private sealed record Section(string Title, List<Ledger> Ledgers);

    private static List<Section> ParseDiary()
    {
        var sections = new List<Section>();
        Section? current = null;
        Ledger? ledger = null;
        foreach (string raw in File.ReadAllLines(DiaryPath))
        {
            string line = raw.TrimEnd();
            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                current = new Section(line[2..].Trim(), new List<Ledger>());
                sections.Add(current);
                ledger = null;
                continue;
            }
            if (current is null) continue;

            if (!line.StartsWith('|')) continue;
            string[] cells = line.Trim('|').Split('|');
            if (cells.Length < 7) continue;
            string span = cells[0].Trim();
            if (span is "Time" || span.StartsWith("---"))
            {
                ledger = new Ledger();
                current.Ledgers.Add(ledger);
                continue;
            }
            if (ledger is null) continue;

            string paceCell = cells[3].Trim();
            string distanceCell = cells[4].Trim();
            bool moves = paceCell.Contains("km/h", StringComparison.Ordinal);
            double paceKmh = moves
                ? double.Parse(paceCell.Replace(" km/h", ""),
                    System.Globalization.CultureInfo.InvariantCulture)
                : 0.0;
            double distanceKm = distanceCell.Contains("km", StringComparison.Ordinal)
                ? double.Parse(distanceCell.Replace(" km", ""),
                    System.Globalization.CultureInfo.InvariantCulture)
                : 0.0;
            ledger.Rows.Add(new Row(span, cells[1].Trim(), paceKmh, distanceKm, moves));

            // A day's total is stated in the row that closes the day, as
            // "<n> km ... total" or "... complete — <n> km". The sleep row's
            // 0.0 km is neither.
            Match claim = Regex.Match(line, @"(\d+(?:\.\d+)?) km[^|]*total",
                RegexOptions.IgnoreCase);
            if (!claim.Success)
                claim = Regex.Match(line, @"complete\D*(\d+(?:\.\d+)?) km",
                    RegexOptions.IgnoreCase);
            if (claim.Success)
                ledger.StatedTotalKm = double.Parse(claim.Groups[1].Value,
                    System.Globalization.CultureInfo.InvariantCulture);
        }
        return sections.Where(section => section.Ledgers.Count > 0).ToList();
    }

    private static double HoursIn(string span)
    {
        Match match = Regex.Match(span, @"^(\d\d):(\d\d)[–-](\d\d):(\d\d)$");
        if (!match.Success) return 0.0;
        double start = int.Parse(match.Groups[1].Value) * 60
            + int.Parse(match.Groups[2].Value);
        double end = int.Parse(match.Groups[3].Value) * 60
            + int.Parse(match.Groups[4].Value);
        if (end <= start) end += 24 * 60;
        return (end - start) / 60.0;
    }

    private static List<Section> Diary => ParseDiary();

    [Fact]
    public void EveryRowDistanceIsItsOwnPaceOverItsOwnSpan()
    {
        // A judge reads pace against distance. If they disagree the day looks
        // physically impossible when the simulation is fine.
        foreach (Section section in Diary)
            foreach (Ledger ledger in section.Ledgers)
                foreach (Row row in ledger.Rows)
                {
                    if (!row.Moves) continue;
                    double hours = HoursIn(row.Span);
                    Assert.True(hours > 0.0,
                        $"{section.Title}: row '{row.Span}' moves but has no clock span.");
                    double expectedKm = row.PaceKmh * hours;
                    Assert.True(Math.Abs(expectedKm - row.DistanceKm) <= 0.06,
                        $"{section.Title}: row '{row.Span}' states {row.PaceKmh:0.0} km/h " +
                        $"over {hours:0.00} h = {expectedKm:0.00} km, but shows " +
                        $"{row.DistanceKm:0.00} km.");
                }
    }

    [Fact]
    public void HourlyRowsTileTheDayWithoutOverlapOrGap()
    {
        // One activity per hour: an hour that starts before the last one ended
        // claims the character was in two places at once. Checked per ledger,
        // because a night's sleep legitimately crosses midnight into the next
        // day's first row.
        foreach (Section section in Diary)
            foreach (Ledger ledger in section.Ledgers)
            {
                var spans = new List<(int Start, int End)>();
                foreach (Row row in ledger.Rows)
                {
                    Match match = Regex.Match(row.Span,
                        @"^(\d\d):(\d\d)[–-](\d\d):(\d\d)$");
                    if (!match.Success) continue;
                    int start = int.Parse(match.Groups[1].Value) * 60
                        + int.Parse(match.Groups[2].Value);
                    int end = int.Parse(match.Groups[3].Value) * 60
                        + int.Parse(match.Groups[4].Value);
                    if (end <= start) end += 24 * 60;
                    spans.Add((start, end));
                }
                for (int i = 1; i < spans.Count; i++)
                    Assert.True(spans[i].Start >= spans[i - 1].End,
                        $"{section.Title}: a row starting at {spans[i].Start / 60:00}:" +
                        $"{spans[i].Start % 60:00} begins before the previous row ended " +
                        $"({spans[i - 1].End / 60:00}:{spans[i - 1].End % 60:00}).");
            }
    }

    [Fact]
    public void EveryDayStatesATotalAndTheRowsSumToIt()
    {
        // A total that is not the sum of its rows is the plainest contradiction
        // a diary can carry, and it is the one both judges caught.
        foreach (Section section in Diary)
            foreach (Ledger ledger in section.Ledgers)
            {
                double movedKm = ledger.Rows.Where(row => row.Moves)
                    .Sum(row => row.DistanceKm);
                if (ledger.Rows.Count == 0) continue;
                Assert.True(ledger.StatedTotalKm.HasValue,
                    $"{section.Title}: the day ending '{ledger.ClosingLabel}' states no " +
                    $"total, so a judge cannot check its rows ({movedKm:0.0} km).");
                Assert.True(Math.Abs(ledger.StatedTotalKm!.Value - movedKm) <= 0.6,
                    $"{section.Title}: the day ending '{ledger.ClosingLabel}' states " +
                    $"{ledger.StatedTotalKm.Value:0.0} km but its rows sum to " +
                    $"{movedKm:0.0} km.");
            }
    }

    [Fact]
    public void TheDiaryExists()
    {
        Assert.True(File.Exists(DiaryPath),
            $"No rendered diary at {Path.GetFullPath(DiaryPath)}. Run the harness " +
            "with no arguments (or 'diaries') before the suite.");
    }
}
