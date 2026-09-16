namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>The artifacts the judged tests read, cut to the day logs: the
/// diaries file's own header block — with its output contract — stays out
/// of what the judge sees.</summary>
public sealed class JudgePromptTests
{
    [Fact]
    public void Diary_artifact_starts_at_the_first_day_heading()
    {
        string artifact = JudgePrompt.ExtractDiaryArtifact("""
            # Field Logs — Plausibility Review

            Output contract — return ONLY a JSON array:
            []

            ---

            # Day 1 — Hill Walk

            | Time | Terrain |
            |---|---|
            | 06:00–07:00 | hill trail |
            """);
        Assert.StartsWith("# Day 1 — Hill Walk", artifact);
        Assert.DoesNotContain("Output contract", artifact);
        Assert.Contains("hill trail", artifact);
    }

    [Fact]
    public void Diary_artifact_without_day_headings_is_a_plain_error()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => JudgePrompt.ExtractDiaryArtifact("nothing here"));
        Assert.Contains("no day headings", error.Message);
    }

    [Fact]
    public void Climb_artifact_starts_at_the_table_header()
    {
        string artifact = JudgePrompt.ExtractClimbArtifact("""
            Diaries written to artifacts/plausibility/diaries.md
            hour  glycogen  legs  arms  back  refill cap  damage  exhausted  out of fuel  km
              7.0   57.4   57.4   57.4   57.4   57.4    0.0  False  False    3.24
            """);
        Assert.StartsWith("hour", artifact);
        Assert.DoesNotContain("Diaries written", artifact);
        Assert.Contains("3.24", artifact);
    }

    [Fact]
    public void Climb_artifact_without_table_header_is_a_plain_error()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => JudgePrompt.ExtractClimbArtifact("no table here"));
        Assert.Contains("no table header line", error.Message);
    }

    [Fact]
    public void User_content_carries_scenario_then_artifact()
    {
        string content = JudgePrompt.UserContent("scenario words", "artifact words");
        Assert.Contains("scenario words", content);
        Assert.Contains("<artifact>", content);
        Assert.Contains("artifact words", content);
        Assert.StartsWith("scenario words", content);
    }
}
