namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>Verdict parsing over canned judge replies — clean JSON, JSON
/// wrapped in prose, and malformed replies — no network.</summary>
public sealed class VerdictParsingTests
{
    private const string CleanJson = """
        [
          {"day": "Day 1 — Hill Walk", "plausible": true, "implausibleElements": [], "notes": "none"},
          {"day": "Day 2 — Loaded March Day", "plausible": false,
           "implausibleElements": ["25 kg at 6.5 km/h in the afternoon"],
           "notes": "The second march holds the morning's pace on 25 kg after a 6.5 km morning march on an 800 kcal midday ration."}
        ]
        """;

    private const string ProseWrapped = """
        Here is my judgment of the day logs:

        ```json
        [
          {"day": "Climb day", "plausible": true, "implausibleElements": [], "notes": "none"}
        ]
        ```

        The pace collapse on the climb looks right to me.
        """;

    private const string ObjectWrapped = """
        My ruling:
        {"verdicts": [
          {"day": "Day 1 — Hill Walk", "plausible": true, "implausibleElements": [], "notes": "none"}
        ]}
        Hope that helps.
        """;

    [Fact]
    public void Clean_array_parses_into_verdicts()
    {
        var verdicts = VerdictParser.Parse(CleanJson);
        Assert.Equal(2, verdicts.Count);
        Assert.True(verdicts[0].Plausible);
        Assert.Equal("Day 1 — Hill Walk", verdicts[0].Day);
        Assert.Empty(verdicts[0].ImplausibleElements);
        Assert.Equal("none", verdicts[0].Notes);
        Assert.False(verdicts[1].Plausible);
        Assert.Equal(
            ["25 kg at 6.5 km/h in the afternoon"],
            verdicts[1].ImplausibleElements);
        Assert.Contains("800 kcal midday ration", verdicts[1].Notes);
    }

    [Fact]
    public void Prose_wrapped_fenced_json_parses()
    {
        var verdicts = VerdictParser.Parse(ProseWrapped);
        var day = Assert.Single(verdicts);
        Assert.Equal("Climb day", day.Day);
        Assert.True(day.Plausible);
    }

    [Fact]
    public void Object_wrapped_json_parses()
    {
        var verdicts = VerdictParser.Parse(ObjectWrapped);
        var day = Assert.Single(verdicts);
        Assert.Equal("Day 1 — Hill Walk", day.Day);
        Assert.True(day.Plausible);
    }

    [Fact]
    public void Reply_without_json_is_a_plain_error()
    {
        var error = Assert.Throws<JudgeProtocolException>(
            () => VerdictParser.Parse("I cannot judge this without the logs."));
        Assert.Contains("no JSON", error.Message);
    }

    [Fact]
    public void Malformed_json_is_a_plain_error()
    {
        var error = Assert.Throws<JudgeProtocolException>(
            () => VerdictParser.Parse("""
                [ {"day": "Day 1", "plausible": tru} ]
                """));
        Assert.Contains("no parseable JSON", error.Message);
    }

    [Fact]
    public void Unclosed_json_is_a_plain_error()
    {
        var error = Assert.Throws<JudgeProtocolException>(
            () => VerdictParser.Parse("""
                [ {"day": "Day 1", "plausible": tru
                """));
        Assert.Contains("no closing ']'", error.Message);
    }
}
