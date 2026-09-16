using System.Diagnostics;
using MikeSurvival.BodyBench;

namespace MikeSurvival.BenchCli;

/// <summary>Real-time pacing for play: the wall clock paces the ticks and
/// never integrates them — one world-clock minute per real second, times the
/// multiplier. Any key stops. The engine has no wall clock; this loop is the
/// console's, which is why it lives here and not in the library.</summary>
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
            double PacedSec = 1.0 / MinutesPerSecond;
            while (Pace.Elapsed.TotalSeconds < PacedSec)
            {
                if (Console.KeyAvailable)
                {
                    Console.ReadKey(true);
                    Session.CloseOpenRow();
                    Report.Lines.Add(
                        $"stopped at {PlainWords.LabelHours(Session.Clock.HourOfDay)} " +
                        $"— {Session.DistanceKmTotal:0.0} km so far.");
                    return Report;
                }
                System.Threading.Thread.Sleep(10);
            }
        }
    }
}
