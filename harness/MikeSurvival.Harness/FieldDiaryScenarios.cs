using System.Text;
using MikeSurvival.Model;

namespace MikeSurvival.Harness;

/// <summary>Renders the four multi-hour golden field diaries (Hill Walk,
/// Loaded March Day, two-day Loaded Climb, and Three Consecutive March Days)
/// in observable plain-English terms.</summary>
public static class FieldDiaryScenarios
{
    private enum MoveAct { Walk, March, Carry }

    private static double Num(Fraction quantity) => quantity.ToDisplayDouble();

    public static string RenderAll()
    {
        var diary = new StringBuilder();
        RenderHillWalk(new Body(), new WorldClock(HourOfDay.Hours(6.0)), diary);
        RenderMarchDay(new Body(), new WorldClock(HourOfDay.Hours(6.0)), diary);
        RenderLoadedClimb(new Body(), new WorldClock(HourOfDay.Hours(6.0)), diary);
        RenderConsecutiveMarches(new Body(), new WorldClock(HourOfDay.Hours(6.0)), diary);
        return diary.ToString();
    }

    /// <summary>The world facts a scenario step hands the body: the surface,
    /// ambient food supply fraction, and current clock hour.</summary>
    private static SimContext ActContext(string surface, FoodFraction foodFraction,
        HourOfDay hourOfDay)
        => new()
        {
            SurfaceName = surface,
            FoodFraction = foodFraction,
            HourOfDay = hourOfDay,
        };

    private static void EnsureClockAligned(WorldClock worldClock, double expectedHour, string caller)
    {
        double actual = Num(worldClock.HourOfDay.Hours());
        double expected = ((expectedHour % 24.0) + 24.0) % 24.0;
        double diff = Math.Abs(actual - expected);
        diff = Math.Min(diff, 24.0 - diff);
        if (diff > 0.01)
            throw new InvalidOperationException(FormattableString.Invariant(
                $"{caller} expected clock at {expected:0.00} h, but worldClock is at {actual:0.00} h."));
    }

    private static (double DistanceKm, int MovingSeconds) RunMove(
        Body body,
        WorldClock worldClock,
        MoveAct actKind,
        double speedMps,
        double gradePct,
        string surface,
        LoadKg packLoadKg,
        FoodFraction foodFraction,
        int runSeconds)
    {
        if (!Energy.Surfaces.ContainsKey(surface))
            throw new ArgumentException($"Unknown surface '{surface}'.", nameof(surface));

        SpeedMps pace = SpeedMps.Mps(speedMps);
        GradePct grade = GradePct.Pct(gradePct);
        return actKind switch
        {
            MoveAct.March => RunActTicks(body, worldClock,
                () => body.RefusalReason(new March(pace, grade, packLoadKg)).Length > 0,
                (ctx, dt) => body.Perform(new March(pace, grade, packLoadKg), ctx, dt),
                surface, foodFraction, runSeconds),
            MoveAct.Carry => RunActTicks(body, worldClock,
                () => body.RefusalReason(new HandCarry(pace, grade, packLoadKg)).Length > 0,
                (ctx, dt) => body.Perform(new HandCarry(pace, grade, packLoadKg), ctx, dt),
                surface, foodFraction, runSeconds),
            _ => RunActTicks(body, worldClock,
                () => body.RefusalReason(new Walk(pace, grade, packLoadKg)).Length > 0,
                (ctx, dt) => body.Perform(new Walk(pace, grade, packLoadKg), ctx, dt),
                surface, foodFraction, runSeconds),
        };
    }

