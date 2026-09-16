using System.Diagnostics;
using MikeSurvival.BodyBench;

namespace MikeSurvival.BenchCli;

/// <summary>Real-time pacing for play: one world-clock minute per real
/// second, times the multiplier. Any key stops.</summary>
public static class PlayLoop
{
    public static Report Run(BenchSession Session, double Multiplier)
    {
        if (Console.IsInputRedirected)
        {
            return new Report
            {
                Lines = { "play needs a console to stop it — use ff <dur> here." },
                Error = true,
            };
        }

        var Report = new Report();
        Console.WriteLine(
            $"playing — 1 world-clock minute per real second x{Multiplier:0.#}. " +
            "Any key stops.");
        var Pace = new Stopwatch();
        double MinutesPerSecond = Multiplier;
        while (true)
        {
            Pace.Restart();
            AdvanceResult Advanced = Session.Advance(1.0 / 60.0, Asleep: false,
                CloseRow: false);
            foreach (string Line in Advanced.Lines) Report.Lines.Add(Line);
            double StepWaitSec = 1.0 / MinutesPerSecond;
            while (Pace.Elapsed.TotalSeconds < StepWaitSec)
            {
                if (Console.KeyAvailable)
                {
                    Console.ReadKey(true);
                    Session.CloseOpenRow();
                    Report.Lines.Add(
                        $"stopped at {PlainWords.FormatClockTime(Session.Clock.HourOfDay)} " +
                        $"— {Session.DistanceKmTotal:0.0} km so far.");
                    return Report;
                }
                System.Threading.Thread.Sleep(10);
            }
        }
    }
}
