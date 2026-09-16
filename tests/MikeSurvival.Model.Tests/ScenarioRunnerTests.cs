using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The sampler's indexing contract. A sample records the step that
/// begins at its ElapsedSec and holds the state after that step, so At(0) is
/// the first sample of the run, one sample later per 0.1 s, and anything at or
/// past the run's length is the last recorded sample.</summary>
public class ScenarioRunnerTests
{
    private static (List<StepSample> Samples, BodyState BodyState) RunSixtySeconds()
    {
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(6.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.4), 60.0);
        return (samples, bodyState);
    }

    [Fact]
    public void AtZeroReturnsTheFirstSample()
    {
        var (samples, _) = RunSixtySeconds();
        StepSample first = samples.At(0.0);
        Assert.Equal(samples[0].ElapsedSec, first.ElapsedSec, 6);
        Assert.Equal(samples[0].HourOfDay, first.HourOfDay, 6);
        Assert.Equal(samples[0].Snap.ReservePerGroupPct[(int)GroupKind.Legs].Value,
            first.Snap.ReservePerGroupPct[(int)GroupKind.Legs].Value, 6);
    }

    [Fact]
    public void AtSampleIntervalReturnsTheNextSample()
    {
        var (samples, _) = RunSixtySeconds();
        Assert.Equal(samples[1].ElapsedSec, samples.At(0.1).ElapsedSec, 6);
        Assert.Equal(samples[7].ElapsedSec, samples.At(0.7).ElapsedSec, 6);
    }

    [Fact]
    public void AtRunLengthAndBeyondReturnsTheLastSample()
    {
        var (samples, _) = RunSixtySeconds();
        StepSample last = samples[^1];
        Assert.Equal(last.ElapsedSec, samples.At(60.0).ElapsedSec, 6);
        Assert.Equal(last.ElapsedSec, samples.At(120.0).ElapsedSec, 6);
        Assert.Equal(samples[0].ElapsedSec, samples.At(-5.0).ElapsedSec, 6);
    }
}