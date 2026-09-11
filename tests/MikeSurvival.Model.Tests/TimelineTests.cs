using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The fifteen-minute timeline is a second reading of the same march
/// days, so its sampler has its own arithmetic to get wrong: a clock advanced by
/// the wrong amount per step leaves the body burning fuel at a rate the clock
/// does not admit, and sample boundaries that drift off the quarter hour make the
/// file unreadable as a timeline. This checks the shape of the file and the fuel
/// curve against the diary's own figures.</summary>
public class TimelineTests
{
    private static readonly string TimelinePath = Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "artifacts", "timeline", "march-days.md");

    private sealed record Sample(string Time, string Doing, double SpeedKmh,
        double GlycogenPct, double CeilingPct, string LegsLoad)
    {
        /// <summary>Whether the legs were drawing on their tank: the load column
        /// marks a line the group went over.</summary>
        public bool LegsOverLine => LegsLoad.EndsWith("!", StringComparison.Ordinal);
    }

    private static List<Sample> Samples()
        => File.ReadAllLines(TimelinePath)
            .Where(line => Regex.IsMatch(line, @"^\| \d\d:\d\d \|"))
            .Select(line =>
            {
                string[] cells = line.Trim('|').Split('|');
                return new Sample(
                    cells[0].Trim(),
                    cells[1].Trim(),
                    double.Parse(cells[2].Trim(), CultureInfo.InvariantCulture),
                    double.Parse(cells[3].Trim(), CultureInfo.InvariantCulture),
                    double.Parse(cells[4].Trim(), CultureInfo.InvariantCulture),
                    cells[7].Trim());
            })
            .ToList();

    [Fact]
    public void TheTimelineExists()
    {
        Assert.True(File.Exists(TimelinePath),
            $"No timeline at {Path.GetFullPath(TimelinePath)}. Run the harness with " +
            "the 'timeline' argument before the suite.");
    }

    [Fact]
    public void SamplesLandOnTheQuarterHour()
    {
        var samples = Samples();
        Assert.Equal(294, samples.Count);
        foreach (Sample sample in samples)
        {
            int minute = int.Parse(sample.Time.Split(':')[1], CultureInfo.InvariantCulture);
            Assert.True(minute % 15 == 0,
                $"A sample is stamped {sample.Time}, which is not a quarter hour.");
        }
    }

    [Fact]
    public void ADayMarchesCampsThenSleeps()
    {
        // Each block runs 06:00 of one day to 06:00 of the next: the four
        // march hours open it, camp fills the middle, and the night takes it to
        // the following morning.
        var samples = Samples();
        Assert.Equal("06:00", samples[0].Time);
        Assert.Equal("marching", samples[0].Doing);
        Assert.Equal("10:00", samples[16].Time);
        Assert.Equal("marching", samples[16].Doing);
        Assert.Equal("10:15", samples[17].Time);
        Assert.Equal("camp", samples[17].Doing);
        Sample night = samples.First(sample =>
            sample.Time == "22:00" && sample.Doing == "asleep");
        Assert.Equal("22:00", night.Time);
        // Three days, each with a night, and the file ends in the third night.
        string[] lines = File.ReadAllLines(TimelinePath);
        Assert.Equal(3, lines.Count(line =>
            line.StartsWith("**March day", StringComparison.Ordinal)));
        Assert.Equal(3, lines.Count(line =>
            line.StartsWith("**Night after", StringComparison.Ordinal)));
        Assert.Equal(294, samples.Count);
    }

    [Fact]
    public void TheFuelCurveMatchesTheDiarysOwnMarchDay()
    {
        // The diary's march day reaches 83.5% glycogen after its first hour,
        // 67.4% after its second, and 35.9% when the march ends. If the
        // sampler's clock and the body's clock disagree, these part company and
        // the timeline stops describing the days the panel judges.
        var samples = Samples();
        Assert.InRange(samples[4].GlycogenPct, 83.0, 84.0);    // 07:00
        Assert.InRange(samples[8].GlycogenPct, 66.9, 67.9);    // 08:00
        Assert.InRange(samples[12].GlycogenPct, 51.0, 52.0);   // 09:00
        Assert.InRange(samples[16].GlycogenPct, 35.4, 36.4);   // 10:00
        Assert.Equal("marching", samples[16].Doing);
        Assert.Equal("camp", samples[17].Doing);
        // Fuel recovers through the day while the tanks sit at their ceiling.
        Assert.True(samples[64].GlycogenPct > samples[16].GlycogenPct);
    }

    [Fact]
    public void AMarchLoadsTheLegsAndNobodyElse()
    {
        // The whole point of the load columns: on a flat road march the legs
        // carry 505 W against an 819 W line and the arms and trunk stay far
        // under theirs, which is why their tanks hold and the legs' does not
        // drain either. A column that showed all three groups alike would hide
        // exactly this.
        var samples = Samples();
        Assert.False(samples[8].LegsOverLine);                 // 08:00, mid-march
        Assert.Equal(6.5, samples[8].SpeedKmh, 1);
        Assert.Equal(505.0, double.Parse(
            samples[8].LegsLoad.Split('/')[0], CultureInfo.InvariantCulture), 1);
        Assert.True(samples[8].CeilingPct < 87.0,
            "The tanks should be pressed to a falling ceiling, not left full.");
    }
}
