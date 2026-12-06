namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>Short-timescale (seconds-to-minutes) physiology-plausibility judge
/// suite inspecting acute heart rate, HRR60, breathing recovery, uphill snow
/// load carriage, W' exhaustion pacing, and cold-wet shivering onset.</summary>
[Trait("Category", "LlmJudge")]
public sealed class ShortTimescaleJudgeTests
{
    private static readonly string[][] ExpectedDays =
    {
        new[] { "Day 1", "Snow", "Pack" },
        new[] { "Day 2", "Sprint", "Run", "Exhaustion" },
        new[] { "Day 3", "Cold", "Gale", "Shivering" },
    };

    [LlmJudgeFact]
    public async Task Short_timescale_cardio_and_thermal_transients_are_plausible()
    {
        using var run = await HarnessRun.RunAsync("short");
        using var client = JudgeClient.FromKeysFile();
        var verdicts = await client.JudgeAsync(
            JudgePrompt.ShortTimescaleScenario, run.ReadShortDiaries());
        JudgeAssertions.AssertAllDaysPlausible(verdicts, ExpectedDays);
    }
}
