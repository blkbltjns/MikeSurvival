using MikeSurvival.BodyBench;
using MikeSurvival.Model;

namespace MikeSurvival.Bench.Tests;

/// <summary>The executor against the model, pinned to the timeline's own
/// figures: four moving hours at the timeline's march pace leave the legs'
/// strength at 70.4 and the fuel store at 33.6, and the bench's ticks land
/// on the same numbers the model produces when driven by hand.</summary>
public class ExecutorMatchesModelTests
{
    private const string MarchPaceKmh = "6.48"; // 1.8 m/s — the timeline's march pace

    [Fact]
    public void FourMarchHoursLandOnTheTimelinesOwnFigures()
    {
        // march 6.48 km/h (the timeline's 1.8 m/s, rendered 6.5), 16 kg,
        // tick 1min, 4 h: the legs' strength 70.4 ± 0.3, glycogen 33.6 ± 0.3
        // the march row at 10:00 on day 1. No refuel runs during movement,
        // so the store lands below the fed band.
        var Executor = BenchTestBase.NewExecutor("matches-model");
        Executor.Execute("reset");
        Executor.Execute("pack 16");
        Executor.Execute($"march {MarchPaceKmh}");
        Executor.Execute("tick 1min");
        Executor.Execute("ff 4h");

        Assert.InRange(Executor.Session.Body.StrengthLevelLegsPct.Value, 70.1, 70.7);
        Assert.InRange(Executor.Session.Body.GlycogenStorePct.Value, 33.3, 33.9);
        Assert.Equal("10:00",
            PlainWords.FormatClockTime(Executor.Session.Clock.HourOfDay));
        Assert.InRange(Executor.Session.DistanceKmTotal, 25.9, 25.95);
    }

    [Fact]
    public void TheBenchTicksLandOnTheModelDrivenByHand()
    {
        // The same four hours, the model driven directly with the march day's
        // own inputs, one world-clock minute per tick: the bench must land on
        // the same state to within floating-point noise.
        var DirectBody = new BodyState();
        var DirectRunner = new Body(DirectBody);
        var DirectClock = new WorldClock(HourOfDay.Hours(6.0));
        for (int Tick = 0; Tick < 240; Tick++)
        {
            var Inputs = new SimInputs
            {
                SpeedMps = SpeedMps.Create(Meter.Create(1.8), Second.Create(1.0)),
                GradePct = GradePct.Pct(0.0),
                SurfaceName = "road",
                LoadKg = LoadKg.From(Kilogram.Create(16.0)),
                FoodFrac = FoodFraction.Full,
                DemandPerGroupPct = (
                    Demand.Drain(ActKind.LoadedMarch,
                        GroupKind.Legs),
                    DemandPct.Zero,
                    Demand.Drain(ActKind.PackCarry,
                        GroupKind.Back)),
            };
            WorldHours ElapsedHours = DirectClock.Advance(Second.Create(60.0));
            Inputs.HourOfDay = DirectClock.HourOfDay;
            DirectRunner.TakeStep(Inputs, ElapsedHours);
        }

        var Executor = BenchTestBase.NewExecutor("matches-model-direct");
        Executor.Execute("reset");
        Executor.Execute("pack 16");
        Executor.Execute($"march {MarchPaceKmh}");
        Executor.Execute("tick 1min");
        Executor.Execute("ff 4h");

        Assert.Equal(DirectBody.StrengthLevelLegsPct.Value,
            Executor.Session.Body.StrengthLevelLegsPct.Value, 6);
        Assert.Equal(DirectBody.GlycogenStorePct.Value,
            Executor.Session.Body.GlycogenStorePct.Value, 6);
        Assert.Equal(DirectBody.ReserveLegsPct.Value,
            Executor.Session.Body.ReserveLegsPct.Value, 6);
        Assert.Equal(DirectBody.ReserveBackPct.Value,
            Executor.Session.Body.ReserveBackPct.Value, 6);
        Assert.Equal(DirectClock.HourOfDay.Value, Executor.Session.Clock.HourOfDay.Value, 9);
    }

