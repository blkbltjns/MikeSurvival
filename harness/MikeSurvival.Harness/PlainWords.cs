using MikeSurvival.Model;

namespace MikeSurvival.Harness;

/// <summary>Plain-English renderers used by the day diaries: graded capability
/// self-reports and waking morning lines.</summary>
public static class PlainWords
{
    internal static string LegsReport(Body body)
        => body.GetStatus().LegsFelt;

    internal static string MorningLine(
        BodyState bodyState,
        bool hasYesterday,
        bool descentSoreness,
        int marchesCompleted)
        => FeltProse.MorningLine(
            bodyState.DescribeFeltOf(GroupKind.Legs),
            new MorningContext(
                hasYesterday,
                descentSoreness,
                marchesCompleted,
                bodyState.GlycogenStorePct >= GlycogenPct.Pct(95.0)));
}
