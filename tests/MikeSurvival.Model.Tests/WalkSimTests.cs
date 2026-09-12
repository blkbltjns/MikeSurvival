using MikeSurvival.Model;
using MikeSurvival.WalkSim;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The dev walk playground's bridge, against the real model: pace,
/// carry, grade, and the HUD read model, stepped one world-clock minute at a
/// time the way the harness's timeline scenario steps the model.</summary>
public class WalkSimTests
{
    [Fact]
    public void MarchingPaceBurnsGlycogen()
    {
        // An hour at the timeline's march pace, 1.8 m/s on the flat road:
        // the fuel store pays for the walking, awake refilling barely dents
        // the burn, and the legs' tank stays full because the effort sits
        // under the legs' line.
        var sim = new WalkSimulator();
        sim.SetTargetSpeedMps(PacePresetsMps.Brisk);
        for (int minute = 0; minute < 60; minute++) sim.Step();
        Assert.InRange(sim.Latest.GlycogenPct, 80.0, 97.0);
        Assert.True(sim.Latest.LegsPct > 80.0,
            $"legs tank at {sim.Latest.LegsPct} — a flat march must sit under the line");
        Assert.Equal(0, sim.Latest.CappedCount);
    }

    [Fact]
    public void FastMarchUpHillDrainsTheLegsTank()
    {
        // 2.4 m/s against an 8% rise puts the legs' share of the effort well
        // over their line: the drain spends nearly the whole legs' tank and
        // crosses the exhaustion threshold early in the second world-clock
        // minute — the fuller tank holds the first minute just above the
        // floor. The latch arms a held pace cap, and the cap re-solves every
        // tick, so the model paces the body down to what the recovering tank
        // supports — below the pace asked for.
        var sim = new WalkSimulator();
        sim.SetTargetSpeedMps(PacePresetsMps.FastMarch);
        sim.SetGradePct(8.0);
        sim.Step();
        sim.Step();
        Assert.True(sim.Body.ReserveLegsPct.Value <= Energy.ExhaustionEntryPct.Value + 1.0,
            $"legs tank at {sim.Body.ReserveLegsPct.Value} after two world-clock minutes");
        Assert.True(sim.Body.GlycogenStorePct.Value < 100.0);
        for (int minute = 2; minute < 10; minute++) sim.Step();
        Assert.True(sim.Latest.CappedCount >= 1,
            "the held pace cap must have latched");
        Assert.True(sim.Latest.SpeedKph < PacePresetsMps.FastMarch * 3.6,
            $"credited {sim.Latest.SpeedKph:0.0} km/h against the asked " +
            $"{PacePresetsMps.FastMarch * 3.6:0.0}");
        Assert.True(sim.Body.ReserveLegsPct.Value > Energy.ExhaustionEntryPct.Value,
            $"the tank recovers under the held cap, not pinned at " +
            $"{sim.Body.ReserveLegsPct.Value}");
    }

    [Fact]
    public void StandingRefillsTheLegsTank()
    {
        // Two fast-marched world-clock minutes on a grade leave the legs at
        // the exhaustion floor; half an hour of standing closes the refill
        // pools back out toward the ceiling, past the exhaustion release
        // threshold.
        var sim = new WalkSimulator();
        sim.SetTargetSpeedMps(PacePresetsMps.FastMarch);
        sim.SetGradePct(8.0);
        sim.Step();
        sim.Step();
        double drainedPct = sim.Latest.LegsPct;
        sim.SetTargetSpeedMps(0.0);
        for (int minute = 0; minute < 30; minute++) sim.Step();
        Assert.True(drainedPct <= Energy.ExhaustionEntryPct.Value + 1.0,
            $"the drain steps left the legs at {drainedPct}");
        Assert.True(sim.Latest.LegsPct > drainedPct + 30.0,
            $"legs tank {drainedPct} -> {sim.Latest.LegsPct} after 30 min standing");
        Assert.False(sim.Body.ExhaustedOf(GroupKind.Legs));
    }

    [Fact]
    public void CarryingTheCanBillsTheArms()
    {
        // The 20 kg one-hand can bills the one-hand carry on the arms: the
        // arms' watts show it against their line, and an hour of the same
        // walk with the can costs arm strength that the same walk without it
        // does not. Carrying also burns more fuel at the same pace.
        var carried = new WalkSimulator();
        carried.SetTargetSpeedMps(PacePresetsMps.Shuffle);
        carried.ToggleCarry();
        Assert.True(carried.Carrying);
        for (int minute = 0; minute < 60; minute++) carried.Step();
        var unloaded = new WalkSimulator();
        unloaded.SetTargetSpeedMps(PacePresetsMps.Shuffle);
        for (int minute = 0; minute < 60; minute++) unloaded.Step();

        Assert.True(carried.Latest.ArmsWatts > 0.0,
            "the can must put watts on the arms");
        Assert.True(carried.Body.StrengthArmsPct.Value < 99.0,
            $"arms strength at {carried.Body.StrengthArmsPct.Value} after an hour with the can");
        Assert.Equal(100.0, unloaded.Body.StrengthArmsPct.Value, 6);
        Assert.True(carried.Latest.GlycogenPct < unloaded.Latest.GlycogenPct,
            $"carried {carried.Latest.GlycogenPct} against unloaded " +
            $"{unloaded.Latest.GlycogenPct}");
    }

