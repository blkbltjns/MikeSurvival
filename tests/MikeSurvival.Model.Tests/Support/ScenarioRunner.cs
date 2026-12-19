using System;
using System.Collections.Generic;

namespace MikeSurvival.Model.Tests;

public sealed record StepSample(double ElapsedSeconds, Snapshot Snapshot);

/// <summary>Reusable <see cref="ScenarioRunner"/> input scripts for body tests.</summary>
internal static class Scenarios
{
    internal static Func<double, WorldClock, SimInputs> Rest()
        => (_, _) => new SimInputs();

    internal static Func<double, WorldClock, SimInputs> Walking(
        double paceMps, double gradePct = 0.0)
        => (_, _) => new SimInputs
        {
            SpeedMps = TestValues.Mps(paceMps),
            GradePct = GradePct.Pct(gradePct),
            SurfaceName = "grass",
        };

    internal static Func<double, WorldClock, SimInputs> Sprinting()
        => (_, _) => new SimInputs
        {
            SpeedMps = TestValues.Mps(4.5),
            SurfaceName = "grass",
        };
}

/// <summary>Steps the body model through time with an input script and optionally
/// records samples. <c>tickSeconds</c> is the real-seconds step (default 0.1 s).
/// Each sample records the step starting at <see cref="StepSample.ElapsedSeconds"/>
/// and holds the state after that step.</summary>
public static class ScenarioRunner
{
    internal static List<StepSample> Run(
        BodyState bodyState,
        WorldClock worldClock,
        Func<double, WorldClock, SimInputs> inputsFn,
        double durationSeconds,
        double tickSeconds = 0.1)
    {
        ValidateTiming(durationSeconds, tickSeconds);
        int steps = (int)Math.Round(durationSeconds / tickSeconds);
        var samples = new List<StepSample>(steps);
        var body = new Body(bodyState);
        for (int i = 0; i < steps; i++)
        {
            double elapsedSeconds = i * tickSeconds;
            SimInputs inputs = inputsFn(elapsedSeconds, worldClock);
            WorldHours elapsedHours = worldClock.Advance(Second.Create(tickSeconds), inputs.Sleeping);
            inputs.HourOfDay = worldClock.HourOfDay;
            Snapshot snapshot = body.TakeStep(inputs, elapsedHours);
            samples.Add(new StepSample(elapsedSeconds, snapshot));
        }
        return samples;
    }

    /// <summary>Steps <paramref name="bodyState"/> without allocating a per-step sample list.</summary>
    internal static void Advance(
        BodyState bodyState,
        WorldClock worldClock,
        Func<double, WorldClock, SimInputs> inputsFn,
        double durationSeconds,
        double tickSeconds = 0.1)
    {
        ValidateTiming(durationSeconds, tickSeconds);
        int steps = (int)Math.Round(durationSeconds / tickSeconds);
        var body = new Body(bodyState);
        for (int i = 0; i < steps; i++)
        {
            double elapsedSeconds = i * tickSeconds;
            SimInputs inputs = inputsFn(elapsedSeconds, worldClock);
            WorldHours elapsedHours = worldClock.Advance(Second.Create(tickSeconds), inputs.Sleeping);
            inputs.HourOfDay = worldClock.HourOfDay;
            body.TakeStep(inputs, elapsedHours);
        }
    }

    private static void ValidateTiming(double durationSeconds, double tickSeconds)
    {
        if (!double.IsFinite(tickSeconds) || tickSeconds <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(tickSeconds), tickSeconds, "Tick duration must be finite and positive.");
        if (!double.IsFinite(durationSeconds) || durationSeconds < 0.0)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), durationSeconds, "Run duration must be finite and non-negative.");
    }

    public static StepSample At(this List<StepSample> samples, double atSeconds)
    {
        if (samples.Count == 0)
            throw new ArgumentException("ScenarioRunner sample list is empty.", nameof(samples));
        if (samples.Count == 1 || atSeconds <= samples[0].ElapsedSeconds)
            return samples[0];
        if (atSeconds >= samples[^1].ElapsedSeconds)
            return samples[^1];

        double tickSeconds = samples[1].ElapsedSeconds - samples[0].ElapsedSeconds;
        if (tickSeconds > 1e-9)
        {
            int index = (int)Math.Round((atSeconds - samples[0].ElapsedSeconds) / tickSeconds);
            if (index < 0) index = 0;
            if (index > samples.Count - 1) index = samples.Count - 1;
            if (Math.Abs(samples[index].ElapsedSeconds - atSeconds) <= tickSeconds * 0.5 + 1e-9)
                return samples[index];
        }

        int bestIdx = 0;
        double bestErr = Math.Abs(samples[0].ElapsedSeconds - atSeconds);
        for (int i = 1; i < samples.Count; i++)
        {
            double err = Math.Abs(samples[i].ElapsedSeconds - atSeconds);
            if (err < bestErr)
            {
                bestErr = err;
                bestIdx = i;
            }
        }
        return samples[bestIdx];
    }
}
