namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>A fact that skips while the keys file is missing or holds no
/// usable key field, with a one-line reason naming the file and the field.
/// xUnit v2 decides a skip through FactAttribute.Skip, read at discovery —
/// which runs in the same host and environment as the execution — so the
/// judged tests skip cleanly and the suite stays green offline.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class LlmJudgeFactAttribute : FactAttribute
{
    public LlmJudgeFactAttribute()
    {
        string? reason = JudgeConfig.FindMissingReason(
            JudgeConfig.FindKeysFileText());
        if (reason is not null)
            Skip = reason;
    }
}