    /// <summary>Steps one simulated second at a time for <paramref name="runSeconds"/>.
    /// Once refused, stops attempting the act and steps <see cref="Stand"/> for the
    /// remainder of the block so world time and rest recovery advance without drift.</summary>
    private static (double DistanceKm, int MovingSeconds) RunActTicks(
        Body body,
        WorldClock worldClock,
        Func<bool> isRefused,
        Func<SimContext, WorldHours, PerformResult> perform,
        string surface,
        FoodFraction foodFraction,
        int runSeconds)
    {
        double distanceKm = 0.0;
        int movingSeconds = 0;
        bool refused = false;
        for (int second = 0; second < runSeconds; second++)
        {
            WorldHours elapsedHours = worldClock.Advance(Second.Create(1.0));
            SimContext ctx = ActContext(surface, foodFraction, worldClock.HourOfDay);
            if (!refused && !isRefused())
            {
                PerformResult result = perform(ctx, elapsedHours);
                if (result.Performed && result.Tick is { } snap)
                {
                    distanceKm += Num(snap.SpeedMps.Mps()) * Num(elapsedHours.Hours()) * 3600.0 / 1000.0;
                    movingSeconds++;
                    continue;
                }
                refused = true;
            }
            body.Perform(new Stand(), ctx, elapsedHours);
        }
        return (distanceKm, movingSeconds);
    }

    private static void RunRest(Body body, WorldClock worldClock, int restSeconds,
        FoodFraction foodFraction)
    {
        for (int second = 0; second < restSeconds; second++)
        {
            WorldHours elapsedHours = worldClock.Advance(Second.Create(1.0));
            body.Perform(new Stand(),
                ActContext("grass", foodFraction, worldClock.HourOfDay), elapsedHours);
        }
    }

    private static double MoveWholeHours(
        Body body,
        WorldClock worldClock,
        StringBuilder diary,
        double fromHour,
        double toHour,
        double speedMps,
        double gradePct,
        string surface,
        double packLoadKg,
        FoodFraction foodFraction,
        MoveAct act = MoveAct.Walk,
        string? terrainLabel = null,
        string? carryItemLabel = null)
    {
        // Whole hours only: one simulated hour is one labeled hour, so the
        // day's clock and its rows agree.
        if (Math.Abs(toHour - fromHour) < 0.001
            || Math.Abs((toHour - fromHour) - Math.Round(toHour - fromHour)) > 0.001)
            throw new ArgumentException(
                $"MoveWholeHours takes whole hours; got {fromHour}-{toHour}.");

        EnsureClockAligned(worldClock, fromHour, nameof(MoveWholeHours));

        double distanceKm = 0.0;
        LoadKg load = LoadKg.Kg(packLoadKg);
        string displayTerrain = terrainLabel ?? surface;

        for (double hour = fromHour; hour < toHour - 0.001; hour += 1.0)
        {
            // The hour's own distance, not a running total.
            var (hourKm, movingSeconds) = RunMove(body, worldClock, act, speedMps, gradePct,
                surface, load, foodFraction, 3600);
            distanceKm += hourKm;

            BodyStatus status = body.GetStatus();
            var notes = new List<string> { status.LegsFelt };
            if (act == MoveAct.Carry)
            {
                if (movingSeconds == 0 || hourKm < 0.05)
                {
                    notes.Clear();
                    string item = carryItemLabel ?? "load";
                    notes.Add($"too fatigued to haul the {item} — forced to set it down and rest");
                }
                else
                {
                    notes.Add(status.ArmsFelt);
                }
            }
            else if (act == MoveAct.March && packLoadKg >= 15.0)
            {
                FeltAnswer backFelt = body.State.DescribeFeltOf(GroupKind.Back);
                if (backFelt.Muscle.Band > 0 || backFelt.Sore.Band > 0)
                    notes.Add(status.BackFelt);
            }

            bool legsSpent = body.State.DescribeFeltOf(GroupKind.Legs).Muscle.Band >= 3;
            bool anyActRefused = BodyFeltTables.ReportedActs.Any(entry => !body.State.CanPerformAct(entry.Act));
            bool showCapability = !body.State.IsOutOfFuel
                && !body.State.Exhausted
                && !legsSpent
                && (act == MoveAct.Carry || anyActRefused);
            if (showCapability)
                notes.Add(body.State.CapabilityReport());

            string timeLabel =
                $"{HourOfDay.Hours(hour).ToClockText()}–{HourOfDay.Hours(hour + 1).ToClockText()}";
            DiaryTable.WriteHourRow(diary, timeLabel, displayTerrain, load,
                hourKm, movingSeconds / 60.0, "—", string.Join("; ", notes));
        }

        return distanceKm;
    }

