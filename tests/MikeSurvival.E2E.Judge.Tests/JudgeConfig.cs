namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>The judge endpoint configuration, read from the environment.
/// Values are checked for presence and sent as bearer auth; they are never
/// printed.</summary>
public sealed record JudgeConfig(string BaseUrl, string ApiKey, string Model)
{
    public const string BaseUrlVar = "MIKESURVIVAL_JUDGE_BASEURL";
    public const string ApiKeyVar = "MIKESURVIVAL_JUDGE_APIKEY";
    public const string ModelVar = "MIKESURVIVAL_JUDGE_MODEL";

    public static readonly IReadOnlyList<string> EnvVars =
        [BaseUrlVar, ApiKeyVar, ModelVar];

    /// <summary>The env var names that are unset or blank — empty when the
    /// judge is configured. Only presence is checked; no value is read
    /// out.</summary>
    public static IReadOnlyList<string> MissingEnvVars(
        Func<string, string?>? lookup = null)
    {
        lookup ??= Environment.GetEnvironmentVariable;
        return EnvVars.Where(name => string.IsNullOrWhiteSpace(lookup(name)))
            .ToList();
    }

    /// <summary>The one-line instruction the judged tests print when they
    /// skip: which variables to set, names only.</summary>
    public static string SkipMessage(IReadOnlyList<string> missingVars) =>
        "LLM judge skipped — set " + string.Join(", ", missingVars) + ".";

    /// <summary>Reads the three variables from the process environment.
    /// Throws when one is missing, naming the variable and never the
    /// value.</summary>
    public static JudgeConfig FromEnvironment()
    {
        var missing = MissingEnvVars();
        if (missing.Count > 0)
            throw new InvalidOperationException(SkipMessage(missing));
        return new JudgeConfig(
            Environment.GetEnvironmentVariable(BaseUrlVar)!.Trim(),
            Environment.GetEnvironmentVariable(ApiKeyVar)!.Trim(),
            Environment.GetEnvironmentVariable(ModelVar)!.Trim());
    }
}
