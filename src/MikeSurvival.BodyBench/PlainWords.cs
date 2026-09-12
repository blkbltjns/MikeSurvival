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
    /// graded feel reads the legs' binding constraint — the lesser of the
    /// tank, the strength, and the force the descent damage leaves — through
    /// the model's one strength-to-feel
    /// translation table (<see cref="MikeSurvival.Model.MuscleGroup.FeltBands"/>):
    /// the strength carries yesterday's march, the tank carries the fuel
    /// ceiling the last refuel left, the damage carries the descent, and
    /// whichever sits lowest is what the
    /// body feels. The acute states (out of fuel, drained
    /// past the exhaustion threshold, a held pace cap) override the graded
    /// feel: they are now-states, not cumulative ones. The composition is the
    /// body's own felt query; the diary renders it. This is the tiredness
    /// half of the report; <see cref="Force"/> is the force half.</summary>
    public static string Legs(BodyState bodyState)
        => new Body(bodyState).LegsFelt;

    /// <summary>The force half of the report: what the body can still lift, what
    /// its strength refuses, and which parts are failing. Strength loss and
    /// reserve tiredness are different states, and the diary has to show both.</summary>
    public static string Force(BodyState bodyState) => bodyState.CapabilityReport();

    public static string Soreness(EimdPct EimdPct) =>
        EimdPct.Value > 30 ? "legs badly sore, stiff"
        : EimdPct.Value > 10 ? "legs noticeably sore"
        : EimdPct.Value > 3 ? "mild leg ache"
        : "legs fine";

    /// <summary>The timeline's clock label, hour and minute.</summary>
    public static string LabelHours(TodHours hours)
    {
        int hour = (int)Math.Floor(hours.Value) % 24;
        int minute = (int)Math.Round((hours.Value - Math.Floor(hours.Value)) * 60.0);
        if (minute == 60) { minute = 0; hour = (hour + 1) % 24; }
        return $"{hour:00}:{minute:00}";
    }
}
