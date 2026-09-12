namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>A fact that skips while any judge env var is unset, with a
/// one-line reason naming them. xUnit v2 decides a skip through
/// FactAttribute.Skip, read at discovery — which runs in the same host and
/// environment as the execution — so the judged tests skip cleanly and the
/// suite stays green offline.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class LlmJudgeFactAttribute : FactAttribute
{
    public LlmJudgeFactAttribute()
    {
        var missing = JudgeConfig.MissingEnvVars();
        if (missing.Count > 0)
            Skip = JudgeConfig.SkipMessage(missing);
    }
}
