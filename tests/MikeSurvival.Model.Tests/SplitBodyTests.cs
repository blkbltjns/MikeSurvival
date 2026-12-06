using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The split body: one reserve per muscle group, each draining from
/// its own group's work against its own sustainable limit, with the
/// cross-group coupling.
///
/// Reference numbers used throughout: tanks legs 13 kJ, arms 5 kJ, back 2 kJ;
/// lines legs 819 W, arms 100 W, back 210 W; locomotion splits 85/5/10,
/// combat 40/35/25, hauling 45/30/25, hand carrying 55/20/25.</summary>
public class SplitBodyTests
{
    private const double LegsTankJ = 44200.0;
    private const double ArmsTankJ = 20000.0;
    private const double BackTankJ = 8000.0;

    // --- the tanks themselves

    [Fact]
    public void EachGroupHasItsOwnTank()
    {
        Assert.Equal(LegsTankJ, Num(Energy.TankJ[GroupKind.Legs]));
        Assert.Equal(ArmsTankJ, Num(Energy.TankJ[GroupKind.Arms]));
        Assert.Equal(BackTankJ, Num(Energy.TankJ[GroupKind.Back]));
        Assert.Equal(LegsTankJ + ArmsTankJ + BackTankJ,
            Num(Energy.TankJ[GroupKind.Legs]) + Num(Energy.TankJ[GroupKind.Arms])
            + Num(Energy.TankJ[GroupKind.Back]));
    }

    [Fact]
    public void EachGroupHasItsOwnLine()
    {
        Assert.Equal(Num(Energy.CriticalPowerFreshWatts) * 0.85,
            Num(Energy.GroupLimitWatts[GroupKind.Legs]), 6);
        Assert.Equal(130.0, Num(Energy.GroupLimitWatts[GroupKind.Arms]));
        Assert.Equal(160.0, Num(Energy.GroupLimitWatts[GroupKind.Back]));
    }

    // --- the watt split

    [Fact]
    public void AllocationFollowsTheDesignTable()
    {
        PowerW watts = PowerW.W(Fraction.Of(1000.0));

        PowerW[] legs = BodyState.SplitWatts(watts, ActClass.Locomotion);
        Assert.Equal(850.0, Num(legs[(int)GroupKind.Legs]), 6);
        Assert.Equal(50.0, Num(legs[(int)GroupKind.Arms]), 6);
        Assert.Equal(100.0, Num(legs[(int)GroupKind.Back]), 6);

        PowerW[] hauling = BodyState.SplitWatts(watts, ActClass.Pulling);
        Assert.Equal(450.0, Num(hauling[(int)GroupKind.Legs]), 6);
        Assert.Equal(300.0, Num(hauling[(int)GroupKind.Arms]), 6);
        Assert.Equal(250.0, Num(hauling[(int)GroupKind.Back]), 6);

        PowerW[] carrying = BodyState.SplitWatts(watts, ActClass.HandCarry);
        Assert.Equal(550.0, Num(carrying[(int)GroupKind.Legs]), 6);
        Assert.Equal(200.0, Num(carrying[(int)GroupKind.Arms]), 6);
        Assert.Equal(250.0, Num(carrying[(int)GroupKind.Back]), 6);

        PowerW[] combat = BodyState.SplitWatts(watts, ActClass.Fight);
        Assert.Equal(400.0, Num(combat[(int)GroupKind.Legs]), 6);
        Assert.Equal(350.0, Num(combat[(int)GroupKind.Arms]), 6);
        Assert.Equal(250.0, Num(combat[(int)GroupKind.Back]), 6);
    }

    [Fact]
    public void EveryAllocationSumsBackToTheWhole()
    {
        // A group's share is a share of the same watts: the three add back
        // to the effort.
        foreach (ActClass actClass in new[] { ActClass.Locomotion, ActClass.Pulling, ActClass.HandCarry, ActClass.Fight })
        {
            PowerW[] legs = BodyState.SplitWatts(PowerW.W(Fraction.Of(1416.0)), actClass);
            double total = Num(legs[(int)GroupKind.Legs]) + Num(legs[(int)GroupKind.Arms])
                + Num(legs[(int)GroupKind.Back]);
            Assert.Equal(1416.0, total, 6);
        }
    }

    // --- draining

