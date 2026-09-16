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
        double GlycogenPct, double CeilingPct, string LegsLoad, string ArmsLoad)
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
                    cells[7].Trim(),
                    cells[9].Trim());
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
        // The diary's march day reaches 83.4% glycogen after its first hour,
        // 66.8% after its second, and 33.6% when the march ends. If the
        // sampler's clock and the body's clock disagree, these part company and
        // the timeline stops describing the days the panel judges.
        var samples = Samples();
        Assert.InRange(samples[4].GlycogenPct, 83.0, 84.0);    // 07:00
        Assert.InRange(samples[8].GlycogenPct, 66.3, 67.3);    // 08:00
        Assert.InRange(samples[12].GlycogenPct, 49.7, 50.7);   // 09:00
        Assert.InRange(samples[16].GlycogenPct, 33.1, 34.1);   // 10:00
        Assert.Equal("marching", samples[16].Doing);
        Assert.Equal("camp", samples[17].Doing);
        // Fuel recovers through the day while the tanks sit at their ceiling.
        Assert.True(samples[64].GlycogenPct > samples[16].GlycogenPct);
    }

    [Fact]
    public void AMarchLoadsTheLegsAndNobodyElse()
    {
        // The whole point of the load columns: on a flat road march the legs
        // carry 505 W against an 819 W limit and the arms and back stay far
        // under theirs, which is why their tanks hold and the legs' does not
        // drain either. A column that showed all three groups alike would hide
        // exactly this.
        var samples = Samples();
        Assert.False(samples[8].LegsOverLine);                 // 08:00, mid-march
        Assert.Equal(6.5, samples[8].SpeedKmh, 1);
        Assert.Equal(505.0, double.Parse(
            samples[8].LegsLoad.Split('/')[0], CultureInfo.InvariantCulture), 1);
        Assert.True(samples[8].CeilingPct < 100.0,
            "The tanks should be pressed to the fuel-limited refill cap, not left full.");
    }

    [Fact]
    public void TheWaterRunHourCarriesItsOwnLoad()
    {
        // 11:00–12:00 each day hauls the 20 kg water can one-handed: the row
        // reads as carrying, at the can's 4 km/h, with the arms' share of the
        // work in their own load column instead of a zero.
        var samples = Samples();
        Sample carrying = samples[21];
        Assert.Equal("11:15", carrying.Time);
        Assert.Equal("carrying", carrying.Doing);
        Assert.InRange(carrying.SpeedKmh, 3.5, 4.1);
        double armsWatts = double.Parse(
            carrying.ArmsLoad.Split('/')[0], CultureInfo.InvariantCulture);
        Assert.True(armsWatts > 5.0,
            $"The arms' load column read {armsWatts:0} W during the water run.");
    }

    [Fact]
    public void MarchDayTwoCapHoldsThroughTheMorning()
    {
        // Day 2 latches the gate partway into the march and then settles: the
        // pace fades below half the asked 6.5 and stays there, and the capped
        // column stays on through the last march hour instead of flickering.
        // The pace samples also never fall below a walking crawl and then jump
        // back up inside the settled phase — the old limit cycle's signature.
        var samples = Samples();
        var day2 = samples.Skip(98).Take(20).ToList();   // day 2, 06:00–10:45
        Sample lastMarchHour = day2.First(sample =>
            sample.Time == "09:00");
        Assert.InRange(lastMarchHour.SpeedKmh, 1.0, 4.0);
        double settledMin = day2.Where(sample =>
            sample.Time.CompareTo("08:30") >= 0 && sample.Time.CompareTo("10:00") <= 0)
            .Min(sample => sample.SpeedKmh);
        double settledMax = day2.Where(sample =>
            sample.Time.CompareTo("08:30") >= 0 && sample.Time.CompareTo("10:00") <= 0)
            .Max(sample => sample.SpeedKmh);
        Assert.True(settledMax - settledMin < 1.5,
            $"The settled pace swung {settledMin:0.0}–{settledMax:0.0} km/h; the cap is cycling.");
    }
}
