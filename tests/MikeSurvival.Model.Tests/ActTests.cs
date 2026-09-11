using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The real acts, mapped to what each one costs: which class its watts
/// split by, what force it demands from each group, and the metabolic effort it
/// bills. The demand values come from the design's table; the metabolic side is
/// the two-curve locomotion model and the ladder rate.
///
/// Refusal is the design's rule: a demand above the acting group's current
/// strength is refused at initiation, except for acts at or below the 12%
/// floor, which stay available at any strength.</summary>
public class ActTests
{
    [Fact]
    public void WalkingIsLocomotionAtLevelDemand()
    {
        var inp = new SimInputs { SpeedMps = 1.3, Surface = "grass" };
        Assert.Equal(ActClass.Locomotion, Energy.ActClassFor(ActKind.Walk));
        Assert.Equal(5.0, Energy.DemandOf(ActKind.Walk, MuscleGroup.Legs), 6);

        double effort = Energy.EffortWFor(ActKind.Walk, inp, new BodyState());
        Assert.InRange(effort, Energy.PandolfW(80.0, 0.0, 1.3, 0.0) - 0.5,
            Energy.PandolfW(80.0, 0.0, 1.3, 0.0) + 0.5);
    }

    [Fact]
    public void RunningCostsMoreThanWalking()
    {
        var walkState = new BodyState();
        var runState = new BodyState();
        double walk = Energy.EffortWFor(ActKind.Walk,
            new SimInputs { SpeedMps = 1.3 }, walkState);
        double run = Energy.EffortWFor(ActKind.Run,
            new SimInputs { SpeedMps = 4.0 }, runState);
        Assert.True(run > walk * 3.0);
    }

    [Fact]
    public void CarryingLoadsBillsPandolfsLoadTerm()
    {
        // A loaded march is walking with the load term live: the same speed with
        // 25 kg bills more than without.
        var unloaded = new BodyState();
        var loaded = new BodyState();
        double bare = Energy.EffortWFor(ActKind.Walk,
            new SimInputs { SpeedMps = 1.4 }, unloaded);
        double withPack = Energy.EffortWFor(ActKind.LoadedMarch,
            new SimInputs { SpeedMps = 1.4, LoadKg = 25.0 }, loaded);
        // 25 kg on the same walk adds 94 W at this speed, which is Pandolf's
        // load term doing the work rather than a separate rule.
        Assert.True(withPack > bare + 80.0);
        Assert.InRange(withPack,
            Energy.PandolfW(80.0, 25.0, 1.4, 0.0) - 0.5,
            Energy.PandolfW(80.0, 25.0, 1.4, 0.0) + 0.5);
    }

    [Fact]
    public void LadderClimbingBillsTheLadderRate()
    {
        var bodyState = new BodyState();
        double effort = Energy.EffortWFor(ActKind.LadderClimb,
            new SimInputs { SpeedVerticalMps = 0.5, LoadKg = 10.0 }, bodyState);
        Assert.InRange(effort, Energy.LadderW(80.0, 10.0) - 0.5,
            Energy.LadderW(80.0, 10.0) + 0.5);
    }

    [Fact]
    public void HaulingAndCarryingUseTheirOwnClasses()
    {
        Assert.Equal(ActClass.Hauling, Energy.ActClassFor(ActKind.PushCart));
        Assert.Equal(ActClass.Hauling, Energy.ActClassFor(ActKind.ChopAndDig));
        Assert.Equal(ActClass.HandCarry, Energy.ActClassFor(ActKind.OneHandCarry));
        Assert.Equal(ActClass.HandCarry, Energy.ActClassFor(ActKind.FarmersCarry));
        Assert.Equal(ActClass.Hauling, Energy.ActClassFor(ActKind.LoadedCarriage));
        Assert.Equal(ActClass.Combat, Energy.ActClassFor(ActKind.Strike));
        Assert.Equal(ActClass.Combat, Energy.ActClassFor(ActKind.FightingGuard));
        Assert.Equal(ActClass.Locomotion, Energy.ActClassFor(ActKind.StairsUp));
    }

    [Fact]
    public void TheDemandLandsOnTheGroupThatCarriesTheAct()
    {
        // A cart is pulled by the arms; a loaded pack is carried by the trunk
        // and walked on the legs; a strike uses all three.
        Assert.Equal(21.0, Energy.DemandOf(ActKind.PushCart, MuscleGroup.Arms), 6);
        Assert.Equal(0.0, Energy.DemandOf(ActKind.PushCart, MuscleGroup.Legs), 6);
        Assert.Equal(16.0, Energy.DemandOf(ActKind.LoadedCarriage,
            MuscleGroup.Trunk), 6);
        Assert.Equal(50.0, Energy.DemandOf(ActKind.Strike, MuscleGroup.Legs), 6);
        Assert.Equal(60.0, Energy.DemandOf(ActKind.Strike, MuscleGroup.Arms), 6);
        Assert.Equal(50.0, Energy.DemandOf(ActKind.Strike, MuscleGroup.Trunk), 6);
    }

