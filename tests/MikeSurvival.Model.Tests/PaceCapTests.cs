using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The exhaustion gate's pace cap. Once the gate latches a group
/// during movement, the cap it holds stays armed past the 10% recovery until
/// the body next stops, so a fatiguing march settles smoothly at a sustainable
/// pace instead of cycling between the 2% latch and the 10% release.</summary>
public class PaceCapTests
{
    private static BodyState LatchedBodyState()
    {
        // Sprint to the 2% latch: the legs bottom out inside a minute at
        // 4.5 m/s.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(TodHours.Hours(6.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 40.0);
        return bodyState;
    }

    [Fact]
    public void TheHeldCapKeepsThePaceCappedPastTheRelease()
    {
        // After the sprint the tank refills through the 10% release point; the
        // exhaustion flag lets go there, but the cap the latch armed stays on,
        // so the walk stays capped at what the refilling tank can hold instead
        // of jumping back to the asked pace.
        var bodyState = LatchedBodyState();
        Assert.True(bodyState.PaceCapHeldOf(GroupKind.Legs),
            "The sprint never armed the held cap.");
        var worldClock = new WorldClock(TodHours.Hours(6.0));
        var body = new Body(bodyState);
        var inp = new SimInputs { SpeedMps = TestValues.Mps(3.0), Surface = "grass" };
        bool releasedAndCapped = false;
        for (int second = 0; second < 300 && !releasedAndCapped; second++)
        {
            inp.TodHours = worldClock.DayHours;
            WorldHours elapsedHours = worldClock.Advance(Second.Create(1.0));
            inp.TodHours = worldClock.DayHours;
            var snap = body.TakeStep(inp, elapsedHours);
            if (!bodyState.ExhaustedOf(GroupKind.Legs)
                && bodyState.PaceCapHeldOf(GroupKind.Legs)
                && bodyState.ReserveLegsPct.Value > 10.0)
            {
                Assert.True(snap.SpeedMps.Value < 3.0,
                    $"The pace came back to {snap.SpeedMps.Value:0.00} m/s after the " +
                    "release; the held cap should still be binding.");
                releasedAndCapped = true;
            }
        }
        Assert.True(releasedAndCapped,
            "The exhaustion flag released but no capped tick followed while the " +
            "cap was held.");
    }

