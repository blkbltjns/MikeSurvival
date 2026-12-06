using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>Behavioral tests for the three-component felt state: wind keys on
/// above-limit drain rate (not tank %), acute now-states override composed lines,
/// walked-hour fatigue escalates severity, and capability reports name spent parts.</summary>
public class FeltTests
{
    [Fact]
    public void WindKeysOnAboveLimitDrainNotTank()
    {
        var body = new Body(new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(30.0),
            StrengthLevelLegsPct = StrengthPct.Pct(90.0),
        });
        Assert.Equal(0.0, Num(body.State.AboveLimitDrainWattsOf(GroupKind.Legs)));
        FeltAnswer atRest = body.State.DescribeFeltOf(GroupKind.Legs);
        Assert.Null(atRest.Breath.Word);
        Assert.Equal(0, atRest.Breath.Band);

        body.TakeStep(new SimInputs
        {
            SpeedMps = SpeedMps.Create(Meter.Create(1.4), Second.Create(1.0)),
            GradePct = GradePct.Pct(15.0),
            LoadKg = LoadKg.From(Kilogram.Create(25.0)),
            HourOfDay = HourOfDay.Hours(11.0),
        }, WorldHours.Hours(Fraction.Of(1.0 / 60.0)));

        PowerW drainWatts = body.State.AboveLimitDrainWattsOf(GroupKind.Legs);
        Assert.True(Num(drainWatts) > 0.0);
        Assert.NotNull(body.State.DescribeFeltOf(GroupKind.Legs).Breath.Word);

        // Resting clears the above-limit drain immediately.
        body.TakeStep(new SimInputs { HourOfDay = HourOfDay.Hours(11.0) },
            WorldHours.Hours(Fraction.Of(1.0 / 60.0)));
        Assert.Equal(0.0, Num(body.State.AboveLimitDrainWattsOf(GroupKind.Legs)));
    }

    [Fact]
    public void DescribeFeltReadsComponentsPerGroupWithoutLeakingLegDamage()
    {
        var state = new BodyState
        {
            StrengthLevelLegsPct = StrengthPct.Pct(80.0),
            StrengthLevelArmsPct = StrengthPct.Pct(50.0),
            EimdPct = EimdPct.Pct(10.0),
        };
        state.Legs.WriteAboveLimitDrainWatts(PowerW.W(Fraction.Of(25.0)));
        state.Arms.WriteAboveLimitDrainWatts(PowerW.W(Fraction.Of(90.0)));

        FeltAnswer legs = state.DescribeFeltOf(GroupKind.Legs);
        Assert.Equal(1, legs.Breath.Band);
        Assert.Equal(1, legs.Muscle.Band);
        Assert.Equal(2, legs.Sore.Band);

        FeltAnswer arms = state.DescribeFeltOf(GroupKind.Arms);
        Assert.Equal(2, arms.Breath.Band);
        Assert.Equal(3, arms.Muscle.Band);
        Assert.Equal(0, arms.Sore.Band);
        Assert.Null(arms.Sore.Word);
    }

    [Fact]
    public void AcuteNowStatesOverrideComposedLegsLine()
    {
        var outOfFuel = new Body(new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(15.0),
            StrengthLevelLegsPct = StrengthPct.Pct(50.0),
        });
        Assert.Contains("slow walk", outOfFuel.GetStatus().LegsFelt);

        var exhausted = new Body(new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(1.0),
        });
        Assert.Contains("worn out", exhausted.GetStatus().LegsFelt);
    }

    [Fact]
    public void DayBandsRankSeverityFromSixToTenWalkedHours()
    {
        var at6h = new BodyState { WalkedHoursSinceSleep = WorldHours.Hours(6.5) }
            .DescribeFeltOf(GroupKind.Legs);
        Assert.Equal(1, at6h.Muscle.Band);

        var at8h = new BodyState
        {
            StrengthLevelLegsPct = StrengthPct.Pct(80.0),
            WalkedHoursSinceSleep = WorldHours.Hours(8.5),
        }.DescribeFeltOf(GroupKind.Legs);
        Assert.Equal(2, at8h.Muscle.Band);

        var at10h = new BodyState
        {
            StrengthLevelLegsPct = StrengthPct.Pct(65.0),
            WalkedHoursSinceSleep = WorldHours.Hours(10.5),
        }.DescribeFeltOf(GroupKind.Legs);
        Assert.Equal(3, at10h.Muscle.Band);
    }

    [Fact]
    public void CapabilityReportNamesOnlyDepletedParts()
    {
        var fresh = new BodyState();
        Assert.DoesNotContain("grip", fresh.CapabilityReport());
        Assert.DoesNotContain("back", fresh.CapabilityReport());

        var weak = new BodyState
        {
            StrengthLevelArmsPct = StrengthPct.Pct(30.0),
            StrengthLevelBackPct = StrengthPct.Pct(40.0),
            StrengthLevelLegsPct = StrengthPct.Pct(95.0),
        };
        string report = weak.CapabilityReport();
        Assert.Contains("grip", report);
        Assert.Contains("back", report);
    }
}
