namespace MikeSurvival.Model.Tests;

public sealed record StepSample(double ElapsedSec, double HourOfDay, Snapshot Snap,
    bool Sleeping);

/// <summary>Test-value constructors: the raw literals the scenarios name,
/// wrapped at the model's own factories: paces as a distance over one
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
        => WorldHours.Hours(worldHours);

    /// <summary>Performs the jump act (instantaneous, no world time) and
    /// returns the result the Perform call gave.</summary>
    public static PerformResult Jump(Body body)
        => body.Perform(new Jump(), new SimContext(), StepHours(0.0));
}

/// <summary>Scenario runner: steps the body model through time with an
/// input script and records what happened. tickSec is the real-seconds tick
/// (default 0.1). A sample records the step that begins at
/// its ElapsedSec and holds the state after that step; At(secAt) returns the
/// sample recorded for that step: the first sample of the run at 0, one
/// sample later per tickSec, and the last recorded sample past the run's end.</summary>
public static class ScenarioRunner
{
    internal static List<StepSample> Run(BodyState bodyState, WorldClock worldClock,
        Func<double, WorldClock, SimInputs> inputsFn, double secDuration,
        double tickSec = 0.1)
    {
        var samples = new List<StepSample>();
        var body = new Body(bodyState);
        int steps = (int)Math.Round(secDuration / tickSec);
        double elapsedSec = 0.0;
        for (int i = 0; i < steps; i++)
        {
            SimInputs inputs = inputsFn(elapsedSec, worldClock);
            WorldHours elapsedHours = worldClock.Advance(Second.Create(tickSec),
                inputs.Sleeping);
            inputs.HourOfDay = worldClock.HourOfDay;
            Snapshot snapshot = body.TakeStep(inputs, elapsedHours);
            samples.Add(new StepSample(elapsedSec,
                Num((inputs.HourOfDay ?? HourOfDay.Hours(6.0)).Hours()), snapshot,
                inputs.Sleeping));
            elapsedSec += tickSec;
        }
        return samples;
    }

    public static StepSample At(this List<StepSample> samples, double secAt)
    {
        if (samples.Count == 0)
            throw new ArgumentException("ScenarioRunner sample list is empty.", nameof(samples));
        if (samples.Count == 1)
            return samples[0];

        double tickSec = samples[1].ElapsedSec - samples[0].ElapsedSec;
        if (tickSec > 1e-9)
        {
            int index = (int)Math.Round((secAt - samples[0].ElapsedSec) / tickSec);
            if (index < 0) index = 0;
            if (index > samples.Count - 1) index = samples.Count - 1;
            if (Math.Abs(samples[index].ElapsedSec - secAt) <= tickSec * 0.5 + 1e-9)
                return samples[index];
        }

        int bestIdx = 0;
        double bestErr = Math.Abs(samples[0].ElapsedSec - secAt);
        for (int i = 1; i < samples.Count; i++)
        {
            double err = Math.Abs(samples[i].ElapsedSec - secAt);
            if (err < bestErr)
            {
                bestErr = err;
                bestIdx = i;
            }
        }
        return samples[bestIdx];
    }
}
