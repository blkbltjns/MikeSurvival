namespace MikeSurvival.Model.Tests;

/// <summary>The exhaustion gate, sustainable pace cap,
/// and three-day loaded march degradation.</summary>
public class PaceCapTests
{
    [Fact]
    public void TheCapEngagesAtTheFloorAndThePaceFollowsTheRefill()
    {
        // While the sprint holds past W' depletion, the cap holds pace smoothly at
        // critical power (no bang-bang freeze to 0 m/s); easing below CP lets the
        // tank refill so the survivor can surge again.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Sprinting(), 95.0);
        Assert.Contains(samples, s => s.Snap.Exhausted);
        Assert.Contains(samples, s => Num(s.Snap.SpeedMps) < 4.5);
        double slowestPaceMps = samples.Min(s => Num(s.Snap.SpeedMps));
        Assert.True(slowestPaceMps > 2.0,
            $"exhausted flat sprint should hold at CP (~2.5 m/s), not freeze at {slowestPaceMps:0.00} m/s");

        // Easing to a sub-CP jog refills W' above the floor and lifts exhaustion.
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Walking(1.8), 120.0);
        Assert.False(bodyState.ExhaustedOf(GroupKind.Legs));
        var surge = ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 1.0);
        Assert.True(Num(surge[0].Snap.SpeedMps) > slowestPaceMps + 0.5,
            "after sub-CP refill, pace must lift back above the exhausted CP cap");
    }

    // --- three march days

    private sealed record MarchDayResult(double MarchKm, List<double> PaceKmh,
        double MinTankPctAfterLatch, bool Latched);

    private sealed record ThreeMarchDays(List<MarchDayResult> Days,
        double[] CarryKgAfterWater);

    private static ThreeMarchDays RunThreeMarchDays(BodyState bodyState)
    {
        var body = new Body(bodyState);
        var worldClock = new WorldClock(HourOfDay.Hours(6.0));
        var days = new List<MarchDayResult>();
        var carryAfterWater = new double[3];
        DemandPct waterDemand = Demand.Drain(ActKind.OneHandCarry, GroupKind.Arms);
        for (int day = 0; day < 3; day++)
        {
            double marchKm = 0.0;
            var paces = new List<double>();
            bool latched = false;
            bool refilledPastLatch = false;
            double minTankAfterLatch = 100.0;
            for (int minute = 0; minute < 240; minute++)
            {
                var inputs = new SimInputs
                {
                    SpeedMps = TestValues.Mps(1.8),
                    SurfaceName = "road",
                    LoadKg = TestValues.Kg(16.0),
                    HourOfDay = worldClock.HourOfDay,
                    DemandPerGroupPct = (
                        Demand.Drain(ActKind.LoadedMarch, GroupKind.Legs),
                        DemandPct.Zero,
                        Demand.Drain(ActKind.PackCarry, GroupKind.Back)),
                };
                WorldHours elapsedHours = worldClock.Advance(Second.Create(60.0));
                inputs.HourOfDay = worldClock.HourOfDay;
                var snapshot = body.TakeStep(inputs, elapsedHours);
                marchKm += Num(snapshot.SpeedMps) * Num(elapsedHours) * 3600.0 / 1000.0;
                paces.Add(Num(snapshot.SpeedMps) * 3.6);
                if (bodyState.ExhaustedOf(GroupKind.Legs)) latched = true;
                if (latched && Num(bodyState.ReserveLegsPct) > 10.0)
                    refilledPastLatch = true;
                if (refilledPastLatch)
                    minTankAfterLatch = Math.Min(minTankAfterLatch,
                        Num(bodyState.ReserveLegsPct));
            }
            days.Add(new MarchDayResult(marchKm, paces, minTankAfterLatch, latched));

            void Rest(int seconds, double loadKg)
            {
                for (int second = 0; second < seconds; second++)
                {
                    var inputs = new SimInputs { SpeedMps = SpeedMps.Zero, LoadKg = TestValues.Kg(loadKg) };
                    WorldHours elapsedHours = worldClock.Advance(Second.Create(1.0));
                    inputs.HourOfDay = worldClock.HourOfDay;
                    body.TakeStep(inputs, elapsedHours);
                }
            }

            Rest(3600, 16.0);                        // midday ration 10:00–11:00
            for (int second = 0; second < 3600; second++)
            {
                var inputs = new SimInputs
                {
                    SpeedMps = TestValues.Mps(1.1),
                    SurfaceName = "road",
                    LoadKg = TestValues.Kg(20.0),
                    HandCarryKg = TestValues.Kg(20.0),
                    HourOfDay = worldClock.HourOfDay,
                    DemandPerGroupPct = (
                        Demand.Drain(ActKind.Walk, GroupKind.Legs),
                        waterDemand, DemandPct.Zero),
                };
                WorldHours elapsedHours = worldClock.Advance(Second.Create(1.0));
                inputs.HourOfDay = worldClock.HourOfDay;
                body.TakeStep(inputs, elapsedHours);
            }
            carryAfterWater[day] = Num(bodyState.HeaviestOneHandCarryKg);
            Rest(21600 + 14400, 20.0);               // camp 12:00–22:00
            var sleepInputs = new SimInputs { SpeedMps = SpeedMps.Zero, LoadKg = TestValues.Kg(20.0),
                Sleeping = true };
            double sleptHours = 0.0;
            while (sleptHours < 8.0 - 0.0001)
            {
                sleepInputs.HourOfDay = worldClock.HourOfDay;
                WorldHours elapsedHours = worldClock.Advance(Second.Create(60.0), sleeping: true);
                sleepInputs.HourOfDay = worldClock.HourOfDay;
                body.TakeStep(sleepInputs, elapsedHours);
                sleptHours += Num(elapsedHours);
            }
        }
        return new ThreeMarchDays(days, carryAfterWater);
    }

    [Fact]
    public void ThreeMarchDays_HoldDayOnePace_DegradeFatiguedDays_AndReduceCarryCapability()
    {
        var bodyState = new BodyState();
        Assert.InRange(Num(bodyState.HeaviestOneHandCarryKg), 25.5, 26.5);
        ThreeMarchDays run = RunThreeMarchDays(bodyState);

        // Day 1: holds the asked 6.5 km/h deep into the morning, never latches, covers prescribed distance.
        Assert.False(run.Days[0].Latched, "Day 1 latched the exhaustion gate.");
        Assert.All(run.Days[0].PaceKmh.Take(120),
            pace => Assert.InRange(pace, 6.3, 6.7));
        Assert.InRange(run.Days[0].MarchKm, 25.9 * 0.8, 25.9 * 1.2);

        // Days 2 & 3: degrade progressively without cycling below the 2% floor.
        foreach (int day in new[] { 1, 2 })
        {
            MarchDayResult result = run.Days[day];
            Assert.True(result.PaceKmh.Min() < 5.5,
                $"March day {day + 1} never left the asked pace; min was {result.PaceKmh.Min():0.0} km/h.");
            Assert.True(result.MinTankPctAfterLatch >= 1.9,
                $"March day {day + 1}'s tank fell to {result.MinTankPctAfterLatch:0.0}% below the exhaustion floor.");
            Assert.True(result.MarchKm < run.Days[day - 1].MarchKm,
                $"March day {day + 1} covered more ground than day {day}: {result.MarchKm:0.0} vs {run.Days[day - 1].MarchKm:0.0} km.");
        }
        Assert.InRange(run.Days[1].MarchKm, 12.0, 22.0);
        Assert.InRange(run.Days[2].MarchKm, 8.0, 19.5);

        // Daily water haul compounds arm fatigue faster than sleep clears it, degrading without collapsing.
        double[] carry = run.CarryKgAfterWater;
        Assert.True(carry[0] > carry[1], $"Carry went {carry[0]:0.0} to {carry[1]:0.0} kg across day 2.");
        Assert.True(carry[1] > carry[2], $"Carry went {carry[1]:0.0} to {carry[2]:0.0} kg across day 3.");
        Assert.True(carry[2] > 18.0, $"Three hard days left one-hand carry at {carry[2]:0.0} kg.");
    }
}
