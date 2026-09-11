using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The split body: one reserve per muscle group, each draining from
/// its own group's work against its own sustainable line, with the
/// cross-group coupling the design describes.
///
/// Reference numbers used throughout, from design/energy-system-design.md:
/// tanks legs 13 kJ, arms 5 kJ, trunk 2 kJ; lines legs 819 W, arms 100 W,
/// trunk 210 W; locomotion splits 85/5/10, combat 40/35/25, hauling
/// 45/30/25, hand carrying 55/20/25.
///
/// Watt allocation is taken at face value as the design gives it. That the
/// fractions sum to 100% for every class is a test, not an assumption.</summary>
public class SplitBodyTests
{
    private const double LegsTankJ = 13000.0;
    private const double ArmsTankJ = 5000.0;
    private const double TrunkTankJ = 2000.0;

    // --- the tanks themselves

    [Fact]
    public void EachGroupHasItsOwnTank()
    {
        var bodyState = new BodyState();
        Assert.Equal(LegsTankJ, Energy.TankJ[MuscleGroup.Legs]);
        Assert.Equal(ArmsTankJ, Energy.TankJ[MuscleGroup.Arms]);
        Assert.Equal(TrunkTankJ, Energy.TankJ[MuscleGroup.Trunk]);
        Assert.Equal(LegsTankJ + ArmsTankJ + TrunkTankJ,
            Energy.TankJ[MuscleGroup.Legs] + Energy.TankJ[MuscleGroup.Arms]
            + Energy.TankJ[MuscleGroup.Trunk]);
    }

    [Fact]
    public void EachGroupHasItsOwnLine()
    {
        Assert.Equal(Energy.WattsCriticalPowerFresh,
            Energy.GroupLineWatts[MuscleGroup.Legs]);
        Assert.Equal(100.0, Energy.GroupLineWatts[MuscleGroup.Arms]);
        Assert.Equal(210.0, Energy.GroupLineWatts[MuscleGroup.Trunk]);
    }

    // --- the watt split

    [Fact]
    public void AllocationFollowsTheDesignTable()
    {
        double watts = 1000.0;

        var legs = Energy.WattsPerGroup(watts, ActClass.Locomotion);
        Assert.Equal(850.0, legs[(int)MuscleGroup.Legs], 6);
        Assert.Equal(50.0, legs[(int)MuscleGroup.Arms], 6);
        Assert.Equal(100.0, legs[(int)MuscleGroup.Trunk], 6);

        var hauling = Energy.WattsPerGroup(watts, ActClass.Hauling);
        Assert.Equal(450.0, hauling[(int)MuscleGroup.Legs], 6);
        Assert.Equal(300.0, hauling[(int)MuscleGroup.Arms], 6);
        Assert.Equal(250.0, hauling[(int)MuscleGroup.Trunk], 6);

        var carrying = Energy.WattsPerGroup(watts, ActClass.HandCarry);
        Assert.Equal(550.0, carrying[(int)MuscleGroup.Legs], 6);
        Assert.Equal(200.0, carrying[(int)MuscleGroup.Arms], 6);
        Assert.Equal(250.0, carrying[(int)MuscleGroup.Trunk], 6);

        var combat = Energy.WattsPerGroup(watts, ActClass.Combat);
        Assert.Equal(400.0, combat[(int)MuscleGroup.Legs], 6);
        Assert.Equal(350.0, combat[(int)MuscleGroup.Arms], 6);
        Assert.Equal(250.0, combat[(int)MuscleGroup.Trunk], 6);
    }

    [Fact]
    public void EveryAllocationSumsBackToTheWhole()
    {
        // A group's share is a share of the same watts, never a multiplier on
        // them: the three always add back to the effort.
        foreach (ActClass ActClassValue in new[] { ActClass.Locomotion, ActClass.Hauling, ActClass.HandCarry, ActClass.Combat })
        {
            var legs = Energy.WattsPerGroup(1416.0, ActClassValue);
            double total = legs[(int)MuscleGroup.Legs] + legs[(int)MuscleGroup.Arms]
                + legs[(int)MuscleGroup.Trunk];
            Assert.Equal(1416.0, total, 6);
        }
    }

