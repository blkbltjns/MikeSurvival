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
        var inp = new SimInputs { SpeedMps = TestValues.Mps(1.3), Surface = "grass" };
        Assert.Equal(ActClass.Locomotion, Energy.ActClassFor(ActKind.Walk));
        Assert.Equal(5.0, Energy.DemandOf(ActKind.Walk, MuscleGroup.Legs).Value, 6);

        PowerW effort = Energy.EffortWFor(ActKind.Walk, inp, new BodyState());
        Assert.InRange(effort.Value,
            Energy.PandolfW(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(0.0),
                TestValues.Mps(1.3), GradePct.Pct(0.0)).Value - 0.5,
            Energy.PandolfW(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(0.0),
                TestValues.Mps(1.3), GradePct.Pct(0.0)).Value + 0.5);
    }

    [Fact]
    public void RunningCostsMoreThanWalking()
    {
        var walkState = new BodyState();
        var runState = new BodyState();
        PowerW walk = Energy.EffortWFor(ActKind.Walk,
            new SimInputs { SpeedMps = TestValues.Mps(1.3) }, walkState);
        PowerW run = Energy.EffortWFor(ActKind.Run,
            new SimInputs { SpeedMps = TestValues.Mps(4.0) }, runState);
        Assert.True(run.Value > walk.Value * 3.0);
    }

    [Fact]
    public void CarryingLoadsBillsPandolfsLoadTerm()
    {
        // A loaded march is walking with the load term live: the same speed with
        // 25 kg bills more than without.
        var unloaded = new BodyState();
        var loaded = new BodyState();
        PowerW bare = Energy.EffortWFor(ActKind.Walk,
            new SimInputs { SpeedMps = TestValues.Mps(1.4) }, unloaded);
        PowerW withPack = Energy.EffortWFor(ActKind.LoadedMarch,
            new SimInputs { SpeedMps = TestValues.Mps(1.4), LoadKg = TestValues.Kg(25.0) }, loaded);
        // 25 kg on the same walk adds 94 W at this speed, which is Pandolf's
        // load term doing the work rather than a separate rule.
        Assert.True(withPack.Value > bare.Value + 80.0);
        Assert.InRange(withPack.Value,
            Energy.PandolfW(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(25.0),
                TestValues.Mps(1.4), GradePct.Pct(0.0)).Value - 0.5,
            Energy.PandolfW(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(25.0),
                TestValues.Mps(1.4), GradePct.Pct(0.0)).Value + 0.5);
    }

    [Fact]
    public void LadderClimbingBillsTheLadderRate()
    {
        var bodyState = new BodyState();
        PowerW effort = Energy.EffortWFor(ActKind.LadderClimb,
            new SimInputs { SpeedVerticalMps = TestValues.Mps(0.5), LoadKg = TestValues.Kg(10.0) }, bodyState);
        Assert.InRange(effort.Value,
            Energy.LadderW(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(10.0)).Value - 0.5,
            Energy.LadderW(MassKg.From(Kilogram.Create(80.0)), TestValues.Kg(10.0)).Value + 0.5);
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
        Assert.Equal(21.0, Energy.DemandOf(ActKind.PushCart, MuscleGroup.Arms).Value, 6);
        Assert.Equal(0.0, Energy.DemandOf(ActKind.PushCart, MuscleGroup.Legs).Value, 6);
        Assert.Equal(16.0, Energy.DemandOf(ActKind.LoadedCarriage,
            MuscleGroup.Trunk).Value, 6);
        Assert.Equal(50.0, Energy.DemandOf(ActKind.Strike, MuscleGroup.Legs).Value, 6);
        Assert.Equal(60.0, Energy.DemandOf(ActKind.Strike, MuscleGroup.Arms).Value, 6);
        Assert.Equal(50.0, Energy.DemandOf(ActKind.Strike, MuscleGroup.Trunk).Value, 6);
    }

    [Fact]
    public void AGaitCycleBillsAFractionOfItsPeak()
    {
        // The table's value is the per-cycle peak, and an act made of repeated
        // cycles bills the cycle fraction of it: a carry is a step with a load,
        // so 45 bills 18. A march is not a cycle — it is hours of the same load
        // held — so it bills its value outright, and a strike is a discrete
        // near-maximal effort, which does the same.
        Assert.Equal(20.0, Energy.DemandOf(ActKind.LoadedMarch,
            MuscleGroup.Legs).Value, 6);
        Assert.Equal(20.0, Energy.BilledDemandPct(ActKind.LoadedMarch,
            MuscleGroup.Legs).Value, 6);
        Assert.Equal(16.0, Energy.BilledDemandPct(ActKind.LoadedCarriage,
            MuscleGroup.Trunk).Value, 6);
        Assert.Equal(60.0, Energy.BilledDemandPct(ActKind.Strike,
            MuscleGroup.Arms).Value, 6);
        Assert.Equal(18.0, Energy.BilledDemandPct(ActKind.OneHandCarry,
            MuscleGroup.Arms).Value, 6);
    }

    [Fact]
    public void AShortCarryCostsTheGripWithoutDestroyingIt()
    {
        // Three quarters of an hour carrying 20 kg in one hand should cost the
        // grip a few points, not the whole arm. Billed at the cycle fraction the
        // arms lose about 5 points; billed at the peak they would lose 30.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(TodHours.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock,
            (secElapsed, clock) => new SimInputs
            {
                SpeedMps = TestValues.Mps(1.1),
                DemandPerGroupPct = (DemandPct.Pct(0.0),
                    Energy.BilledDemandPct(ActKind.OneHandCarry, MuscleGroup.Arms),
                    DemandPct.Pct(0.0)),
            }, 45 * 60.0);
        double lost = 100.0 - bodyState.StrengthArmsPct.Value;
        Assert.InRange(lost, 3.0, 9.0);
        Assert.True(Energy.CanPerformAct(bodyState, ActKind.OneHandCarry));
    }

    // --- refusal

    [Fact]
    public void AnActAboveTheFloorIsRefusedWhenStrengthIsGone()
    {
        // A one-hand carry of 20 kg demands 45% of the arms' fresh max. At 40%
        // strength that is above what the arms can produce, so it is refused.
        var bodyState = new BodyState { StrengthArmsPct = StrengthPct.Pct(40.0) };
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
        var exhausted = new BodyState { StrengthLegsPct = StrengthPct.Pct(1.0) };
        Assert.True(Energy.CanPerformAct(exhausted, ActKind.Walk));
        Assert.False(Energy.IsRefusedForForce(exhausted, ActKind.Walk));
    }

    [Fact]
    public void RefusalReadsTheGroupThatCarriesTheAct()
    {
        // Weak legs do not stop a cart push, and weak arms do not stop a march.
        var weakLegs = new BodyState { StrengthLegsPct = StrengthPct.Pct(5.0) };
        Assert.True(Energy.CanPerformAct(weakLegs, ActKind.PushCart));
        Assert.False(Energy.CanPerformAct(weakLegs, ActKind.LoadedMarch));

        var weakArms = new BodyState { StrengthArmsPct = StrengthPct.Pct(5.0) };
        Assert.True(Energy.CanPerformAct(weakArms, ActKind.LoadedMarch));
        Assert.False(Energy.CanPerformAct(weakArms, ActKind.PushCart));
    }

    [Fact]
    public void CouplingCanRefuseAnActTheGroupCouldOtherwiseDo()
    {
        // The design says act refusal reads usable reserve. A one-hand carry
        // demands 45% of the arms' fresh max; at 55% strength the arms could pay
        // it, but with both other groups drained the coupling takes 49.4% of
        // what they have, leaving 27.8% — so the carry is refused.
        var alone = new BodyState { StrengthArmsPct = StrengthPct.Pct(55.0) };
        Assert.True(Energy.CanPerformAct(alone, ActKind.OneHandCarry));

        var coupled = new BodyState
        {
            StrengthArmsPct = StrengthPct.Pct(55.0),
            ReserveLegsPct = ReservePct.Pct(1.5),
            ReserveTrunkPct = ReservePct.Pct(1.5),
        };
        Assert.Equal(0.494, coupled.CouplingPenaltyFrac(MuscleGroup.Arms).Value, 6);
        Assert.False(Energy.CanPerformAct(coupled, ActKind.OneHandCarry));
    }

    // --- the observable facts the doc asks the diary to render

    [Fact]
    public void TheHeaviestCarryFallsWithArmStrength()
    {
        // A one-hand carry costs 45% of arm max at 20 kg, so the mass a group can
        // hold scales with what it has left.
        var fresh = new BodyState();
        var half = new BodyState { StrengthArmsPct = StrengthPct.Pct(50.0) };
        LoadKg freshKg = Energy.HeaviestOneHandCarryKg(fresh);
        LoadKg halfKg = Energy.HeaviestOneHandCarryKg(half);
        Assert.InRange(freshKg.Value, 20.0 * 100.0 / 45.0 - 0.1,
            20.0 * 100.0 / 45.0 + 0.1);
        Assert.InRange(halfKg.Value, freshKg.Value * 0.5 - 0.1, freshKg.Value * 0.5 + 0.1);
    }

    [Fact]
    public void TheBodyReportsFailingGripAndStoopedBack()
    {
        // The doc's body-part notes: a failing grip, a stooped back. Each is a
        // reading of the group that owns it, through the one strength-to-feel
        // translation table. Legs at 90% sit in the 75-93 band, so the legs'
        // note reads sore rather than fine — the words track the number.
        var bodyState = new BodyState
        {
            StrengthArmsPct = StrengthPct.Pct(25.0),
            StrengthTrunkPct = StrengthPct.Pct(30.0),
            StrengthLegsPct = StrengthPct.Pct(90.0),
        };
        string arms = Energy.BodyNoteOf(bodyState, MuscleGroup.Arms);
        string trunk = Energy.BodyNoteOf(bodyState, MuscleGroup.Trunk);
        string legs = Energy.BodyNoteOf(bodyState, MuscleGroup.Legs);

        Assert.Contains("grip", arms);
        Assert.Contains("back", trunk);
        Assert.Equal("sore — legs heavy", legs);
    }

    [Fact]
    public void AWeakGroupIsReportedAsWeakNotTired()
    {
        // The doc distinguishes reserve tiredness from force loss: "legs heavy"
        // and "legs weak" are different states. This reads the strength half.
        var tired = new BodyState { ReserveLegsPct = ReservePct.Pct(20.0) };
        var weak = new BodyState { StrengthLegsPct = StrengthPct.Pct(25.0) };
        Assert.DoesNotContain("weak", Energy.BodyNoteOf(tired, MuscleGroup.Legs));
        Assert.Contains("legs", Energy.BodyNoteOf(weak, MuscleGroup.Legs));
    }

    // --- the one-line capability report the diary carries

    [Fact]
    public void TheCapabilityReportNamesTheHeaviestCarryAndTheRefusals()
    {
        // What the doc asks the diary to render: the heaviest mass the character
        // can carry, which acts are refused, and the body-part notes.
        var fresh = new BodyState();
        string freshLine = Energy.CapabilityReport(fresh);
        Assert.Contains("carry", freshLine);

        var weakened = new BodyState
        {
            StrengthArmsPct = StrengthPct.Pct(30.0),
            StrengthTrunkPct = StrengthPct.Pct(40.0),
            StrengthLegsPct = StrengthPct.Pct(95.0),
        };
        string weakLine = Energy.CapabilityReport(weakened);
        Assert.Contains("refused", weakLine);
        Assert.Contains("grip", weakLine);
        Assert.Contains("back", weakLine);
    }

    [Fact]
    public void TheReportNamesTheHeaviestActTheBodyCanStillDo()
    {
        // With arms at 30%, a 20 kg one-hand carry (45% of fresh max) is refused
        // while level walking and a march stay available; the report should say
        // what is heaviest and what is out.
        var bodyState = new BodyState { StrengthArmsPct = StrengthPct.Pct(30.0) };
        Assert.True(Energy.CanPerformAct(bodyState, ActKind.LoadedMarch));
        Assert.False(Energy.CanPerformAct(bodyState, ActKind.OneHandCarry));
        string line = Energy.CapabilityReport(bodyState);
        Assert.Contains("20 kg one-hand carry", line);
    }

    [Fact]
    public void AStrongBodyReportsNoRefusals()
    {
        string line = Energy.CapabilityReport(new BodyState());
        Assert.DoesNotContain("refused for force", line);
        Assert.Contains("every reported act available", line);
    }
}
