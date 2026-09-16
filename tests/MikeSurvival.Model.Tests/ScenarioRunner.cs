using MikeSurvival.Model;

namespace MikeSurvival.Model.Tests;

public sealed record Sample(double ElapsedSec, double HourOfDay, Snapshot Snap,
    bool Sleeping);

/// <summary>Test-value constructors: the raw literals the scenarios name,
/// wrapped at the model's own factories — paces as a distance over one
/// second, loads through the kilogram, durations exactly as written.</summary>
public static class TestValues
{
    /// <summary>A pace in metres per second.</summary>
    public static SpeedMps Mps(double metresPerSecond)
        => SpeedMps.Create(Meter.Create(metresPerSecond), Second.Create(1.0));

    /// <summary>A load in kilograms.</summary>
    public static LoadKg Kg(double kilograms)
        => LoadKg.From(Kilogram.Create(kilograms));

    /// <summary>World-clock hours for a direct Step call, exactly as written.</summary>
    public static WorldHours StepHours(double worldHours)
        => WorldHours.FromRaw(worldHours);

    /// <summary>Performs the jump act — instantaneous, no world time — and
    /// returns the result the Perform call gave.</summary>
    public static PerformResult Jump(Body body)
        => body.Perform(new Jump(), new SimContext(), StepHours(0.0));
}

/// <summary>Scenario runner: steps the body model through time with an
/// input script and records what happened. dt is the real-seconds tick
/// (default 0.1). A sample records the step that begins at
/// its ElapsedSec and holds the state after that step; At(secAt) returns the
/// sample recorded for that step — the first sample of the run at 0, one
/// sample later per dt, and the last recorded sample past the run's end.</summary>
public static class ScenarioRunner
{
    internal static List<Sample> Run(BodyState bodyState, WorldClock worldClock,
        Func<double, WorldClock, SimInputs> inputsFn, double secDuration,
        double dt = 0.1)
    {
        var samples = new List<Sample>();
        var body = new Body(bodyState);
        int steps = (int)Math.Round(secDuration / dt);
        double Secelapsed = 0.0;
        for (int i = 0; i < steps; i++)
        {
            SimInputs inp = inputsFn(Secelapsed, worldClock);
            WorldHours ElapsedHours = worldClock.Advance(Second.Create(dt),
                inp.Sleeping);
            inp.HourOfDay = worldClock.HourOfDay;
            Snapshot snap = body.TakeStep(inp, ElapsedHours);
            samples.Add(new Sample(Secelapsed, inp.HourOfDay.Value.Value, snap,
                inp.Sleeping));
            Secelapsed += dt;
        }
        return samples;
    }

    public static Sample At(this List<Sample> samples, double secAt)
    {
        int Index = (int)Math.Round(secAt / 0.1);
        if (Index < 0) Index = 0;
        if (Index > samples.Count - 1) Index = samples.Count - 1;
        return samples[Index];
    }
}
