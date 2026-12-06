using System;
using MikeSurvival.Model;

namespace MikeSurvival.Harness;

/// <summary>The plain-words renderers the day diaries are written in: graded
/// capability self-reports, soreness, the force report, and the clock label.</summary>
public static class PlainWords
{
    public static string LegsReport(BodyState bodyState)
        => new Body(bodyState).GetStatus().LegsFelt;

    public static string MorningLine(BodyState bodyState, bool HasYesterday,
        bool DescentSoreness, int MarchesCompleted)
        => FeltProse.MorningLine(bodyState.DescribeFeltOf(GroupKind.Legs),
            new MorningContext(HasYesterday, DescentSoreness, MarchesCompleted,
                bodyState.GlycogenStorePct >= GlycogenPct.Pct(95.0)),
            FeltProse.SeedOf(
                bodyState.AboveLimitDrainWattsOf(GroupKind.Legs),
                bodyState.ReserveLegsPct, bodyState.StrengthLevelLegsPct,
                bodyState.EimdPct));

    public static string Capability(BodyState bodyState) => bodyState.CapabilityReport();

    public static string FormatClockTime(HourOfDay hours)
    {
        double HoursNum = hours.Hours().ToDisplayDouble();
        int hour = (int)Math.Floor(HoursNum) % 24;
        int minute = (int)Math.Round((HoursNum - Math.Floor(HoursNum)) * 60.0);
        if (minute == 60) { minute = 0; hour = (hour + 1) % 24; }
        return $"{hour:00}:{minute:00}";
    }
}
