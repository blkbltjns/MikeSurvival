using System;
using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>The plain-words renderers the day diaries are written in: graded
/// capability self-reports, soreness, the force report, and the clock label.
/// The labels are observable and the thresholds mapping state to labels are
/// rendering choices, not model constants.</summary>
public static class PlainWords
{
    /// <summary>Graded capability self-report, rendered from state. The
    /// graded feel composes the legs' three felt components — the wind off
    /// the above-limit drain (the effort above the group's own line, silent
    /// at rest and sleep), the muscle off the strength, the sore off the
    /// descent damage — through the phrase bank's composition
    /// (<see cref="MikeSurvival.Model.FeltProse"/>); each speaks its own
    /// word, the worst leading. The acute states (out of fuel, drained
    /// past the exhaustion threshold, a held pace cap) override the graded
    /// feel: they are now-states, not cumulative ones. The composition is the
    /// body's own felt query; the diary renders it. This is the tiredness
    /// half of the report; <see cref="Capability"/> is the force half.</summary>
    public static string Legs(BodyState bodyState)
        => new Body(bodyState).GetStatus().LegsFelt;

    /// <summary>The morning row's waking prose: the legs' felt components at
    /// the wake state, composed through the phrase bank's morning voice with
    /// what yesterday did to the legs — a descent, the marches already in
    /// them — and whether the body woke fed. Day 1 has no yesterday, and the
    /// context says so: no slot names a descent or a march that never
    /// happened. The seed is the wake state's own numbers, so the same
    /// morning always wakes to the same words, and the sleep row and the
    /// next morning's row carry the same line.</summary>
    public static string Morning(BodyState bodyState, bool HasYesterday,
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

    /// <summary>The damage band the diary names, cut where the body's own felt
    /// bands cut it: one body is one severity in the diary and on the screen.</summary>
    public static string Soreness(EimdPct EimdPct) =>
        EimdPct >= MuscleGroup.SoreBands[0].MinPct ? "legs badly sore, stiff"
        : EimdPct >= MuscleGroup.SoreBands[1].MinPct ? "legs noticeably sore"
        : EimdPct >= MuscleGroup.SoreBands[2].MinPct ? "mild leg ache"
        : "legs fine";

    /// <summary>The timeline's clock label, hour and minute.</summary>
    public static string LabelHours(HourOfDay hours)
    {
        int hour = (int)Math.Floor(hours.Value) % 24;
        int minute = (int)Math.Round((hours.Value - Math.Floor(hours.Value)) * 60.0);
        if (minute == 60) { minute = 0; hour = (hour + 1) % 24; }
        return $"{hour:00}:{minute:00}";
    }
}
