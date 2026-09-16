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
        SpeedMps capMps = bodyState.CarryPaceCapMps(TestValues.Kg(20.0),
            GradePct.Pct(0.0), TerrainFraction.Fraction(1.0), HourOfDay.Hours(11.0));
        Assert.True(capMps.Value >= 1.1,
            $"a fresh body's carry cap is {capMps.Value * 3.6:0.0} km/h — the asked " +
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
            StrengthLevelLegsPct = StrengthPct.Pct(49.0),
            StrengthLevelArmsPct = StrengthPct.Pct(97.0),
            StrengthLevelBackPct = StrengthPct.Pct(85.0),
            GlycogenStorePct = GlycogenPct.Pct(34.0),
            ReserveLegsPct = ReserveTankPct.Pct(34.0),
        };
        SpeedMps capMps = bodyState.CarryPaceCapMps(TestValues.Kg(20.0),
            GradePct.Pct(0.0), TerrainFraction.Fraction(1.0), HourOfDay.Hours(11.0));
        Assert.True(capMps.Value < 1.05,
            $"the failing legs' carry cap is {capMps.Value * 3.6:0.0} km/h — it must " +
            "bind materially below the asked 4 km/h");
        Assert.True(capMps.Value > 0.5,
            $"the failing legs' carry cap is {capMps.Value * 3.6:0.0} km/h — a carry " +
            "is still possible, just slower");
    }

    private static Snapshot StepOneMinute(BodyState bodyState,
        WorldClock clock)
    {
        var inp = new SimInputs
        {
            SpeedMps = TestValues.Mps(1.1),
            Surface = "road",
            LoadKg = TestValues.Kg(20.0),
            HandCarryKg = TestValues.Kg(20.0),
            HourOfDay = clock.HourOfDay,
            DemandPerGroupPct = (
                Demand.Billed(ActKind.Walk, GroupKind.Legs),
                Demand.Billed(ActKind.OneHandCarry, GroupKind.Arms),
                DemandPct.Zero),
        };
        WorldHours elapsedHours = clock.Advance(Second.Create(60.0));
        inp.HourOfDay = clock.HourOfDay;
        return new Body(bodyState).TakeStep(inp, elapsedHours);
    }

    [Fact]
    public void AStepWithTheCanCreditsTheSustainablePace()
    {
        // Step-level: with the can in hand and the legs failing, the step
        // credits a slower pace than the 1.1 m/s asked for; the same inputs
        // on a fresh body credit the ask in full.
        var failing = new BodyState
        {
            StrengthLevelLegsPct = StrengthPct.Pct(49.0),
            StrengthLevelArmsPct = StrengthPct.Pct(97.0),
            StrengthLevelBackPct = StrengthPct.Pct(85.0),
            GlycogenStorePct = GlycogenPct.Pct(34.0),
            ReserveLegsPct = ReserveTankPct.Pct(34.0),
        };
        Snapshot snap = StepOneMinute(failing, new WorldClock(HourOfDay.Hours(11.0)));
        Assert.True(snap.SpeedMps.Value < 1.05,
            $"the failing body's carry credited {snap.SpeedMps.Value * 3.6:0.0} km/h " +
            "against the asked 4.0");

        Snapshot freshSnap = StepOneMinute(new BodyState(),
            new WorldClock(HourOfDay.Hours(11.0)));
        Assert.Equal(1.1, freshSnap.SpeedMps.Value, 3);
    }

    [Fact]
    public void TheTrunkShareStaysUnderItsLineAtCarryPaces()
    {
        // The trunk's 25 share of the carry's watts at the 4 km/h ask sits
        // far under the trunk's line even on a failing morning — the third
        // bearing group is honored and never the binding one.
        var bodyState = new BodyState
        {
            StrengthLevelBackPct = StrengthPct.Pct(85.0),
            GlycogenStorePct = GlycogenPct.Pct(52.0),
        };
        PowerW trunkShareWatts = BodyState.SplitWatts(
            Gait.UsedW(TestValues.Kg(20.0), TestValues.Mps(1.1), GradePct.Pct(0.0),
                EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0)),
            ActClass.HandCarry)[(int)GroupKind.Back];
        PowerW trunkLineWatts = bodyState.GroupLimitWattsNow(
            GroupKind.Back, HourOfDay.Hours(11.0));
        Assert.True(trunkShareWatts.Value < trunkLineWatts.Value,
            $"the trunk's carry share {trunkShareWatts.Value:0} W meets its " +
            $"{trunkLineWatts.Value:0} W line at the carry's own pace");
    }

    [Fact]
    public void TheGripLineBindsOnlyWithAWeakGrip()
    {
        // The grip solve runs against the arms' line through their 20 share:
        // at fresh strength it leaves the 1.1 m/s ask untouched; with the
        // grip near refusal it holds the carry under the asked pace.
        var fresh = new BodyState();
        Assert.True(fresh.CarryPaceCapMps(TestValues.Kg(20.0),
                GradePct.Pct(0.0), TerrainFraction.Fraction(1.0), HourOfDay.Hours(11.0)).Value
            >= 1.1);
        var weakGrip = new BodyState
        {
            StrengthLevelLegsPct = StrengthPct.Pct(100.0),
            StrengthLevelArmsPct = StrengthPct.Pct(46.0),
            StrengthLevelBackPct = StrengthPct.Pct(100.0),
        };
        Assert.True(weakGrip.CanPerformAct(ActKind.OneHandCarry),
            "a 46% grip can still hold the 20 kg can; the cap paces, not refuses");
        Assert.True(weakGrip.CarryPaceCapMps(TestValues.Kg(20.0),
                GradePct.Pct(0.0), TerrainFraction.Fraction(1.0), HourOfDay.Hours(11.0)).Value
            < 1.1,
            "a 46% grip must hold the carry under the asked pace");
    }
}