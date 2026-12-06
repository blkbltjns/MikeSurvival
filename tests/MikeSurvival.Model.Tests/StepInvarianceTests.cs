using MikeSurvival.Model;
using Xunit;
using static MikeSurvival.Model.Tests.TestNums;

namespace MikeSurvival.Model.Tests;

/// <summary>Step-invariance, conservation, and anti-cheat pins for the body
/// integrator across 0.25 s, 1 s, 60 s, and 600 s steps.</summary>
public class StepInvarianceTests
{
    [Fact]
    public void GlycogenRefillIsStepSizeInvariant()
    {
        double RunAtStep(double stepSec)
        {
            var body = new Body(new BodyState
            {
                GlycogenStorePct = GlycogenPct.Pct(30.0),
            });
            var ctx = new SimContext
            {
                Sleeping = true,
                FoodFraction = FoodFraction.Full,
                HourOfDay = HourOfDay.Hours(23.0),
            };
            int steps = (int)Math.Round(4.0 * 3600.0 / stepSec);
            WorldHours dt = WorldHours.Hours(stepSec / 3600.0);
            for (int i = 0; i < steps; i++)
                body.Perform(new Stand(), ctx, dt);
            return Num(body.State.GlycogenStorePct);
        }

        double at1s = RunAtStep(1.0);
        double at60s = RunAtStep(60.0);
        double at600s = RunAtStep(600.0);

        Assert.InRange(Math.Abs(at1s - at60s), 0.0, 1e-6);
        Assert.InRange(Math.Abs(at60s - at600s), 0.0, 1e-6);
    }

    [Fact]
    public void OneSecondOfSleepDoesNotSnapTankOrEraseDayFatigue()
    {
        var body = new Body(new BodyState
        {
            ReserveLegsPct = ReserveTankPct.Pct(5.0),
            WalkedHoursSinceSleep = WorldHours.Hours(10.0),
        });
        var sleepCtx = new SimContext
        {
            Sleeping = true,
            HourOfDay = HourOfDay.Hours(23.0),
        };

        // One second of sleep must not teleport the tank to 100% or wipe 10h walked.
        body.Perform(new Stand(), sleepCtx, WorldHours.Hours(1.0 / 3600.0));
        Assert.True(Num(body.State.ReserveLegsPct) < 10.0,
            $"1s sleep snapped tank to {body.State.ReserveLegsPct}");
        Assert.True(Num(body.State.WalkedHoursSinceSleep) > 9.9,
            $"1s sleep wiped walked hours to {body.State.WalkedHoursSinceSleep}");

        // Eight hours of sleep refills the tank to ceiling and clears walked hours.
        for (int i = 0; i < 8 * 60; i++)
            body.Perform(new Stand(), sleepCtx, WorldHours.Hours(1.0 / 60.0));
        Assert.True(Num(body.State.ReserveLegsPct) > 99.9);
        Assert.Equal(WorldHours.Zero, body.State.WalkedHoursSinceSleep);
    }

    [Fact]
    public void EimdRepeatedBoutDampingUsesPercentScale()
    {
        var fresh = new Body(new BodyState { EimdPct = EimdPct.Pct(0.0) });
        var damaged = new Body(new BodyState { EimdPct = EimdPct.Pct(50.0) });
        var walk = new Walk(SpeedMps.Mps(Fraction.Of(1.3)), GradePct.Pct(-15.0), LoadKg.Zero);
        var ctx = new SimContext { HourOfDay = HourOfDay.Hours(12.0) };

        fresh.Perform(walk, ctx, WorldHours.Hours(1.0 / 60.0));
        damaged.Perform(walk, ctx, WorldHours.Hours(1.0 / 60.0));

        double freshGain = Num(fresh.State.EimdPct);
        // Decay over 1 min is tiny (~0.05%), so damaged net gain should be ~75% of fresh.
        double damagedGain = Num(damaged.State.EimdPct) - 50.0 * Math.Exp(-(1.0 / 60.0) / 32.0);
        double ratio = damagedGain / freshGain;
        Assert.InRange(ratio, 0.70, 0.80);
    }