    [Fact]
    public void GradeRaisesLegEffortAtTheSameSpeed()
    {
        // The grade rides the movement term of the locomotion cost: the same
        // 1.4 m/s walk up an 8% rise costs the legs well over what the flat
        // does, and the fuel store notices within a step.
        var flat = new WalkSimulator();
        flat.SetTargetSpeedMps(PacePresetsMps.Walk);
        SimSnapshot FlatSnapshot = flat.Step();
        var rise = new WalkSimulator();
        rise.SetTargetSpeedMps(PacePresetsMps.Walk);
        rise.SetGradePct(8.0);
        SimSnapshot RiseSnapshot = rise.Step();

        Assert.True(RiseSnapshot.LegsWatts > FlatSnapshot.LegsWatts * 1.5,
            $"uphill legs {RiseSnapshot.LegsWatts:0.#} W against flat " +
            $"{FlatSnapshot.LegsWatts:0.#} W");
        Assert.True(RiseSnapshot.GlycogenPct < FlatSnapshot.GlycogenPct);
        Assert.Equal(8.0, RiseSnapshot.GradePct, 6);
    }

    [Fact]
    public void SnapshotPopulatesFromARealStep()
    {
        // Three brisk world-clock minutes: the read model carries the timeline's
        // columns straight off the body state and the step.
        var sim = new WalkSimulator();
        Assert.Equal("06:00", sim.Latest.ClockTime);
        Assert.Equal("standing", sim.Latest.Doing);
        sim.SetTargetSpeedMps(PacePresetsMps.Brisk);
        sim.Step();
        sim.Step();
        SimSnapshot snap = sim.Step();

        Assert.Equal("06:03", snap.ClockTime);
        Assert.Equal("walking", snap.Doing);
        Assert.Equal(PacePresetsMps.Brisk * 3.6, snap.SpeedKph, 6);
        Assert.Equal(sim.Body.GlycogenStorePct.Value, snap.GlycogenPct, 6);
        Assert.Equal(sim.Body.CeilingPct(GroupKind.Legs).Value,
            snap.CeilingPct, 6);
        Assert.Equal(sim.Body.EimdPct.Value, snap.EimdPct, 6);
        Assert.Equal(sim.Body.ReserveLegsPct.Value, snap.LegsPct, 6);
        Assert.Equal(sim.Body.ReserveArmsPct.Value, snap.ArmsPct, 6);
        Assert.Equal(sim.Body.ReserveTrunkPct.Value, snap.TrunkPct, 6);
        Assert.Equal(sim.Body.StrengthLegsPct.Value, snap.StrengthPct, 6);
        PowerW[] ExpectedWatts = Energy.WattsPerGroup(
            Energy.UsedW(TestValues.Kg(0.0), TestValues.Mps(PacePresetsMps.Brisk),
                GradePct.Pct(0.0), EimdPct.Pct(0.0), 1.0),
            ActClass.Locomotion);
        Assert.Equal(ExpectedWatts[0].Value, snap.LegsWatts, 6);
        Assert.Equal(ExpectedWatts[1].Value, snap.ArmsWatts, 6);
        Assert.Equal(ExpectedWatts[2].Value, snap.TrunkWatts, 6);
        Assert.Equal(Energy.GroupLineWatts[GroupKind.Legs].Value, snap.LegsLineWatts, 6);
        Assert.Equal(Energy.GroupLineWatts[GroupKind.Arms].Value, snap.ArmsLineWatts, 6);
        Assert.Equal(Energy.GroupLineWatts[GroupKind.Trunk].Value, snap.TrunkLineWatts, 6);
        Assert.Equal(0, snap.CappedCount);
        Assert.Equal(0.0, snap.GradePct, 6);
        Assert.Equal(PacePresetsMps.Brisk, snap.TargetSpeedMps, 6);
    }

    [Fact]
    public void StandingWithTheCanKeepsBillingTheArms()
    {
        // A sustained hold is billed whether the body moves or not: standing
        // with the can holds the one-hand carry on the arms; putting it down
        // stops the billing and the arms start recovering.
        var sim = new WalkSimulator();
        sim.ToggleCarry();
        for (int minute = 0; minute < 60; minute++) sim.Step();
        Assert.Equal("standing", sim.Latest.Doing);
        double heldStrengthPct = sim.Body.StrengthArmsPct.Value;
        Assert.True(heldStrengthPct < 99.0,
            $"arms strength at {heldStrengthPct} after an hour holding the can");
        sim.ToggleCarry();
        for (int minute = 0; minute < 60; minute++) sim.Step();
        Assert.True(sim.Body.StrengthArmsPct.Value > heldStrengthPct,
            $"arms {heldStrengthPct:0.0} -> {sim.Body.StrengthArmsPct.Value:0.0} " +
            "with the can down — the hold must stop billing");
    }
}