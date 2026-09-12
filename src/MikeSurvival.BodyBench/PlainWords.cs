using System;
using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>The plain-words renderers the day diaries are written in: graded
/// capability self-reports, soreness, the force report, and the clock label.
/// The labels are observable and the thresholds mapping state to labels are
/// rendering choices, not model constants.</summary>
public static class PlainWords
{
    /// <summary>Graded capability self-report, rendered from state. This reads
    /// the reserve and the fuel store, so it is the tiredness half of the
    /// report; <see cref="Force"/> is the force half.
    ///
    /// The fuel store and the legs' own reserve are two different states and
    /// are named separately. Running out of fuel shuffles the pace to a fixed
    /// fraction of it; a drained reserve caps the pace at what the legs' line
    /// still supports, which can be a little below the pace asked for. Calling
    /// both of those a shuffle would print a walking pace under a shuffling
    /// label.</summary>
    public static string Legs(BodyState bodyState) =>
        bodyState.GlycogenStorePct <= Energy.BonkFloorPct
            ? (bodyState.Exhausted ? "out of fuel and empty — shuffling"
                : "out of fuel — shuffling")
        : bodyState.Exhausted ? "legs empty — pace capped at what they can hold"
        : bodyState.PaceCapHeldOf(MuscleGroup.Legs)
            ? "capped — the pace cap holds while the legs refill; it lifts when you stop"
        : bodyState.ReservePct >= 75.0 ? "fresh — could run"
        : bodyState.ReservePct >= 45.0 ? "holding pace"
        : "tired — legs heavy";

    /// <summary>The force half of the report: what the body can still lift, what
    /// its strength refuses, and which parts are failing. Strength loss and
    /// reserve tiredness are different states, and the diary has to show both.</summary>
    public static string Force(BodyState bodyState) => Energy.CapabilityReport(bodyState);

    public static string Soreness(double EimdPct) =>
        EimdPct > 30 ? "legs badly sore, stiff"
        : EimdPct > 10 ? "legs noticeably sore"
        : EimdPct > 3 ? "mild leg ache"
        : "legs fine";

    /// <summary>The timeline's clock label, hour and minute.</summary>
    public static string LabelHours(double hours)
    {
        int hour = (int)Math.Floor(hours) % 24;
        int minute = (int)Math.Round((hours - Math.Floor(hours)) * 60.0);
        if (minute == 60) { minute = 0; hour = (hour + 1) % 24; }
        return $"{hour:00}:{minute:00}";
    }
}
