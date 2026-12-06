namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>The agent-run e2e: the survivor's own decisions drive the
/// golden route, and the LLM judge rules on the diary that comes out.</summary>
[Trait("Category", "LlmJudge")]
public sealed class AgentRunJudgeTests
{
    private static readonly string[][] ExpectedDays =
    {
        new[] { "20-mile", "walk", "decision", "day" },
    };

    [LlmJudgeFact]
    public async Task Unloaded_agent_run_diary_is_judged_plausible()
    {
        using var run = await AgentRunRun.RunUnloadedAsync();
        using var client = JudgeClient.FromKeysFile();
        var verdicts = await client.JudgeAsync(
            JudgePrompt.AgentRunScenario, run.ReadDiary());
        Assert.True(verdicts.Count > 0,
            "The judge returned no verdicts for the agent diary.");
        JudgeAssertions.AssertAllDaysPlausible(verdicts, ExpectedDays);
    }
}
