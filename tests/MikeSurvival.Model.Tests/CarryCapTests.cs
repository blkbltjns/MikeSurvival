using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The carry act's own pace cap. A moving hand carry splits its
/// effort by the hand-carry allocation 55/20/25 and is credited at the pace
/// the body's state supports: the legs' walking share under load solved
/// against their usable line, the arms' grip line and the trunk's share solved
/// against theirs. A fresh morning's carry runs at the asked pace; a failing
/// body's carry binds materially below it.</summary>
public class CarryCapTests
{
    [Fact]
    public void AFreshMorningCarryIsNotCapped()
    {
        // The 20 kg can at 4 km/h (1.1 m/s) on a fresh fed morning: every
        // bearing group's solve leaves the asked pace untouched, so the
        // water run covers its prescribed 3.96 km.
        var bodyState = new BodyState();
        double capMps = Energy.CarryPaceCapMps(bodyState, 20.0, 0.0, 0.0,
            1.0, 11.0);
        Assert.True(capMps >= 1.1,
            $"a fresh body's carry cap is {capMps * 3.6:0.0} km/h — the asked " +
            "4 km/h must stand");
    }

    [Fact]
    public void AFailingCarryHourBindsBelowTheAskedPace()
    {
        // The march days' carry hour as the diary holds it at 11:00 on the
        // second day — legs' strength 49%, legs' tank resting at the
        // fuel-limited ceiling's 34%, glycogen 34%: the "failing, badly"
        // state that credited the full 4.0 km/h hour under the old model,
        // the conviction the carry cap answers. The cap must sit materially
        // below the asked pace, without stopping it.
        var bodyState = new BodyState
        {
            StrengthLegsPct = 49.0,
            StrengthArmsPct = 97.0,
            StrengthTrunkPct = 85.0,
            GlycogenStorePct = 34.0,
            ReserveLegsPct = 34.0,
        };
        double capMps = Energy.CarryPaceCapMps(bodyState, 20.0, 0.0, 0.0,
            1.0, 11.0);
        Assert.True(capMps < 1.05,
            $"the failing legs' carry cap is {capMps * 3.6:0.0} km/h — it must " +
            "bind materially below the asked 4 km/h");
        Assert.True(capMps > 0.5,
            $"the failing legs' carry cap is {capMps * 3.6:0.0} km/h — a carry " +
            "is still possible, just slower");
    }

    private static Snapshot StepOneMinute(BodyState bodyState,
        WorldClock clock)
    {
        var inp = new SimInputs
        {
            SpeedMps = 1.1,
            Surface = "road",
            LoadKg = 20.0,
            HandCarryKg = 20.0,
            TodHours = clock.DayHours,
            DemandPerGroupPct = (
                Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs),
                Energy.BilledDemandPct(ActKind.OneHandCarry, MuscleGroup.Arms),
                0.0),
        };
        double elapsedHours = clock.Advance(60.0);
        inp.TodHours = clock.DayHours;
        return bodyState.Step(inp, elapsedHours);
    }

    [Fact]
    public void AStepWithTheCanCreditsTheSustainablePace()
    {
        // Step-level: with the can in hand and the legs failing, the step
        // credits a slower pace than the 1.1 m/s asked for; the same inputs
        // on a fresh body credit the ask in full.
        var failing = new BodyState
        {
            StrengthLegsPct = 49.0,
            StrengthArmsPct = 97.0,
            StrengthTrunkPct = 85.0,
            GlycogenStorePct = 34.0,
            ReserveLegsPct = 34.0,
        };
        Snapshot snap = StepOneMinute(failing, new WorldClock(11.0));
        Assert.True(snap.SpeedMps < 1.05,
            $"the failing body's carry credited {snap.SpeedMps * 3.6:0.0} km/h " +
            "against the asked 4.0");

        Snapshot freshSnap = StepOneMinute(new BodyState(),
            new WorldClock(11.0));
        Assert.Equal(1.1, freshSnap.SpeedMps, 3);
    }

    [Fact]
    public void TheTrunkShareStaysUnderItsLineAtCarryPaces()
    {
        // The trunk's 25 share of the carry's watts at the 4 km/h ask sits
        // far under the trunk's line even on a failing morning — the third
        // bearing group is honored and never the binding one.
        var bodyState = new BodyState
        {
            StrengthTrunkPct = 85.0,
            GlycogenStorePct = 52.0,
        };
        double trunkShareWatts = Energy.WattsPerGroup(
            Energy.UsedW(20.0, 1.1, 0.0, 0.0, 1.0),
            ActClass.HandCarry)[(int)MuscleGroup.Trunk];
        double trunkLineWatts = Energy.GroupLineWattsNow(bodyState,
            MuscleGroup.Trunk, 11.0);
        Assert.True(trunkShareWatts < trunkLineWatts,
            $"the trunk's carry share {trunkShareWatts:0} W meets its " +
            $"{trunkLineWatts:0} W line at the carry's own pace");
    }

    [Fact]
    public void TheGripLineBindsOnlyWithAWeakGrip()
    {
        // The grip solve runs against the arms' line through their 20 share:
        // at fresh strength it leaves the 1.1 m/s ask untouched; with the
        // grip near refusal it holds the carry under the asked pace.
        var fresh = new BodyState();
        Assert.True(Energy.CarryPaceCapMps(fresh, 20.0, 0.0, 0.0, 1.0, 11.0)
            >= 1.1);
        var weakGrip = new BodyState
        {
            StrengthLegsPct = 100.0,
            StrengthArmsPct = 46.0,
            StrengthTrunkPct = 100.0,
        };
        Assert.True(Energy.CanPerformAct(weakGrip, ActKind.OneHandCarry),
            "a 46% grip can still hold the 20 kg can; the cap paces, not refuses");
        Assert.True(Energy.CarryPaceCapMps(weakGrip, 20.0, 0.0, 0.0, 1.0, 11.0)
            < 1.1,
            "a 46% grip must hold the carry under the asked pace");
    }
}
