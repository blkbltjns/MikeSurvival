using MikeSurvival.BodyBench;

namespace MikeSurvival.Bench.Tests;

/// <summary>The curated march-day script: the harness's three consecutive
/// march days in bench commands, with the day totals as the pinned
/// assertion.</summary>
public class MarchDayScriptTests
{
    // The harness day's key numbers (artifacts/plausibility/diaries.md,
    // the "march day N complete" rows): day totals 29.9 / 16.4 / 15.2 km,
    // marching 25.9 / 13.4 / 11.7 km, partial feeding (fed 0.6), and the
    // carry hour at the body's own sustainable carry pace (4.0 km on the
    // fresh morning, then 3.0 and 3.5). Tolerance 0.15 covers the
    // transcription rounding between the diaries' 1-world-clock-second tick
    // and the harness's mixed 1-second and 20-world-minute steps.
    private static readonly double[] DayTotalsKm = { 29.9, 16.4, 15.2 };
    private static readonly double[] MarchingKm = { 25.9, 13.4, 11.7 };
    private static readonly double[] WaterPaceKmh = { 3.96, 2.99, 3.51 };
    private const double Tolerance = 0.15;

    [Fact]
    public void ThePilotScriptReproducesTheHarnessDaysKeyNumbers()
    {
        Executor Executor = RunMarchDay();
        List<BenchRow> Rows = Executor.Session.Rows;
        Assert.Equal(18, Rows.Count);

        for (int Day = 0; Day < 3; Day++)
        {
            List<BenchRow> DayRows = Rows.Skip(Day * 6).Take(6).ToList();
            double Total = DayRows.Sum(Row => Row.DistanceKm);
            double March = DayRows.First(Row => Row.Doing == "marching")
                .DistanceKm;
            double WaterKm = DayRows.First(Row => Row.Doing == "carrying")
                .DistanceKm;

            Assert.True(Math.Abs(Total - DayTotalsKm[Day]) <= Tolerance,
                $"march day {Day + 1}: bench total {Total:0.00} km against " +
                $"the harness's {DayTotalsKm[Day]:0.0} km.");
            Assert.True(Math.Abs(March - MarchingKm[Day]) <= Tolerance,
                $"march day {Day + 1}: bench marching {March:0.00} km against " +
                $"the harness's {MarchingKm[Day]:0.0} km.");
            Assert.True(Math.Abs(WaterKm - WaterPaceKmh[Day]) <= 0.1,
                $"march day {Day + 1}: bench water run {WaterKm:0.00} km against " +
                $"the harness's {WaterPaceKmh[Day]:0.0} km.");
        }
    }

    [Fact]
    public void TheSameScriptTwiceGivesTheSameNumbers()
    {
        Executor First = RunMarchDay();
        Executor Second = RunMarchDay();

        for (int Day = 0; Day < 3; Day++)
        {
            List<BenchRow> FirstDay = First.Session.Rows.Skip(Day * 6)
                .Take(6).ToList();
            List<BenchRow> SecondDay = Second.Session.Rows.Skip(Day * 6)
                .Take(6).ToList();
            Assert.Equal(
                FirstDay.Sum(Row => Row.DistanceKm),
                SecondDay.Sum(Row => Row.DistanceKm), 9);
            Assert.Equal(FirstDay[0].EndStrengthPct,
                SecondDay[0].EndStrengthPct, 9);
            Assert.Equal(FirstDay[0].EndGlycogenPct,
                SecondDay[0].EndGlycogenPct, 9);
        }
    }

    [Fact]
    public void TheDaysDegradeTheWayTheRecordedDaysDo()
    {
        // On day 2 the legs' line falls under the march's 505 W, the tank
        // drains, and the pace caps, so the day's marching drops well below
        // day 1's.
        Executor Executor = RunMarchDay();
        double Day1 = Executor.Session.Rows[0].DistanceKm;
        double Day2 = Executor.Session.Rows[6].DistanceKm;
        double Day3 = Executor.Session.Rows[12].DistanceKm;
        Assert.True(Day2 < Day1 - 5.0,
            $"day 2 marched {Day2:0.0} km against day 1's {Day1:0.0} — the " +
            "cap must bite.");
        Assert.True(Day3 < Day2,
            $"day 3 marched {Day3:0.0} km against day 2's {Day2:0.0}.");
    }

    private static Executor RunMarchDay()
    {
        var Executor = BenchTestBase.NewExecutor("march-day");
        Report Run = Executor.Execute(
            $"run {BenchTestBase.MarchDayScriptPath()}");
        Assert.False(Run.Error,
            "the march-day script stopped: " +
            string.Join(" | ", Run.Lines.TakeLast(3)));
        return Executor;
    }
}
