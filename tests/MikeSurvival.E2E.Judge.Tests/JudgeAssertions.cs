namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>Shared assertions over the judge's verdicts: every day
/// plausible, every expected day judged, and the judge's own words printed
/// verbatim in the failure.</summary>
public static class JudgeAssertions
{
    public static void AssertAllDaysPlausible(
        IReadOnlyList<DayVerdict> verdicts, params string[] expectedDayPrefixes)
    {
        var failures = verdicts.Where(verdict => !verdict.Plausible).ToList();
        Assert.True(failures.Count == 0, FailureReport(failures));
        var unjudged = expectedDayPrefixes
            .Where(prefix => !verdicts.Any(verdict =>
                verdict.Day.Contains(prefix, StringComparison.OrdinalIgnoreCase)
                || verdict.Notes.Contains(prefix, StringComparison.OrdinalIgnoreCase)
                || verdict.ImplausibleElements.Any(element =>
                    element.Contains(prefix, StringComparison.OrdinalIgnoreCase))))
            .ToList();
        Assert.True(unjudged.Count == 0,
            "The judge returned no verdict covering: " +
            string.Join(", ", unjudged) + ".");
    }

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
