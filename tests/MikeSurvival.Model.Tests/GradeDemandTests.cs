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
        Assert.Equal(Num(Demand.Of(ActKind.Walk, GroupKind.Legs)), Num(flat), 6);
        Assert.True(Num(steep) > Num(flat),
            $"A 15% climb demanded {steep} against flat ground's {flat}.");
    }

    [Fact]
    public void GentleGroundStaysOnTheLevelRow()
    {
        // Demand rises continuously with grade up to the +20% grade addition cap.
        DemandPct flat = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(0.0));
        DemandPct gentle = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(3.0));
        DemandPct steep = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(15.0));
        DemandPct verySteep = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(25.0));
        Assert.True(Num(gentle) > Num(flat) && Num(gentle) < Num(steep));
        Assert.True(Num(verySteep) > Num(steep));
        Assert.Equal(Num(verySteep),
            Num(Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(35.0))), 6);
    }

    [Fact]
    public void DescendingIsChargedToo()
    {
        // Going down drains the legs too.
        DemandPct downhill = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(-15.0));
        DemandPct flat = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(0.0));
        Assert.True(Num(downhill) >= Num(flat),
            $"A 15% descent drains {downhill} against flat ground's {flat}.");
    }

    [Fact]
    public void AnActWithNoGradeKeepsItsOwnDemand()
    {
        // Flat march anchors at 20%, one-hand carry at 18% (per-cycle), and steep march rises with grade.
        Assert.Equal(20.0, Num(Demand.Drain(ActKind.LoadedMarch, GroupKind.Legs)), 6);
        Assert.Equal(18.0, Num(Demand.Drain(ActKind.OneHandCarry, GroupKind.Arms)), 6);
        Assert.True(Num(Demand.Drain(ActKind.LoadedMarch,
            GroupKind.Legs, GradePct: GradePct.Pct(20.0))) > 24.0);
    }

    [Fact]
    public void SteepGroundDrainsMoreThanFlat()
    {
        // Drained walk demand rises continuously from 5% on the flat to 20% on a 25% climb.
        DemandPct flat = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(0.0));
        DemandPct steep = Demand.Drain(ActKind.Walk, GroupKind.Legs, GradePct: GradePct.Pct(25.0));
        Assert.Equal(5.0, Num(flat), 6);
        Assert.Equal(20.0, Num(steep), 6);
        Assert.True(Num(steep) > Num(flat));
    }
}