    private static string RestReport(Body body)
        => PlainWords.LegsReport(body);

    private static void Sleep(
        StringBuilder diary,
        Body body,
        WorldClock worldClock,
        double hoursFrom,
        double hoursTo,
        FoodFraction foodFraction,
        bool hasYesterday,
        bool descentSoreness,
        int marchesCompleted)
    {
        EnsureClockAligned(worldClock, hoursFrom, nameof(Sleep));
        double targetHours = (hoursTo - hoursFrom + 24.0) % 24.0;
        double remainingSeconds = targetHours * 3600.0;
        while (remainingSeconds > 1e-3)
        {
            double stepSeconds = Math.Min(60.0, remainingSeconds);
            Second realSeconds = WorldClock.RealSecondsFor(
                WorldSeconds.Seconds(stepSeconds), sleeping: true);
            WorldHours elapsedHours = worldClock.Advance(realSeconds, sleeping: true);
            body.Perform(new Stand(), new SimContext
            {
                FoodFraction = foodFraction,
                Sleeping = true,
                HourOfDay = worldClock.HourOfDay,
            }, elapsedHours);
            remainingSeconds -= Num(elapsedHours.Hours()) * 3600.0;
        }
        DiaryTable.WriteSleepRow(
            diary,
            HourOfDay.Hours(hoursFrom).ToClockText(),
            HourOfDay.Hours(hoursTo).ToClockText(),
            PlainWords.MorningLine(body.State, hasYesterday, descentSoreness, marchesCompleted));
    }

    // Golden-day sources, kept here and never in the judge's copy:
    // - Hill walk: Ainslie et al. 2002, J Appl Physiol 92:179-187 — measured
    //   12 km hill walk, mixed terrain. Pack load not extracted from the paper
    //   — 5 kg day pack is a design assumption [D]; meal kcal are declared
    //   scenario metadata [D] for ambient-fed diary runs.
    // - March day: O'Leary et al. 2018, J Sci Med Sport 21:591-595 — 9.7 km
    //   loaded march, 15-16 kg, inside 90 min; Blacker et al. 2013, J Hum Kinet
    //   37:91-98 — 2 h at 6.5 km/h with 25 kg. Combined into one training day.
    // - Loaded climb: designer scenario [D].

    private static void RenderHillWalk(Body body, WorldClock worldClock, StringBuilder diary)
    {
        diary.AppendLine();
        diary.AppendLine("---");
        diary.AppendLine();
        diary.AppendLine("# Day 1 — Hill Walk");
        diary.AppendLine();
        diary.AppendLine("A steep 15% hill climb on mixed trail (~1,085 m ascent and descent), whole hours " +
                         "only — climbing 06:00 to 09:00, lunch on the ridge 09:00 to 10:00, " +
                         "back down by 12:00, dinner at 18:00. Load: 5 kg day pack. Breakfast " +
                         "650 kcal at 06:00; packed lunch 750 kcal at 09:00; dinner 950 kcal " +
                         "at 18:00. Sleep 22:00–06:00.");
        // Ambient food availability from stated rations: 2350 kcal against ~3400 -> 0.7. [D]
        FoodFraction foodFraction = FoodFraction.Fraction(0.7);
        diary.AppendLine();
        DiaryTable.OpenTable(diary);
        DiaryTable.WriteHourRow(diary, "06:00", "camp", LoadKg.Kg(5.0), 0.0, 0.0, "breakfast 650 kcal",
            PlainWords.MorningLine(body.State, hasYesterday: false,
                descentSoreness: false, marchesCompleted: 0));
        double dayKm = 0.0;
        dayKm += MoveWholeHours(body, worldClock, diary, 6, 9, 0.67, 15.0,
            "gravel", 5.0, foodFraction, terrainLabel: "hill trail");
        RunRest(body, worldClock, 3600, foodFraction);
        DiaryTable.WriteHourRow(diary, "09:00–10:00", "ridge", LoadKg.Kg(5.0), 0.0, 0.0, "lunch 750 kcal",
            RestReport(body));
        dayKm += MoveWholeHours(body, worldClock, diary, 10, 12, 1.005, -15.0,
            "gravel", 5.0, foodFraction, terrainLabel: "hill trail");
        RunRest(body, worldClock, 21600, foodFraction);
        DiaryTable.WriteHourRow(diary, HourOfDay.Hours(18).ToClockText(), "home",
            LoadKg.Kg(5.0), 0.0, 0.0, "dinner 950 kcal",
            RestReport(body),
            FormattableString.Invariant($"{dayKm:0.0} km total for the day"));
        RunRest(body, worldClock, 14400, foodFraction);
        Sleep(diary, body, worldClock, 22.0, 6.0, foodFraction,
            hasYesterday: true, descentSoreness: true, marchesCompleted: 0);
    }

