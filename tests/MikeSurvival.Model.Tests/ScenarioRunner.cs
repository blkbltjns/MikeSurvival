using MikeSurvival.Model;

namespace MikeSurvival.Model.Tests;

public sealed record Sample(double SecElapsed, double HoursTod, Snapshot Snap,
    bool Sleeping);

/// <summary>Scenario runner: steps the body model through time with an
/// input script and records what happened. dt is the real-seconds tick
/// (default 0.1, the spec's loop).</summary>
public static class ScenarioRunner
{
    public static List<Sample> Run(BodyState bodyState, WorldClock worldClock,
        Func<double, WorldClock, SimInputs> inputsFn, double secDuration,
        double dt = 0.1)
    {
        var samples = new List<Sample>();
        int steps = (int)Math.Round(secDuration / dt);
        double secElapsed = 0.0;
        for (int i = 0; i < steps; i++)
        {
            SimInputs inp = inputsFn(secElapsed, worldClock);
            double hoursElapsed = worldClock.Advance(dt, inp.Sleeping);
            inp.HoursTod = worldClock.HoursOfDay;
            Snapshot snap = bodyState.Step(inp, hoursElapsed);
            samples.Add(new Sample(secElapsed, inp.HoursTod.Value, snap,
                inp.Sleeping));
            secElapsed += dt;
        }
        return samples;
    }

    public static Sample At(this List<Sample> samples, double secAt)
        => samples[(int)Math.Round(secAt / 0.1) - 1];
}