    [Fact]
    public void StrengthRecoversInRealFoodModeWhenMealIsOnBoard()
    {
        var body = new Body(new BodyState
        {
            StrengthLevelLegsPct = StrengthPct.Pct(70.0),
            GlycogenStorePct = GlycogenPct.Pct(50.0),
        });
        body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(600.0))));

        var realFoodRest = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            HourOfDay = HourOfDay.Hours(12.0),
        };
        for (int i = 0; i < 60; i++)
            body.Perform(new Stand(), realFoodRest, WorldHours.Hours(1.0 / 60.0));

        Assert.True(Num(body.State.StrengthLevelLegsPct) > 75.0,
            $"Strength failed to recover with food on board: {body.State.StrengthLevelLegsPct}");
    }

    [Fact]
    public void StomachClearsAtRestWithinHoursEvenWhenGlycogenIsPartial()
    {
        var body = new Body(new BodyState
        {
            GlycogenStorePct = GlycogenPct.Pct(50.0),
        });
        body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(600.0))));
        var restCtx = new SimContext
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            HourOfDay = HourOfDay.Hours(12.0),
        };
        for (int i = 0; i < 4 * 60; i++)
            body.Perform(new Stand(), restCtx, WorldHours.Hours(1.0 / 60.0));

        Assert.Equal(EnergyKcal.Zero, body.State.FoodOnBoardKcal);
    }

    [Fact]
    public void WorldDispatchesHeavyPackLocomotionAsMarchDrainingBackStrength()
    {
        var route = new Route(new List<Stretch>
        {
            new(Meter.Create(20_000.0), GradePct.Pct(0.0), "road"),
        });
        var world = new World(route);
        world.SetIntent(new Locomotion(
            SpeedMps.Mps(Fraction.Of(1.4)), 1, LoadKg.Zero,
            LoadKg.From(Kilogram.Create(25.0))));

        for (int i = 0; i < 60; i++)
            world.Advance(Second.Create(60.0));

        Assert.True(Num(world.Body.State.StrengthLevelBackPct) < 99.0,
            $"Heavy pack walk in World did not drain back strength: " +
            $"{world.Body.State.StrengthLevelBackPct}");
    }

    [Fact]
    public void BodyStateSaveIncludesVersionAndRestoresLegacyDictionariesSafely()
    {
        var state = new BodyState
        {
            BodyMassKg = MassKg.From(Kilogram.Create(74.5)),
            GlycogenStorePct = GlycogenPct.Pct(62.0),
            EimdPct = EimdPct.Pct(8.0),
            WalkedHoursSinceSleep = WorldHours.Hours(4.5),
            FoodOnBoardKcal = EnergyKcal.Kcal(Fraction.Of(320.0)),
        };
        var saved = state.ToDictionary();
        Assert.Equal(BodyState.CurrentSaveVersion, saved["SaveVersion"]);

        var restored = BodyState.FromDictionary(saved);
        Assert.Equal(state.BodyMassKg, restored.BodyMassKg);
        Assert.Equal(state.WalkedHoursSinceSleep, restored.WalkedHoursSinceSleep);
        Assert.Equal(state.FoodOnBoardKcal, restored.FoodOnBoardKcal);

        // Legacy dictionary missing optional newer fields restores cleanly to defaults.
        saved.Remove("SaveVersion");
        saved.Remove("BodyMassKg");
        saved.Remove("WalkedHoursSinceSleep");
        saved.Remove("FoodOnBoardKcal");
        var legacy = BodyState.FromDictionary(saved);
        Assert.Equal(Energy.MassKg, legacy.BodyMassKg);
        Assert.Equal(WorldHours.Zero, legacy.WalkedHoursSinceSleep);
        Assert.Equal(EnergyKcal.Zero, legacy.FoodOnBoardKcal);
    }

    [Fact]
    public void LowGlycogenTapersPaceSmoothlyBetween35And20Percent()
    {
        double CreditedAt(double glycogenPct)
        {
            var body = new Body(new BodyState
            {
                GlycogenStorePct = GlycogenPct.Pct(glycogenPct),
            });
            var res = body.Perform(
                new Walk(SpeedMps.Mps(Fraction.Of(2.0)), GradePct.Pct(0.0), LoadKg.Zero),
                new SimContext { HourOfDay = HourOfDay.Hours(12.0) },
                WorldHours.Hours(1.0 / 3600.0));
            return Num(res.CreditedPaceMps);
        }

        double at40 = CreditedAt(40.0);
        double at27_5 = CreditedAt(27.5);
        double at20 = CreditedAt(20.0);

        Assert.InRange(at40, 1.99, 2.01);
        Assert.InRange(at27_5, 1.30, 1.40); // midpoint between 1.0 and 0.35 -> 0.675 * 2.0 = 1.35
        Assert.InRange(at20, 0.69, 0.71);   // 0.35 * 2.0 = 0.70
        Assert.True(at40 > at27_5 && at27_5 > at20);
    }
}
