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
        Assert.Equal(LegsTankJ, Energy.TankJ[GroupKind.Legs].Value);
        Assert.Equal(ArmsTankJ, Energy.TankJ[GroupKind.Arms].Value);
        Assert.Equal(TrunkTankJ, Energy.TankJ[GroupKind.Back].Value);
        Assert.Equal(LegsTankJ + ArmsTankJ + TrunkTankJ,
            Energy.TankJ[GroupKind.Legs].Value + Energy.TankJ[GroupKind.Arms].Value
            + Energy.TankJ[GroupKind.Back].Value);
    }

    [Fact]
    public void EachGroupHasItsOwnLine()
    {
        Assert.Equal(Energy.CriticalPowerFreshWatts,
            Energy.GroupLimitWatts[GroupKind.Legs]);
        Assert.Equal(100.0, Energy.GroupLimitWatts[GroupKind.Arms].Value);
        Assert.Equal(210.0, Energy.GroupLimitWatts[GroupKind.Back].Value);
    }

    // --- the watt split

    [Fact]
    public void AllocationFollowsTheDesignTable()
    {
        PowerW watts = PowerW.FromRaw(1000.0);

        PowerW[] legs = BodyState.SplitWatts(watts, ActClass.Locomotion);
        Assert.Equal(850.0, legs[(int)GroupKind.Legs].Value, 6);
        Assert.Equal(50.0, legs[(int)GroupKind.Arms].Value, 6);
        Assert.Equal(100.0, legs[(int)GroupKind.Back].Value, 6);

        PowerW[] hauling = BodyState.SplitWatts(watts, ActClass.Pulling);
        Assert.Equal(450.0, hauling[(int)GroupKind.Legs].Value, 6);
        Assert.Equal(300.0, hauling[(int)GroupKind.Arms].Value, 6);
        Assert.Equal(250.0, hauling[(int)GroupKind.Back].Value, 6);

        PowerW[] carrying = BodyState.SplitWatts(watts, ActClass.HandCarry);
        Assert.Equal(550.0, carrying[(int)GroupKind.Legs].Value, 6);
        Assert.Equal(200.0, carrying[(int)GroupKind.Arms].Value, 6);
        Assert.Equal(250.0, carrying[(int)GroupKind.Back].Value, 6);

        PowerW[] combat = BodyState.SplitWatts(watts, ActClass.Fight);
        Assert.Equal(400.0, combat[(int)GroupKind.Legs].Value, 6);
        Assert.Equal(350.0, combat[(int)GroupKind.Arms].Value, 6);
        Assert.Equal(250.0, combat[(int)GroupKind.Back].Value, 6);
    }

    [Fact]
    public void EveryAllocationSumsBackToTheWhole()
    {
        // A group's share is a share of the same watts, never a multiplier on
        // them: the three always add back to the effort.
        foreach (ActClass ActClassValue in new[] { ActClass.Locomotion, ActClass.Pulling, ActClass.HandCarry, ActClass.Fight })
        {
            PowerW[] legs = BodyState.SplitWatts(PowerW.FromRaw(1416.0), ActClassValue);
            double total = legs[(int)GroupKind.Legs].Value + legs[(int)GroupKind.Arms].Value
                + legs[(int)GroupKind.Back].Value;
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
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.3), 3600.0);
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
        // Nothing drained; the full tanks follow the store's ceiling down the
        // 0.92 points its hour of burn costs, refilling onto it as it falls.
        Assert.InRange(bodyState.ReserveLegsPct.Value, 99.0, 99.15);
        Assert.InRange(bodyState.ReserveArmsPct.Value, 99.0, 99.15);
        Assert.InRange(bodyState.ReserveBackPct.Value, 99.0, 99.15);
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
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Sprinting(), 10.0);

        double legsLineWatts = bodyState.GroupLimitWattsNow(
            GroupKind.Legs, HourOfDay.Hours(12.0)).Value;
        double legsWatts = 0.85 * samples[0].Snap.EffortWatts.Value;
        double expectedPctPerSec = 100.0 * (legsWatts - legsLineWatts) / LegsTankJ;

        Assert.True(samples[0].Snap.DrainedBy[GroupKind.Legs]);
        Assert.InRange(expectedPctPerSec, 2.86, 2.89);

        // The tanks start full, 100, and at 10 s the legs have lost about
        // 28.7 points of that; the other two are untouched by the drain and
        // ride the store's falling ceiling down (≈99.7).
        Assert.InRange(bodyState.ReserveLegsPct.Value, 100.0 - 28.75 - 0.5,
            100.0 - 28.75 + 0.5);
        Assert.InRange(bodyState.ReserveArmsPct.Value, 99.5, 99.9);
        Assert.InRange(bodyState.ReserveBackPct.Value, 99.5, 99.9);
    }

    [Fact]
    public void OneGroupDrainingDoesNotTouchAnother()
    {
        // The measured basis: a fatigued group's metabolites stay in it.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 10.0);
        Assert.True(bodyState.ReserveLegsPct.Value < 86.0);
        Assert.InRange(bodyState.ReserveArmsPct.Value, 99.5, 99.9);
        Assert.InRange(bodyState.ReserveBackPct.Value, 99.5, 99.9);
    }

    [Fact]
    public void CombatDrainsTheArms()
    {
        // Fight bills 0.75 x VO2max = 878.4 W through a 40/35/25 split:
        // arms 307.4 W against their 100 W line, a 207.4 W surplus over 5 kJ
        // = 4.149 %/s, so the arms empty from the full tank in about 21 s.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            (secElapsed, clock) => new SimInputs { Combat = true }, 10.0);

        double armsWatts = 0.35 * Energy.Vo2maxWatts.Value * Energy.CombatIntensityFrac;
        double armsSurplusWatts = armsWatts - Energy.GroupLimitWatts[GroupKind.Arms].Value;
        double expectedPctPerSec = 100.0 * armsSurplusWatts / ArmsTankJ;

        Assert.True(samples[0].Snap.DrainedBy[GroupKind.Arms]);
        Assert.InRange(expectedPctPerSec, 4.14, 4.16);
        Assert.InRange(bodyState.ReserveArmsPct.Value, 100.0 - 41.5 - 1.0,
            100.0 - 41.5 + 1.0);
        // The legs' share of the same act, 351.4 W, is well under their line;
        // their tank rides the store's falling ceiling down (≈99.7).
        Assert.InRange(bodyState.ReserveLegsPct.Value, 99.5, 99.9);
    }

    // --- ceilings, per group

    [Fact]
    public void DamageCutsOnlyTheLegsCeiling()
    {
        // The cap is 87 whatever the store, so damage only shows below it.
        var bodyState = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(60.0),
            EimdPct = EimdPct.Pct(20.0),
        };
        Assert.Equal(54.0, bodyState.CeilingPct(GroupKind.Legs).Value, 3);
        Assert.Equal(60.0, bodyState.CeilingPct(GroupKind.Arms).Value, 3);
        Assert.Equal(60.0, bodyState.CeilingPct(GroupKind.Back).Value, 3);
    }

    [Fact]
    public void DamageScalesTheFullTankDownAndNeverAboveIt()
    {
        // A full store with damage scales the full tank down by the damage
        // multiplier; nothing lifts a ceiling above the tank's own full.
        var bodyState = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(100.0),
            EimdPct = EimdPct.Pct(20.0),
        };
        Assert.Equal(90.0, bodyState.CeilingPct(GroupKind.Legs).Value, 3);
    }

    // --- exhaustion, per group

    [Fact]
    public void ExhaustionIsPerGroup()
    {
        var bodyState = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(2.0),
            ExhaustedLegs = true,
        };
        Assert.True(bodyState.ExhaustedLegs);
        Assert.False(bodyState.ExhaustedArms);
        Assert.False(bodyState.ExhaustedBack);
    }

    [Fact]
    public void SpeedSustainableSolvesTheLegsShareOfTheEffort()
    {
        // The cap is the pace at which the legs' share of the effort reaches
        // their line. For locomotion that share is 85%, so the whole-body rate
        // at the cap is the line divided by 0.85.
        SpeedMps capSpeed = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0),
            Energy.CriticalPowerFreshWatts, GroupKind.Legs);
        double wattsAtCap = Gait.UsedW(TestValues.Kg(0.0), capSpeed,
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0)).Value;
        double wattsAboveCap = Gait.UsedW(TestValues.Kg(0.0),
            TestValues.Mps(capSpeed.Value + 0.01), GradePct.Pct(0.0),
            EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0)).Value;
        double legsLineWatts = Energy.GroupLimitWatts[GroupKind.Legs].Value;
        Assert.True(0.85 * wattsAtCap <= legsLineWatts + 1e-6);
        Assert.True(0.85 * wattsAboveCap > legsLineWatts);
    }

    // --- coupling

    [Fact]
    public void DrainedGroupPenaltyUsesItsMassScale()
    {
        // A group at its 2% trigger reduces the others by 38% of its weight:
        // legs 1.0, trunk 0.6, arms 0.4.
        var legsDrained = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(1.5) };
        Assert.Equal(0.38, legsDrained.CouplingPenaltyFraction(GroupKind.Arms).Value, 6);
        Assert.Equal(0.38, legsDrained.CouplingPenaltyFraction(GroupKind.Back).Value, 6);

        var trunkDrained = new BodyState { ReserveBackPct = ReserveTankPct.Pct(1.5) };
        Assert.Equal(0.38 * 0.6, trunkDrained.CouplingPenaltyFraction(GroupKind.Legs).Value, 6);

        var armsDrained = new BodyState { ReserveArmsPct = ReserveTankPct.Pct(1.5) };
        Assert.Equal(0.38 * 0.4, armsDrained.CouplingPenaltyFraction(GroupKind.Legs).Value, 6);
    }

    [Fact]
    public void WeakGroupTriggersTheSamePenalty()
    {
        // The trigger is a tank at 2% or a strength at 10.
        var weak = new BodyState { StrengthLevelLegsPct = StrengthPct.Pct(9.0) };
        Assert.Equal(0.38, weak.CouplingPenaltyFraction(GroupKind.Arms).Value, 6);
    }

    [Fact]
    public void HandgripScaleFatigueTransfersLittle()
    {
        // Arms are the lightest group at 0.4, so their fatigue costs the legs
        // 15.2% of usable reserve rather than the 38% a drained leg costs.
        var armsDrained = new BodyState { ReserveArmsPct = ReserveTankPct.Pct(1.5) };
        Assert.Equal(0.0, armsDrained.CouplingPenaltyFraction(GroupKind.Arms).Value, 6);
        Assert.Equal(0.38 * 0.4,
            armsDrained.CouplingPenaltyFraction(GroupKind.Legs).Value, 6);

        var legsDrained = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(1.5) };
        Assert.Equal(0.38, legsDrained.CouplingPenaltyFraction(GroupKind.Arms).Value, 6);
    }

    [Fact]
    public void FurtherDrainedGroupsAddHalfTheirPenaltyAndTheCapApplies()
    {
        // The first drained group applies 38% of its own weight; each further
        // one adds half of its weight again, so a survivor's penalty depends on
        // which groups are drained.
        var oneDrained = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(1.5) };
        var legsAndTrunk = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(1.5),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };
        var legsAndArms = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(1.5),
            ReserveArmsPct = ReserveTankPct.Pct(1.5),
        };
        var allDrained = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(1.5),
            ReserveArmsPct = ReserveTankPct.Pct(1.5),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };

        Assert.Equal(0.38, oneDrained.CouplingPenaltyFraction(GroupKind.Arms).Value, 6);

        // Legs first at full weight, trunk at half of 0.6.
        Assert.Equal(0.494, legsAndTrunk.CouplingPenaltyFraction(GroupKind.Arms).Value, 6);

        // Legs first at full weight, arms at half of 0.4.
        Assert.Equal(0.456, legsAndArms.CouplingPenaltyFraction(GroupKind.Back).Value, 6);

        // The heaviest group never reaches the cap when it is the survivor,
        // because its own weight is not part of what penalises it.
        Assert.Equal(0.266, allDrained.CouplingPenaltyFraction(GroupKind.Legs).Value, 6);
        Assert.Equal(0.494, allDrained.CouplingPenaltyFraction(GroupKind.Arms).Value, 6);
        Assert.Equal(0.456, allDrained.CouplingPenaltyFraction(GroupKind.Back).Value, 6);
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
        foreach (GroupKind Group in BodyState.AllGroups)
        {
            var allDrained = new BodyState
            {
                ReserveLegsPct = ReserveTankPct.Pct(1.5),
                ReserveArmsPct = ReserveTankPct.Pct(1.5),
                ReserveBackPct = ReserveTankPct.Pct(1.5),
            };
            heaviest = System.Math.Max(heaviest,
                allDrained.CouplingPenaltyFraction(Group).Value);
        }
        Assert.Equal(0.494, heaviest, 6);
        Assert.True(heaviest < Energy.CouplingPenaltyMaxFrac.Value);
    }

    [Fact]
    public void CouplingDecaysOnAFifteenMinuteCountdown()
    {
        var bodyState = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(1.5),
            ReserveArmsPct = ReserveTankPct.Pct(60.0),
        };
        double before = bodyState.CouplingPenaltyFraction(GroupKind.Arms).Value;

        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 16 * 60.0);

        Assert.True(before > 0.3);
        Assert.Equal(0.0, bodyState.CouplingPenaltyFraction(GroupKind.Arms).Value, 6);
    }

    [Fact]
    public void ASavedCouplingCountdownSurvivesTheRoundTrip()
    {
        // A drained group keeps penalising the others for fifteen minutes
        // after it has recovered, so the penalty is state rather than a
        // reading of the tanks. A save taken mid-countdown has to carry the
        // countdown and the penalty, or reloading mid-penalty wipes it.
        var bodyState = new BodyState { ReserveArmsPct = ReserveTankPct.Pct(60.0) };
        bodyState.SetCoupling(GroupKind.Legs, true, WorldMinutes.FromRaw(11.5));
        Assert.Equal(11.5, bodyState.CouplingTimerMinOf(GroupKind.Legs).Value, 6);
        Assert.True(bodyState.CouplingArmedOf(GroupKind.Legs));

        var restored = BodyState.FromDictionary(bodyState.ToDictionary());
        Assert.True(restored.CouplingArmedOf(GroupKind.Legs));
        Assert.Equal(11.5, restored.CouplingTimerMinOf(GroupKind.Legs).Value, 6);
        // And it still penalises after the round trip.
        Assert.Equal(0.38, restored.CouplingPenaltyFraction(GroupKind.Arms).Value, 6);
    }

    [Fact]
    public void NoCouplingStaysNoCouplingAcrossASave()
    {
        var bodyState = new BodyState();
        bodyState.SetCoupling(GroupKind.Back, false, WorldMinutes.FromRaw(0.0));
        var restored = BodyState.FromDictionary(bodyState.ToDictionary());
        Assert.False(restored.CouplingArmedOf(GroupKind.Back));
        Assert.Equal(0.0, restored.CouplingTimerMinOf(GroupKind.Back).Value, 6);
    }

    [Fact]
    public void CouplingReducesUsableReserveNotTheTank()
    {
        // The rested limb's tank is untouched; what falls is what can be used.
        var bodyState = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(1.5),
            ReserveArmsPct = ReserveTankPct.Pct(60.0),
        };
        double usable = bodyState.UsableReservePct(GroupKind.Arms).Value;
        Assert.InRange(usable, 60.0 * (1.0 - 0.38) - 0.01,
            60.0 * (1.0 - 0.38) + 0.01);
        Assert.Equal(60.0, bodyState.ReserveArmsPct.Value, 6);
        Assert.Equal(100.0, bodyState.StrengthLevelArmsPct.Value, 6);
    }

    // --- the jump now draws on the legs' tank

    [Fact]
    public void JumpDrawsOnTheLegsTank()
    {
        var bodyState = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(50.0) };
        var body = new Body(bodyState);
        Assert.True(TestValues.Jump(body).Performed);
        Assert.Equal(45.0, bodyState.ReserveLegsPct.Value, 3);
        Assert.Equal(100.0, bodyState.ReserveArmsPct.Value, 3);

        // Refused when the drop would cross the legs' exhaustion threshold.
        bodyState.ReserveLegsPct = ReserveTankPct.Pct(5.0);
        Assert.False(TestValues.Jump(body).Performed);
    }

    // --- the coupling bites: the pace cap, the pace solver and the jump

    [Fact]
    public void CouplingLowersThePaceTheLegsSupport()
    {
        // The pace cap is solved against usable reserve, so a drained partner
        // costs the legs pace even though the legs' own tank is untouched.
        // Draining the trunk and the arms cuts the legs' usable reserve to
        // 1 - 0.494, or 50.6% of 60.
        var drained = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(60.0),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
            ReserveArmsPct = ReserveTankPct.Pct(1.5),
        };
        // The legs are the survivor here, so their own weight is not counted:
        // 0.38 x 0.4 plus half of 0.38 x 0.6 is 0.266, and usable reserve is
        // 60 x 0.734, or 44.04.
        double penalty = drained.CouplingPenaltyFraction(GroupKind.Legs).Value;
        Assert.Equal(0.266, penalty, 6);
        double usablePct = 60.0 * (1.0 - penalty);
        Assert.InRange(usablePct, 44.04 - 0.01, 44.04 + 0.01);

        SpeedMps capDrained = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0),
            drained.WattsAtReserve(GroupKind.Legs, HourOfDay.Hours(12.0)),
            GroupKind.Legs);
        var fresh = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(60.0) };
        SpeedMps capFresh = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0),
            fresh.WattsAtReserve(GroupKind.Legs, HourOfDay.Hours(12.0)),
            GroupKind.Legs);
        Assert.True(capDrained.Value < capFresh.Value);
    }

    [Fact]
    public void CouplingDoesNotMoveTheLineItself()
    {
        // The doc is explicit that the critical power is unchanged by coupling:
        // what falls is the usable reserve, not the line it is measured against.
        var fresh = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(60.0) };
        var drained = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(60.0),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };
        Assert.Equal(fresh.GroupLimitWattsNow(GroupKind.Legs, HourOfDay.Hours(12.0)).Value,
            drained.GroupLimitWattsNow(GroupKind.Legs, HourOfDay.Hours(12.0)).Value, 6);
    }

    [Fact]
    public void CouplingLowersTheCapTheSolverReturns()
    {
        // The tick's cap is BodyState.SustainablePaceMps solved against WattsAtReserve,
        // so the two runs differ only in whether a partner group is drained.
        var alone = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(40.0) };
        alone.SetExhausted(GroupKind.Legs, true);
        var withPartner = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(40.0) };
        withPartner.SetExhausted(GroupKind.Legs, true);
        withPartner.StrengthLevelBackPct = StrengthPct.Pct(5.0);

        Assert.True(alone.CouplingPenaltyFraction(GroupKind.Legs).Value < 0.01);
        Assert.Equal(0.38 * 0.6,
            withPartner.CouplingPenaltyFraction(GroupKind.Legs).Value, 6);

        SpeedMps capAlone = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0),
            alone.WattsAtReserve(GroupKind.Legs, HourOfDay.Hours(12.0)),
            GroupKind.Legs);
        SpeedMps capWithPartner = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainFraction.Fraction(1.0),
            withPartner.WattsAtReserve(GroupKind.Legs, HourOfDay.Hours(12.0)),
            GroupKind.Legs);

        Assert.True(capAlone.Value > 0.0);
        Assert.True(capWithPartner.Value < capAlone.Value);
    }

    [Fact]
    public void ExhaustedLegsBelowTheReleasePointStopMovement()
    {
        // Past the point of failure the legs' line is a percent of a tank that
        // is nearly empty, so the pace its own line supports falls under the
        // standing cost and the solver returns zero. The character stops rather
        // than shuffling: that is the hard limit, not a bug, and it is why the
        // release at 10% matters.
        var spent = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(5.0) };
        spent.SetExhausted(GroupKind.Legs, true);
        var samples = ScenarioRunner.Run(spent, new WorldClock(HourOfDay.Hours(12.0)),
            Scenarios.Walking(5.0), 0.1);
        Assert.Equal(0.0, samples[0].Snap.SpeedMps.Value, 6);
        Assert.True(samples[0].Snap.Exhausted);
    }

    [Fact]
    public void CouplingScalesTheRateThePaceIsSolvedAgainst()
    {
        // WattsAtReserve is the whole-body rate a reserve percentage supports,
        // so half the reserve halves the rate the pace is solved against.
        var half = new BodyState { ReservePct = ReserveTankPct.Pct(50.0) };
        Assert.Equal(half.WattsAtReserve(GroupKind.Legs, HourOfDay.Hours(12.0)).Value,
            half.CriticalPowerWatts(HourOfDay.Hours(12.0)).Value * 0.5, 6);
    }

    [Fact]
    public void JumpIsRefusedWhenCouplingLeavesTooLittleUsableReserve()
    {
        // The jump refusal reads the legs' usable reserve, so a drained partner
        // can take the jump away while the legs' own tank still shows plenty.
        var healthy = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(50.0) };
        Assert.True(healthy.UsableReservePct(GroupKind.Legs).Value > 45.0);

        var coupled = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(9.0),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };
        // On the tank alone the jump passes the refusal test: 9 - 5 clears the
        // 2% entry. On usable reserve it does not: the coupling takes the tank
        // to 6.948, and 6.948 - 5 is below the entry.
        Assert.True(coupled.ReserveLegsPct.Value - Energy.JumpDrainPct.Value
            > Energy.ExhaustionEntryPct.Value);
        Assert.InRange(coupled.UsableReservePct(GroupKind.Legs).Value,
            6.948 - 0.01, 6.948 + 0.01);
        Assert.False(TestValues.Jump(new Body(coupled)).Performed);

        // Three more points of tank and the same coupling allows it: usable
        // 9.264 less the 5% jump clears the entry.
        var roomier = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(12.0),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };
        Assert.True(TestValues.Jump(new Body(roomier)).Performed);
    }

    // --- persistence, one pair of refill pools per group

    [Fact]
    public void EveryGroupPersistsItsOwnState()
    {
        var bodyState = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(61.5),
            ReserveArmsPct = ReserveTankPct.Pct(42.25),
            ReserveBackPct = ReserveTankPct.Pct(13.75),
            ReserveRefillFastLegsPct = ReserveTankPct.Pct(1.5),
            ReserveRefillSlowLegsPct = ReserveTankPct.Pct(4.5),
            ReserveRefillFastArmsPct = ReserveTankPct.Pct(2.5),
            ReserveRefillSlowArmsPct = ReserveTankPct.Pct(5.5),
            ReserveRefillFastBackPct = ReserveTankPct.Pct(3.5),
            ReserveRefillSlowBackPct = ReserveTankPct.Pct(6.5),
            ExhaustedLegs = true,
        };
        var restored = BodyState.FromDictionary(bodyState.ToDictionary());

        Assert.Equal(bodyState.ReserveLegsPct.Value, restored.ReserveLegsPct.Value);
        Assert.Equal(bodyState.ReserveArmsPct.Value, restored.ReserveArmsPct.Value);
        Assert.Equal(bodyState.ReserveBackPct.Value, restored.ReserveBackPct.Value);
        Assert.Equal(bodyState.ReserveRefillFastLegsPct.Value,
            restored.ReserveRefillFastLegsPct.Value);
        Assert.Equal(bodyState.ReserveRefillSlowLegsPct.Value,
            restored.ReserveRefillSlowLegsPct.Value);
        Assert.Equal(bodyState.ReserveRefillFastArmsPct.Value,
            restored.ReserveRefillFastArmsPct.Value);
        Assert.Equal(bodyState.ReserveRefillSlowArmsPct.Value,
            restored.ReserveRefillSlowArmsPct.Value);
        Assert.Equal(bodyState.ReserveRefillFastBackPct.Value,
            restored.ReserveRefillFastBackPct.Value);
        Assert.Equal(bodyState.ReserveRefillSlowBackPct.Value,
            restored.ReserveRefillSlowBackPct.Value);
        Assert.Equal(bodyState.ExhaustedLegs, restored.ExhaustedLegs);
    }

    [Fact]
    public void GroupKeysAreStable()
    {
        // The saved names, so a save from before the split keeps loading.
        var dictionary = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(12.0) }.ToDictionary();
        Assert.True(dictionary.ContainsKey("ReserveLegsPct"));
        Assert.True(dictionary.ContainsKey("ReserveArmsPct"));
        Assert.True(dictionary.ContainsKey("ReserveBackPct"));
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
        foreach (GroupKind group in BodyState.AllGroups)
        {
            bodyState.ReservePctOf(group, ReserveTankPct.Pct(0.0));
            bodyState.SetExhausted(group, true);
        }
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Rest(), 600.0);

        foreach (GroupKind group in BodyState.AllGroups)
        {
            Assert.InRange(bodyState.ReservePctOf(group).Value, 76.5 - 0.5, 76.5 + 0.5);
        }
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
    }
}
