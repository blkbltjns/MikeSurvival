using System;
using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>The plain-words renderers the day diaries are written in: graded
/// capability self-reports, soreness, the force report, and the clock label.</summary>
public static class PlainWords
{
    /// <summary>The legs' graded felt self-report, rendered from state. The
    /// tiredness half of the report; <see cref="Capability"/> is the force
    /// half.</summary>
    public static string LegsReport(BodyState bodyState)
        => new Body(bodyState).GetStatus().LegsFelt;

    /// <summary>The morning row's waking line: the legs' felt state at the
    /// wake, what yesterday did to the legs, and whether the body woke fed.
    /// Deterministic for a given wake state.</summary>
    public static string MorningLine(BodyState bodyState, bool HasYesterday,
        bool DescentSoreness, int MarchesCompleted)
        => FeltProse.MorningLine(bodyState.DescribeFeltOf(GroupKind.Legs),
            new MorningContext(HasYesterday, DescentSoreness, MarchesCompleted,
                bodyState.GlycogenStorePct.Value >= 95.0),
            FeltProse.SeedOf(
                bodyState.AboveLimitDrainWattsOf(GroupKind.Legs),
                bodyState.ReserveLegsPct, bodyState.StrengthLevelLegsPct,
                bodyState.EimdPct));

    /// <summary>The force half of the report: what the body can still lift, what
    /// its strength refuses, and which parts are failing. Strength loss and
    /// reserve tiredness are different states, and the diary has to show both.</summary>
    public static string Capability(BodyState bodyState) => bodyState.CapabilityReport();

    /// <summary>The diary's damage band, cut at the body's own felt-band
    /// thresholds.</summary>
    public static string SorenessText(EimdPct EimdPct) =>
        EimdPct >= MuscleGroup.SoreBands[0].MinPct ? "legs badly sore, stiff"
        : EimdPct >= MuscleGroup.SoreBands[1].MinPct ? "legs noticeably sore"
        : EimdPct >= MuscleGroup.SoreBands[2].MinPct ? "mild leg ache"
        : "legs fine";

    /// <summary>The timeline's clock label, hour and minute.</summary>
    public static string FormatClockTime(HourOfDay hours)
    {
        int hour = (int)Math.Floor(hours.Value) % 24;
        int minute = (int)Math.Round((hours.Value - Math.Floor(hours.Value)) * 60.0);
        if (minute == 60) { minute = 0; hour = (hour + 1) % 24; }
        return $"{hour:00}:{minute:00}";
    }
}
