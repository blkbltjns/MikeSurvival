namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>Shared assertions over the judge's verdicts: every day
/// plausible, every expected day judged, and the judge's own words printed
/// verbatim in the failure.</summary>
public static class JudgeAssertions
{
    /// <summary>Every group is one artifact block; the group's strings are
    /// the acceptable ways the judge may title it (its own titling varies —
    /// "Days 4–6", "Day 4" through "Day 6", "the march days"). A group is
    /// covered when any verdict's text mentions any alternative.</summary>
    public static void AssertAllDaysPlausible(
        IReadOnlyList<DayVerdict> verdicts,
        params string[][] expectedDayPrefixGroups)
    {
        var failures = verdicts.Where(verdict => !verdict.Plausible).ToList();
        Assert.True(failures.Count == 0, FailureReport(failures));
        var unjudged = expectedDayPrefixGroups
            .Where(group => !verdicts.Any(verdict =>
            {
                string Text = Normalize(verdict.Day + " " + verdict.Notes + " " +
                    string.Join(" ", verdict.ImplausibleElements));
                return group.Any(prefix => Normalize(prefix)
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .All(word => Text.Contains(word)));
            }))
            .ToList();
        Assert.True(unjudged.Count == 0,
            "The judge returned no verdict covering: " +
            string.Join(", ", unjudged.Select(g => g[0])) + ".");
    }

    /// <summary>The naive-reader check: every day must ring true, every
    /// expected day judged, and whatever read wrong or artificial printed
    /// verbatim in the failure.</summary>
    public static void AssertAllDaysFeelReal(
        IReadOnlyList<FeelsRealVerdict> verdicts,
        params string[][] expectedDayPrefixGroups)
    {
        var failures = verdicts.Where(verdict => !verdict.FeelsReal).ToList();
        Assert.True(failures.Count == 0, FeelsRealFailureReport(failures));
        var unjudged = expectedDayPrefixGroups
            .Where(group => !verdicts.Any(verdict =>
            {
                string Text = Normalize(verdict.Day + " " +
                    string.Join(" ", verdict.OffNotes));
                return group.Any(prefix => Normalize(prefix)
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .All(word => Text.Contains(word)));
            }))
            .ToList();
        Assert.True(unjudged.Count == 0,
            "The naive reader returned no verdict covering: " +
            string.Join(", ", unjudged.Select(g => g[0])) + ".");
    }

    private static string FeelsRealFailureReport(
        List<FeelsRealVerdict> failures) =>
        "The naive reader ruled the days not real:\n" +
        string.Join("\n---\n", failures.Select(verdict =>
            verdict.Day + "\nOff notes: " +
            (verdict.OffNotes.Count > 0
                ? string.Join("; ", verdict.OffNotes)
                : "(none listed)")));

    /// <summary>Lowercase letters and digits only, so "Day 4–6", "Days 4-6"
    /// and "day 4" all collapse to comparable text.</summary>
    private static string Normalize(string text) =>
        string.Concat(text.ToLowerInvariant().Where(char.IsLetterOrDigit));

    /// <summary>The judge's reasons, verbatim, one block per failed
    /// day.</summary>
    private static string FailureReport(List<DayVerdict> failures) =>
        "Judge ruled implausible:\n" + string.Join("\n---\n", failures.Select(
            verdict =>
                verdict.Day + "\nImplausible elements: " +
                (verdict.ImplausibleElements.Count > 0
                    ? string.Join("; ", verdict.ImplausibleElements)
                    : "(none listed)") +
                "\nNotes: " + verdict.Notes));
}
