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

    /// <summary>Scenario 1: Hot 34 °C sunny march with a 10 kg pack and inadequate
    /// plain-water intake, followed by shade rest with electrolyte rehydration.</summary>
    private static void RenderHotDesertMarch(StringBuilder sb)
    {
        var body = new Body();
        body.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(0.55);
        body.State.Clothing.WindproofFrac = Fraction.Of(0.15);
        body.State.Clothing.WaterproofFrac = Fraction.Of(0.05);
        var clock = new WorldClock(HourOfDay.Hours(7.0));

        var hotSun = new EnvironmentState
        {
            AmbientTempC = TempC.C(34.0),
            WindSpeedMps = SpeedMps.Mps(1.5),
            RelativeHumidityFrac = Fraction.Of(0.40),
            SolarRadiationWPerM2 = IrradianceWPerM2.WPerM2(520.0),
        };
        var shade = new EnvironmentState
        {
            AmbientTempC = TempC.C(26.0),
            WindSpeedMps = SpeedMps.Mps(1.2),
            RelativeHumidityFrac = Fraction.Of(0.40),
            SolarRadiationWPerM2 = IrradianceWPerM2.Zero,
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
        RequirePerformed(body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(600.0)))), "07:00 breakfast");
        RequirePerformed(body.Perform(new Drink(VolumeL.L(0.25))), "07:00 water");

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
                RequirePerformed(body.Perform(new Drink(VolumeL.L(0.40))), "08:00 water");
            else if (h == 3)
                RequirePerformed(body.Perform(new Drink(VolumeL.L(0.35))), "10:00 water");

            double km = RunHourWalk(body, clock, desertPacesMps[h], 0.0, "dirt", 10.0, hotSun);
            totalKm += km;
            WriteVitalsRow(sb, 7 + h, 8 + h, "34 °C sun, light kit",
                FormattableString.Invariant($"walk 10 kg ({km:0.00} km)"), intake, body, moving: true);
        }

        // 12:00–14:00: 2 h shade recovery with electrolyte water + meal
        RequirePerformed(body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(600.0)))), "12:00 shade meal");
        RequirePerformed(body.Perform(new Drink(VolumeL.L(0.8), MassKg.Kg(0.0008))), "12:00 electrolyte drink");
        RunHourRest(body, clock, shade, sleeping: false);
        WriteVitalsRow(sb, 12, 13, "26 °C shade", "seated rest",
            "600 kcal meal, 0.8 L electrolyte water (800 mg sodium)", body, moving: false);

        RequirePerformed(body.Perform(new Drink(VolumeL.L(0.6), MassKg.Kg(0.0006))), "13:00 electrolyte drink");
        RunHourRest(body, clock, shade, sleeping: false);
        WriteVitalsRow(sb, 13, 14, "26 °C shade", "seated rest",
            "0.6 L electrolyte water (600 mg sodium)", body, moving: false);

        sb.AppendLine();
        sb.AppendLine(FormattableString.Invariant(
            $"Day 1 total: {totalKm:0.00} km covered; ending weight {body.State.BodyMassKg.Kg().ToDisplayDouble():0.0} kg, water deficit {body.State.Hydration.DehydrationPct.Points().ToDisplayDouble():0.0}% of body weight."));
        sb.AppendLine();
    }

    /// <summary>Scenario 2: Cold afternoon uphill rain soaking trail clothes on
    /// the approach to a backcountry cabin, followed by collapsing wet in the
    /// unheated cabin at dusk (shivering &amp; wake-interrupt), then stripping into
    /// dry spare layers, lighting the stove, and eating hot food to rewarm.</summary>
    private static void RenderColdWetExposure(StringBuilder sb)
    {
        // Constructs a World instance directly to exercise World's shivering sleep-interrupt event path.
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
        body.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(0.95);
        body.State.Clothing.WindproofFrac = Fraction.Of(0.30);
        body.State.Clothing.WaterproofFrac = Fraction.Of(0.15);

        var coldRain = new EnvironmentState
        {
            AmbientTempC = TempC.C(3.0),
            WindSpeedMps = SpeedMps.Mps(7.0),
            RelativeHumidityFrac = Fraction.Of(0.92),
            PrecipitationFrac = Fraction.Of(0.85),
        };
        var draftyCabin = new EnvironmentState
        {
            AmbientTempC = TempC.C(-4.0),
            WindSpeedMps = SpeedMps.Mps(1.5),
            RelativeHumidityFrac = Fraction.Of(0.80),
            PrecipitationFrac = Fraction.Zero,
        };
        var warmedCabin = new EnvironmentState
        {
            AmbientTempC = TempC.C(14.0),
            WindSpeedMps = SpeedMps.Mps(0.3),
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
        sb.AppendLine("0.5 L warm drink (500 mg sodium) to rewarm over two hours.");
        sb.AppendLine();
        OpenVitalsTable(sb);

        RequirePerformed(body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(600.0)))), "14:00 pre-hike meal");
        world.Environment = coldRain;
        double[] rainPacesMps = [1.30, 1.24, 1.18];

        double totalKm = 0.0;
        for (int h = 0; h < 3; h++)
        {
            world.SetIntent(new Locomotion(SpeedMps.Mps(rainPacesMps[h]), 1,
                LoadKg.Zero, LoadKg.Kg(10.0)));
            double beforeMeters = world.State.OdometerMeters.Meters().ToDisplayDouble();
            for (int m = 0; m < 60; m++)
                world.Advance(Second.Create(60.0));
            double km = (world.State.OdometerMeters.Meters().ToDisplayDouble() - beforeMeters) / 1000.0;
            totalKm += km;
            WriteVitalsRow(sb, 14 + h, 15 + h,
                FormattableString.Invariant($"3 °C rain, clothes {body.State.Clothing.WetnessFrac.ToDisplayDouble() * 100:0}% wet"),
                FormattableString.Invariant($"uphill walk 10 kg ({km:0.00} km)"), h == 0 ? "600 kcal meal" : "—",
                body, moving: true);
        }

        // 17:00–18:00: Reached unheated drafty cabin at dusk; collapsed wet at -4 °C before starting stove
        world.Environment = draftyCabin;
        world.SetIntent(new SleepingUntil(HourOfDay.Hours(6.0), LoadKg.Zero));
        WorldSeconds target18h = world.State.ElapsedSeconds + WorldSeconds.Seconds(3600.0);
        WorldSeconds stepEpsilon = WorldSeconds.Seconds(1e-4);
        while (world.State.ElapsedSeconds + world.State.PendingSeconds + stepEpsilon < target18h)
        {
            WorldSeconds remaining = target18h - (world.State.ElapsedSeconds + world.State.PendingSeconds);
            WorldSeconds step = WorldSeconds.Min(WorldSeconds.Seconds(60.0), remaining);
            bool sleepingNow = world.CurrentActivity is SleepingUntil;
            world.Advance(WorldClock.RealSecondsFor(step, sleepingNow));
        }
        bool wokeCold = world.CurrentActivity is not SleepingUntil;
        // Flush any remaining cold-cabin pending time before changing clothes, warming the cabin, and taking food/drink.
        world.SetIntent(new Idling(LoadKg.Zero));
        wokeCold |= world.Events.Any(e =>
            e.What.Contains("woke up shivering", StringComparison.Ordinal)
            || e.What.Contains("woke up dangerously cold", StringComparison.Ordinal));
        string actText = wokeCold
            ? "lay down wet in unheated cabin — woke up shivering hard"
            : "lay down wet in unheated cabin";
        WriteVitalsRow(sb, 17, 18,
            FormattableString.Invariant($"−4 °C drafty cabin, clothes {body.State.Clothing.WetnessFrac.ToDisplayDouble() * 100:0}% wet"),
            actText, "—", body, moving: false);

        // 18:00–20:00: Lit cabin stove (14 °C), changed into dry 2.2 clo spare layers + hot meal & drink
        body.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(2.20);
        body.State.Clothing.WindproofFrac = Fraction.Of(0.80);
        body.State.Clothing.WetnessFrac = Fraction.Zero;
        world.Environment = warmedCabin;
        RequirePerformed(body.Perform(new Eat(EnergyKcal.Kcal(Fraction.Of(800.0)))), "18:00 hot meal");
        RequirePerformed(body.Perform(new Drink(VolumeL.L(0.5), MassKg.Kg(0.0005))), "18:00 warm drink");

        for (int h = 0; h < 2; h++)
        {
            for (int m = 0; m < 60; m++)
                world.Advance(Second.Create(60.0));
            WriteVitalsRow(sb, 18 + h, 19 + h, "14 °C heated cabin, dry 2.2 clo",
                h == 0 ? "lit stove, changed into dry kit" : "resting by stove, warming up",
                h == 0 ? "800 kcal hot meal, 0.5 L warm drink (500 mg sodium)" : "—",
                body, moving: false);
        }

        sb.AppendLine();
        sb.AppendLine(FormattableString.Invariant(
            $"Day 2 total: {totalKm:0.00} km walked uphill in rain; core recovered to {body.State.Thermal.CoreTempC.Celsius().ToDisplayDouble():0.0} °C in heated cabin."));
        sb.AppendLine();
    }

    /// <summary>Scenario 3: 48-hour total fast with adequate water and electrolytes,
    /// moderate daily walking, and overnight sleep.</summary>
    private static void RenderTwoDayFast(StringBuilder sb)
    {
        var body = new Body();
        body.State.Clothing.DryInsulationClo = ThermalInsulationClo.Clo(0.95);
        var clock = new WorldClock(HourOfDay.Hours(6.0));
        var mild = new EnvironmentState
        {
            AmbientTempC = TempC.C(21.0),
            WindSpeedMps = SpeedMps.Mps(0.4),
            RelativeHumidityFrac = Fraction.Of(0.50),
        };

        sb.AppendLine("# Days 3–4 — Two-Day Fast on Water and Salt");
        sb.AppendLine();
        sb.AppendLine("An 80 kg survivor in calm 21 °C mild weather goes 48 hours with zero");
        sb.AppendLine("food, drinking water with modest electrolytes (0.5 L + 300 mg sodium at");
        sb.AppendLine("06:00 and 08:00, then 0.45 L + 300 mg sodium across each camp rest block)");
        sb.AppendLine("to stay hydrated, walking 3 hours each morning unloaded at a moderate");
        sb.AppendLine("foraging pace (easing slightly as fatigue builds), resting around camp,");
        sb.AppendLine("and sleeping overnight.");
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
                string intake = h == 0 || h == 2 ? "0.5 L water + 300 mg sodium" : "—";
                if (h == 0 || h == 2)
                {
                    RequirePerformed(
                        body.Perform(new Drink(VolumeL.L(0.5), MassKg.Kg(0.0003))),
                        FormattableString.Invariant($"Fast Day {day} {6 + h:00}:00 drink"));
                }
                double km = RunHourWalk(body, clock, pacesMps[h], 0.0, "dirt", 0.0, mild);
                dayKm += km;
                WriteVitalsRow(sb, 6 + h, 7 + h, "21 °C mild",
                    FormattableString.Invariant($"walk unloaded ({km:0.00} km)"), intake, body, moving: true);
            }

            // 09:00–22:00: camp rest logged in 3 blocks (4 h, 4 h, 5 h)
            int[] blockHours = [4, 4, 5];
            int cursorHour = 9;
            for (int block = 0; block < 3; block++)
            {
                RequirePerformed(
                    body.Perform(new Drink(VolumeL.L(0.45), MassKg.Kg(0.0003))),
                    FormattableString.Invariant($"Fast Day {day} {cursorHour:00}:00 camp drink"));
                for (int h = 0; h < blockHours[block]; h++)
                    RunHourRest(body, clock, mild, sleeping: false);
                WriteVitalsRow(sb, cursorHour, cursorHour + blockHours[block], "21 °C camp", "camp rest",
                    "0.45 L water + 300 mg sodium", body, moving: false);
                cursorHour += blockHours[block];
            }

            // 22:00–06:00: 8 h overnight rest
            for (int h = 0; h < 8; h++)
                RunHourRest(body, clock, mild, sleeping: true);
            WriteVitalsRow(sb, 22, 6, "21 °C camp", "slept 8 h", "—", body, moving: false);

            double fatKg = body.State.Nutrition.FatMassKg.Kg().ToDisplayDouble();
            double leanKg = body.State.Nutrition.LeanMassKg.Kg().ToDisplayDouble();
            double muscleGlycMaxG = Energy.GlycogenStoreMassG.Grams().ToDisplayDouble();
            double liverGlycMaxG = NutritionStore.LiverGlycogenMaxMassG.Grams().ToDisplayDouble();
            double glycWaterLossKg = ((1.0 - body.State.GlycogenStorePct.Fraction().ToDisplayDouble()) * muscleGlycMaxG
                + (liverGlycMaxG - body.State.Nutrition.LiverGlycogenMassG.Grams().ToDisplayDouble())) * 4.0 / 1000.0;
            double fluidDeficitKg = (body.State.Hydration.NormalBodyWaterLiters - body.State.Hydration.TotalBodyWaterL)
                .Liters().ToDisplayDouble();
            double gutWaterKg = body.State.Hydration.GutWaterL.Liters().ToDisplayDouble();
            string fluidPart = fluidDeficitKg >= 0.0
                ? FormattableString.Invariant($"fluid −{fluidDeficitKg:0.00} kg")
                : FormattableString.Invariant($"fluid +{-fluidDeficitKg:0.00} kg");
            string gutPart = gutWaterKg > 0.005
                ? FormattableString.Invariant($", stomach water +{gutWaterKg:0.00} kg")
                : "";
            sb.AppendLine();
            sb.AppendLine(FormattableString.Invariant(
                $"Fast Day {day} total: {dayKm:0.00} km walked; weight {body.State.BodyMassKg.Kg().ToDisplayDouble():0.0} kg (fat {fatKg:0.00} kg, wet lean tissue {leanKg:0.00} kg, glycogen+bound water −{glycWaterLossKg:0.00} kg, {fluidPart}{gutPart}), liver glycogen {body.State.Nutrition.LiverGlycogenPct.Percent().ToDisplayDouble():0}%."));
            sb.AppendLine();
        }
    }

    private static void RequirePerformed(PerformResult result, string label)
    {
        if (!result.Performed)
            throw new InvalidOperationException(
                $"Scripted vitals intake '{label}' was refused: {result.RefusalReason}");
    }

    private static double RunHourWalk(
        Body body,
        WorldClock clock,
        double speedMps,
        double gradePct,
        string surface,
        double packLoadKg,
        EnvironmentState env)
    {
        var act = new Walk(SpeedMps.Mps(speedMps), GradePct.Pct(gradePct), LoadKg.Kg(packLoadKg));
        return RunHour(body, clock, env, sleeping: false, surface: surface,
            step: (ctx, dt) => body.Perform(act, ctx, dt));
    }

    private static void RunHourRest(Body body, WorldClock clock, EnvironmentState env, bool sleeping)
        => RunHour(body, clock, env, sleeping: sleeping, surface: "grass",
            step: (ctx, dt) => body.Perform(new Stand(), ctx, dt));

    private static double RunHour(
        Body body,
        WorldClock clock,
        EnvironmentState env,
        bool sleeping,
        string surface,
        Func<SimContext, WorldHours, PerformResult> step)
    {
        Second realSecondsPerWorldMinute = WorldClock.RealSecondsFor(WorldSeconds.Seconds(60.0), sleeping);
        double distanceKm = 0.0;
        for (int minute = 0; minute < 60; minute++)
        {
            WorldHours dt = clock.Advance(realSecondsPerWorldMinute, sleeping: sleeping);
            var ctx = new SimContext
            {
                SurfaceName = surface,
                FoodFraction = FoodFraction.Fraction(0.0),
                AmbientHydration = false,
                Environment = env,
                Sleeping = sleeping,
                HourOfDay = clock.HourOfDay,
            };
            PerformResult result = step(ctx, dt);
            if (!result.Performed)
                result = body.Perform(new Stand(), ctx, dt);
            if (result.Performed && result.Tick is { } snap)
                distanceKm += snap.SpeedMps.Mps().ToDisplayDouble()
                    * dt.ToWorldSeconds().Seconds().ToDisplayDouble() / 1000.0;
        }
        return distanceKm;
    }

    private static void OpenVitalsTable(StringBuilder sb)
    {
        sb.AppendLine("| Time | Conditions | Activity | Intake | Vitals | Status |");
        sb.AppendLine("|---|---|---|---|---|---|");
    }

    private static void WriteVitalsRow(
        StringBuilder sb,
        int fromHour,
        int toHour,
        string conditions,
        string activity,
        string intake,
        Body body,
        bool moving)
    {
        BodyState state = body.State;
        BodyStatus status = body.GetStatus();

        double shiveringWatts = state.Thermal.LastShiveringWatts.W().ToDisplayDouble();
        double sweatRateLPerHour = state.Thermal.LastSweatRateLPerHour.LitersPerHour().ToDisplayDouble();
        string sweatOrShiver = shiveringWatts > 10.0
            ? FormattableString.Invariant($"shiver {shiveringWatts:0} W")
            : FormattableString.Invariant($"sweat {sweatRateLPerHour:0.00} L/h");

        string vitals = FormattableString.Invariant(
            $"HR {state.Cardio.HeartRateBpm.PerMin().ToDisplayDouble():0} bpm, breath {state.Cardio.BreathingRateBreathsPerMin.BreathsPerMin().ToDisplayDouble():0}/min, core {state.Thermal.CoreTempC.Celsius().ToDisplayDouble():0.0} °C, {sweatOrShiver}, water −{state.Hydration.DehydrationPct.Points().ToDisplayDouble():0.0}% body wt, sodium {state.Hydration.PlasmaSodiumMmolL.MmolPerL().ToDisplayDouble():0} mmol/L, weight {state.BodyMassKg.Kg().ToDisplayDouble():0.0} kg");

        var felt = new List<string>();
        if (moving) felt.Add(status.LegsFelt);
        if (status.ThermalFelt is not null) felt.Add(status.ThermalFelt);
        if (status.HydrationFelt is not null) felt.Add(status.HydrationFelt);
        if (status.Hunger is not null) felt.Add(status.Hunger);
        if (status.CardioFelt is not null) felt.Add(status.CardioFelt);
        if (felt.Count == 0) felt.Add("normal");

        sb.AppendLine(FormattableString.Invariant(
            $"| {fromHour:00}:00–{toHour:00}:00 | {conditions} | {activity} | {intake} | {vitals} | {string.Join("; ", felt)} |"));
    }
}