    [Fact]
    public void SubCriticalWalkDrainsNoGroup()
    {
        // A 1.3 m/s walk drains 323 W: legs get 274 W against an 819 W limit,
        // arms 16 W against 100 W, back 32 W against 210 W. Nothing is above
        // its own limit, so no tank moves.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Walking(1.3), 3600.0);
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
        // Nothing drained; the full tanks follow the store's ceiling down the
        // 8.2 points its hour of burn costs, riding it as it falls.
        Assert.InRange(Num(bodyState.ReserveLegsPct), 91.3, 92.3);
        Assert.InRange(Num(bodyState.ReserveArmsPct), 91.3, 92.3);
        Assert.InRange(Num(bodyState.ReserveBackPct), 91.3, 92.3);
    }

    [Fact]
    public void SprintDrainsOnlyTheLegs()
    {
        // Max sprint drains 1416 W. The legs take 85% of that, 1203.6 W,
        // against their noon line of 829.9 W, leaving a 373.7 W surplus over
        // the legs' 13 kJ tank, or 2.875 %/s of it. The exhaustion threshold
        // holds the floor: the tank bottoms at ~2%, never drained to zero
        // through movement.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Sprinting(), 10.0);

        double legsLineWatts = Num(bodyState.GroupLimitWattsNow(
            GroupKind.Legs, HourOfDay.Hours(12.0)));
        double legsWatts = 0.85 * Num(samples[0].Snap.EffortWatts);
        double expectedPctPerSec = 100.0 * (legsWatts - legsLineWatts) / LegsTankJ;

        Assert.True(samples[0].Snap.DrainedBy[GroupKind.Legs]);
        Assert.InRange(expectedPctPerSec, 1.11, 1.15);

        // The tanks start full, 100, and at 10 s the legs have lost about
        // 11.3 points of that; the other two are untouched by the drain and
        // ride the store's falling ceiling down (≈99.7).
        Assert.InRange(Num(bodyState.ReserveLegsPct), 100.0 - 11.3 - 0.5,
            100.0 - 11.3 + 0.5);
        Assert.InRange(Num(bodyState.ReserveArmsPct), 99.5, 99.9);
        Assert.InRange(Num(bodyState.ReserveBackPct), 99.5, 99.9);
    }

