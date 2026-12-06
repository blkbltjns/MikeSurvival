using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The real acts: the groups each demand, the metabolic effort each and the refusal rule at the 12% floor.</summary>
public class ActTests
{
    [Fact]
    public void WalkingIsLocomotionAtLevelDemand()
    {
        var inputs = new SimInputs { SpeedMps = TestValues.Mps(1.3), SurfaceName = "grass" };
        Assert.Equal(ActClass.Locomotion, Demand.ClassOf(ActKind.Walk));
        Assert.Equal(5.0, Num(Demand.Of(ActKind.Walk, GroupKind.Legs)), 6);

        PowerW effortWatts = BodyState.EffortWattsFor(ActKind.Walk, inputs, new BodyState());
        Assert.InRange(Num(effortWatts),
            Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(0.0),
                TestValues.Mps(1.3), GradePct.Pct(0.0))) - 0.5,
            Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(0.0),
                TestValues.Mps(1.3), GradePct.Pct(0.0))) + 0.5);
    }

    [Fact]
    public void CarryingLoadsDrainsPandolfsLoadTerm()
    {
        // The same speed with 25 kg drains more than without.
        var unloaded = new BodyState();
        var loaded = new BodyState();
        PowerW bare = BodyState.EffortWattsFor(ActKind.Walk,
            new SimInputs { SpeedMps = TestValues.Mps(1.4) }, unloaded);
        PowerW withPack = BodyState.EffortWattsFor(ActKind.LoadedMarch,
            new SimInputs { SpeedMps = TestValues.Mps(1.4), LoadKg = TestValues.Kg(25.0) }, loaded);
        // 25 kg on the same walk adds 94 W at this speed.
        Assert.True(Num(withPack) > Num(bare) + 80.0);
        Assert.InRange(Num(withPack),
            Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(25.0),
                TestValues.Mps(1.4), GradePct.Pct(0.0))) - 0.5,
            Num(Gait.WalkWatts(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(25.0),
                TestValues.Mps(1.4), GradePct.Pct(0.0))) + 0.5);
    }

    [Fact]
    public void LadderClimbingDrainsTheLadderRate()
    {
        var bodyState = new BodyState();
        PowerW effortWatts = BodyState.EffortWattsFor(ActKind.LadderClimb,
            new SimInputs { SpeedVerticalMps = TestValues.Mps(0.5), LoadKg = TestValues.Kg(10.0) }, bodyState);
        Assert.InRange(Num(effortWatts),
            Num(Gait.LadderWatts(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(10.0), TestValues.Mps(0.5))) - 0.5,
            Num(Gait.LadderWatts(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(10.0), TestValues.Mps(0.5))) + 0.5);
    }

    [Fact]
    public void HaulingAndCarryingUseTheirOwnClasses()
    {
        Assert.Equal(ActClass.Pulling, Demand.ClassOf(ActKind.PullCart));
        Assert.Equal(ActClass.HandCarry, Demand.ClassOf(ActKind.OneHandCarry));
        Assert.Equal(ActClass.HandCarry, Demand.ClassOf(ActKind.FarmersCarry));
        Assert.Equal(ActClass.Pulling, Demand.ClassOf(ActKind.PackCarry));
        Assert.Equal(ActClass.Fight, Demand.ClassOf(ActKind.Fight));
    }

    [Fact]
    public void TheDemandLandsOnTheGroupThatCarriesTheAct()
    {
        // A cart is pulled by the arms; a loaded pack is carried by the back
        // and walked on the legs; a strike uses all three.
        Assert.Equal(21.0, Num(Demand.Of(ActKind.PullCart, GroupKind.Arms)), 6);
        Assert.Equal(0.0, Num(Demand.Of(ActKind.PullCart, GroupKind.Legs)), 6);
        Assert.Equal(16.0, Num(Demand.Of(ActKind.PackCarry,
            GroupKind.Back)), 6);
        Assert.Equal(50.0, Num(Demand.Of(ActKind.Fight, GroupKind.Legs)), 6);
        Assert.Equal(60.0, Num(Demand.Of(ActKind.Fight, GroupKind.Arms)), 6);
        Assert.Equal(50.0, Num(Demand.Of(ActKind.Fight, GroupKind.Back)), 6);
    }

    [Fact]
    public void AGaitCycleDrainsAFractionOfItsPeak()
    {
        // A carry drains its cycle fraction of the table's value: 45 drains 18.
        Assert.Equal(20.0, Num(Demand.Of(ActKind.LoadedMarch,
            GroupKind.Legs)), 6);
        Assert.Equal(20.0, Num(Demand.Drain(ActKind.LoadedMarch,
            GroupKind.Legs)), 6);
        Assert.Equal(16.0, Num(Demand.Drain(ActKind.PackCarry,
            GroupKind.Back)), 6);
        Assert.Equal(60.0, Num(Demand.Drain(ActKind.Fight,
            GroupKind.Arms)), 6);
        Assert.Equal(18.0, Num(Demand.Drain(ActKind.OneHandCarry,
            GroupKind.Arms)), 6);
    }

    [Fact]
    public void AShortCarryCostsTheGripWithoutDestroyingIt()
    {
        // 45 minutes carrying 20 kg in one hand costs the arms about 5 points
        // at the cycle fraction; the peak would cost 30.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock,
            (secElapsed, clock) => new SimInputs
            {
                SpeedMps = TestValues.Mps(1.1),
                DemandPerGroupPct = (DemandPct.Pct(0.0),
                    Demand.Drain(ActKind.OneHandCarry, GroupKind.Arms),
                    DemandPct.Pct(0.0)),
            }, 45 * 60.0);
        double lost = 100.0 - Num(bodyState.StrengthLevelArmsPct);
        Assert.InRange(lost, 3.0, 9.0);
        Assert.True(bodyState.CanPerformAct(ActKind.OneHandCarry));
    }

    [Fact]
    public void AnActAboveTheFloorIsRefusedWhenStrengthIsGone()
    {
        // A 20 kg one-hand carry demands 45% of the arms' fresh max; at 40%
        // strength it is refused.
        var bodyState = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(40.0) };
        Assert.False(bodyState.CanPerformAct(ActKind.OneHandCarry));
        Assert.True(bodyState.IsRefusedForForce(ActKind.OneHandCarry));
    }

    [Fact]
    public void TheSameActIsAllowedWhenTheGroupIsFresh()
    {
        var bodyState = new BodyState();
        Assert.True(bodyState.CanPerformAct(ActKind.OneHandCarry));
        Assert.False(bodyState.IsRefusedForForce(ActKind.OneHandCarry));
    }

    [Fact]
    public void ActsAtOrBelowTheFloorStayAvailableAtAnyStrength()
    {
        // Level walking demands 5%, below the 12% floor.
        var exhausted = new BodyState { StrengthLevelLegsPct = StrengthPct.Pct(1.0) };
        Assert.True(exhausted.CanPerformAct(ActKind.Walk));
        Assert.False(exhausted.IsRefusedForForce(ActKind.Walk));
    }

    [Fact]
    public void RefusalReadsTheGroupThatCarriesTheAct()
    {
        // Weak legs do not stop a cart push, and weak arms do not stop a march.
        var weakLegs = new BodyState { StrengthLevelLegsPct = StrengthPct.Pct(5.0) };
        Assert.True(weakLegs.CanPerformAct(ActKind.PullCart));
        Assert.False(weakLegs.CanPerformAct(ActKind.LoadedMarch));

        var weakArms = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(5.0) };
        Assert.True(weakArms.CanPerformAct(ActKind.LoadedMarch));
        Assert.False(weakArms.CanPerformAct(ActKind.PullCart));
    }

    [Fact]
    public void CouplingCutsUsableReserveWithoutAlteringPeakStrength()
    {
        // Cross-limb coupling cuts usable W' reserve, never peak MVC strength (Johnson 2014).
        var alone = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(55.0) };
        Assert.True(alone.CanPerformAct(ActKind.OneHandCarry));

        var coupled = new BodyState
        {
            StrengthLevelArmsPct = StrengthPct.Pct(55.0),
            ReserveLegsPct = ReserveTankPct.Pct(1.5),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };
        Assert.Equal(0.494, Num(coupled.CouplingPenaltyFraction(GroupKind.Arms)), 6);
        Assert.True(coupled.CanPerformAct(ActKind.OneHandCarry));
        Assert.True(Num(coupled.UsableReservePct(GroupKind.Arms))
            < Num(alone.UsableReservePct(GroupKind.Arms)));
    }

    [Fact]
    public void TheHeaviestCarryFallsWithArmStrength()
    {
        // Fresh one-hand carry max is Energy.FreshOneHandCarryMaxKg (26 kg),
        // falling monotonically as the exact inverse of Demand.RawPercentFor(OneHandCarry).
        var fresh = new BodyState();
        var half = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(50.0) };
        var quarter = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(22.5) };
        LoadKg freshKg = fresh.HeaviestOneHandCarryKg;
        LoadKg halfKg = half.HeaviestOneHandCarryKg;
        LoadKg quarterKg = quarter.HeaviestOneHandCarryKg;
        Assert.InRange(Num(freshKg), 26.0 - 0.1, 26.0 + 0.1);
        Assert.InRange(Num(halfKg), 20.55 - 0.1, 20.55 + 0.1);
        Assert.InRange(Num(quarterKg), 10.0 - 0.1, 10.0 + 0.1);
    }

    [Fact]
    public void TheBodyPartLinesNameTheirParts()
    {
        // Each part line is a composition of the group that owns it: legs at
        // 90% strength with a full tank read their muscle band, the emptied
        // arms and back read their worst band.
        var bodyState = new BodyState
        {
            StrengthLevelArmsPct = StrengthPct.Pct(25.0),
            StrengthLevelBackPct = StrengthPct.Pct(30.0),
            StrengthLevelLegsPct = StrengthPct.Pct(90.0),
        };
        string arms = bodyState.FeltLineOf(GroupKind.Arms);
        string back = bodyState.FeltLineOf(GroupKind.Back);
        string legs = bodyState.FeltLineOf(GroupKind.Legs);

        Assert.Contains("grip", arms);
        Assert.Contains("back", back);
        Assert.Equal("legs heavy under me", legs);
    }

    [Fact]
    public void TheCapabilityReportNamesTheHeaviestCarryAndTheRefusals()
    {
        // The heaviest carryable mass, the refused acts, and the body-part notes.
        var fresh = new BodyState();
        string freshLine = fresh.CapabilityReport();
        Assert.Contains("carry", freshLine);

        var weakened = new BodyState
        {
            StrengthLevelArmsPct = StrengthPct.Pct(30.0),
            StrengthLevelBackPct = StrengthPct.Pct(40.0),
            StrengthLevelLegsPct = StrengthPct.Pct(95.0),
        };
        string weakLine = weakened.CapabilityReport();
        Assert.Contains("not strong enough yet", weakLine);
        Assert.Contains("grip", weakLine);
        Assert.Contains("back", weakLine);
    }

    [Fact]
    public void TheReportNamesTheHeaviestActTheBodyCanStillDo()
    {
        // Arms at 30%: the 20 kg one-hand carry (45% of fresh max) is refused
        // while a march stays available.
        var bodyState = new BodyState { StrengthLevelArmsPct = StrengthPct.Pct(30.0) };
        Assert.True(bodyState.CanPerformAct(ActKind.LoadedMarch));
        Assert.False(bodyState.CanPerformAct(ActKind.OneHandCarry));
        string line = bodyState.CapabilityReport();
        Assert.Contains("20 kg one-hand carry", line);
    }

    [Fact]
    public void AStrongBodyReportsNoRefusals()
    {
        string line = new BodyState().CapabilityReport();
        Assert.DoesNotContain("refused", line);
        Assert.Contains("you can still do everything on the list", line);
    }

    [Fact]
    public void ClonePreservesWalkedHoursAndFoodOnBoard()
    {
        var original = new BodyState
        {
            WalkedHoursSinceSleep = WorldHours.Hours(7.5),
            FoodOnBoardKcal = EnergyKcal.Kcal(Fraction.Of(450.0)),
        };
        BodyState copy = original.Clone();
        Assert.Equal(original.WalkedHoursSinceSleep, copy.WalkedHoursSinceSleep);
        Assert.Equal(original.FoodOnBoardKcal, copy.FoodOnBoardKcal);
    }

    [Fact]
    public void FoodOnBoardClearsWhenStoreIsFullAndWhileWalking()
    {
        // Eating when glycogen is already full clears food on board over time
        // rather than leaving it stuck forever.
        var fullBody = new Body();
        fullBody.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(300.0))));
        fullBody.Perform(new Stand(), new SimContext(), WorldHours.Hours(2.0));
        Assert.Equal(EnergyKcal.Zero, fullBody.State.FoodOnBoardKcal);

        // Eating and then walking also clears the stomach so hunger can return.
        var walkingBody = new Body(new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(30.0),
        });
        walkingBody.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(200.0))));
        Assert.Null(walkingBody.GetStatus().Hunger);
        walkingBody.Perform(
            new Walk(SpeedMps.Mps(Fraction.Of(1.2)), GradePct.Pct(0.0), LoadKg.Zero),
            new SimContext { FoodFraction = FoodFraction.Fraction(0.0) },
            WorldHours.Hours(1.5));
        Assert.Equal(EnergyKcal.Zero, walkingBody.State.FoodOnBoardKcal);
        Assert.NotNull(walkingBody.GetStatus().Hunger);
    }
}
