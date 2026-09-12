namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>The skip gate: which judge env vars are missing decides whether
/// the judged tests run. The decision is driven here with an injected
/// lookup, so the process environment is untouched and no credential value
/// is read out.</summary>
public sealed class JudgeGateTests
{
    [Fact]
    public void All_three_vars_missing_when_nothing_is_set()
    {
        var missing = JudgeConfig.MissingEnvVars(_ => null);
        Assert.Equal(JudgeConfig.EnvVars, missing);
    }

    [Fact]
    public void No_vars_missing_when_all_are_set()
    {
        var missing = JudgeConfig.MissingEnvVars(name => name + "-value");
        Assert.Empty(missing);
    }

    [Fact]
    public void Blank_value_counts_as_missing()
    {
        var missing = JudgeConfig.MissingEnvVars(name =>
            name == JudgeConfig.ApiKeyVar ? "  " : name + "-value");
        Assert.Equal([JudgeConfig.ApiKeyVar], missing);
    }

    [Fact]
    public void Skip_message_names_the_vars_only()
    {
        string message = JudgeConfig.SkipMessage(JudgeConfig.EnvVars);
        Assert.Equal(
            "LLM judge skipped — set MIKESURVIVAL_JUDGE_BASEURL, " +
            "MIKESURVIVAL_JUDGE_APIKEY, MIKESURVIVAL_JUDGE_MODEL.", message);
        Assert.DoesNotContain("\n", message);
    }
}