    [Fact]
    public void TheWaterHourCarriesTheCanAndDrainsTheArms()
    {
        // The 20 kg can in one hand at 3.96 km/h (1.1 m/s): the arms' share
        // of the work shows against their limit, and an hour of it costs arm
        // strength, the sustained hold of the walk playground's mapping.
        var Executor = BenchTestBase.NewExecutor("matches-model-water");
        Executor.Execute("reset");
        Executor.Execute("carry on");
        Executor.Execute("walk 3.96");
        Executor.Execute("tick 1min");
        Executor.Execute("ff 1h");

        Assert.True(Executor.Session.Body.StrengthLevelArmsPct.Value < 99.0,
            $"arms strength at {Executor.Session.Body.StrengthLevelArmsPct.Value} after " +
            "an hour with the can — the hold must drain the arms.");
        Assert.InRange(Executor.Session.DistanceKmTotal, 3.9, 4.0);
    }

    [Fact]
    public void StandingUnderALoadDrainsNothingButTheCan()
    {
        // Standing under the pack drains nothing: the pack on
        // its own costs no strength. The can in hand is a sustained hold and
        // keeps draining.
        var Packed = BenchTestBase.NewExecutor("matches-model-stand-pack");
        Packed.Execute("reset");
        Packed.Execute("pack 25");
        Packed.Execute("tick 1min");
        Packed.Execute("ff 2h");
        Assert.Equal(100.0, Packed.Session.Body.StrengthLevelLegsPct.Value, 4);
        Assert.Equal(100.0, Packed.Session.Body.StrengthLevelArmsPct.Value, 4);
        Assert.Equal(100.0, Packed.Session.Body.StrengthLevelBackPct.Value, 4);

        var CanInHand = BenchTestBase.NewExecutor("matches-model-stand-can");
        CanInHand.Execute("reset");
        CanInHand.Execute("carry on");
        CanInHand.Execute("tick 1min");
        CanInHand.Execute("ff 2h");
        Assert.True(CanInHand.Session.Body.StrengthLevelArmsPct.Value < 99.5,
            "standing with the can must keep draining the arms — the " +
            "sustained hold.");
        Assert.Equal(100.0, CanInHand.Session.Body.StrengthLevelLegsPct.Value, 4);
    }

    [Fact]
    public void MarchAndCarryAreMutuallyExclusive()
    {
        var Executor = BenchTestBase.NewExecutor("matches-model-exclusive");
        Executor.Execute("reset");
        Executor.Execute("pack 16");

        Report CarriedWhilePacked = Executor.Execute("carry on");
        Assert.True(CarriedWhilePacked.Error);
        Assert.Contains("pack down", CarriedWhilePacked.Lines[0]);

        Executor.Execute("pack 0");
        Executor.Execute("carry on");
        Report MarchedWithCan = Executor.Execute("march 6.48");
        Assert.True(MarchedWithCan.Error);
        Assert.Contains("carry off", MarchedWithCan.Lines[0]);

        Executor.Execute("carry off");
        Executor.Execute("pack 16");
        Report MarchedOk = Executor.Execute("march 6.48");
        Assert.False(MarchedOk.Error);

        Executor.Execute("pack 0");
        Report MarchedNoPack = Executor.Execute("march 6.48");
        Assert.True(MarchedNoPack.Error);
        Assert.Contains("pack on first", MarchedNoPack.Lines[0]);
    }

    [Fact]
    public void AScriptRunAndTheSameCommandsByHandGiveTheSameNumbers()
    {
        // Same model, same commands, same numbers: the bench's determinism
        // rule, driven once through the parser and once by hand.
        string ScriptPath = Path.Combine(Path.GetTempPath(),
            $"matches-model-script-{Guid.NewGuid():N}.bench");
        File.WriteAllLines(ScriptPath, new[]
        {
            "reset", "pack 16", "march 6.48", "tick 1min", "ff 4h",
        });

        var FromScript = BenchTestBase.NewExecutor("matches-model-script");
        FromScript.Execute($"run {ScriptPath}");

        var ByHand = BenchTestBase.NewExecutor("matches-model-hand");
        ByHand.Execute("reset");
        ByHand.Execute("pack 16");
        ByHand.Execute("march 6.48");
        ByHand.Execute("tick 1min");
        ByHand.Execute("ff 4h");

        Assert.Equal(ByHand.Session.Body.GlycogenStorePct.Value,
            FromScript.Session.Body.GlycogenStorePct.Value, 9);
        Assert.Equal(ByHand.Session.Body.StrengthLevelLegsPct.Value,
            FromScript.Session.Body.StrengthLevelLegsPct.Value, 9);
        Assert.Equal(ByHand.Session.DistanceKmTotal,
            FromScript.Session.DistanceKmTotal, 9);
    }
}
