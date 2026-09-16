namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>The keys file's content decides whether the judged tests run.
/// Parsing, the blank-field rule, and the skip messages
/// are driven here with injected file text, so the real file system is
/// untouched and no credential value is read out.</summary>
public sealed class JudgeSkipTests
{
    [Fact]
    public void Key_field_missing_when_the_file_holds_no_entries()
    {
        var missing = JudgeConfig.FindMissingKeyFields(
            JudgeConfig.ParseKeys("# notes\n\nOTHER=x\n"));
        Assert.Equal([JudgeConfig.ApiKeyField], missing);
    }

    [Fact]
    public void No_fields_missing_when_the_key_is_set()
    {
        var missing = JudgeConfig.FindMissingKeyFields(JudgeConfig.ParseKeys(
            "OPENROUTER_API_KEY=sk-or-v1-test\n"));
        Assert.Empty(missing);
    }

    [Fact]
    public void Blank_key_counts_as_missing()
    {
        var missing = JudgeConfig.FindMissingKeyFields(
            JudgeConfig.ParseKeys("OPENROUTER_API_KEY=  \n"));
        Assert.Equal([JudgeConfig.ApiKeyField], missing);
    }

    [Fact]
    public void Quoted_key_is_stripped()
    {
        var config = JudgeConfig.FromKeysText(
            "OPENROUTER_API_KEY=\"sk-or-v1-test\"\n");
        Assert.Equal("sk-or-v1-test", config.ApiKey);
    }

    [Fact]
    public void Comments_blanks_and_other_fields_are_skipped()
    {
        var config = JudgeConfig.FromKeysText(
            "# comment\n\nOTHER=x\nOPENROUTER_API_KEY = sk-or-v1-test\n");
        Assert.Equal("sk-or-v1-test", config.ApiKey);
    }

    [Fact]
    public void FromKeysText_builds_the_fixed_endpoint_and_model()
    {
        var config = JudgeConfig.FromKeysText(
            "OPENROUTER_API_KEY=sk-or-v1-test\n");
        Assert.Equal(JudgeConfig.DefaultBaseUrl, config.BaseUrl);
        Assert.Equal(JudgeConfig.JudgeModel, config.Model);
    }

    [Fact]
    public void Key_missing_throws_naming_field_and_file_not_value()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => JudgeConfig.FromKeysText("OPENROUTER_API_KEY=\n"));
        Assert.Contains(JudgeConfig.ApiKeyField, error.Message);
        Assert.Contains(JudgeConfig.KeysFilePath, error.Message);
        Assert.DoesNotContain("sk-or", error.Message);
    }

    [Fact]
    public void File_absent_skips_naming_the_file()
    {
        string message = JudgeConfig.FindMissingReason(null)!;
        Assert.Contains(JudgeConfig.KeysFilePath, message);
        Assert.DoesNotContain("\n", message);
    }

    [Fact]
    public void Usable_key_lets_the_tests_run()
    {
        Assert.Null(JudgeConfig.FindMissingReason(
            "OPENROUTER_API_KEY=sk-or-v1-test\n"));
    }

    [Fact]
    public void Blank_key_skips_naming_the_field_and_file()
    {
        string message =
            JudgeConfig.FindMissingReason("OPENROUTER_API_KEY=  \n")!;
        Assert.Contains(JudgeConfig.ApiKeyField, message);
        Assert.Contains(JudgeConfig.KeysFilePath, message);
        Assert.DoesNotContain("\n", message);
    }
}