    private static void RenderMarchDay(Body body, WorldClock worldClock, StringBuilder diary)
    {
        diary.AppendLine();
        diary.AppendLine("---");
        diary.AppendLine();
        diary.AppendLine("# Day 2 — Loaded March Day");
        diary.AppendLine();
        diary.AppendLine("Standalone training day (fresh start, separate from Day 1) with two " +
                         "loaded road marches and a water haul, whole " +
                         "hours only — first march 06:00 to 08:00, water haul 09:00 to 10:00, " +
                         "midday ration 11:00 to 12:00, second march 12:00 to 14:00, dinner at " +
                         "18:00. Morning: a 16 kg pack at 5.0 km/h. Midday: a 15 kg water can " +
                         "hauled with hand switches and brief pauses. Afternoon: a 25 kg pack at " +
                         "4.5 km/h. Breakfast 900 kcal at 06:00; midday ration 1000 kcal at 11:00; " +
                         "dinner 1000 kcal at 18:00. Sleep 22:00–06:00.");
        // Ambient food availability: 2900 kcal of rations against ~4300 kcal demand -> 0.65. [D]
        FoodFraction foodFraction = FoodFraction.Fraction(0.65);
        diary.AppendLine();
        DiaryTable.OpenTable(diary);
        DiaryTable.WriteHourRow(diary, "06:00", "camp", LoadKg.Kg(16.0), 0.0, 0.0, "breakfast 900 kcal",
            PlainWords.MorningLine(body.State, hasYesterday: false,
                descentSoreness: false, marchesCompleted: 0));
        double dayKm = 0.0;
        dayKm += MoveWholeHours(body, worldClock, diary, 6, 8, 1.39, 0.0, "road", 16.0,
            foodFraction, act: MoveAct.March);
        RunRest(body, worldClock, 3600, foodFraction);
        dayKm += MoveWholeHours(body, worldClock, diary, 9, 10, 0.70, 0.0, "road", 15.0,
            foodFraction, act: MoveAct.Carry, carryItemLabel: "water can");
        RunRest(body, worldClock, 3600, foodFraction);
        RunRest(body, worldClock, 3600, foodFraction);
        DiaryTable.WriteHourRow(diary, "11:00–12:00", "camp", LoadKg.Kg(15.0), 0.0, 0.0,
            "midday ration 1000 kcal", RestReport(body));
        dayKm += MoveWholeHours(body, worldClock, diary, 12, 14, 1.25, 0.0, "road", 25.0,
            foodFraction, act: MoveAct.March);
        RunRest(body, worldClock, 14400, foodFraction);
        DiaryTable.WriteHourRow(diary, HourOfDay.Hours(18).ToClockText(), "camp",
            LoadKg.Kg(25.0), 0.0, 0.0, "dinner 1000 kcal",
            RestReport(body),
            FormattableString.Invariant($"{dayKm:0.0} km total for the day"));
        RunRest(body, worldClock, 14400, foodFraction);
        Sleep(diary, body, worldClock, 22.0, 6.0, foodFraction,
            hasYesterday: true, descentSoreness: false, marchesCompleted: 0);
    }

