namespace MikeSurvival.Model.Tests;

/// <summary>The split body: cross-limb coupling decay, persistence, and jump refusal.</summary>
public class SplitBodyTests
{
    [Fact]
    public void CouplingDecaysOnAFifteenMinuteCountdownAndPersistsAcrossSave()
    {
        // Mid-countdown state survives save/load and remains armed.
        var savedState = new BodyState { ReserveArmsPct = ReserveTankPct.Pct(60.0) };
        savedState.SetCoupling(GroupKind.Legs, true, WorldMinutes.Minutes(Fraction.Of(11.5)));
        savedState.SetCoupling(GroupKind.Back, false, WorldMinutes.Minutes(Fraction.Of(0.0)));

        var restored = BodyState.FromDictionary(savedState.ToDictionary());
        Assert.True(restored.CouplingArmedOf(GroupKind.Legs));
        Assert.Equal(11.5, Num(restored.CouplingTimerMinOf(GroupKind.Legs)), 6);
        Assert.Equal(0.38, Num(restored.CouplingPenaltyFraction(GroupKind.Arms)), 6);
        Assert.False(restored.CouplingArmedOf(GroupKind.Back));

        // 16 min rest clears the 15 min countdown completely.
        var decaying = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(1.5),
            ReserveArmsPct = ReserveTankPct.Pct(60.0),
        };
        Assert.True(Num(decaying.CouplingPenaltyFraction(GroupKind.Arms)) > 0.3);
        ScenarioRunner.Run(decaying, new WorldClock(HourOfDay.Hours(12.0)), Scenarios.Rest(), 16 * 60.0);
        Assert.Equal(0.0, Num(decaying.CouplingPenaltyFraction(GroupKind.Arms)), 6);
    }

    [Fact]
    public void JumpIsRefusedWhenCouplingLeavesTooLittleUsableReserve()
    {
        // On tank alone 9 - 5 > 2 passes, but coupling reduces usable reserve to 6.948 (6.948 - 5 < 2) -> refused.
        var coupled = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(9.0),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };
        Assert.True(Num(coupled.ReserveLegsPct) - Num(Energy.JumpDrainPct) > Num(Energy.ExhaustionEntryPct));
        Assert.InRange(Num(coupled.UsableReservePct(GroupKind.Legs)), 6.938, 6.958);
        Assert.False(TestValues.Jump(new Body(coupled)).Performed);

        // At 12% tank, usable 9.264 - 5 clears the 2% entry -> allowed.
        var roomier = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(12.0),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };
        Assert.True(TestValues.Jump(new Body(roomier)).Performed);
    }
}
