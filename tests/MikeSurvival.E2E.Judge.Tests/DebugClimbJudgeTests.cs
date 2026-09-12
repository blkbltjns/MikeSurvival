namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>Scenario (b): the debug-climb harness run prints the climb
/// day's hourly table on stdout; the LLM judge reads the table and rules on
/// the day.</summary>
[Trait("Category", "LlmJudge")]
public sealed class DebugClimbJudgeTests
{
    [LlmJudgeFact]
    public async Task Debug_climb_table_is_judged_plausible()
    {
        using var run = await HarnessRun.RunAsync("debug-climb");
        Assert.True(run.ExitCode == 0,
            $"The harness exited {run.ExitCode}. Stderr: " +
            VerdictParser.Snippet(run.StdError));
        using var client = JudgeClient.FromEnvironment();
        var verdicts = await client.JudgeAsync(
            JudgePrompt.ClimbScenario, JudgePrompt.ClimbArtifact(run.StdOut));
        JudgeAssertions.AssertAllDaysPlausible(verdicts, new[] { "climb" });
    }
}