    [Fact]
    public void StoppingClearsTheHeldCap()
    {
        // The held cap is a pacing decision, not an injury: the moment the
        // body next stops, it lets go, and a fresh ask starts from the gate's
        // own thresholds again.
        var bodyState = LatchedBodyState();
        var worldClock = new WorldClock(TodHours.Hours(6.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 2.0);
        Assert.False(bodyState.PaceCapHeldOf(GroupKind.Legs));
        Assert.False(bodyState.ExhaustedOf(GroupKind.Legs));
    }

    [Fact]
    public void ExhaustionWithoutALatchLeavesTheCapOff()
    {
        // A group pushed under its release point without touching the 2% latch
        // — the manual-exhaustion path — has no cap armed: the exhaustion flag
        // alone still stops movement at zero, and the held flag stays clear.
        var bodyState = new BodyState { ReserveLegsPct = ReservePct.Pct(5.0) };
        bodyState.SetExhausted(GroupKind.Legs, true);
        var worldClock = new WorldClock(TodHours.Hours(6.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(5.0), 1.0);
        Assert.Equal(0.0, samples[0].Snap.SpeedMps.Value, 6);
        Assert.False(bodyState.PaceCapHeldOf(GroupKind.Legs),
            "The gate never latched; the cap should not have armed itself.");
    }

    [Fact]
    public void TheHeldCapPersistsThroughSaveAndLoad()
    {
        var bodyState = LatchedBodyState();
        var restored = BodyState.FromDictionary(bodyState.ToDictionary());
        Assert.True(restored.PaceCapHeldOf(GroupKind.Legs));
        Assert.Equal(bodyState.ReserveLegsPct.Value, restored.ReserveLegsPct.Value, 6);
    }

    // --- three march days

    private sealed record MarchDayResult(double MarchKm, List<double> PaceKmh,
        double MinTankPctAfterLatch, bool Latched);

    private sealed record ThreeMarchDays(List<MarchDayResult> Days,
        double[] CarryKgAfterWater);

    /// <summary>Runs the three prescribed march days — four loaded hours at
    /// 6.5 km/h from 06:00, the midday ration 10:00–11:00, an hour hauling the
    /// 20 kg water can at 4 km/h from 11:00, camp to 22:00, sleep to 06:00 —
    /// at one world-clock minute a step, recording each day's march distance, its
    /// 15-minute pace samples, the legs' tank minimum after the first refill
    /// past the release point, and the one-hand carry right after each day's
    /// water run.</summary>
    private static ThreeMarchDays RunThreeMarchDays(BodyState bodyState)
    {
        var body = new Body(bodyState);
        var worldClock = new WorldClock(TodHours.Hours(6.0));
        var days = new List<MarchDayResult>();
        var carryAfterWater = new double[3];
        DemandPct waterDemand = Energy.BilledDemandPct(ActKind.OneHandCarry,
            GroupKind.Arms);
        for (int day = 0; day < 3; day++)
        {
            double marchKm = 0.0;
            var paces = new List<double>();
            bool latched = false;
            bool refilledPastLatch = false;
            double minTankAfterLatch = 100.0;
            for (int minute = 0; minute < 240; minute++)
            {
                var inp = new SimInputs
                {
                    SpeedMps = TestValues.Mps(1.8),
                    Surface = "road",
                    LoadKg = TestValues.Kg(16.0),
                    TodHours = worldClock.DayHours,
                    DemandPerGroupPct = (
                        Energy.BilledDemandPct(ActKind.LoadedMarch, GroupKind.Legs),
                        DemandPct.Zero,
                        Energy.BilledDemandPct(ActKind.LoadedCarriage, GroupKind.Trunk)),
                };
                WorldHours elapsedHours = worldClock.Advance(Second.Create(60.0));
                inp.TodHours = worldClock.DayHours;
                var snap = body.TakeStep(inp, elapsedHours);
                marchKm += snap.SpeedMps.Value * elapsedHours.Value * 3600.0 / 1000.0;
                paces.Add(snap.SpeedMps.Value * 3.6);
                if (bodyState.ExhaustedOf(GroupKind.Legs)) latched = true;
                if (latched && bodyState.ReserveLegsPct.Value > 10.0)
                    refilledPastLatch = true;
                if (refilledPastLatch)
                    minTankAfterLatch = Math.Min(minTankAfterLatch,
                        bodyState.ReserveLegsPct.Value);
            }
            days.Add(new MarchDayResult(marchKm, paces, minTankAfterLatch, latched));

            void Rest(int seconds, double kg)
            {
                for (int second = 0; second < seconds; second++)
                {
                    var inp = new SimInputs { SpeedMps = SpeedMps.Zero, LoadKg = TestValues.Kg(kg) };
                    WorldHours elapsedHours = worldClock.Advance(Second.Create(1.0));
                    inp.TodHours = worldClock.DayHours;
                    body.TakeStep(inp, elapsedHours);
                }
            }

            Rest(3600, 16.0);                        // midday ration 10:00–11:00
            for (int second = 0; second < 3600; second++)
            {
                var inp = new SimInputs
                {
                    SpeedMps = TestValues.Mps(1.1),
                    Surface = "road",
                    LoadKg = TestValues.Kg(20.0),
                    HandCarryKg = TestValues.Kg(20.0),
                    TodHours = worldClock.DayHours,
                    DemandPerGroupPct = (
                        Energy.BilledDemandPct(ActKind.Walk, GroupKind.Legs),
                        waterDemand, DemandPct.Zero),
                };
                WorldHours elapsedHours = worldClock.Advance(Second.Create(1.0));
                inp.TodHours = worldClock.DayHours;
                body.TakeStep(inp, elapsedHours);
            }
            carryAfterWater[day] = Energy.HeaviestOneHandCarryKg(bodyState).Value;
            Rest(21600 + 14400, 20.0);               // camp 12:00–22:00
            var sleepInp = new SimInputs { SpeedMps = SpeedMps.Zero, LoadKg = TestValues.Kg(20.0),
                Sleeping = true };
            double sleptHours = 0.0;
            while (sleptHours < 8.0 - 0.0001)
            {
                sleepInp.TodHours = worldClock.DayHours;
                WorldHours elapsedHours = worldClock.Advance(Second.Create(60.0), sleeping: true);
                sleepInp.TodHours = worldClock.DayHours;
                body.TakeStep(sleepInp, elapsedHours);
                sleptHours += elapsedHours.Value;
            }
        }
        return new ThreeMarchDays(days, carryAfterWater);
    }

    [Fact]
    public void MarchDayOneHoldsThePaceAllMorning()
    {
        // A fresh body holds 6.5 km/h through the whole first march: the load
        // sits under the line for hours, so the gate never latches and the day
        // covers the prescribed distance.
        var run = RunThreeMarchDays(new BodyState());
        Assert.False(run.Days[0].Latched, "Day 1 latched the exhaustion gate.");
        Assert.All(run.Days[0].PaceKmh, pace => Assert.InRange(pace, 6.3, 6.7));
        Assert.InRange(run.Days[0].MarchKm, 25.9 * 0.8, 25.9 * 1.2);
    }

    [Fact]
    public void FatiguedMarchDaysSettleInsteadOfCycling()
    {
        // Days 2 and 3 each latch the gate once, early, and then settle: the
        // pace fades smoothly to a low steady value and never surges back
        // toward the asked 6.5, and the tank, once refilled past the 10%
        // release, never drains back down to the latch. The old gate produced
        // exactly that relatch every couple of minutes on these days, which is
        // what sawtoothed the pace and the tank.
        var run = RunThreeMarchDays(new BodyState());
        foreach (int day in new[] { 1, 2 })
        {
            MarchDayResult result = run.Days[day];
            Assert.True(result.Latched,
                $"March day {day + 1} never latched; the fatigue did not reach the gate.");
            // No surge back: once the pace has left the asked 6.5 behind, it
            // stays under three quarters of it for the rest of the march.
            bool paceHasFaded = false;
            foreach (double pace in result.PaceKmh)
            {
                if (pace < 5.5) paceHasFaded = true;
                if (paceHasFaded)
                    Assert.True(pace < 4.9,
                        $"March day {day + 1} surged back to {pace:0.0} km/h after " +
                        "the cap took hold.");
            }
            // No re-latch: past the refill the tank holds above the release.
            Assert.True(result.MinTankPctAfterLatch > 10.0,
                $"March day {day + 1}'s tank fell to {result.MinTankPctAfterLatch:0.0}% " +
                "after refilling past the release point — the gate is cycling.");
            // Day 2 lands near its reference total (17.0 km, ±20%), and each
            // fatigued day covers less ground than the one before it.
            if (day == 1)
                Assert.InRange(result.MarchKm, 17.0 * 0.8, 17.0 * 1.2);
            Assert.True(result.MarchKm < run.Days[day - 1].MarchKm,
                $"March day {day + 1} covered more ground than day {day}: " +
                $"{result.MarchKm:0.0} vs {run.Days[day - 1].MarchKm:0.0} km.");
        }
        // Day 3's settled pace rides the refilled tank, so it covers more than
        // the limit-cycled 11.6 km it replaced: that figure came from the gate
        // surging and relatching every couple of minutes, which held the tank
        // near the floor. With the tank free to refill, day 3 lands between
        // day 2 and day 1.
        Assert.InRange(run.Days[2].MarchKm, 13.0, 19.5);
    }

    [Fact]
    public void CarryCapabilityStrictlyDecreasesAcrossMarchDays()
    {
        // The water run bills the arms through the hand-carry act each day:
        // 45% of max in one hand for an hour. The strength dose compounds
        // faster than a night of sleep clears it, so the heaviest one-hand
        // carry falls day over day — real degradation, and nowhere near zero.
        var bodyState = new BodyState();
        Assert.InRange(Energy.HeaviestOneHandCarryKg(bodyState).Value, 44.0, 45.0);
        double[] carry = RunThreeMarchDays(bodyState).CarryKgAfterWater;
        Assert.True(carry[0] > carry[1],
            $"Carry went {carry[0]:0.0} to {carry[1]:0.0} kg across day 2; it should fall.");
        Assert.True(carry[1] > carry[2],
            $"Carry went {carry[1]:0.0} to {carry[2]:0.0} kg across day 3; it should fall.");
        Assert.True(carry[2] > 30.0,
            $"Three hard days left the one-hand carry at {carry[2]:0.0} kg; it should " +
            "degrade, not collapse.");
    }
}