    private static void RenderLoadedClimb(Body body, WorldClock worldClock, StringBuilder diary)
    {
        diary.AppendLine();
        diary.AppendLine("---");
        diary.AppendLine();
        diary.AppendLine("# Day 3 — The Loaded Climb (two days)");
        diary.AppendLine();
        diary.AppendLine("A 20 kg pack over a steep mountain pass, then a two-hour " +
                         "descent into the valley, followed by a second day in the valley. " +
                         "Whole hours only: 06:00 to 18:00 on the climb day, and 08:00 to 18:00 " +
                         "on the valley day after a slow morning in camp. Breakfast and dinner " +
                         "each day; trail lunch at the summit 10:00–11:00.");
        diary.AppendLine();
        // Ambient food availability: climb day 2500/4500 -> 0.55; valley day 2200/3300 -> 0.65. [D]
        FoodFraction climbFraction = FoodFraction.Fraction(0.55);
        FoodFraction valleyFraction = FoodFraction.Fraction(0.65);
        DiaryTable.OpenTable(diary);
        DiaryTable.WriteHourRow(diary, "06:00", "camp", LoadKg.Kg(20.0), 0.0, 0.0, "breakfast 800 kcal",
            PlainWords.MorningLine(body.State, hasYesterday: false,
                descentSoreness: false, marchesCompleted: 0));
        double climbKm = 0.0;
        climbKm += MoveWholeHours(body, worldClock, diary, 6, 10, 0.55, 15.0, "rock", 20.0,
            climbFraction, act: MoveAct.March);
        RunRest(body, worldClock, 3600, climbFraction);
        DiaryTable.WriteHourRow(diary, "10:00–11:00", "summit", LoadKg.Kg(20.0), 0.0, 0.0,
            "trail lunch 700 kcal — 1 h sit", RestReport(body));
        climbKm += MoveWholeHours(body, worldClock, diary, 11, 12, 0.65, -15.0, "rock", 20.0,
            climbFraction);
        climbKm += MoveWholeHours(body, worldClock, diary, 12, 13, 0.75, -10.0, "grass", 20.0,
            climbFraction);
        RunRest(body, worldClock, 18000, climbFraction);
        DiaryTable.WriteHourRow(diary, HourOfDay.Hours(18).ToClockText(), "camp",
            LoadKg.Kg(20.0), 0.0, 0.0, "dinner 1000 kcal",
            RestReport(body),
            FormattableString.Invariant($"{climbKm:0.0} km total for the climb day; camp for the night"));
        RunRest(body, worldClock, 14400, climbFraction);
        Sleep(diary, body, worldClock, 22.0, 6.0, climbFraction,
            hasYesterday: true, descentSoreness: true, marchesCompleted: 0);

        diary.AppendLine();
        diary.AppendLine("**Day 2 after the descent** — a second day in the valley, " +
                         "08:00 to 18:00 (after two hours resting in camp from 06:00).");
        diary.AppendLine();
        DiaryTable.OpenTable(diary);
        RunRest(body, worldClock, 7200, valleyFraction);
        DiaryTable.WriteHourRow(diary, "08:00", "camp", LoadKg.Kg(15.0), 0.0, 0.0,
            "breakfast 700 kcal", PlainWords.LegsReport(body));
        double valleyKm = 0.0;
        valleyKm += MoveWholeHours(body, worldClock, diary, 8, 10, 1.0, 0.0, "grass", 15.0,
            valleyFraction);
        RunRest(body, worldClock, 3600, valleyFraction);
        DiaryTable.WriteHourRow(diary, "10:00–11:00", "trail", LoadKg.Kg(15.0), 0.0, 0.0,
            "lunch 600 kcal — 1 h sit", RestReport(body));
        valleyKm += MoveWholeHours(body, worldClock, diary, 11, 13, 1.0, 0.0, "grass", 15.0,
            valleyFraction);
        RunRest(body, worldClock, 18000, valleyFraction);
        DiaryTable.WriteHourRow(diary, HourOfDay.Hours(18).ToClockText(), "camp",
            LoadKg.Kg(15.0), 0.0, 0.0, "dinner 900 kcal",
            RestReport(body),
            FormattableString.Invariant($"{valleyKm:0.0} km total — valley day complete"));
        RunRest(body, worldClock, 14400, valleyFraction);
        Sleep(diary, body, worldClock, 22.0, 6.0, valleyFraction,
            hasYesterday: true, descentSoreness: false, marchesCompleted: 0);
    }

