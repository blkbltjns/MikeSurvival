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
        Assert.Equal(11.5, restored.CouplingTimerMinOf(GroupKind.Legs).Minutes().ToDisplayDouble(), 6);
        Assert.Equal(0.38, restored.CouplingPenaltyFraction(GroupKind.Arms).Fraction().ToDisplayDouble(), 6);
        Assert.False(restored.CouplingArmedOf(GroupKind.Back));

        // Arm the 15-minute coupling countdown while legs reserve sits below 2%, verify it
        // stays armed at 10 minutes even after legs reserve refills above 2%, and clears by 16 minutes.
        var decaying = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(1.5),
            ReserveArmsPct = ReserveTankPct.Pct(60.0),
        };
        var clock = new WorldClock(HourOfDay.Hours(12.0));
        ScenarioRunner.Advance(decaying, clock, Scenarios.Rest(), 0.5, tickSeconds: 0.5);
        Assert.True(decaying.CouplingArmedOf(GroupKind.Legs));
        Assert.True(decaying.CouplingPenaltyFraction(GroupKind.Arms).Fraction().ToDisplayDouble() > 0.3);

        ScenarioRunner.Advance(decaying, clock, Scenarios.Rest(), 10 * 60.0, tickSeconds: 60.0);
        Assert.True(decaying.ReserveLegsPct.Percent().ToDisplayDouble() > 2.0);
        Assert.True(decaying.CouplingArmedOf(GroupKind.Legs));
        Assert.True(decaying.CouplingPenaltyFraction(GroupKind.Arms).Fraction().ToDisplayDouble() > 0.3);

        ScenarioRunner.Advance(decaying, clock, Scenarios.Rest(), 6 * 60.0, tickSeconds: 60.0);
        Assert.False(decaying.CouplingArmedOf(GroupKind.Legs));
        Assert.Equal(0.0, decaying.CouplingPenaltyFraction(GroupKind.Arms).Fraction().ToDisplayDouble(), 6);
    }

    [Fact]
    public void JumpIsRefusedWhenCouplingLeavesTooLittleUsableReserve()
    {
        // On reserve alone 9 - 5 > 2 passes, but coupling reduces usable reserve to 6.948 (6.948 - 5 < 2) -> refused.
        var coupled = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(9.0),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };
        Assert.True(
            coupled.ReserveLegsPct.Percent().ToDisplayDouble() - Energy.JumpDrainPct.Percent().ToDisplayDouble()
            > Energy.ExhaustionEntryPct.Percent().ToDisplayDouble());
        Assert.InRange(coupled.UsableReservePct(GroupKind.Legs).Percent().ToDisplayDouble(), 6.938, 6.958);
        Assert.False(TestValues.Jump(new Body(coupled)).Performed);

        // At 12% reserve, usable 9.264 - 5 clears the 2% entry threshold -> allowed.
        var roomier = new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(12.0),
            ReserveBackPct = ReserveTankPct.Pct(1.5),
        };
        Assert.True(TestValues.Jump(new Body(roomier)).Performed);
    }
}
