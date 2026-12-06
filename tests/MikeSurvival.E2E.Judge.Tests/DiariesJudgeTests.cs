namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>Scenario (a): the default harness run regenerates the
/// plausibility diaries; the LLM judge reads the day logs and rules on
/// them.</summary>
[Trait("Category", "LlmJudge")]
public sealed class DiariesJudgeTests
{
    private static readonly string[][] ExpectedDays =
    {
        new[] { "Day 1" },
        new[] { "Day 2" },
        new[] { "Day 3", "climb" },
        new[] { "Days 4", "Day 4", "Day 5", "Day 6", "march day" },
    };

    [LlmJudgeFact]
    public async Task Regenerated_diaries_are_judged_plausible()
    {
        using var run = await HarnessRun.RunAsync("");
        using var client = JudgeClient.FromKeysFile();
        var verdicts = await client.JudgeAsync(
            JudgePrompt.DiariesScenario, run.ReadDiaries());
        JudgeAssertions.AssertAllDaysPlausible(verdicts, ExpectedDays);
    }
}
