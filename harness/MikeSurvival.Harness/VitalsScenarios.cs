using System.Text;
using MikeSurvival.Model;

namespace MikeSurvival.Harness;

/// <summary>
/// Plausibility-review scenarios exercising the coupled nutrition, thermoregulation,
/// clothing, hydration/sodium, and cardiovascular/breathing subsystems in real
/// survival mode (FoodFraction = 0, AmbientHydration = false).
/// </summary>
public static class VitalsScenarios
{
    public static string RenderAll()
    {
        var sb = new StringBuilder();
        RenderHotDesertMarch(sb);
        RenderColdWetExposure(sb);
        RenderTwoDayFast(sb);
        return sb.ToString();
    }

    /// <summary>Scenario 1: Hot 34 C sunny march with a 10 kg pack and inadequate
    /// plain-water intake, followed by shade rest with electrolyte rehydration.</summary>
    private static void RenderHotDesertMarch(StringBuilder sb)
    {
        var body = new Body();
        body.State.Clothing.DryInsulationClo = Fraction.Of(0.55);
        body.State.Clothing.WindproofFrac = Fraction.Of(0.15);
        body.State.Clothing.WaterproofFrac = Fraction.Of(0.05);
        var clock = new WorldClock(HourOfDay.Hours(7.0));

        var hotSun = new EnvironmentState
        {
            AmbientTempC = TempC.C(34.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(1.5)),
            RelativeHumidityFrac = Fraction.Of(0.40),
            SolarRadiationWPerM2 = Fraction.Of(520.0),
        };
        var shade = new EnvironmentState
        {
            AmbientTempC = TempC.C(26.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(1.2)),
            RelativeHumidityFrac = Fraction.Of(0.40),
            SolarRadiationWPerM2 = Fraction.Zero,
        };

        sb.AppendLine("# Day 1 — Hot Desert March and Dehydration");
        sb.AppendLine();
        sb.AppendLine("An 80 kg hiker in light summer clothes (0.55 clo) eats a 600 kcal");
        sb.AppendLine("breakfast with 0.25 L water at 07:00, then carries a 10 kg pack");
        sb.AppendLine("for five hours across flat dirt road in 34 °C midday sun (40% RH, light");
        sb.AppendLine("1.5 m/s breeze) with limited plain water (0.4 L at 08:00 and 0.35 L at");
        sb.AppendLine("10:00 — 1.0 L total), then stops in 26 °C shade for two hours to drink");
        sb.AppendLine("1.4 L of salted water (1,400 mg sodium) and eat a 600 kcal meal.");
        sb.AppendLine();
        OpenVitalsTable(sb);

        // Pre-walk breakfast + water at 07:00
        body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(600.0))));
        body.Perform(new Drink(VolumeL.L(0.25)));

        double totalKm = 0.0;
        double[] desertPacesMps = [1.38, 1.35, 1.30, 1.24, 1.18];
        for (int h = 0; h < 5; h++)
        {
            string intake = h switch
            {
                0 => "600 kcal breakfast + 0.25 L water (at 07:00)",
                1 => "0.4 L plain water",
                3 => "0.35 L plain water",
                _ => "—",
            };
            if (h == 1)
                body.Perform(new Drink(VolumeL.L(0.40)));
            else if (h == 3)
                body.Perform(new Drink(VolumeL.L(0.35)));

            double km = RunHourWalk(body, clock, desertPacesMps[h], 0.0, "dirt", 10.0, hotSun);
            totalKm += km;
            WriteVitalsRow(sb, 7 + h, 8 + h, "34 °C sun, light kit",
                $"walk 10 kg ({km:0.00} km)", intake, body, moving: true);
        }

        // 12:00–14:00: 2 h shade recovery with electrolyte water + meal
        body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(600.0))));
        body.Perform(new Drink(VolumeL.L(0.8), MassKg.From(Kilogram.Create(0.0008))));
        RunHourRest(body, clock, shade, sleeping: false);
        WriteVitalsRow(sb, 12, 13, "26 °C shade", "seated rest",
            "600 kcal meal, 0.8 L electrolyte water", body, moving: false);

        body.Perform(new Drink(VolumeL.L(0.6), MassKg.From(Kilogram.Create(0.0006))));
        RunHourRest(body, clock, shade, sleeping: false);
        WriteVitalsRow(sb, 13, 14, "26 °C shade", "seated rest",
            "0.6 L electrolyte water", body, moving: false);

        sb.AppendLine();
        sb.AppendLine($"Day 1 total: {totalKm:0.00} km covered; ending weight " +
            $"{body.State.BodyMassKg.Kg().ToDisplayDouble():0.0} kg, water deficit " +
            $"{body.State.Hydration.DehydrationPct.ToDisplayDouble():0.0}% of body weight.");
        sb.AppendLine();
    }

    /// <summary>Scenario 2: Cold afternoon uphill rain soaking trail clothes on
    /// the approach to a backcountry cabin, followed by collapsing wet in the
    /// unheated cabin at dusk (shivering &amp; wake-interrupt), then stripping into
    /// dry spare layers, lighting the stove, and eating hot food to rewarm.</summary>
    private static void RenderColdWetExposure(StringBuilder sb)
    {
        var route = new Route(new List<Stretch>
        {
            new(Meter.Create(20_000.0), GradePct.Pct(2.0), "dirt"),
        });
        var world = new World(route, new BodyState(),
            new WorldState { HourOfDay = HourOfDay.Hours(14.0) },
            new WorldClock(HourOfDay.Hours(14.0)), WorldSeconds.Seconds(60.0))
        {
            FoodFraction = FoodFraction.Fraction(0.0),
            AmbientHydration = false,
        };
        Body body = world.Body;
        body.State.Clothing.DryInsulationClo = Fraction.Of(0.95);
        body.State.Clothing.WindproofFrac = Fraction.Of(0.30);
        body.State.Clothing.WaterproofFrac = Fraction.Of(0.15);

        var coldRain = new EnvironmentState
        {
            AmbientTempC = TempC.C(3.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(7.0)),
            RelativeHumidityFrac = Fraction.Of(0.92),
            PrecipitationFrac = Fraction.Of(0.85),
        };
        var draftyCabin = new EnvironmentState
        {
            AmbientTempC = TempC.C(-4.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(1.5)),
            RelativeHumidityFrac = Fraction.Of(0.80),
            PrecipitationFrac = Fraction.Zero,
        };
        var warmedCabin = new EnvironmentState
        {
            AmbientTempC = TempC.C(14.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(0.3)),
            RelativeHumidityFrac = Fraction.Of(0.50),
            PrecipitationFrac = Fraction.Zero,
        };

        sb.AppendLine("# Day 2 — Cold Rain, Shivering, and Sheltered Rewarming");
        sb.AppendLine();
        sb.AppendLine("An 80 kg hiker in breathable trail clothes (0.95 clo, low rain");
        sb.AppendLine("resistance) hikes uphill (+2% grade) for three afternoon hours");
        sb.AppendLine("(14:00–17:00) through 3 °C driving rain (7 m/s wind) carrying a");
        sb.AppendLine("10 kg pack toward a backcountry cabin, soaking their clothes.");
        sb.AppendLine("Reaching the unheated, drafty cabin at dusk (17:00) chilled and");
        sb.AppendLine("exhausted, they make the mistake of lying down in wet clothes");
        sb.AppendLine("as the temperature drops to −4 °C before starting a fire; they");
        sb.AppendLine("wake up shivering violently, then force themselves up to light");
        sb.AppendLine("the cabin stove (warming it to 14 °C), change into dry spare");
        sb.AppendLine("winter layers (2.2 clo), and take an 800 kcal hot meal and");
        sb.AppendLine("0.5 L warm drink to rewarm over two hours.");
        sb.AppendLine();
        OpenVitalsTable(sb);

        body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(600.0))));
        world.Environment = coldRain;
        double[] rainPacesMps = [1.30, 1.24, 1.18];

        double totalKm = 0.0;
        for (int h = 0; h < 3; h++)
        {
            world.SetIntent(new Locomotion(SpeedMps.Mps(Fraction.Of(rainPacesMps[h])), 1,
                LoadKg.Zero, LoadKg.From(Kilogram.Create(10.0))));
            double beforeM = world.State.OdometerMeters.Meters().ToDisplayDouble();
            for (int m = 0; m < 60; m++)
                world.Advance(Second.Create(60.0));
            double km = (world.State.OdometerMeters.Meters().ToDisplayDouble() - beforeM) / 1000.0;
            totalKm += km;
            WriteVitalsRow(sb, 14 + h, 15 + h,
                $"3 °C rain, clothes {body.State.Clothing.WetnessFrac.ToDisplayDouble() * 100:0}% wet",
                $"uphill walk 10 kg ({km:0.00} km)", h == 0 ? "600 kcal meal" : "—",
                body, moving: true);
        }

        // 17:00–18:00: Reached unheated drafty cabin at dusk; collapsed wet at -4 °C before starting stove
        world.Environment = draftyCabin;
        world.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Zero));
        for (int m = 0; m < 60; m++)
        {
            bool sleepingNow = world.CurrentActivity is SleepingUntil;
            double realSec = sleepingNow ? 60.0 / WorldClock.FactorSleepDilation : 60.0;
            world.Advance(Second.Create(realSec));
        }
        bool woke = world.Events.Any(e => e.What.Contains("woke up shivering"));
        string actText = woke
            ? "lay down wet in unheated cabin — woke up shivering hard"
            : "lay down wet in unheated cabin";
        WriteVitalsRow(sb, 17, 18,
            $"−4 °C drafty cabin, clothes {body.State.Clothing.WetnessFrac.ToDisplayDouble() * 100:0}% wet",
            actText, "—", body, moving: false);

        // 18:00–20:00: Lit cabin stove (14 °C), changed into dry 2.2 clo spare layers + hot meal & drink
        body.State.Clothing.DryInsulationClo = Fraction.Of(2.20);
        body.State.Clothing.WindproofFrac = Fraction.Of(0.80);
        body.State.Clothing.WetnessFrac = Fraction.Zero;
        world.Environment = warmedCabin;
        body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(800.0))));
        body.Perform(new Drink(VolumeL.L(0.5), MassKg.From(Kilogram.Create(0.0005))));
        world.SetIntent(new Idling(LoadKg.Zero));

        for (int h = 0; h < 2; h++)
        {
            for (int m = 0; m < 60; m++)
                world.Advance(Second.Create(60.0));
            WriteVitalsRow(sb, 18 + h, 19 + h, "14 °C heated cabin, dry 2.2 clo",
                h == 0 ? "lit stove, changed into dry kit" : "resting by stove, warming up",
                h == 0 ? "800 kcal hot meal, 0.5 L warm drink" : "—",
                body, moving: false);
        }

        sb.AppendLine();
        sb.AppendLine($"Day 2 total: {totalKm:0.00} km walked uphill in rain; core recovered to " +
            $"{body.State.Thermal.CoreTempC.Celsius().ToDisplayDouble():0.0} °C in heated cabin.");
        sb.AppendLine();
    }

    /// <summary>Scenario 3: 48-hour total fast with adequate water and electrolytes,
    /// moderate daily walking, and overnight sleep.</summary>
    private static void RenderTwoDayFast(StringBuilder sb)
    {
        var body = new Body();
        body.State.Clothing.DryInsulationClo = Fraction.Of(0.95);
        var clock = new WorldClock(HourOfDay.Hours(6.0));
        var mild = new EnvironmentState
        {
            AmbientTempC = TempC.C(21.0),
            WindSpeedMps = SpeedMps.Mps(Fraction.Of(0.4)),
            RelativeHumidityFrac = Fraction.Of(0.50),
        };

        sb.AppendLine("# Days 3–4 — Two-Day Fast on Water and Salt");
        sb.AppendLine();
        sb.AppendLine("An 80 kg survivor in calm 21 °C mild weather goes 48 hours with zero");
        sb.AppendLine("food, drinking water with modest electrolytes (0.5 L + 300 mg Na every");
        sb.AppendLine("3–4 h) to stay hydrated, walking 3 hours each morning unloaded at a");
        sb.AppendLine("moderate foraging pace (easing slightly as fatigue builds), resting");
        sb.AppendLine("around camp, and sleeping overnight.");
        sb.AppendLine();

        for (int day = 1; day <= 2; day++)
        {
            sb.AppendLine($"## Fast Day {day}");
            sb.AppendLine();
            OpenVitalsTable(sb);

            double dayKm = 0.0;
            // 06:00–09:00: 3 h morning unloaded walk (pace eases modestly on Day 2)
            double[] pacesMps = day == 1
                ? [1.26, 1.24, 1.20]
                : [1.16, 1.12, 1.06];
            for (int h = 0; h < 3; h++)
            {
                string intake = h == 0 || h == 2 ? "0.5 L water + 300 mg Na" : "—";
                if (h == 0 || h == 2)
                    body.Perform(new Drink(VolumeL.L(0.5), MassKg.From(Kilogram.Create(0.0003))));
                double km = RunHourWalk(body, clock, pacesMps[h], 0.0, "dirt", 0.0, mild);
                dayKm += km;
                WriteVitalsRow(sb, 6 + h, 7 + h, "21 °C mild",
                    $"walk unloaded ({km:0.00} km)", intake, body, moving: true);
            }

            // 09:00–22:00: camp rest logged in 3 blocks (4 h, 4 h, 5 h)
            int[] blockHours = [4, 4, 5];
            int cursorH = 9;
            for (int block = 0; block < 3; block++)
            {
                body.Perform(new Drink(VolumeL.L(0.45), MassKg.From(Kilogram.Create(0.0003))));
                for (int h = 0; h < blockHours[block]; h++)
                    RunHourRest(body, clock, mild, sleeping: false);
                WriteVitalsRow(sb, cursorH, cursorH + blockHours[block], "21 °C camp", "camp rest",
                    "0.45 L water + 300 mg Na", body, moving: false);
                cursorH += blockHours[block];
            }

            // 22:00–06:00: 8 h overnight rest
            for (int h = 0; h < 8; h++)
                RunHourRest(body, clock, mild, sleeping: true);
            WriteVitalsRow(sb, 22, 6, "21 °C camp", "slept 8 h", "—", body, moving: false);

            double fatKg = body.State.Nutrition.FatMassKg.Kg().ToDisplayDouble();
            double leanKg = body.State.Nutrition.LeanMassKg.Kg().ToDisplayDouble();
            double glycWaterLossKg = ((1.0 - body.State.GlycogenStorePct.Fraction().ToDisplayDouble()) * Energy.GlycogenStoreG
                + (100.0 - body.State.Nutrition.LiverGlycogenG.ToDisplayDouble())) * 4.0 / 1000.0;
            double fluidDeficitKg = body.State.Hydration.DehydrationPct.ToDisplayDouble() / 100.0 * 80.0;
            sb.AppendLine();
            sb.AppendLine($"Fast Day {day} total: {dayKm:0.00} km walked; weight " +
                $"{body.State.BodyMassKg.Kg().ToDisplayDouble():0.0} kg " +
                $"(fat {fatKg:0.00} kg, wet lean tissue {leanKg:0.00} kg, " +
                $"glycogen+bound water −{glycWaterLossKg:0.00} kg, fluid −{fluidDeficitKg:0.00} kg), " +
                $"liver glycogen {body.State.Nutrition.LiverGlycogenPct.ToDisplayDouble():0}%.");
            sb.AppendLine();
        }
    }

    private static double RunHourWalk(Body body, WorldClock clock, double speedMps,
        double gradePct, string surface, double packKg, EnvironmentState env)
    {
        var act = new Walk(
            SpeedMps.Create(Meter.Create(speedMps), Second.Create(1.0)),
            GradePct.Pct(gradePct),
            LoadKg.From(Kilogram.Create(packKg)));
        double km = 0.0;
        for (int m = 0; m < 60; m++)
        {
            WorldHours dt = clock.Advance(Second.Create(60.0), sleeping: false);
            PerformResult res = body.Perform(act, new SimContext
            {
                SurfaceName = surface,
                FoodFraction = FoodFraction.Fraction(0.0),
                AmbientHydration = false,
                Environment = env,
                Sleeping = false,
                HourOfDay = clock.HourOfDay,
            }, dt);
            if (res.Performed && res.Tick is not null)
                km += res.Tick.SpeedMps.Mps().ToDisplayDouble() * 60.0 / 1000.0;
        }
        return km;
    }

    private static void RunHourRest(Body body, WorldClock clock, EnvironmentState env,
        bool sleeping)
    {
        double realSecPerWorldMin = sleeping ? 60.0 / WorldClock.FactorSleepDilation : 60.0;
        for (int m = 0; m < 60; m++)
        {
            WorldHours dt = clock.Advance(Second.Create(realSecPerWorldMin), sleeping: sleeping);
            body.Perform(new Stand(), new SimContext
            {
                SurfaceName = "grass",
                FoodFraction = FoodFraction.Fraction(0.0),
                AmbientHydration = false,
                Environment = env,
                Sleeping = sleeping,
                HourOfDay = clock.HourOfDay,
            }, dt);
        }
    }

    private static void OpenVitalsTable(StringBuilder sb)
    {
        sb.AppendLine("| Time | Conditions | Activity | Intake | Vitals | Status |");
        sb.AppendLine("|---|---|---|---|---|---|");
    }

    private static void WriteVitalsRow(StringBuilder sb, int fromH, int toH,
        string conditions, string activity, string intake, Body body, bool moving)
    {
        BodyState s = body.State;
        BodyStatus status = body.GetStatus();

        string sweatOrShiver = s.Thermal.LastShiveringWatts.W().ToDisplayDouble() > 10.0
            ? $"shiver {s.Thermal.LastShiveringWatts.W().ToDisplayDouble():0} W"
            : $"sweat {s.Thermal.LastSweatRateLPerHour.ToDisplayDouble():0.00} L/h";

        string vitals =
            $"HR {s.Cardio.HeartRateBpm.PerMin().ToDisplayDouble():0} bpm, " +
            $"breath {s.Cardio.BreathingRateBpm.PerMin().ToDisplayDouble():0}/min, " +
            $"core {s.Thermal.CoreTempC.Celsius().ToDisplayDouble():0.0} °C, " +
            $"{sweatOrShiver}, " +
            $"water −{s.Hydration.DehydrationPct.ToDisplayDouble():0.0}% wt, " +
            $"Na {s.Hydration.PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble():0} mmol/L, " +
            $"wt {s.BodyMassKg.Kg().ToDisplayDouble():0.0} kg";

        var felt = new List<string>();
        if (moving) felt.Add(status.LegsFelt);
        if (status.ThermalFelt is not null) felt.Add(status.ThermalFelt);
        if (status.HydrationFelt is not null) felt.Add(status.HydrationFelt);
        if (status.Hunger is not null) felt.Add(status.Hunger);
        if (status.CardioFelt is not null) felt.Add(status.CardioFelt);
        if (felt.Count == 0) felt.Add("normal");

        sb.AppendLine($"| {fromH:00}:00–{toH:00}:00 | {conditions} | {activity} | " +
            $"{intake} | {vitals} | {string.Join("; ", felt)} |");
    }
}
