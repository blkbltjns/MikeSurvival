namespace MikeSurvival.Model.Tests;

/// <summary>The exhaustion gate, sustainable pace cap,
/// and three-day loaded march degradation.</summary>
public class PaceCapTests
{
    [Fact]
    public void TheCapEngagesAtTheFloorAndThePaceFollowsTheRefill()
    {
        // While the sprint holds past anaerobic reserve (W') depletion, the cap holds pace
        // smoothly at sustainable critical power (no on-off oscillation freeze to 0 m/s);
        // easing below critical power lets the reserve refill so the survivor can surge again.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 95.0);
        Assert.Contains(samples, s => s.Snapshot.Exhausted);
        Assert.Contains(samples, s => s.Snapshot.SpeedMps.Mps().ToDisplayDouble() < 4.5);
        double slowestPaceMps = samples.Min(s => s.Snapshot.SpeedMps.Mps().ToDisplayDouble());
        Assert.True(slowestPaceMps > 2.0,
            $"Exhausted flat sprint should hold near critical power (~2.5 m/s), not freeze at {slowestPaceMps:0.00} m/s.");

        // Easing to a sub-critical-power jog refills reserve above the floor and clears exhaustion.
        ScenarioRunner.Advance(bodyState, worldClock, Scenarios.Walking(1.8), 120.0);
        Assert.False(bodyState.ExhaustedOf(GroupKind.Legs));
        var surge = ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 1.0);
        Assert.True(surge[0].Snapshot.SpeedMps.Mps().ToDisplayDouble() > slowestPaceMps + 0.5,
            "After sub-critical-power refill, pace must lift back above the exhausted cap.");
    }

    // --- three march days

    private sealed record MarchDayResult(
        double MarchKm,
        List<double> PaceKmh,
        double MinReservePctAfterLatch,
        bool Latched);

    private sealed record ThreeMarchDays(
        List<MarchDayResult> Days,
        double[] CarryKgAfterWater);

    private static ThreeMarchDays RunThreeMarchDays(BodyState bodyState)
    {
        var body = new Body(bodyState);
        var worldClock = new WorldClock(HourOfDay.Hours(6.0));
        var days = new List<MarchDayResult>();
        var carryAfterWaterKg = new double[3];

        // Consistent public acts: 23 kg pack march on road (sustains Day 1 pace while
        // compounding leg fatigue to latch Days 2-3) and 20 kg one-hand water haul.
        var morningMarch = new March(TestValues.Mps(1.8), GradePct.Pct(0.0), TestValues.Kg(23.0));
        var waterHaul = new HandCarry(TestValues.Mps(1.1), GradePct.Pct(0.0), TestValues.Kg(20.0), LoadKg.Zero);
        var stand = new Stand();

        void RestMinutes(int minutes, bool sleeping = false)
        {
            for (int m = 0; m < minutes; m++)
            {
                WorldHours elapsedHours = worldClock.Advance(Second.Create(60.0), sleeping: sleeping);
                var ctx = new SimContext { Sleeping = sleeping, HourOfDay = worldClock.HourOfDay };
                body.Perform(stand, ctx, elapsedHours);
            }
        }

        for (int day = 0; day < 3; day++)
        {
            double marchKm = 0.0;
            var pacesKmh = new List<double>(240);
            bool latched = false;
            double minReservePctAfterLatch = bodyState.ReserveLegsPct.Percent().ToDisplayDouble();

            for (int minute = 0; minute < 240; minute++)
            {
                WorldHours elapsedHours = worldClock.Advance(Second.Create(60.0));
                var marchCtx = new SimContext
                {
                    SurfaceName = "road",
                    HourOfDay = worldClock.HourOfDay,
                };
                PerformResult result = body.Perform(morningMarch, marchCtx, elapsedHours);
                Assert.True(result.Performed, result.RefusalReason);

                double creditedSpeedMps = result.CreditedPaceMps.Mps().ToDisplayDouble();
                marchKm += creditedSpeedMps * elapsedHours.Hours().ToDisplayDouble() * 3.6;
                pacesKmh.Add(creditedSpeedMps * 3.6);

                double legsReservePct = bodyState.ReserveLegsPct.Percent().ToDisplayDouble();
                if (bodyState.ExhaustedOf(GroupKind.Legs))
                {
                    if (!latched)
                        minReservePctAfterLatch = legsReservePct;
                    latched = true;
                }
                if (latched)
                    minReservePctAfterLatch = Math.Min(minReservePctAfterLatch, legsReservePct);
            }
            days.Add(new MarchDayResult(marchKm, pacesKmh, minReservePctAfterLatch, latched));

            RestMinutes(60); // midday ration 10:00–11:00

            for (int minute = 0; minute < 60; minute++)
            {
                WorldHours elapsedHours = worldClock.Advance(Second.Create(60.0));
                var carryCtx = new SimContext
                {
                    SurfaceName = "road",
                    HourOfDay = worldClock.HourOfDay,
                };
                PerformResult carryResult = body.Perform(waterHaul, carryCtx, elapsedHours);
                Assert.True(carryResult.Performed, carryResult.RefusalReason);
            }
            carryAfterWaterKg[day] = bodyState.HeaviestOneHandCarryKg.Kg().ToDisplayDouble();

            RestMinutes(10 * 60); // camp 12:00–22:00

            double sleptHours = 0.0;
            while (sleptHours < 8.0 - 0.0001)
            {
                WorldHours elapsedHours = worldClock.Advance(Second.Create(60.0), sleeping: true);
                var sleepCtx = new SimContext { Sleeping = true, HourOfDay = worldClock.HourOfDay };
                body.Perform(stand, sleepCtx, elapsedHours);
                sleptHours += elapsedHours.Hours().ToDisplayDouble();
            }
        }
        return new ThreeMarchDays(days, carryAfterWaterKg);
    }

    [Fact]
    public void ThreeMarchDays_HoldDayOnePace_DegradeFatiguedDays_AndReduceCarryCapability()
    {
        var bodyState = new BodyState();
        Assert.InRange(bodyState.HeaviestOneHandCarryKg.Kg().ToDisplayDouble(), 25.5, 26.5);
        ThreeMarchDays run = RunThreeMarchDays(bodyState);

        // Day 1: holds the asked 6.5 km/h deep into the morning, never latches, covers prescribed distance.
        Assert.False(run.Days[0].Latched, "Day 1 latched the exhaustion gate.");
        Assert.All(run.Days[0].PaceKmh.Take(120),
            paceKmh => Assert.InRange(paceKmh, 6.3, 6.7));
        Assert.InRange(run.Days[0].MarchKm, 25.9 * 0.8, 25.9 * 1.2);

        // Days 2 & 3: latch exhaustion and degrade progressively without dropping below the 2% reserve floor.
        foreach (int day in new[] { 1, 2 })
        {
            MarchDayResult result = run.Days[day];
            Assert.True(result.Latched, $"Expected march day {day + 1} to latch the exhaustion gate.");
            Assert.True(result.PaceKmh.Min() < 5.5,
                $"March day {day + 1} never left the asked pace; min was {result.PaceKmh.Min():0.0} km/h.");
            Assert.True(result.MinReservePctAfterLatch >= 1.9,
                $"March day {day + 1}'s reserve fell to {result.MinReservePctAfterLatch:0.0}% below the exhaustion floor.");
            Assert.True(result.MarchKm < run.Days[day - 1].MarchKm,
                $"March day {day + 1} covered more ground than day {day}: {result.MarchKm:0.0} vs {run.Days[day - 1].MarchKm:0.0} km.");
        }
        Assert.InRange(run.Days[1].MarchKm, 12.0, 22.0);
        Assert.InRange(run.Days[2].MarchKm, 8.0, 19.5);

        // Daily water haul compounds arm fatigue faster than sleep clears it, degrading without collapsing.
        double[] carryKg = run.CarryKgAfterWater;
        Assert.True(carryKg[0] > carryKg[1], $"Carry went {carryKg[0]:0.0} to {carryKg[1]:0.0} kg across day 2.");
        Assert.True(carryKg[1] > carryKg[2], $"Carry went {carryKg[1]:0.0} to {carryKg[2]:0.0} kg across day 3.");
        Assert.True(carryKg[2] > 18.0, $"Three hard days left one-hand carry at {carryKg[2]:0.0} kg.");
    }
}
