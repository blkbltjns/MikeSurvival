using MikeSurvival.Model;

namespace MikeSurvival.AgentRun;

/// <summary>A fixed-pace diagnostic: walks the golden route at one steady pace
/// and prints the body's state every half hour without an LLM driver.</summary>
public static class Probe
{
    private const double MaxHorizonDays = 4.0;
    private const double DefaultPackLoadKg = 2.4;

    public static void Run(
        Route route,
        LoadKg? packLoadKg = null,
        FoodFraction? foodFraction = null,
        bool ambientHydration = true)
    {
        var world = new World(route)
        {
            FoodFraction = foodFraction ?? FoodFraction.Full,
            AmbientHydration = ambientHydration,
        };
        LoadKg carriedPack = packLoadKg ?? LoadKg.Kg(DefaultPackLoadKg);
        double wattsToKcalPerHour = 3600.0 / NutritionStore.JoulesPerKcal.ToDisplayDouble();
        WorldSeconds horizonSeconds = WorldSeconds.Seconds(MaxHorizonDays * 24.0 * 3600.0);

        Console.WriteLine(
            "time  | miles | grade | kW   | kcal/h | " +
            "glycogen% | legs% | strength% | damage% | legs");
        world.SetIntent(new Locomotion(
            SpeedMps.Mps(Fraction.Of(4.0 / 3.6)),
            direction: 1,
            LoadKg.Zero,
            carriedPack));

        while (world.State.PositionMeters < route.TotalMeters
               && world.State.ElapsedSeconds < horizonSeconds)
        {
            Meter posBefore = world.State.PositionMeters;
            world.Advance(Second.Seconds(Fraction.Of(1800.0)));
            if (world.LastTick is not { } snap)
                break;

            double kcalPerHour = Program.Num(snap.EffortWatts.W()) * wattsToKcalPerHour;
            double gradePct = Program.Num(route.StretchAt(world.State.PositionMeters)
                .GradePct.Percent());
            BodyStatus status = world.Body.GetStatus();
            Console.WriteLine(FormattableString.Invariant(
                $"{world.HourOfDay.ToClockText(),5} | {Program.MilesOf(world.State.PositionMeters),5:0.0} | {gradePct,+4:0.#}% | {Program.Num(snap.EffortWatts.W()) / 1000.0,4:0.00} | {kcalPerHour,6:0} | {world.Body.State.GlycogenStorePct.Percent(),9:0} | {world.Body.State.ReservePctOf(GroupKind.Legs).Percent(),5:0} | {world.Body.State.StrengthPctOf(GroupKind.Legs).Percent(),9:0} | {world.Body.State.MuscleDamagePct.Percent(),7:0} | {status.LegsFelt}"));

            if (world.RefusalReason.Length > 0)
            {
                Console.WriteLine($"Stopped — body refused: {world.RefusalReason}");
                break;
            }
            if (world.State.PositionMeters <= posBefore)
            {
                Console.WriteLine("Stopped — no forward progress in half-hour step.");
                break;
            }
        }
    }
}
