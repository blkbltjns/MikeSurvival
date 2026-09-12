using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>One line of the act log: the world clock it happened on and what
/// happened, in plain words.</summary>
public sealed record BenchEvent(string TimeLabel, string Text)
{
    public override string ToString() => $"{TimeLabel}  {Text}";
}

/// <summary>The act log's derivation: per tick, from public reads only — the
/// state diff plus the model's own capability reads. Everything that crosses
/// a visible threshold gets a line: the 2% exhaustion floor, the 10% release,
/// the held pace cap clearing on stopping, the 20% bonk floor, the cross-group
/// penalty arming on a drained group with its 15-minute countdown, the pace
/// held below the pace asked for, and muscle damage accruing on a descent.</summary>
public static class BenchEvents
{
    private static string GroupWord(MuscleGroup Group) => Group switch
    {
        MuscleGroup.Arms => "arms",
        MuscleGroup.Trunk => "trunk",
        _ => "legs",
    };

    private static string GroupPossessive(MuscleGroup Group) => Group switch
    {
        MuscleGroup.Arms => "arms'",
        MuscleGroup.Trunk => "trunk'",
        _ => "legs'",
    };

    /// <summary>What one tick changed, as event lines. Empty when the tick
    /// crossed nothing. The previous reads are the session's own — the body
    /// state before the tick, the pace that tick credited, and whether the
    /// pace was held below the pace asked for.</summary>
    public static List<BenchEvent> Derive(BodyState Prev, BodyState Body,
        double PrevCreditedKmh, double CreditedSpeedKmh,
        double AskedSpeedKmh, bool WasPaceHeld, bool MovingInput)
    {
        var Events = new List<BenchEvent>();

        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            bool WasExhausted = Prev.ExhaustedOf(Group);
            bool IsExhausted = Body.ExhaustedOf(Group);
            double WasReserve = Prev.ReservePctOf(Group).Value;
            double IsReserve = Body.ReservePctOf(Group).Value;

            if (!WasExhausted && !IsExhausted
                && WasReserve > Energy.ExhaustionEntryPct.Value
                && IsReserve <= Energy.ExhaustionEntryPct.Value)
            {
                string Text = $"{GroupPossessive(Group)} tank crossed the " +
                    $"{Energy.ExhaustionEntryPct.Value:0}% floor — exhausted.";
                if (MovingInput)
                    Text += " pace now capped at what the " +
                        $"{GroupWord(Group)}' line supports.";
                Events.Add(new BenchEvent("", Text));
            }
            else if (WasExhausted && !IsExhausted
                && IsReserve >= Energy.ExhaustionReleasePct.Value)
            {
                Events.Add(new BenchEvent("",
                    $"{GroupPossessive(Group)} tank back past " +
                    $"{Energy.ExhaustionReleasePct.Value:0}% — the exhaustion flag " +
                    "lifts."));
            }

            // The held pace cap clears the moment the body stops moving awake;
            // asleep it stays armed.
            if (Prev.PaceCapHeldOf(Group) && !Body.PaceCapHeldOf(Group)
                && !MovingInput)
                Events.Add(new BenchEvent("",
                    "stopped moving — the held pace cap clears."));
        }

        if (Prev.GlycogenStorePct.Value > Energy.BonkFloorPct.Value
            && Body.GlycogenStorePct.Value <= Energy.BonkFloorPct.Value)
        {
            Events.Add(new BenchEvent("",
                $"out of fuel — glycogen at the {Energy.BonkFloorPct.Value:0}% bonk " +
                $"floor; the pace shuffles to {CreditedSpeedKmh:0.0} km/h."));
        }

        // The cross-group penalty: a drained source arms it; report the
        // transition and what the others can still draw on.
        bool WasAnyDrained = BodyState.AllGroups.Any(Prev.IsDrainedSource);
        bool IsAnyDrained = BodyState.AllGroups.Any(Body.IsDrainedSource);
        if (!WasAnyDrained && IsAnyDrained)
        {
            string Drained = string.Join(", ",
                BodyState.AllGroups.Where(Body.IsDrainedSource).Select(GroupWord));
            var Others = BodyState.AllGroups.Where(g => !Body.IsDrainedSource(g))
                .ToList();
            string OthersText;
            if (Others.Count > 0)
            {
                double ReservePct = Body.ReservePctOf(Others[0]).Value;
                double UsableFrac = ReservePct > 0.0
                    ? Body.UsableReservePct(Others[0]).Value / ReservePct : 1.0;
                // The countdown rides on the drained source's own timer.
                double TimerMin = BodyState.AllGroups
                    .Where(Body.IsDrainedSource)
                    .Max(Body.CouplingTimerMinOf).Value;
                int MinutesLeft = (int)Math.Round(TimerMin);
                string OthersNames = string.Join(" and ",
                    Others.Select(GroupWord));
                OthersText = $"{OthersNames} can draw on " +
                    $"{UsableFrac * 100.0:0}% of their tanks for " +
                    $"{MinutesLeft} min";
            }
            else
            {
                OthersText = "every group is drained";
            }
            Events.Add(new BenchEvent("",
                "cross-group penalty armed — " +
                $"{Drained} drained; {OthersText}."));
        }

        // The pace held below the pace asked for: on the tick the hold begins
        // and again each whole km/h it falls past.
        bool HeldNow = AskedSpeedKmh > 0.01
            && CreditedSpeedKmh < AskedSpeedKmh - 0.01;
        if (HeldNow && (!WasPaceHeld
            || (int)CreditedSpeedKmh != (int)PrevCreditedKmh))
        {
            Events.Add(new BenchEvent("",
                $"pace held to {CreditedSpeedKmh:0.0} km/h — the cap keeps it " +
                "there."));
        }

        // Descent damage, on the soreness thresholds the report names.
        foreach (double Threshold in new[] { 3.0, 10.0, 30.0 })
        {
            if (Prev.EimdPct.Value < Threshold && Body.EimdPct.Value >= Threshold)
                Events.Add(new BenchEvent("",
                    $"muscle damage accruing — eimd {Body.EimdPct.Value:0.0}% " +
                    $"({PlainWords.Soreness(Body.EimdPct)})."));
        }

        return Events;
    }
}