    // --- draining

    [Fact]
    public void SubCriticalWalkDrainsNoGroup()
    {
        // A 1.3 m/s walk bills 323 W: legs get 274 W against an 819 W line,
        // arms 16 W against 100 W, trunk 32 W against 210 W. Nothing is above
        // its own line, so no tank moves.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(12.0);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.3), 3600.0);
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
        Assert.Equal(87.0, bodyState.ReserveLegsPct, 3);
        Assert.Equal(87.0, bodyState.ReserveArmsPct, 3);
        Assert.Equal(87.0, bodyState.ReserveTrunkPct, 3);
    }

    [Fact]
    public void SprintDrainsOnlyTheLegs()
    {
        // Max sprint bills 1416 W. The legs take 85% of that, 1203.6 W, against
        // their own line — critical power at the current hour, which is
        // 829.9 W at noon — leaving a 373.7 W surplus over the legs' 13 kJ
        // tank, or 2.875 %/s of it. The exhaustion threshold holds the floor:
        // the tank bottoms at ~2%, never drains to zero through movement —
        // the pace cap engages first.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(12.0);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Sprinting(), 10.0);

        double legsLineWatts = Energy.GroupLineWattsNow(bodyState,
            MuscleGroup.Legs, 12.0);
        double legsWatts = 0.85 * samples[0].Snap.WattsEffort;
        double expectedPctPerSec = 100.0 * (legsWatts - legsLineWatts) / LegsTankJ;

        Assert.InRange(samples[0].Snap.DrainedBy[MuscleGroup.Legs], 0.5, 1.5);
        Assert.InRange(expectedPctPerSec, 2.86, 2.89);

        // The tanks start at the fed ceiling, 87, and at 10 s the legs have
        // lost about 28.7 points of that; the other two are untouched.
        Assert.InRange(bodyState.ReserveLegsPct, 87.0 - 28.75 - 0.5,
            87.0 - 28.75 + 0.5);
        Assert.Equal(87.0, bodyState.ReserveArmsPct, 3);
        Assert.Equal(87.0, bodyState.ReserveTrunkPct, 3);
    }

