using System.Globalization;
using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>The side-by-side: two sessions sampled on their shared 15-minute
/// grid, one delta table, and a closing plain-words delta. The grid is world
/// time from each session's start; the tick is world time too, so sessions
/// that stepped at different ticks are refused — the same script twice must
/// land on the same numbers, and a different tick would not.</summary>
public static class Compare
{
    /// <summary>The shared grid's step, in world-clock hours.</summary>
    public const double GridHours = 0.25;

    /// <summary>Why the two sessions cannot be compared, or null when they
    /// can: they must have stepped at the same tick.</summary>
    public static string? TickMismatch(BenchSession A, BenchSession B)
        => Math.Abs(A.TickSec - B.TickSec) > 1e-9
            ? $"these sessions stepped at different ticks ({TickText(A.TickSec)} " +
              $"against {TickText(B.TickSec)}) — the comparison would read " +
              "the tick, not the choices. Set both with tick before comparing."
            : null;

    private static string TickText(double TickSec) => TickSec <= 1.0 + 1e-9
        ? "1s" : $"{TickSec:0} s";

    /// <summary>The delta table and the closing plain-words delta for two
    /// sessions, on the shared 15-minute grid up to the shorter one's end.</summary>
    public static (List<string> Lines, string Summary) Run(BenchSession A,
        BenchSession B)
    {
        double EndHours = Math.Min(A.ElapsedHours, B.ElapsedHours);
        var Lines = new List<string>
        {
            "time    km A      km B     Δkm    gly A   gly B    Δgly   " +
            "str A   str B    Δstr",
        };
        for (double T = GridHours; T <= EndHours + 1e-9; T += GridHours)
        {
            BenchHistoryPoint Pa = Sample(A, T);
            BenchHistoryPoint Pb = Sample(B, T);
            Lines.Add(Formatted(
                $"{Label(T),-7} {Pa.DistanceKm,7:0.0} {Pb.DistanceKm,9:0.0} " +
                $"{Pb.DistanceKm - Pa.DistanceKm,6:0.0}   " +
                $"{Pa.GlycogenPct,6:0.0} {Pb.GlycogenPct,7:0.0} " +
                $"{Pb.GlycogenPct - Pa.GlycogenPct,6:0.0}   " +
                $"{Pa.StrengthPct,6:0.0} {Pb.StrengthPct,7:0.0} " +
                $"{Pb.StrengthPct - Pa.StrengthPct,6:0.0}"));
        }
        BenchHistoryPoint EndA = A.History.Count > 0
            ? A.History[^1] : new BenchHistoryPoint(0, 100, 87, 87, 87, 100, 0, 0, 0, 0);
        BenchHistoryPoint EndB = B.History.Count > 0
            ? B.History[^1] : new BenchHistoryPoint(0, 100, 87, 87, 87, 100, 0, 0, 0, 0);
        string Summary = Formatted(
            $"after {EndHours:0.0} h of world time: " +
            $"a covered {EndA.DistanceKm:0.0} km against b's " +
            $"{EndB.DistanceKm:0.0} km ({EndB.DistanceKm - EndA.DistanceKm:+0.0;-0.0;0} km); " +
            $"glycogen {EndA.GlycogenPct:0.0}% against {EndB.GlycogenPct:0.0}% " +
            $"({EndB.GlycogenPct - EndA.GlycogenPct:+0.0;-0.0;0} points); " +
            $"legs strength {EndA.StrengthPct:0.0}% against " +
            $"{EndB.StrengthPct:0.0}% " +
            $"({EndB.StrengthPct - EndA.StrengthPct:+0.0;-0.0;0} points).");
        return (Lines, Summary);
    }

    /// <summary>The history point at or before the grid time.</summary>
    public static BenchHistoryPoint Sample(BenchSession Session, double AtHours)
    {
        var History = Session.History;
        if (History.Count == 0)
            return new BenchHistoryPoint(0, 100, 87, 87, 87, 100, 0, 0, 0, 0);
        int Index = History.Count - 1;
        while (Index > 0 && History[Index].ElapsedHours > AtHours + 1e-9)
            Index--;
        return History[Index];
    }

    private static string Label(double ElapsedHours)
        => PlainWords.LabelHours(HourOfDay.Hours((6.0 + ElapsedHours) % 24.0));

    private static string Formatted(string Text) => Text;
}
