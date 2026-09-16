using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The carry act's own pace cap: a moving hand carry is credited at
/// the pace the body's state supports, at the asked pace when fresh and
/// materially below it on a failing body.</summary>
public class CarryCapTests
{
    [Fact]
    public void AFreshMorningCarryIsNotCapped()
    {
        // The 20 kg can at 4 km/h (1.1 m/s) on a fresh morning: the water run
        // covers its prescribed 3.96 km.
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
        // The march days' carry hour at 11:00 on day 2: legs' strength 49%,
        // legs' tank 34%, glycogen 34%. The cap must sit materially below the
        // asked pace, without stopping it.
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
        // With the can in hand on the failing body the step credits a slower
        // pace than the asked 1.1 m/s; a fresh body credits the ask in full.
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
    public void TheBackShareStaysUnderItsLimitAtCarryPaces()
    {
        // The back's 25 share of the carry's watts sits far under the back's
        // line even on a failing morning.
        var bodyState = new BodyState
        {
            StrengthLevelBackPct = StrengthPct.Pct(85.0),
            GlycogenStorePct = GlycogenPct.Pct(52.0),
        };
        PowerW backShareWatts = BodyState.SplitWatts(
            Gait.UsedW(TestValues.Kg(20.0), TestValues.Mps(1.1), GradePct.Pct(0.0),
                EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0)),
            ActClass.HandCarry)[(int)GroupKind.Back];
        PowerW backLimitWatts = bodyState.GroupLimitWattsNow(
            GroupKind.Back, HourOfDay.Hours(11.0));
        Assert.True(backShareWatts.Value < backLimitWatts.Value,
            $"the back's carry share {backShareWatts.Value:0} W meets its " +
            $"{backLimitWatts.Value:0} W limit at the carry's own pace");
    }

    [Fact]
    public void TheGripLineBindsOnlyWithAWeakGrip()
    {
        // The grip solve runs through the arms' 20 share: at fresh strength
        // the 1.1 m/s ask stands; near refusal the carry is held under it.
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