    /// <summary>Three consecutive loaded march days under partial feeding
    /// (FoodFraction = 0.65): 4 h morning road march with a 16 kg pack at
    /// 5.0 km/h (06:00–10:00), 1 h midday ration rest (10:00–11:00), and 1 h
    /// one-hand 20 kg water-can haul (11:00–12:00), followed by afternoon/evening
    /// rest and 8 h overnight sleep. Block cadence follows Vaananen et al. 1997
    /// (Mil Med 162:118-122).</summary>
    private static void RenderConsecutiveMarches(Body body, WorldClock worldClock, StringBuilder diary)
    {
        diary.AppendLine();
        diary.AppendLine("---");
        diary.AppendLine();
        diary.AppendLine("# Days 4–6 — Three Consecutive March Days");
        diary.AppendLine();
        diary.AppendLine("Three days in a row of the same day: a four-hour loaded march " +
                         "with a 16 kg pack at 5.0 km/h, 06:00 to 10:00 each morning; the midday " +
                         "ration; then an hour hauling a 20 kg water can (switching hands and " +
                         "pausing as needed), 11:00 to 12:00. Food each day: breakfast 800 kcal, " +
                         "midday ration 900 kcal, dinner 1000 kcal. Sleep eight hours each night. " +
                         "Each day's distance row is what the character actually covered.");
        for (int day = 1; day <= 3; day++)
            RenderOneMarchDay(body, worldClock, diary, day);
    }

    /// <summary>One march day of the three, as the diary renders it.</summary>
    private static void RenderOneMarchDay(Body body, WorldClock worldClock, StringBuilder diary, int day)
    {
        // Ambient food availability: 2700 kcal of rations against ~4000 kcal demand -> 0.65.
        // Partial feeding is the march block's design intent. [D]
        FoodFraction foodFraction = FoodFraction.Fraction(0.65);
        diary.AppendLine();
        diary.AppendLine($"**March day {day} of 3**");
        diary.AppendLine();
        DiaryTable.OpenTable(diary);
        DiaryTable.WriteHourRow(diary, "06:00", "camp", LoadKg.Kg(16.0), 0.0, 0.0, "breakfast 800 kcal",
            PlainWords.MorningLine(body.State, hasYesterday: day > 1,
                descentSoreness: false, marchesCompleted: day - 1));
        double marchKm = MoveWholeHours(body, worldClock, diary, 6, 10, 1.39, 0.0,
            "road", 16.0, foodFraction, act: MoveAct.March);
        RunRest(body, worldClock, 3600, foodFraction);
        DiaryTable.WriteHourRow(diary, "10:00–11:00", "camp", LoadKg.Kg(16.0), 0.0, 0.0,
            "midday ration 900 kcal", RestReport(body));
        double waterKm = MoveWholeHours(body, worldClock, diary, 11, 12, 0.56, 0.0,
            "road", 20.0, foodFraction, act: MoveAct.Carry, carryItemLabel: "water can");
        RunRest(body, worldClock, 21600, foodFraction);
        DiaryTable.WriteHourRow(diary, HourOfDay.Hours(18).ToClockText(), "camp",
            LoadKg.Kg(20.0), 0.0, 0.0, "dinner 1000 kcal",
            RestReport(body),
            FormattableString.Invariant(
                $"march day {day} complete — {marchKm + waterKm:0.0} km day total ({marchKm:0.0} km marching)"));
        RunRest(body, worldClock, 14400, foodFraction);
        Sleep(diary, body, worldClock, 22.0, 6.0, foodFraction,
            hasYesterday: true, descentSoreness: false, marchesCompleted: day);
    }
}