    // --- refusal

    [Fact]
    public void AnActAboveTheFloorIsRefusedWhenStrengthIsGone()
    {
        // A one-hand carry of 20 kg demands 45% of the arms' fresh max. At 40%
        // strength that is above what the arms can produce, so it is refused.
        var bodyState = new BodyState { StrengthArmsPct = 40.0 };
        Assert.False(Energy.CanPerformAct(bodyState, ActKind.OneHandCarry));
        Assert.True(Energy.IsRefusedForForce(bodyState, ActKind.OneHandCarry));
    }

    [Fact]
    public void TheSameActIsAllowedWhenTheGroupIsFresh()
    {
        var bodyState = new BodyState();
        Assert.True(Energy.CanPerformAct(bodyState, ActKind.OneHandCarry));
        Assert.False(Energy.IsRefusedForForce(bodyState, ActKind.OneHandCarry));
    }

    [Fact]
    public void ActsAtOrBelowTheFloorStayAvailableAtAnyStrength()
    {
        // Level walking demands 5%, below the 12% floor, so it never needs a
        // force check however weak the legs are: the metabolic cap paces it.
        var exhausted = new BodyState { StrengthLegsPct = 1.0 };
        Assert.True(Energy.CanPerformAct(exhausted, ActKind.Walk));
        Assert.False(Energy.IsRefusedForForce(exhausted, ActKind.Walk));
    }

    [Fact]
    public void RefusalReadsTheGroupThatCarriesTheAct()
    {
        // Weak legs do not stop a cart push, and weak arms do not stop a march.
        var weakLegs = new BodyState { StrengthLegsPct = 5.0 };
        Assert.True(Energy.CanPerformAct(weakLegs, ActKind.PushCart));
        Assert.False(Energy.CanPerformAct(weakLegs, ActKind.LoadedMarch));

        var weakArms = new BodyState { StrengthArmsPct = 5.0 };
        Assert.True(Energy.CanPerformAct(weakArms, ActKind.LoadedMarch));
        Assert.False(Energy.CanPerformAct(weakArms, ActKind.PushCart));
    }

    // --- the observable facts the doc asks the diary to render

    [Fact]
    public void TheHeaviestCarryFallsWithArmStrength()
    {
        // A one-hand carry costs 45% of arm max at 20 kg, so the mass a group can
        // hold scales with what it has left.
        var fresh = new BodyState();
        var half = new BodyState { StrengthArmsPct = 50.0 };
        double freshKg = Energy.HeaviestOneHandCarryKg(fresh);
        double halfKg = Energy.HeaviestOneHandCarryKg(half);
        Assert.InRange(freshKg, 20.0 * 100.0 / 45.0 - 0.1,
            20.0 * 100.0 / 45.0 + 0.1);
        Assert.InRange(halfKg, freshKg * 0.5 - 0.1, freshKg * 0.5 + 0.1);
    }

    [Fact]
    public void TheBodyReportsFailingGripAndStoopedBack()
    {
        // The doc's body-part notes: a failing grip, a stooped back. Each is a
        // reading of the group that owns it.
        var bodyState = new BodyState
        {
            StrengthArmsPct = 25.0,
            StrengthTrunkPct = 30.0,
            StrengthLegsPct = 90.0,
        };
        string arms = Energy.BodyNoteOf(bodyState, MuscleGroup.Arms);
        string trunk = Energy.BodyNoteOf(bodyState, MuscleGroup.Trunk);
        string legs = Energy.BodyNoteOf(bodyState, MuscleGroup.Legs);

        Assert.Contains("grip", arms);
        Assert.Contains("back", trunk);
        Assert.Equal("legs fine", legs);
    }

    [Fact]
    public void AWeakGroupIsReportedAsWeakNotTired()
    {
        // The doc distinguishes reserve tiredness from force loss: "legs heavy"
        // and "legs weak" are different states. This reads the strength half.
        var tired = new BodyState { ReserveLegsPct = 20.0 };
        var weak = new BodyState { StrengthLegsPct = 25.0 };
        Assert.DoesNotContain("weak", Energy.BodyNoteOf(tired, MuscleGroup.Legs));
        Assert.Contains("legs", Energy.BodyNoteOf(weak, MuscleGroup.Legs));
    }
}
