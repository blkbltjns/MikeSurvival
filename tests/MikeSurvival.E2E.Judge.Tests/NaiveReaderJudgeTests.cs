namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>Scenario (a), the naive reader: the default harness run regenerates
/// the diaries, the narrative strip renders the survivor's felt experience,
/// and the naive-reader judge answers whether the days ring true. Both
/// judges must pass for the suite to be green.</summary>
[Trait("Category", "LlmJudge")]
public sealed class NaiveReaderJudgeTests
{
    [LlmJudgeFact]
    public async Task Regenerated_days_read_as_real_experience()
    {
        using var run = await HarnessRun.RunAsync("");
        using var client = JudgeClient.FromKeysFile();
        var narrative = DiaryNarrative.FromDayLogs(run.ReadDiaries());
        var verdicts = await client.JudgeFeelRealAsync(
            JudgePrompt.NaiveReaderScenario, narrative);
        JudgeAssertions.AssertAllDaysFeelReal(verdicts,
            new[] { "Day 1" },
            new[] { "Day 2" },
            new[] { "Day 3", "climb" },
            new[] { "Days 4", "Day 4", "Day 5", "Day 6", "march day" });
    }
}
