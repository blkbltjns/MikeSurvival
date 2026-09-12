namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>Scenario (a): the default harness run regenerates the
/// plausibility diaries; the LLM judge reads the day logs and rules on
/// them.</summary>
[Trait("Category", "LlmJudge")]
public sealed class DiariesJudgeTests
{
    [LlmJudgeFact]
    public async Task Regenerated_diaries_are_judged_plausible()
    {
        using var run = await HarnessRun.RunAsync("");
        using var client = JudgeClient.FromEnvironment();
        var verdicts = await client.JudgeAsync(
            JudgePrompt.DiariesScenario, run.ReadDiaries());
        JudgeAssertions.AssertAllDaysPlausible(
            verdicts, JudgePrompt.DiaryDayPrefixes);
    }
}