    [Fact]
    public void OneGroupDrainingDoesNotTouchAnother()
    {
        // The measured basis: a fatigued group's metabolites stay in it.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(12.0);
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 10.0);
        Assert.True(bodyState.ReserveLegsPct < 86.0);
        Assert.Equal(87.0, bodyState.ReserveArmsPct, 3);
        Assert.Equal(87.0, bodyState.ReserveTrunkPct, 3);
    }

    [Fact]
    public void CombatDrainsTheArms()
    {
        // Combat bills 0.75 x VO2max = 878.4 W through a 40/35/25 split:
        // arms 307.4 W against their 100 W line, a 207.4 W surplus over 5 kJ
        // = 4.149 %/s, so the arms empty from full in about 21 s.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(12.0);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            (secElapsed, clock) => new SimInputs { Combat = true }, 10.0);

        double armsWatts = 0.35 * Energy.WattsVo2max * Energy.CombatIntensityFrac;
        double armsSurplusWatts = armsWatts - Energy.GroupLineWatts[MuscleGroup.Arms];
        double expectedPctPerSec = 100.0 * armsSurplusWatts / ArmsTankJ;

        Assert.InRange(samples[0].Snap.DrainedBy[MuscleGroup.Arms], 0.5, 1.5);
        Assert.InRange(expectedPctPerSec, 4.14, 4.16);
        Assert.InRange(bodyState.ReserveArmsPct, 87.0 - 41.5 - 1.0,
            87.0 - 41.5 + 1.0);
        // The legs' share of the same act, 351.4 W, is well under their line.
        Assert.Equal(87.0, bodyState.ReserveLegsPct, 3);
    }

    // --- ceilings, per group

    [Fact]
    public void DamageCutsOnlyTheLegsCeiling()
    {
        // The cap is 87 whatever the store, so damage only shows below it.
        var bodyState = new BodyState
        {
            GlycogenStorePct = 60.0,
            EimdPct = 20.0,
        };
        Assert.Equal(54.0, Energy.CeilingPctFor(bodyState, MuscleGroup.Legs), 3);
        Assert.Equal(60.0, Energy.CeilingPctFor(bodyState, MuscleGroup.Arms), 3);
        Assert.Equal(60.0, Energy.CeilingPctFor(bodyState, MuscleGroup.Trunk), 3);
    }

    [Fact]
    public void DamageCannotLiftTheCeilingAboveTheFedCap()
    {
        // A full store with damage is still capped at the fed ceiling.
        var bodyState = new BodyState
        {
            GlycogenStorePct = 100.0,
            EimdPct = 20.0,
        };
        Assert.Equal(87.0, Energy.CeilingPctFor(bodyState, MuscleGroup.Legs), 3);
    }

    // --- exhaustion, per group

    [Fact]
    public void ExhaustionIsPerGroup()
    {
        var bodyState = new BodyState
        {
            ReserveLegsPct = 2.0,
            ExhaustedLegs = true,
        };
        Assert.True(bodyState.ExhaustedLegs);
        Assert.False(bodyState.ExhaustedArms);
        Assert.False(bodyState.ExhaustedTrunk);
    }

    [Fact]
    public void SpeedSustainableSolvesTheLegsShareOfTheEffort()
    {
        // The cap is the pace at which the legs' share of the effort reaches
        // their line. For locomotion that share is 85%, so the whole-body rate
        // at the cap is the line divided by 0.85.
        double capSpeed = Energy.SpeedSustainableMps(0.0, 0.0, 0.0, 1.0,
            Energy.WattsCriticalPowerFresh, MuscleGroup.Legs);
        double wattsAtCap = Energy.UsedW(0.0, capSpeed, 0.0, 0.0, 1.0);
        double wattsAboveCap = Energy.UsedW(0.0, capSpeed + 0.01, 0.0, 0.0, 1.0);
        double legsLineWatts = Energy.GroupLineWatts[MuscleGroup.Legs];
        Assert.True(0.85 * wattsAtCap <= legsLineWatts + 1e-6);
        Assert.True(0.85 * wattsAboveCap > legsLineWatts);
    }

    // --- coupling

    [Fact]
    public void DrainedGroupPenaltyUsesItsMassScale()
    {
        // A group at its 2% latch reduces the others by 38% of its weight:
        // legs 1.0, trunk 0.6, arms 0.4.
        var legsDrained = new BodyState { ReserveLegsPct = 1.5 };
        Assert.Equal(0.38, legsDrained.CouplingPenaltyFrac(MuscleGroup.Arms), 6);
        Assert.Equal(0.38, legsDrained.CouplingPenaltyFrac(MuscleGroup.Trunk), 6);

        var trunkDrained = new BodyState { ReserveTrunkPct = 1.5 };
        Assert.Equal(0.38 * 0.6, trunkDrained.CouplingPenaltyFrac(MuscleGroup.Legs), 6);

        var armsDrained = new BodyState { ReserveArmsPct = 1.5 };
        Assert.Equal(0.38 * 0.4, armsDrained.CouplingPenaltyFrac(MuscleGroup.Legs), 6);
    }

    [Fact]
    public void WeakGroupTriggersTheSamePenalty()
    {
        // The trigger is a tank at 2% or a strength at 10.
        var weak = new BodyState { StrengthLegsPct = 9.0 };
        Assert.Equal(0.38, weak.CouplingPenaltyFrac(MuscleGroup.Arms), 6);
    }

    [Fact]
    public void HandgripScaleFatigueTransfersLittle()
    {
        // Arms are the lightest group at 0.4, so their fatigue costs the legs
        // 15.2% of usable reserve rather than the 38% a drained leg costs.
        var armsDrained = new BodyState { ReserveArmsPct = 1.5 };
        Assert.Equal(0.0, armsDrained.CouplingPenaltyFrac(MuscleGroup.Arms), 6);
        Assert.Equal(0.38 * 0.4,
            armsDrained.CouplingPenaltyFrac(MuscleGroup.Legs), 6);

        var legsDrained = new BodyState { ReserveLegsPct = 1.5 };
        Assert.Equal(0.38, legsDrained.CouplingPenaltyFrac(MuscleGroup.Arms), 6);
    }

    [Fact]
    public void FurtherDrainedGroupsAddHalfTheirPenaltyAndTheCapApplies()
    {
        // The first drained group applies 38% of its own weight; each further
        // one adds half of its weight again, so a survivor's penalty depends on
        // which groups are drained.
        var oneDrained = new BodyState { ReserveLegsPct = 1.5 };
        var legsAndTrunk = new BodyState
        {
            ReserveLegsPct = 1.5,
            ReserveTrunkPct = 1.5,
        };
        var legsAndArms = new BodyState
        {
            ReserveLegsPct = 1.5,
            ReserveArmsPct = 1.5,
        };
        var allDrained = new BodyState
        {
            ReserveLegsPct = 1.5,
            ReserveArmsPct = 1.5,
            ReserveTrunkPct = 1.5,
        };

        Assert.Equal(0.38, oneDrained.CouplingPenaltyFrac(MuscleGroup.Arms), 6);

        // Legs first at full weight, trunk at half of 0.6.
        Assert.Equal(0.494, legsAndTrunk.CouplingPenaltyFrac(MuscleGroup.Arms), 6);

        // Legs first at full weight, arms at half of 0.4.
        Assert.Equal(0.456, legsAndArms.CouplingPenaltyFrac(MuscleGroup.Trunk), 6);

        // The heaviest group never reaches the cap when it is the survivor,
        // because its own weight is not part of what penalises it.
        Assert.Equal(0.266, allDrained.CouplingPenaltyFrac(MuscleGroup.Legs), 6);
        Assert.Equal(0.494, allDrained.CouplingPenaltyFrac(MuscleGroup.Arms), 6);
        Assert.Equal(0.456, allDrained.CouplingPenaltyFrac(MuscleGroup.Trunk), 6);
    }

    [Fact]
    public void TheCapIsNotReachedWithTheseMassFractions()
    {
        // With legs 1.0, trunk 0.6, arms 0.4, the heaviest penalty any group can
        // take is 0.494: the group's own weight is never part of its own
        // penalty, so the two partners can only reach 1.0 plus half of 0.6.
        // The 0.60 cap is therefore unreachable at these weights, and only bites
        // if the mass fractions are ever raised.
        double heaviest = 0.0;
        foreach (MuscleGroup Group in BodyState.AllGroups)
        {
            var allDrained = new BodyState
            {
                ReserveLegsPct = 1.5,
                ReserveArmsPct = 1.5,
                ReserveTrunkPct = 1.5,
            };
            heaviest = System.Math.Max(heaviest,
                allDrained.CouplingPenaltyFrac(Group));
        }
        Assert.Equal(0.494, heaviest, 6);
        Assert.True(heaviest < Energy.CouplingPenaltyMaxFrac);
    }

    [Fact]
    public void CouplingDecaysOnAFifteenMinuteCountdown()
    {
        var bodyState = new BodyState { ReserveLegsPct = 1.5, ReserveArmsPct = 60.0 };
        double before = bodyState.CouplingPenaltyFrac(MuscleGroup.Arms);

        var worldClock = new WorldClock(12.0);
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 16 * 60.0);

        Assert.True(before > 0.3);
        Assert.Equal(0.0, bodyState.CouplingPenaltyFrac(MuscleGroup.Arms), 6);
    }

    [Fact]
    public void CouplingReducesUsableReserveNotTheTank()
    {
        // The rested limb's tank is untouched; what falls is what can be used.
        var bodyState = new BodyState
        {
            ReserveLegsPct = 1.5,
            ReserveArmsPct = 60.0,
        };
        double usable = bodyState.UsableReservePct(MuscleGroup.Arms);
        Assert.InRange(usable, 60.0 * (1.0 - 0.38) - 0.01,
            60.0 * (1.0 - 0.38) + 0.01);
        Assert.Equal(60.0, bodyState.ReserveArmsPct, 6);
        Assert.Equal(100.0, bodyState.StrengthArmsPct, 6);
    }

    // --- the jump now draws on the legs' tank

    [Fact]
    public void JumpDrawsOnTheLegsTank()
    {
        var bodyState = new BodyState { ReserveLegsPct = 50.0 };
        Assert.True(bodyState.Jump());
        Assert.Equal(45.0, bodyState.ReserveLegsPct, 3);
        Assert.Equal(87.0, bodyState.ReserveArmsPct, 3);

        // Refused when the drop would cross the legs' exhaustion threshold.
        bodyState.ReserveLegsPct = 5.0;
        Assert.False(bodyState.Jump());
    }

    // --- persistence, one pair of refill pools per group

    [Fact]
    public void EveryGroupPersistsItsOwnState()
    {
        var bodyState = new BodyState
        {
            ReserveLegsPct = 61.5,
            ReserveArmsPct = 42.25,
            ReserveTrunkPct = 13.75,
            ReserveRefillFastLegsPct = 1.5,
            ReserveRefillSlowLegsPct = 4.5,
            ReserveRefillFastArmsPct = 2.5,
            ReserveRefillSlowArmsPct = 5.5,
            ReserveRefillFastTrunkPct = 3.5,
            ReserveRefillSlowTrunkPct = 6.5,
            ExhaustedLegs = true,
        };
        var restored = BodyState.FromDictionary(bodyState.ToDictionary());

        Assert.Equal(bodyState.ReserveLegsPct, restored.ReserveLegsPct);
        Assert.Equal(bodyState.ReserveArmsPct, restored.ReserveArmsPct);
        Assert.Equal(bodyState.ReserveTrunkPct, restored.ReserveTrunkPct);
        Assert.Equal(bodyState.ReserveRefillFastLegsPct,
            restored.ReserveRefillFastLegsPct);
        Assert.Equal(bodyState.ReserveRefillSlowLegsPct,
            restored.ReserveRefillSlowLegsPct);
        Assert.Equal(bodyState.ReserveRefillFastArmsPct,
            restored.ReserveRefillFastArmsPct);
        Assert.Equal(bodyState.ReserveRefillSlowArmsPct,
            restored.ReserveRefillSlowArmsPct);
        Assert.Equal(bodyState.ReserveRefillFastTrunkPct,
            restored.ReserveRefillFastTrunkPct);
        Assert.Equal(bodyState.ReserveRefillSlowTrunkPct,
            restored.ReserveRefillSlowTrunkPct);
        Assert.Equal(bodyState.ExhaustedLegs, restored.ExhaustedLegs);
    }

    [Fact]
    public void GroupKeysAreStable()
    {
        // The saved names, so a save from before the split keeps loading.
        var dictionary = new BodyState { ReserveLegsPct = 12.0 }.ToDictionary();
        Assert.True(dictionary.ContainsKey("ReserveLegsPct"));
        Assert.True(dictionary.ContainsKey("ReserveArmsPct"));
        Assert.True(dictionary.ContainsKey("ReserveTrunkPct"));
        Assert.True(dictionary.ContainsKey("ReserveRefillFastLegsPct"));
        Assert.True(dictionary.ContainsKey("ReserveRefillSlowLegsPct"));
        Assert.True(dictionary.ContainsKey("ExhaustedLegs"));
    }

    // --- refill runs per tank

    [Fact]
    public void EachTankRefillsOnItsOwnDeficit()
    {
        // From empty, the paired pools close on the same taus for every group,
        // so the percentage trajectory is group-independent.
        var bodyState = new BodyState();
        foreach (MuscleGroup group in BodyState.AllGroups)
        {
            bodyState.ReservePctOf(group, 0.0);
            bodyState.SetExhausted(group, true);
        }
        var worldClock = new WorldClock(12.0);
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Rest(), 600.0);

        foreach (MuscleGroup group in BodyState.AllGroups)
        {
            Assert.InRange(bodyState.ReservePctOf(group), 66.5 - 0.5, 66.5 + 0.5);
        }
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
    }
}