    [Fact]
    public void OneGroupDrainingDoesNotTouchAnother()
    {
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Sprinting(), 10.0);
        Assert.True(Num(bodyState.ReserveLegsPct) < 90.0);
        Assert.InRange(Num(bodyState.ReserveArmsPct), 99.5, 99.9);
        Assert.InRange(Num(bodyState.ReserveBackPct), 99.5, 99.9);
    }

    [Fact]
    public void CombatDrainsTheArms()
    {
        // Fight drains 0.75 x VO2max = 878.4 W through a 40/35/25 split:
        // arms 307.4 W against their 130 W line, a 177.4 W surplus over 20 kJ
        // = 0.887 %/s.
        var bodyState = new BodyState();
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            (secElapsed, clock) => new SimInputs { Combat = true }, 10.0);

        double armsWatts = 0.35 * Num(Energy.Vo2maxWatts) * Energy.CombatIntensityFrac;
        double armsSurplusWatts = armsWatts - Num(Energy.GroupLimitWatts[GroupKind.Arms]);
        double expectedPctPerSec = 100.0 * armsSurplusWatts / ArmsTankJ;

        Assert.True(samples[0].Snap.DrainedBy[GroupKind.Arms]);
        Assert.InRange(expectedPctPerSec, 0.87, 0.90);
        Assert.InRange(Num(bodyState.ReserveArmsPct), 100.0 - 8.87 - 0.8,
            100.0 - 8.87 + 0.8);
        // The legs' share of the same act, 351.4 W, is well under their limit;
        // their tank rides the store's falling ceiling down (≈99.7).
        Assert.InRange(Num(bodyState.ReserveLegsPct), 99.5, 99.9);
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
        Assert.Equal(54.0, Num(bodyState.CeilingPct(GroupKind.Legs)), 3);
        Assert.Equal(60.0, Num(bodyState.CeilingPct(GroupKind.Arms)), 3);
        Assert.Equal(60.0, Num(bodyState.CeilingPct(GroupKind.Back)), 3);
    }

    [Fact]
    public void DamageScalesTheFullTankDownAndNeverAboveIt()
    {
        // A full store with damage scales the full tank down by the damage
        // multiplier; nothing lifts a refill cap above the tank's own full.
        var bodyState = new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(100.0),
            EimdPct = EimdPct.Pct(20.0),
        };
        Assert.Equal(90.0, Num(bodyState.CeilingPct(GroupKind.Legs)), 3);
    }

    // --- exhaustion, per group

    [Fact]
    public void ExhaustionIsPerGroup()
    {
        var bodyState = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(2.0),
        };
        Assert.True(bodyState.ExhaustedOf(GroupKind.Legs));
        Assert.False(bodyState.ExhaustedOf(GroupKind.Arms));
        Assert.False(bodyState.ExhaustedOf(GroupKind.Back));
    }

    [Fact]
    public void SpeedSustainableSolvesTheLegsShareOfTheEffort()
    {
        // The cap is the pace at which the legs' share of the effort reaches
        // their limit. For locomotion that share is 85%, so the whole-body rate
        // at the cap is the line divided by 0.85.
        SpeedMps capSpeed = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainMultiplier.Fraction(1.0),
            Energy.GroupLimitWatts[GroupKind.Legs], GroupKind.Legs);
        double wattsAtCap = Num(Gait.UsedWatts(TestValues.Kg(0.0), capSpeed,
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainMultiplier.Fraction(1.0)));
        double wattsAboveCap = Num(Gait.UsedWatts(TestValues.Kg(0.0),
            TestValues.Mps(Num(capSpeed) + 0.01), GradePct.Pct(0.0),
            EimdPct.Pct(0.0), TerrainMultiplier.Fraction(1.0)));
        double legsLineWatts = Num(Energy.GroupLimitWatts[GroupKind.Legs]);
        Assert.True(0.85 * wattsAtCap <= legsLineWatts + 1e-6);
        Assert.True(0.85 * wattsAboveCap > legsLineWatts);
    }

    // --- coupling

    [Fact]
    public void DrainedGroupPenaltyUsesItsMassScale()
    {
        // A group at its 2% trigger reduces the others by 38% of its weight:
        // legs 1.0, back 0.6, arms 0.4.
        var legsDrained = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(1.5) };
        Assert.Equal(0.38, Num(legsDrained.CouplingPenaltyFraction(GroupKind.Arms)), 6);
        Assert.Equal(0.38, Num(legsDrained.CouplingPenaltyFraction(GroupKind.Back)), 6);

        var backDrained = new BodyState { ReserveBackPct = ReserveTankPct.Pct(1.5) };
        Assert.Equal(0.38 * 0.6, Num(backDrained.CouplingPenaltyFraction(GroupKind.Legs)), 6);

        var armsDrained = new BodyState { ReserveArmsPct = ReserveTankPct.Pct(1.5) };
        Assert.Equal(0.38 * 0.4, Num(armsDrained.CouplingPenaltyFraction(GroupKind.Legs)), 6);
    }

    [Fact]
    public void WeakGroupTriggersTheSamePenalty()
    {
        // The trigger is a tank at 2% or a strength at 10.
        var weak = new BodyState { StrengthLevelLegsPct = StrengthPct.Pct(9.0) };
        Assert.Equal(0.38, Num(weak.CouplingPenaltyFraction(GroupKind.Arms)), 6);
    }

    [Fact]
    public void GripScaleFatigueTransfersLittle()
    {
        // Arms are the lightest group at 0.4, so their fatigue costs the legs
        // 15.2% of usable reserve rather than the 38% a drained leg costs.
        var armsDrained = new BodyState { ReserveArmsPct = ReserveTankPct.Pct(1.5) };
        Assert.Equal(0.0, Num(armsDrained.CouplingPenaltyFraction(GroupKind.Arms)), 6);
        Assert.Equal(0.38 * 0.4,
            Num(armsDrained.CouplingPenaltyFraction(GroupKind.Legs)), 6);

        var legsDrained = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(1.5) };
        Assert.Equal(0.38, Num(legsDrained.CouplingPenaltyFraction(GroupKind.Arms)), 6);
    }

    [Fact]
    public void FurtherDrainedGroupsAddHalfTheirPenaltyAndTheCapApplies()
    {
        // The first drained group applies 38% of its own weight; each further
        // one adds half of its weight again, so a survivor's penalty depends on
        // which groups are drained.
        var oneDrained = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(1.5) };
        var legsAndBack = new BodyState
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

        Assert.Equal(0.38, Num(oneDrained.CouplingPenaltyFraction(GroupKind.Arms)), 6);

        // Legs first at full weight, back at half of 0.6.
        Assert.Equal(0.494, Num(legsAndBack.CouplingPenaltyFraction(GroupKind.Arms)), 6);

        // Legs first at full weight, arms at half of 0.4.
        Assert.Equal(0.456, Num(legsAndArms.CouplingPenaltyFraction(GroupKind.Back)), 6);

        // Largest drained partner first (back 0.6 at full, arms 0.4 at half): 0.38*(0.6 + 0.2) = 0.304.
        Assert.Equal(0.304, Num(allDrained.CouplingPenaltyFraction(GroupKind.Legs)), 6);
        Assert.Equal(0.494, Num(allDrained.CouplingPenaltyFraction(GroupKind.Arms)), 6);
        Assert.Equal(0.456, Num(allDrained.CouplingPenaltyFraction(GroupKind.Back)), 6);
    }

    [Fact]
    public void TheCapIsNotReachedWithTheseMassFractions()
    {
        // With legs 1.0, back 0.6, arms 0.4, the heaviest penalty any group can
        // take is 0.494: the group's own weight is never part of its own
        // penalty, so the two partners can only reach 1.0 plus half of 0.6.
        // The 0.60 cap is therefore unreachable at these weights, and only bites
        // if the mass fractions are ever raised.
        double heaviest = 0.0;
        foreach (GroupKind group in BodyState.AllGroups)
        {
            var allDrained = new BodyState
            {
                ReserveLegsPct = ReserveTankPct.Pct(1.5),
                ReserveArmsPct = ReserveTankPct.Pct(1.5),
                ReserveBackPct = ReserveTankPct.Pct(1.5),
            };
            heaviest = System.Math.Max(heaviest,
                Num(allDrained.CouplingPenaltyFraction(group)));
        }
        Assert.Equal(0.494, heaviest, 6);
        Assert.True(heaviest < Num(Energy.CouplingPenaltyMaxFrac));
    }

    [Fact]
    public void CouplingDecaysOnAFifteenMinuteCountdown()
    {
        var bodyState = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(1.5),
            ReserveArmsPct = ReserveTankPct.Pct(60.0),
        };
        double before = Num(bodyState.CouplingPenaltyFraction(GroupKind.Arms));

        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Run(bodyState, worldClock, Scenarios.Rest(), 16 * 60.0);

        Assert.True(before > 0.3);
        Assert.Equal(0.0, Num(bodyState.CouplingPenaltyFraction(GroupKind.Arms)), 6);
    }

    [Fact]
    public void ASavedCouplingCountdownSurvivesTheRoundTrip()
    {
        // A save taken mid-countdown has to carry the countdown and the
        // penalty, so the penalty is state rather than a reading of the tanks.
        var bodyState = new BodyState { ReserveArmsPct = ReserveTankPct.Pct(60.0) };
        bodyState.SetCoupling(GroupKind.Legs, true, WorldMinutes.Minutes(Fraction.Of(11.5)));
        Assert.Equal(11.5, Num(bodyState.CouplingTimerMinOf(GroupKind.Legs)), 6);
        Assert.True(bodyState.CouplingArmedOf(GroupKind.Legs));

        var restored = BodyState.FromDictionary(bodyState.ToDictionary());
        Assert.True(restored.CouplingArmedOf(GroupKind.Legs));
        Assert.Equal(11.5, Num(restored.CouplingTimerMinOf(GroupKind.Legs)), 6);
        // And it still penalises after the round trip.
        Assert.Equal(0.38, Num(restored.CouplingPenaltyFraction(GroupKind.Arms)), 6);
    }

    [Fact]
    public void NoCouplingStaysNoCouplingAcrossASave()
    {
        var bodyState = new BodyState();
        bodyState.SetCoupling(GroupKind.Back, false, WorldMinutes.Minutes(Fraction.Of(0.0)));
        var restored = BodyState.FromDictionary(bodyState.ToDictionary());
        Assert.False(restored.CouplingArmedOf(GroupKind.Back));
        Assert.Equal(0.0, Num(restored.CouplingTimerMinOf(GroupKind.Back)), 6);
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
        double usable = Num(bodyState.UsableReservePct(GroupKind.Arms));
        Assert.InRange(usable, 60.0 * (1.0 - 0.38) - 0.01,
            60.0 * (1.0 - 0.38) + 0.01);
        Assert.Equal(60.0, Num(bodyState.ReserveArmsPct), 6);
        Assert.Equal(100.0, Num(bodyState.StrengthLevelArmsPct), 6);
    }

    // --- the jump draws on the legs' tank

    [Fact]
    public void JumpDrawsOnTheLegsTank()
    {
        var bodyState = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(50.0) };
        var body = new Body(bodyState);
        Assert.True(TestValues.Jump(body).Performed);
        Assert.Equal(45.0, Num(bodyState.ReserveLegsPct), 3);
        Assert.Equal(100.0, Num(bodyState.ReserveArmsPct), 3);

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
        // Draining the back and the arms cuts the legs' usable reserve to
        // 1 - 0.494, or 50.6% of 60.
        var drained = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(60.0),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
            ReserveArmsPct = ReserveTankPct.Pct(1.5),
        };
        // Largest drained partner first: back (0.6) at full + arms (0.4) at half = 0.304.
        double penalty = Num(drained.CouplingPenaltyFraction(GroupKind.Legs));
        Assert.Equal(0.304, penalty, 6);
        double usablePct = 60.0 * (1.0 - penalty);
        Assert.InRange(usablePct, 41.76 - 0.01, 41.76 + 0.01);

        SpeedMps capDrained = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainMultiplier.Fraction(1.0),
            drained.WattsAtReserve(GroupKind.Legs, HourOfDay.Hours(12.0)),
            GroupKind.Legs);
        var fresh = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(60.0) };
        SpeedMps capFresh = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainMultiplier.Fraction(1.0),
            fresh.WattsAtReserve(GroupKind.Legs, HourOfDay.Hours(12.0)),
            GroupKind.Legs);
        Assert.True(Num(capDrained) < Num(capFresh));
    }

    [Fact]
    public void CouplingDoesNotMoveTheLineItself()
    {
        // The critical power is unchanged by coupling: what falls is the
        // usable reserve, not the line it is measured against.
        var fresh = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(60.0) };
        var drained = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(60.0),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };
        Assert.Equal(Num(fresh.GroupLimitWattsNow(GroupKind.Legs, HourOfDay.Hours(12.0))),
            Num(drained.GroupLimitWattsNow(GroupKind.Legs, HourOfDay.Hours(12.0))), 6);
    }

    [Fact]
    public void CouplingLowersTheCapTheSolverReturns()
    {
        // The tick's cap is BodyState.SustainablePaceMps solved against WattsAtReserve,
        // so the two runs differ only in whether a partner group is drained.
        var alone = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(40.0) };
        var withPartner = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(40.0) };
        withPartner.StrengthLevelBackPct = StrengthPct.Pct(5.0);

        Assert.True(Num(alone.CouplingPenaltyFraction(GroupKind.Legs)) < 0.01);
        Assert.Equal(0.38 * 0.6,
            Num(withPartner.CouplingPenaltyFraction(GroupKind.Legs)), 6);

        SpeedMps capAlone = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainMultiplier.Fraction(1.0),
            alone.WattsAtReserve(GroupKind.Legs, HourOfDay.Hours(12.0)),
            GroupKind.Legs);
        SpeedMps capWithPartner = BodyState.SustainablePaceMps(TestValues.Kg(0.0),
            GradePct.Pct(0.0), EimdPct.Pct(0.0), TerrainMultiplier.Fraction(1.0),
            withPartner.WattsAtReserve(GroupKind.Legs, HourOfDay.Hours(12.0)),
            GroupKind.Legs);

        Assert.True(Num(capAlone) > 0.0);
        Assert.True(Num(capWithPartner) < Num(capAlone));
    }

    [Fact]
    public void LegsAtTheFloorReadExhaustedAndHoldThePaceUnderTheAsk()
    {
        // The legs' line over a nearly empty tank supports a fraction of the
        // ask: the credited pace is held under it and the group reads
        // exhausted.
        var spent = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(1.0) };
        var samples = ScenarioRunner.Run(spent, new WorldClock(HourOfDay.Hours(12.0)),
            Scenarios.Walking(5.0), 0.1);
        Assert.True(Num(samples[0].Snap.SpeedMps) < 5.0);
        Assert.True(samples[0].Snap.Exhausted);
    }

    [Fact]
    public void CouplingScalesTheRateThePaceIsSolvedAgainst()
    {
        // WattsAtReserve scales the group's own sustainable line by its usable reserve.
        var half = new BodyState { ReservePct = ReserveTankPct.Pct(50.0) };
        Assert.Equal(Num(half.WattsAtReserve(GroupKind.Legs, HourOfDay.Hours(12.0))),
            Num(half.GroupLimitWattsNow(GroupKind.Legs, HourOfDay.Hours(12.0))) * 0.5, 6);
    }

    [Fact]
    public void JumpIsRefusedWhenCouplingLeavesTooLittleUsableReserve()
    {
        // The jump refusal reads the legs' usable reserve, so a drained partner
        // can take the jump away while the legs' own tank still shows plenty.
        var healthy = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(50.0) };
        Assert.True(Num(healthy.UsableReservePct(GroupKind.Legs)) > 45.0);

        var coupled = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(9.0),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };
        // On the tank alone the jump passes the refusal test: 9 - 5 clears the
        // 2% entry. On usable reserve it does not: the coupling takes the tank
        // to 6.948, and 6.948 - 5 is below the entry.
        Assert.True(Num(coupled.ReserveLegsPct) - Num(Energy.JumpDrainPct)
            > Num(Energy.ExhaustionEntryPct));
        Assert.InRange(Num(coupled.UsableReservePct(GroupKind.Legs)),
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
        };
        var restored = BodyState.FromDictionary(bodyState.ToDictionary());

        Assert.Equal(Num(bodyState.ReserveLegsPct), Num(restored.ReserveLegsPct));
        Assert.Equal(Num(bodyState.ReserveArmsPct), Num(restored.ReserveArmsPct));
        Assert.Equal(Num(bodyState.ReserveBackPct), Num(restored.ReserveBackPct));
        Assert.Equal(Num(bodyState.ReserveRefillFastLegsPct),
            Num(restored.ReserveRefillFastLegsPct));
        Assert.Equal(Num(bodyState.ReserveRefillSlowLegsPct),
            Num(restored.ReserveRefillSlowLegsPct));
        Assert.Equal(Num(bodyState.ReserveRefillFastArmsPct),
            Num(restored.ReserveRefillFastArmsPct));
        Assert.Equal(Num(bodyState.ReserveRefillSlowArmsPct),
            Num(restored.ReserveRefillSlowArmsPct));
        Assert.Equal(Num(bodyState.ReserveRefillFastBackPct),
            Num(restored.ReserveRefillFastBackPct));
        Assert.Equal(Num(bodyState.ReserveRefillSlowBackPct),
            Num(restored.ReserveRefillSlowBackPct));
        Assert.Equal(bodyState.ExhaustedOf(GroupKind.Legs), restored.ExhaustedOf(GroupKind.Legs));
    }

    [Fact]
    public void GroupKeysAreStable()
    {
        // The saved key names.
        var dictionary = new BodyState { ReserveLegsPct = ReserveTankPct.Pct(12.0) }.ToDictionary();
        Assert.True(dictionary.ContainsKey("ReserveLegsPct"));
        Assert.True(dictionary.ContainsKey("ReserveArmsPct"));
        Assert.True(dictionary.ContainsKey("ReserveBackPct"));
        Assert.True(dictionary.ContainsKey("ReserveRefillFastLegsPct"));
        Assert.True(dictionary.ContainsKey("ReserveRefillSlowLegsPct"));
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
            bodyState.SetReservePct(group, ReserveTankPct.Pct(0.0));
        }
        var worldClock = new WorldClock(HourOfDay.Hours(12.0));
        var samples = ScenarioRunner.Run(bodyState, worldClock,
            Scenarios.Rest(), 600.0);

        foreach (GroupKind group in BodyState.AllGroups)
        {
            Assert.InRange(Num(bodyState.ReservePctOf(group)), 76.5 - 0.5, 76.5 + 0.5);
        }
        Assert.All(samples, s => Assert.False(s.Snap.Drained));
    }
}
