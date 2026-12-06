namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>End-to-end physiology-plausibility judge suite for the coupled
/// nutrition, thermoregulation/clothing, hydration/sodium, and cardiovascular
/// scenarios.</summary>
[Trait("Category", "LlmJudge")]
public sealed class VitalsJudgeTests
{
    private static readonly string[][] ExpectedDays =
    {
        new[] { "Day 1", "Hot", "Desert" },
        new[] { "Day 2", "Cold", "Rain" },
        new[] { "Days 3", "Day 3", "Day 4", "Fast" },
    };

    [LlmJudgeFact]
    public async Task Vitals_scenarios_are_judged_physiologically_plausible()
    {
        using var run = await HarnessRun.RunAsync("vitals");
        using var client = JudgeClient.FromKeysFile();
        var verdicts = await client.JudgeAsync(
            JudgePrompt.VitalsDiariesScenario, run.ReadVitalsDiaries());
        JudgeAssertions.AssertAllDaysPlausible(verdicts, ExpectedDays);
    }
}
