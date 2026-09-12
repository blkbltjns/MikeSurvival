using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>Walking is one act whatever the ground under it, so the demand it
/// bills has to come from the ground as well as the act. The table already
/// carries a steep-grade entry that no walk could reach, which is why a climb
/// used to be billed as a flat stroll.</summary>
public class GradeDemandTests
{
    [Fact]
    public void SteepGroundIsNotBilledAsFlatGround()
    {
        // Flat walking is the level-walk row; steep ground is the steep-grade
        // row. The two must not be the same number, or climbing charges the legs
        // for a stroll. Asserted on the demand itself, before the per-step
        // fraction that walking takes for being made of steps.
        DemandPct flat = Energy.DemandOf(ActKind.Walk, MuscleGroup.Legs, GradePct: GradePct.Pct(0.0));
        DemandPct steep = Energy.DemandOf(ActKind.Walk, MuscleGroup.Legs, GradePct: GradePct.Pct(15.0));
        Assert.Equal(Energy.DemandOf(ActKind.Walk, MuscleGroup.Legs).Value, flat.Value, 6);
        Assert.True(steep.Value > flat.Value,
            $"A 15% climb demanded {steep} against flat ground's {flat}.");
    }

    [Fact]
    public void GentleGroundStaysOnTheLevelRow()
    {
        // A stroll on the flat and a shallow rise are the same work; the steep
        // row is for ground that actually costs something.
        DemandPct flat = Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs, GradePct: GradePct.Pct(0.0));
        DemandPct gentle = Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs, GradePct: GradePct.Pct(3.0));
        Assert.Equal(flat.Value, gentle.Value, 6);
        Assert.Equal(Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs, GradePct: GradePct.Pct(15.0)).Value,
            Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs, GradePct: GradePct.Pct(25.0)).Value, 6);
    }

    [Fact]
    public void DescendingIsChargedToo()
    {
        // Going down is not free: the legs brake every step. It is billed on
        // the legs, and the muscle damage on top of it is what the descent
        // really costs.
        DemandPct downhill = Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs, GradePct: GradePct.Pct(-15.0));
        DemandPct flat = Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs, GradePct: GradePct.Pct(0.0));
        Assert.True(downhill.Value >= flat.Value,
            $"A 15% descent billed {downhill} against flat ground's {flat}.");
    }

    [Fact]
    public void AnActWithNoGradeKeepsItsOwnDemand()
    {
        // The grade only chooses between walking's rows. Every other act bills
        // what it always billed, at any ground.
        Assert.Equal(20.0, Energy.BilledDemandPct(ActKind.LoadedMarch, MuscleGroup.Legs).Value, 6);
        Assert.Equal(18.0, Energy.BilledDemandPct(ActKind.OneHandCarry, MuscleGroup.Arms).Value, 6);
        Assert.Equal(20.0, Energy.BilledDemandPct(ActKind.LoadedMarch,
            MuscleGroup.Legs, GradePct: GradePct.Pct(20.0)).Value, 6);
    }

    [Fact]
    public void SteepGroundBillsMoreThanFlat()
    {
        // The wiring, at the sizes the table carries today. Billable demand is
        // what the loss law sees, and it is still 8% at a 25% climb — under the
        // 12% floor, so climbing still charges the legs nothing. What the steep
        // row should actually be is a research question; this pins only that the
        // grade now reaches the lookup at all, which it did not before.
        DemandPct flat = Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs, GradePct: GradePct.Pct(0.0));
        DemandPct steep = Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs, GradePct: GradePct.Pct(25.0));
        Assert.Equal(2.0, flat.Value, 6);
        Assert.Equal(8.0, steep.Value, 6);
        Assert.True(steep.Value > flat.Value);
    }
}
