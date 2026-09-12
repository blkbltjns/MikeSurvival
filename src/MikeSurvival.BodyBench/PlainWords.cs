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
    /// <summary>Graded capability self-report, rendered from state. The
    /// graded feel reads the legs' strength — the slow-recovering capability
    /// that carries yesterday's march — because the reserve refills in
    /// minutes and sleep snaps it back, and a report keyed to the reserve
    /// would wake up fresh every morning no matter what the day before cost.
    /// The acute states (out of fuel, drained past the exhaustion threshold,
    /// a held pace cap) override the graded feel: they are now-states, not
    /// cumulative ones. Thresholds are rendering choices, not model
    /// constants. This is the tiredness half of the report;
    /// <see cref="Force"/> is the force half.</summary>
    public static string Legs(BodyState bodyState)
    {
        if (bodyState.GlycogenStorePct <= Energy.BonkFloorPct)
            return bodyState.Exhausted
                ? "out of fuel and empty — shuffling" : "out of fuel — shuffling";
        if (bodyState.Exhausted)
            return "legs empty — pace capped at what they can hold";
        if (bodyState.PaceCapHeldOf(MuscleGroup.Legs))
            return "capped — the pace cap holds while the legs refill; " +
                   "it lifts when you stop";
        double StrengthPct = bodyState.StrengthPctOf(MuscleGroup.Legs);
        return StrengthPct >= 92.0 ? "fresh — could run"
            : StrengthPct >= 75.0 ? "holding pace"
            : StrengthPct >= 55.0 ? "tired — legs heavy"
            : "failing — legs heavy and slow";
    }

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
