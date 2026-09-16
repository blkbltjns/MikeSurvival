using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>One line of the act log: the world clock it happened on and what
/// happened, in plain words.</summary>
public sealed record BenchEvent(string TimeLabel, string Text)
{
    public override string ToString() => $"{TimeLabel}  {Text}";
}

/// <summary>Derives the act log's lines for one tick, from the previous and
/// current body states and public reads only.</summary>
public static class BenchEvents
{
    private static string GroupWord(GroupKind Group) => Group switch
    {
        GroupKind.Arms => "arms",
        GroupKind.Back => "back",
        _ => "legs",
    };

    private static string GroupPossessive(GroupKind Group) => Group switch
    {
        GroupKind.Arms => "arms'",
        GroupKind.Back => "back''",
        _ => "legs'",
    };

    /// <summary>The event lines one tick produces, empty when the tick
    /// crossed no visible threshold.</summary>
    public static List<BenchEvent> Derive(BodyState Prev, BodyState Body,
        double PrevCreditedKmh, double CreditedPaceKmh,
        double AskedSpeedKmh, bool WasPaceHeld, bool MovingOnFoot)
    {
        var Events = new List<BenchEvent>();

        foreach (GroupKind Group in BodyState.AllGroups)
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
                    $"{Energy.ExhaustionEntryPct.Value:0}% empty mark — worn out.";
                if (MovingOnFoot)
                    Text += " the pace is now held to what the " +
                        $"{GroupWord(Group)} can hold.";
                Events.Add(new BenchEvent("", Text));
            }
            else if (WasExhausted && !IsExhausted
                && IsReserve >= Energy.ExhaustionReleasePct.Value)
            {
                Events.Add(new BenchEvent("",
                    $"{GroupPossessive(Group)} tank recovered past " +
                    $"{Energy.ExhaustionReleasePct.Value:0}% — the group can " +
                    "carry pace again."));
            }

            if (Prev.PaceCapHeldOf(Group) && !Body.PaceCapHeldOf(Group)
                && !MovingOnFoot)
                Events.Add(new BenchEvent("",
                    "stopped moving — the held pace cap lifts."));
        }

        if (!Prev.Glycogen.OutOfFuel && Body.Glycogen.OutOfFuel)
        {
            Events.Add(new BenchEvent("",
                $"out of fuel — glycogen at the {Energy.OutOfFuelFloorPct.Value:0}% floor; " +
                    $"the pace drops to a slow {CreditedPaceKmh:0.0} km/h."));
        }

        bool WasAnyDrained = BodyState.AllGroups.Any(Prev.IsCouplingDrainedOf);
        bool IsAnyDrained = BodyState.AllGroups.Any(Body.IsCouplingDrainedOf);
        if (!WasAnyDrained && IsAnyDrained)
        {
            string Drained = string.Join(", ",
                BodyState.AllGroups.Where(Body.IsCouplingDrainedOf).Select(GroupWord));
            var Others = BodyState.AllGroups.Where(g => !Body.IsCouplingDrainedOf(g))
                .ToList();
            string OthersText;
            if (Others.Count > 0)
            {
                double ReservePct = Body.ReservePctOf(Others[0]).Value;
                double UsableFrac = ReservePct > 0.0
                    ? Body.UsableReservePct(Others[0]).Value / ReservePct : 1.0;
                double TimerMin = BodyState.AllGroups
                    .Where(Body.IsCouplingDrainedOf)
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
                OthersText = "every other group is drained";
            }
            Events.Add(new BenchEvent("",
                "tired legs are holding the other groups back — " +
                $"{Drained} drained; {OthersText}."));
        }

        bool HeldNow = AskedSpeedKmh > 0.01
            && CreditedPaceKmh < AskedSpeedKmh - 0.01;
        if (HeldNow && (!WasPaceHeld
            || (int)CreditedPaceKmh != (int)PrevCreditedKmh))
        {
            Events.Add(new BenchEvent("",
                $"pace held to {CreditedPaceKmh:0.0} km/h — the cap keeps it " +
                "there."));
        }

        foreach (double Threshold in new[] { 3.0, 8.0, 15.0 })
        {
            if (Prev.EimdPct.Value < Threshold && Body.EimdPct.Value >= Threshold)
                Events.Add(new BenchEvent("",
                    $"muscle damage building — {Body.EimdPct.Value:0.0}% " +
                    $"({PlainWords.SorenessText(Body.EimdPct)})."));
        }

        return Events;
    }
}
