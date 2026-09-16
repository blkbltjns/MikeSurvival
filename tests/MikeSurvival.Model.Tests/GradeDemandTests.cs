using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>Walking drains its demand through the demand table's grade rows.</summary>
public class GradeDemandTests
{
    [Fact]
    public void SteepGroundIsNotDrainedAsFlatGround()
    {
        // Flat walking is the level row; steep ground is the steep-grade row.
        // Asserted on the demand itself, before the per-step cycle fraction.
        DemandPct flat = Demand.Of(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(0.0));
        DemandPct steep = Demand.Of(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(15.0));
        Assert.Equal(Demand.Of(ActKind.Walk, GroupKind.Legs).Value, flat.Value, 6);
        Assert.True(steep.Value > flat.Value,
            $"A 15% climb demanded {steep} against flat ground's {flat}.");
    }

    [Fact]
    public void GentleGroundStaysOnTheLevelRow()
    {
        // A shallow rise stays on the level row.
        DemandPct flat = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(0.0));
        DemandPct gentle = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(3.0));
        Assert.Equal(flat.Value, gentle.Value, 6);
        Assert.Equal(Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(15.0)).Value,
            Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(25.0)).Value, 6);
    }

    [Fact]
    public void DescendingIsChargedToo()
    {
        // Going down drains the legs too.
        DemandPct downhill = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(-15.0));
        DemandPct flat = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(0.0));
        Assert.True(downhill.Value >= flat.Value,
            $"A 15% descent drains {downhill} against flat ground's {flat}.");
    }

    [Fact]
    public void AnActWithNoGradeKeepsItsOwnDemand()
    {
        // The grade only chooses between walking's rows.
        Assert.Equal(20.0, Demand.Drain(ActKind.LoadedMarch, GroupKind.Legs).Value, 6);
        Assert.Equal(18.0, Demand.Drain(ActKind.OneHandCarry, GroupKind.Arms).Value, 6);
        Assert.Equal(20.0, Demand.Drain(ActKind.LoadedMarch,
            GroupKind.Legs, GradePct: GradePct.Pct(20.0)).Value, 6);
    }

    [Fact]
    public void SteepGroundDrainsMoreThanFlat()
    {
        // Drained demand is 2% on the flat and 8% at a 25% climb, under the
        // 12% floor; this pins the grade reaching the demand lookup.
        DemandPct flat = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(0.0));
        DemandPct steep = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(25.0));
        Assert.Equal(2.0, flat.Value, 6);
        Assert.Equal(8.0, steep.Value, 6);
        Assert.True(steep.Value > flat.Value);
    }
}
