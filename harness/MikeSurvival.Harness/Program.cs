using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MikeSurvival.Model;

// Plausibility review (design/dev-plan.md): renders golden-day diaries in
// observable terms only — distance, pace, load, food in kcal, sleep, and
// graded capability self-reports — never formulas, constants, or model
// vocabulary. A panel of formula-blind vision-enabled LLM judges reads the
// diaries and rules on realism; verdicts land in
// artifacts/plausibility/verdicts-judge-*.json. The check command merges the
// panel: a day passes only if every judge ruled it plausible; disagreement
// escalates. Every check run appends a timestamped, model-hash-stamped entry
// to verdicts-log.jsonl. Judges only report what seems implausible; the
// implementing agent diagnoses.

const string ArtifactsDirPath = "artifacts/plausibility";

var bodyState = new BodyState();
var worldClock = new WorldClock(6.0);
var diary = new StringBuilder();

RenderHillWalk(bodyState, worldClock, diary);
Reset(bodyState, worldClock, 6.0);
RenderMarchDay(bodyState, worldClock, diary);
Reset(bodyState, worldClock, 6.0);
RenderLoadedClimb(bodyState, worldClock, diary);
Reset(bodyState, worldClock, 6.0);
RenderConsecutiveMarches(bodyState, worldClock, diary);

Directory.CreateDirectory(ArtifactsDirPath);
const string header = """
# Expedition Logs — Plausibility Review

These are day logs from a survival-simulation character. For each day, judge
as a physiologist: could a human do this day — at these weights, on this
food, at these paces, with this recovery? Point out anything implausible
(too fast, too far, too strong, too recovered, too little food, impossible
efforts) and say why it seems implausible.

The "Legs" column is the character's own capability self-report at the
end of each hour.

Output contract — return ONLY a SONJ array, no prose before or after:
[
  {"day": "<day title>", "plausible": true, "implausibleElements": [],
   "notes": "<one paragraph; 'none' if nothing implausible>"}
]

""";
File.WriteAllText(Path.Combine(ArtifactsDirPath, "diaries.md"),
    header + diary.ToString());
Console.WriteLine($"Diaries written to {ArtifactsDirPath}/diaries.md");

if (args.Length > 0 && args[0] == "debug-climb")
{
    var climbState = new BodyState();
    var climbClock = new WorldClock(6.0);
    double DistanceKm = 0.0;
    Console.WriteLine("hour  glycogen  legs  arms  trunk  ceiling  eimd  exhausted  bonked  km");
    void Tick(double TickHours, bool sleeping, double SpeedMps, double GradePct,
        string surface, double LoadKg)
    {
        double HoursRemaining = TickHours;
        while (HoursRemaining > 0.0001)
        {
            double HoursStep = Math.Min(HoursRemaining, 1.0 / 3600.0);
            var inp = new SimInputs
            {
                SpeedMps = sleeping ? 0.0 : SpeedMps,
                GradePct = GradePct,
                Surface = surface,
                LoadKg = LoadKg,
                Sleeping = sleeping,
                TodHours = climbClock.DayHours,
            };
            double ElapsedHours = climbClock.Advance(
                HoursStep * 3600.0 / WorldClock.FactorSleepDilation, sleeping);
            var snap = climbState.Step(inp, ElapsedHours);
            HoursRemaining -= ElapsedHours;
            DistanceKm += snap.SpeedMps * ElapsedHours * 3600.0 / 1000.0;
        }
        Console.WriteLine(
            $"{climbClock.DayHours,5:0.0}  {climbState.GlycogenStorePct,5:0.0}  " +
            $"{climbState.ReserveLegsPct,5:0.0}  {climbState.ReserveArmsPct,5:0.0}  " +
            $"{climbState.ReserveTrunkPct,5:0.0}  " +
            $"{Energy.CeilingPctFor(climbState, MuscleGroup.Legs),5:0.0}  " +
            $"{climbState.EimdPct,5:0.0}  {climbState.Exhausted}  " +
            $"{climbState.GlycogenStorePct <= Energy.BonkFloorPct}  {DistanceKm,6:0.00}");
    }
    for (int hour = 0; hour < 4; hour++) Tick(1.0, false, 0.9, 15.0, "rock", 20.0);   // 06-10
    Tick(1.0, false, 0.0, 0.0, "rock", 20.0);                                          // 10-11 sit
    for (int hour = 0; hour < 2; hour++) Tick(1.0, false, 1.0, -15.0, "rock", 20.0);   // 11-13 descent
    return 0;
}

if (args.Length > 0 && args[0] == "timeline")
{
    RenderMarchTimeline();
    return 0;
}

if (args.Length > 0 && args[0] == "check")
{
    string? RepoRoot = FindRepoRoot();
    if (RepoRoot is null)
    {
        Console.WriteLine(
            "No model sources (src/MikeSurvival.Model/Energy.cs) found from the " +
            "harness location or the working directory — cannot stamp the model hash.");
        return 3;
    }
    string hashModel = ComputeModelHash(RepoRoot);
    var judgeFiles = Directory.GetFiles(ArtifactsDirPath, "verdicts-judge-*.json");
    if (judgeFiles.Length == 0)
    {
        Console.WriteLine("No verdicts-judge-*.json files — the panel has not ruled yet.");
        return 2;
    }
    var judgePanel = new List<(string Judge, List<PanelVerdict> Verdicts)>();
    foreach (var file in judgeFiles.OrderBy(x => x))
    {
        var judge = Path.GetFileNameWithoutExtension(file)["verdicts-".Length..];
        var verdicts = JsonSerializer.Deserialize<List<PanelVerdict>>(
            File.ReadAllText(file),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        judgePanel.Add((judge, verdicts!));
    }

    var verdictDays = judgePanel
        .SelectMany(panel => panel.Verdicts.Select(verdict => verdict.Day))
        .Distinct().ToList();
    var verdictResults = new List<object>();
    int dayFailures = 0;
    foreach (var day in verdictDays)
    {
        var dayRulings = judgePanel
            .Where(panel => panel.Verdicts.Any(verdict => verdict.Day == day))
            .Select(panel => (judge: panel.Judge,
                verdict: panel.Verdicts.First(verdict => verdict.Day == day)))
            .ToList();
        bool anyImplausible = dayRulings.Any(ruling => !ruling.verdict.Plausible);
        bool disagreement = dayRulings
            .Select(ruling => ruling.verdict.Plausible)
            .Distinct().Count() > 1;
        string outcome = anyImplausible ? "implausible"
            : disagreement ? "disagreement"
            : "plausible";
        if (outcome != "plausible") dayFailures++;
        verdictResults.Add(new
        {
            day,
            outcome,
            rulings = dayRulings.Select(ruling => new
            {
                judge = ruling.judge,
                ruling.verdict.Plausible,
                ruling.verdict.Notes,
            }),
        });
        if (anyImplausible)
            Console.WriteLine($"IMPLAUSIBLE: {day} — " +
                string.Join(" | ", dayRulings.Where(ruling => !ruling.verdict.Plausible)
                    .Select(ruling => $"[{ruling.judge}] {ruling.verdict.Notes}")));
        else if (disagreement)
            Console.WriteLine($"DISAGREEMENT: {day} — " +
                string.Join(" | ", dayRulings.Select(ruling =>
                    $"[{ruling.judge}] {(ruling.verdict.Plausible ? "plausible" : "implausible")}")));
    }

    var logEntryJson = JsonSerializer.Serialize(new
    {
        timestamp = DateTime.UtcNow.ToString("o"),
        hashModel,
        verdictResults,
    });
    File.AppendAllText(Path.Combine(ArtifactsDirPath, "verdicts-log.jsonl"),
        logEntryJson + Environment.NewLine);

    Console.WriteLine(dayFailures == 0
        ? $"Check passed — all {verdictDays.Count} day(s) plausible across {judgePanel.Count} judge(s). Logged ({hashModel})."
        : $"Check failed — {dayFailures} day(s) need diagnosis. Logged ({hashModel}).");
    return dayFailures == 0 ? 0 : 1;
}
return 0;

/// <summary>Locates the repository root — the nearest enclosing directory of
/// the harness assembly's own location or of the working directory that holds
/// the model's sources. The harness moves with its build output, so the
/// assembly location is the primary anchor and the working directory the
/// fallback; null when neither finds the sources.</summary>
static string? FindRepoRoot()
{
    foreach (string Start in new[]
    {
        AppContext.BaseDirectory, Directory.GetCurrentDirectory(),
    })
    {
        string? Dir = Start;
        for (int Depth = 0; Depth < 12 && Dir is not null; Depth++)
        {
            if (File.Exists(Path.Combine(
                    Dir, "src", "MikeSurvival.Model", "Energy.cs")))
                return Dir;
            Dir = Path.GetDirectoryName(Dir);
        }
    }
    return null;
}

static string ComputeModelHash(string RepoRoot)
{
    using var hashSha = SHA256.Create();
    var hashBytes = new List<byte>();
    foreach (var file in new[]
    {
        Path.Combine(RepoRoot, "src", "MikeSurvival.Model", "Energy.cs"),
        Path.Combine(RepoRoot, "src", "MikeSurvival.Model", "Clock.cs"),
    })
        hashBytes.AddRange(File.ReadAllBytes(file));
    return Convert.ToHexString(hashSha.ComputeHash(hashBytes.ToArray()))[..12].ToLower();
}

static void Reset(BodyState bodyState, WorldClock worldClock, double Hourstod)
{
    foreach (MuscleGroup Group in BodyState.AllGroups)
    {
        bodyState.ReservePctOf(Group, Energy.MaxCapacityFedPct);
        bodyState.ReserveRefillFastPctOf(Group, 0.0);
        bodyState.ReserveRefillSlowPctOf(Group, 0.0);
        bodyState.StrengthPctOf(Group, Energy.StrengthFreshPct);
        bodyState.SetExhausted(Group, false);
        bodyState.SetCoupling(Group, false, 0.0);
    }
    bodyState.GlycogenStorePct = 100.0;
    bodyState.EimdPct = 0.0;
    worldClock.DayHours = Hourstod;
}

/// <summary>Graded capability self-report, rendered from state. The labels
/// are observable and the thresholds mapping state to labels are rendering
/// choices, not model constants. This reads the reserve and the fuel store,
/// so it is the tiredness half of the report; <see cref="Force"/> is the
/// force half.
///
/// The fuel store and the legs' own reserve are two different states and are
/// named separately. Running out of fuel shuffles the pace to a fixed fraction
/// of it; a drained reserve caps the pace at what the legs' line still
/// supports, which can be a little below the pace asked for. Calling both of
/// those a shuffle would print a walking pace under a shuffling label.</summary>
static string Legs(BodyState bodyState) =>
    bodyState.GlycogenStorePct <= Energy.BonkFloorPct
        ? (bodyState.Exhausted ? "out of fuel and empty — shuffling"
            : "out of fuel — shuffling")
    : bodyState.Exhausted ? "legs empty — pace capped at what they can hold"
    : bodyState.ReservePct >= 75.0 ? "fresh — could run"
    : bodyState.ReservePct >= 45.0 ? "holding pace"
    : "tired — legs heavy";

/// <summary>The force half of the report: what the body can still lift, what
/// its strength refuses, and which parts are failing. Strength loss and reserve
/// tiredness are different states, and the diary has to show both.</summary>
static string Force(BodyState bodyState) => Energy.CapabilityReport(bodyState);

static string Soreness(double EimdPct) =>
    EimdPct > 30 ? "legs badly sore, stiff"
    : EimdPct > 10 ? "legs noticeably sore"
    : EimdPct > 3 ? "mild leg ache"
    : "legs fine";

/// <summary>One rendered hour: aggregated observable facts only. The Legs
/// column is the capability at the END of the hour (what the character can
/// do now); soreness is the symptom afterwards. Distance is that hour's own
/// distance; a day's total is stated in the row that closes the day.</summary>
static void Hour(StringBuilder diary, string timeLabel, string terrain,
    double LoadKg, double DistanceKm, double movingMinutes, string food,
    string legs, string soreness, string note = "")
{
    double paceKmh = movingMinutes > 0
        ? DistanceKm / (movingMinutes / 60.0) : 0.0;
    string distanceText = movingMinutes > 0
        ? $"{DistanceKm:0.00} km" : $"{DistanceKm:0.0} km";
    diary.AppendLine($"| {timeLabel} | {terrain} | {LoadKg:0} kg | " +
                     $"{(movingMinutes > 0 ? $"{paceKmh:0.0} km/h" : "—")} | " +
                     $"{distanceText} " +
                     $"| {food} | {legs}{(note.Length > 0 ? $"; {note}" : "")} |");
}

static double RunMove(BodyState bodyState, WorldClock worldClock,
    double SpeedMps, double GradePct, string surface, double LoadKg,
    double EnergyFrac, int runSeconds, double DemandPct = 0.0,
    (double Legs, double Arms, double Trunk)? DemandPerGroupPct = null)
{
    double DistanceKm = 0.0;
    for (int second = 0; second < runSeconds; second++)
    {
        var inp = new SimInputs
        {
            SpeedMps = SpeedMps,
            GradePct = GradePct,
            Surface = surface,
            LoadKg = LoadKg,
            EnergyFrac = EnergyFrac,
            DemandPct = DemandPct,
            DemandPerGroupPct = DemandPerGroupPct,
        };
        double ElapsedHours = worldClock.Advance(1.0);
        inp.TodHours = worldClock.DayHours;
        var snap = bodyState.Step(inp, ElapsedHours);
        DistanceKm += snap.SpeedMps * ElapsedHours * 3600.0 / 1000.0;
    }
    return DistanceKm;
}

static void RunRest(BodyState bodyState, WorldClock worldClock, int restSeconds,
    double LoadKg, double EnergyFrac = 1.0)
{
    for (int second = 0; second < restSeconds; second++)
    {
        var inp = new SimInputs
        {
            SpeedMps = 0.0,
            LoadKg = LoadKg,
            EnergyFrac = EnergyFrac,
        };
        double ElapsedHours = worldClock.Advance(1.0);
        inp.TodHours = worldClock.DayHours;
        bodyState.Step(inp, ElapsedHours);
    }
}

static double MoveWholeHours(BodyState bodyState, WorldClock worldClock,
    StringBuilder diary, double Hoursstart, double Hoursend, double SpeedMps,
    double GradePct, string surface, double LoadKg, double EnergyFrac = 1.0,
    string food = "—", Func<string>? sorenessFactory = null,
    double DemandPct = 0.0,
    (double Legs, double Arms, double Trunk)? DemandPerGroupPct = null)
{
    // Whole hours only: one simulated hour is one labelled hour, so the day's
    // clock and its rows agree. A fractional block would bill a whole hour and
    // print a shorter span, which reads back as two activities at once.
    if (Math.Abs(Hoursend - Hoursstart) < 0.001
        || Math.Abs((Hoursend - Hoursstart) - Math.Round(Hoursend - Hoursstart)) > 0.001)
        throw new ArgumentException(
            $"MoveWholeHours takes whole hours; got {Hoursstart}-{Hoursend}.");

    double DistanceKm = 0.0;
    for (double hour = Hoursstart; hour < Hoursend - 0.001; hour += 1.0)
    {
        // The hour's own distance, not a running total: the column says
        // Distance and a judge reads pace against it.
        double HourKm = RunMove(bodyState, worldClock, SpeedMps, GradePct,
            surface, LoadKg, EnergyFrac, 3600, DemandPct, DemandPerGroupPct);
        DistanceKm += HourKm;
        // Capability rendered from the end-of-hour state: what the character
        // can do now, not what they could do an hour ago. The Legs column is
        // the reserve reading and the force report follows it, because
        // tiredness and force loss are different states.
        Hour(diary, $"{LabelHours(hour)}–{LabelHours(hour + 1)}", surface,
            LoadKg, HourKm, 60.0, food,
            $"{Legs(bodyState)}; {Force(bodyState)}",
            sorenessFactory?.Invoke() ?? Soreness(bodyState.EimdPct));
    }
    return DistanceKm;
}

static void Sleep(StringBuilder diary, BodyState bodyState,
    WorldClock worldClock, double HoursFrom, double HoursTo, double LoadKg)
{
    var target = (HoursTo - HoursFrom + 24.0) % 24.0;
    double advanced = 0.0;
    while (advanced < target - 0.001)
    {
        var inp = new SimInputs
        {
            SpeedMps = 0.0,
            Sleeping = true,
            LoadKg = LoadKg,
        };
        double ElapsedHours = worldClock.Advance(60.0, sleeping: true);
        inp.TodHours = worldClock.DayHours;
        bodyState.Step(inp, ElapsedHours);
        advanced += ElapsedHours;
    }
    diary.AppendLine($"| {LabelHours(HoursFrom)}–{LabelHours(HoursTo)} | slept | " +
                     $"— | — | — | — | {Soreness(bodyState.EimdPct)} |");
}

static string LabelHours(double hours)
{
    int hour = (int)Math.Floor(hours) % 24;
    int minute = (int)Math.Round((hours - Math.Floor(hours)) * 60.0);
    if (minute == 60) { minute = 0; hour = (hour + 1) % 24; }
    return $"{hour:00}:{minute:00}";
}

// Golden days are modeled on published protocols so scenario realism is not
// the renderer's invention. Sources live here, never in the judge's copy:
// - Hill walk: Ainslie et al. 2002, J Appl Physiol 92:179-187 — measured
//   12 km hill walk, mixed terrain. Pack load not extracted from the paper
//   — 5 kg day pack is a design assumption [D]; meal kcal are declared
//   scenario metadata [D] until the intake system exists.
// - March day: O'Leary et al. 2018, J Sci Med Sport 21:591-595 — 9.7 km
//   loaded march, 15-16 kg, inside 90 min; Blacker et al. 2013, J Hum Kinet
//   37:91-98 — 2 h at 6.5 km/h with 25 kg. Combined into one training day;
//   the two-hour road blocks follow Blacker's protocol.
// - Loaded climb: designer scenario [D].

static void RenderHillWalk(BodyState bodyState, WorldClock worldClock,
    StringBuilder diary)
{
    diary.AppendLine();
    diary.AppendLine("---");
    diary.AppendLine();
    diary.AppendLine("# Day 1 — Hill Walk");
    diary.AppendLine();
    diary.AppendLine("A hill walk on steep mixed terrain, whole hours only — climbing " +
                     "06:00 to 09:00, lunch on the ridge 09:00 to 10:00, back down by " +
                     "12:00, dinner at 18:00. Load: 5 kg day pack. Breakfast 650 kcal at " +
                     "06:00; packed lunch 750 kcal at 09:00; dinner 950 kcal at 18:00. " +
                     "Sleep 22:00–06:00.");
    diary.AppendLine();
    diary.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
    diary.AppendLine("|---|---|---|---|---|---|---|");
    Hour(diary, "06:00", "camp", 5.0, 0.0, 0.0, "breakfast 650 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct));
    double dayKm = 0.0;
    dayKm += MoveWholeHours(bodyState, worldClock, diary, 6, 9, 0.67, 15.0,
        "hill trail", 5.0);
    RunRest(bodyState, worldClock, 3600, 5.0);
    Hour(diary, "09:00–10:00", "ridge", 5.0, 0.0, 0.0, "lunch 750 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct));
    dayKm += MoveWholeHours(bodyState, worldClock, diary, 10, 12, 0.67, -15.0,
        "hill trail", 5.0);
    RunRest(bodyState, worldClock, 21600, 5.0);
    Hour(diary, LabelHours(18), "home", 5.0, 0.0, 0.0, "dinner 950 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct),
        $"{dayKm:0.0} km total for the day");
    RunRest(bodyState, worldClock, 14400, 5.0);
    Sleep(diary, bodyState, worldClock, 22.0, 6.0, 5.0);
}

static void RenderMarchDay(BodyState bodyState, WorldClock worldClock,
    StringBuilder diary)
{
    diary.AppendLine();
    diary.AppendLine("---");
    diary.AppendLine();
    diary.AppendLine("# Day 2 — Loaded March Day");
    diary.AppendLine();
    diary.AppendLine("Training day with two loaded road marches and a water run, whole " +
                     "hours only — first march 06:00 to 08:00, water run 09:00 to 10:00, " +
                     "midday ration 11:00 to 12:00, second march 12:00 to 14:00, dinner at " +
                     "18:00. Morning: a 16 kg pack at 6.5 km/h. Midday: a 20 kg water can in " +
                     "one hand. Afternoon: a 25 kg pack at 6.5 km/h. Breakfast 700 kcal at " +
                     "06:00; midday ration 800 kcal at 11:00; dinner 900 kcal at 18:00. " +
                     "Sleep 22:00–06:00.");
    diary.AppendLine();
    diary.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
    diary.AppendLine("|---|---|---|---|---|---|---|");
    Hour(diary, "06:00", "camp", 16.0, 0.0, 0.0, "breakfast 700 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct));
    double dayKm = 0.0;
    dayKm += MoveWholeHours(bodyState, worldClock, diary, 6, 8, 1.8, 0.0, "road", 16.0,
        DemandPerGroupPct: (Energy.BilledDemandPct(ActKind.LoadedMarch, MuscleGroup.Legs),
            0.0, Energy.BilledDemandPct(ActKind.LoadedCarriage, MuscleGroup.Trunk)));
    RunRest(bodyState, worldClock, 3600, 16.0);
    dayKm += MoveWholeHours(bodyState, worldClock, diary, 9, 10, 1.1, 0.0, "road", 20.0,
        DemandPerGroupPct: (Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs),
            Energy.BilledDemandPct(ActKind.OneHandCarry, MuscleGroup.Arms), 0.0));
    RunRest(bodyState, worldClock, 3600, 20.0);
    Hour(diary, "11:00–12:00", "camp", 20.0, 0.0, 0.0, "midday ration 800 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct));
    dayKm += MoveWholeHours(bodyState, worldClock, diary, 12, 14, 1.8, 0.0, "road", 25.0,
        DemandPerGroupPct: (Energy.BilledDemandPct(ActKind.LoadedMarch, MuscleGroup.Legs),
            0.0, Energy.BilledDemandPct(ActKind.LoadedCarriage, MuscleGroup.Trunk)));
    RunRest(bodyState, worldClock, 14400, 25.0);
    Hour(diary, LabelHours(18), "camp", 25.0, 0.0, 0.0, "dinner 900 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct),
        $"{dayKm:0.0} km total for the day");
    RunRest(bodyState, worldClock, 14400, 25.0);
    Sleep(diary, bodyState, worldClock, 22.0, 6.0, 25.0);
}

static void RenderLoadedClimb(BodyState bodyState, WorldClock worldClock,
    StringBuilder diary)
{
    diary.AppendLine();
    diary.AppendLine("---");
    diary.AppendLine();
    diary.AppendLine("# Day 3 — The Loaded Climb (two days)");
    diary.AppendLine();
    diary.AppendLine("A 20 kg pack over a steep mountain pass at 3.2 km/h, then a two-hour " +
                     "descent into the valley, followed by an easy valley day on sore legs. " +
                     "Whole hours only, 06:00 to 18:00 both days. Breakfast and dinner each " +
                     "day; trail lunch at the summit at 10:00.");
    diary.AppendLine();
    diary.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
    diary.AppendLine("|---|---|---|---|---|---|---|");
    double climbKm = 0.0;
    climbKm += MoveWholeHours(bodyState, worldClock, diary, 6, 10, 0.9, 15.0, "rock", 20.0,
        food: "breakfast 800 kcal at 06:00",
        DemandPerGroupPct: (Energy.BilledDemandPct(ActKind.LoadedMarch, MuscleGroup.Legs),
            0.0, Energy.BilledDemandPct(ActKind.LoadedCarriage, MuscleGroup.Trunk)));
    Hour(diary, LabelHours(10), "summit", 20.0, 0.0, 0.0,
        "trail lunch 700 kcal — 1 h sit", Legs(bodyState),
        Soreness(bodyState.EimdPct));
    RunRest(bodyState, worldClock, 3600, 20.0);
    climbKm += MoveWholeHours(bodyState, worldClock, diary, 11, 12, 1.0, -15.0, "rock", 20.0);
    climbKm += MoveWholeHours(bodyState, worldClock, diary, 12, 13, 1.0, -10.0, "grass", 20.0,
        sorenessFactory: () => Soreness(bodyState.EimdPct));
    RunRest(bodyState, worldClock, 18000, 20.0);
    Hour(diary, LabelHours(18), "camp", 20.0, 0.0, 0.0, "dinner 1000 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct),
        $"{climbKm:0.0} km total for the climb day; camp for the night");
    RunRest(bodyState, worldClock, 14400, 20.0);
    Sleep(diary, bodyState, worldClock, 22.0, 6.0, 20.0);
    diary.AppendLine();
    diary.AppendLine("**Day 2 after the descent** — an easy valley day on sore legs, " +
                     "06:00 to 18:00.");
    diary.AppendLine();
    diary.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
    diary.AppendLine("|---|---|---|---|---|---|---|");
    double valleyKm = 0.0;
    valleyKm += MoveWholeHours(bodyState, worldClock, diary, 6, 8, 1.0, 0.0, "grass", 15.0,
        food: "breakfast 700 kcal",
        sorenessFactory: () => Soreness(bodyState.EimdPct));
    RunRest(bodyState, worldClock, 7200, 15.0);
    Hour(diary, "10:00–11:00", "trail", 15.0, 0.0, 0.0,
        "lunch 600 kcal — 1 h sit", Legs(bodyState),
        Soreness(bodyState.EimdPct));
    valleyKm += MoveWholeHours(bodyState, worldClock, diary, 11, 13, 1.0, 0.0, "grass", 15.0,
        sorenessFactory: () => Soreness(bodyState.EimdPct));
    RunRest(bodyState, worldClock, 18000, 15.0);
    Hour(diary, LabelHours(18), "camp", 15.0, 0.0, 0.0,
        "dinner 900 kcal", Legs(bodyState), Soreness(bodyState.EimdPct),
        $"{valleyKm:0.0} km total — short day, letting the legs recover");
    RunRest(bodyState, worldClock, 14400, 15.0);
    Sleep(diary, bodyState, worldClock, 22.0, 6.0, 15.0);
}

/// <summary>Three consecutive loaded march days on adequate food — modeled on
/// published repeated-day protocols: Vaananen et al. 1997 (Mil Med
/// 162:118-122, 185 km over four days) for the shape of the block, with each
/// day's marching following Blacker et al. 2013 (2 h at 6.5 km/h, 25 kg).
/// Each day also hauls its water: the 20 kg can goes 11:00 to 12:00, the same
/// one-hand carry the training day runs. The question this day set puts to
/// the judge: does the character degrade across consecutive days the way real
/// bodies do?</summary>
static void RenderConsecutiveMarches(BodyState bodyState, WorldClock worldClock,
    StringBuilder diary)
{
    diary.AppendLine();
    diary.AppendLine("---");
    diary.AppendLine();
    diary.AppendLine("# Days 4–6 — Three Consecutive March Days");
    diary.AppendLine();
    diary.AppendLine("Three days in a row of the same prescribed day: a four-hour loaded " +
                     "march with a 16 kg pack, 06:00 to 10:00 each morning, at 6.5 km/h; " +
                     "the midday ration; then an hour hauling the 20 kg water can in one " +
                     "hand, 11:00 to 12:00 at 4 km/h. Adequate field rations each day " +
                     "(breakfast 700 kcal, midday ration 800 kcal, dinner 900 kcal — " +
                     "~2400 kcal/day), eight hours of sleep each night. The day's distance " +
                     "row states what the character actually covered, which is the " +
                     "prescribed distance only while the pace holds.");
    for (int day = 1; day <= 3; day++) MarchDay(bodyState, worldClock, diary, day);
}

/// <summary>One march day of the three, as the diary renders it.</summary>
static void MarchDay(BodyState bodyState, WorldClock worldClock,
    StringBuilder diary, int day)
{
    diary.AppendLine();
    diary.AppendLine($"**March day {day} of 3**");
    diary.AppendLine();
    diary.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
    diary.AppendLine("|---|---|---|---|---|---|---|");
    Hour(diary, "06:00", "camp", 16.0, 0.0, 0.0, "breakfast 700 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct));
    double marchKm = MoveWholeHours(bodyState, worldClock, diary, 6, 10, 1.8, 0.0,
        "road", 16.0,
        DemandPerGroupPct: (Energy.BilledDemandPct(ActKind.LoadedMarch, MuscleGroup.Legs),
            0.0, Energy.BilledDemandPct(ActKind.LoadedCarriage, MuscleGroup.Trunk)));
    Hour(diary, "10:00–11:00", "camp", 16.0, 0.0, 0.0,
        "midday ration 800 kcal", Legs(bodyState),
        Soreness(bodyState.EimdPct));
    RunRest(bodyState, worldClock, 3600, 16.0);
    double waterKm = MoveWholeHours(bodyState, worldClock, diary, 11, 12, 1.1, 0.0,
        "road", 20.0,
        DemandPerGroupPct: (Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs),
            Energy.BilledDemandPct(ActKind.OneHandCarry, MuscleGroup.Arms), 0.0));
    RunRest(bodyState, worldClock, 21600, 20.0);
    Hour(diary, LabelHours(18), "camp", 20.0, 0.0, 0.0, "dinner 900 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct),
        $"march day {day} complete — {marchKm + waterKm:0.0} km day total " +
        $"({marchKm:0.0} km marching)");
    RunRest(bodyState, worldClock, 14400, 20.0);
    Sleep(diary, bodyState, worldClock, 22.0, 6.0, 20.0);
}

/// <summary>Three march days at fifteen-minute resolution: what the body is
/// doing and what state it is in. The model is stepped one world-clock minute
/// at a time and sampled every fifteen, because the fast refill pool closes on a
/// 45-second tau that a fifteen-minute step would walk straight past. The
/// inputs are the march day's own, so the sampled days are the days the diaries
/// hold.</summary>
static void RenderMarchTimeline()
{
    const string TimelineDirPath = "artifacts/timeline";
    Directory.CreateDirectory(TimelineDirPath);
    var bodyState = new BodyState();
    var worldClock = new WorldClock(6.0);
    double ElapsedWorldHours = 0.0;

    var lines = new StringBuilder();
    lines.AppendLine("# Three March Days — Body State Every 15 Minutes");
    lines.AppendLine();
    lines.AppendLine("The same three days the plausibility diaries hold: four moving " +
                     "hours with a 16 kg pack, 06:00 to 10:00 each morning, at 6.5 km/h, " +
                     "then the 20 kg water can hauled one-handed 11:00 to 12:00 at " +
                     "4 km/h. Sampled every 15 minutes from 06:00 through the night to " +
                     "the next 06:00, with the model stepped every world-clock minute between " +
                     "samples.");
    lines.AppendLine();
    lines.AppendLine("Reserves are a percent of that group's own full tank (legs 13 kJ, " +
                     "arms 5 kJ, trunk 2 kJ), so the three are not comparable to each " +
                     "other: one percent of the legs is 130 J and one percent of the " +
                     "trunk is 20 J. Load is the group's share of the work actually " +
                     "performed in watts against its own sustainable line, averaged over " +
                     "the fifteen minutes; a line marked ! means the group was drawing on " +
                     "its tank. The arms and trunk carry weight, not watts, on a march: " +
                     "their shares stay far under their lines, so their tanks never " +
                     "drain.");
    lines.AppendLine();
    lines.AppendLine("While the fuel store is what limits the tanks, every tank sits at " +
                     "the ceiling, so the tank columns repeat the ceiling and the fuel " +
                     "figures behind it. They part company where a group is over its " +
                     "line (a climb) or where damage cuts one group's ceiling and not " +
                     "the others (a descent).");
    lines.AppendLine();
    lines.AppendLine("Capped counts the groups whose pace or act is capped: a group " +
                     "that reached the 2% exhaustion threshold, or one whose held cap " +
                     "the latch armed, which keeps the cap past the 10% recovery until " +
                     "the body next stops. Glycogen at or below 20% is the bonk floor, " +
                     "which shuffles the pace.");
    lines.AppendLine();

    for (int day = 1; day <= 3; day++)
    {
        SampleMarchHours(lines, bodyState, worldClock,
            $"March day {day} of 3 — 06:00 to 22:00",
            fromElapsed: 24.0 * (day - 1), toElapsed: 24.0 * (day - 1) + 16.0,
            asleep: false, ElapsedWorldHours: ref ElapsedWorldHours);
        SampleMarchHours(lines, bodyState, worldClock,
            $"Night after march day {day} of 3 — 22:00 to 06:00, asleep",
            fromElapsed: 24.0 * (day - 1) + 16.0, toElapsed: 24.0 * day,
            asleep: true, ElapsedWorldHours: ref ElapsedWorldHours);
    }

    string timelinePath = Path.Combine(TimelineDirPath, "march-days.md");
    File.WriteAllText(timelinePath, lines.ToString());
    Console.WriteLine($"Timeline written to {timelinePath}");
}

/// <summary>Samples one stretch of a march day every fifteen minutes, stepping
/// the model one world-clock minute at a time. Time is counted from the start of the
/// first day rather than read off the 24-hour clock, so a run that crosses
/// midnight keeps its sample boundaries; the 24-hour clock labels a row and
/// decides whether the four moving hours are on.
///
/// Each row carries what the body is being asked for as well as what state it
/// is in. The load columns are the average watts the group's share of the work
/// actually performed came to over the fifteen minutes, against that group's
/// own sustainable line, and the line is what decides whether the tank drains
/// at all. The tanks alone cannot say this: every tank sits at the fuel
/// ceiling while the work is under the group's line, so all three read the
/// same figure as the fuel store.</summary>
static void SampleMarchHours(StringBuilder lines, BodyState bodyState,
    WorldClock worldClock, string title, double fromElapsed, double toElapsed,
    bool asleep, ref double ElapsedWorldHours)
{
    WriteTimelineHeader(lines, title);
    const double SampleHours = 0.25;
    int SampleCount = (int)Math.Round((toElapsed - fromElapsed) / SampleHours);
    for (int sample = 0; sample <= SampleCount; sample++)
    {
        double TargetElapsed = fromElapsed + sample * SampleHours;
        var WattsSum = new double[3];
        double SpeedSumMps = 0.0;
        double Steps = 0.0;
        while (ElapsedWorldHours < TargetElapsed - 0.0001)
        {
            double StepMinutes = Math.Min(
                (TargetElapsed - ElapsedWorldHours) * 60.0, 1.0);
            double TodHours = worldClock.DayHours;
            bool Marching = !asleep && TodHours >= 6.0 && TodHours < 10.0;
            bool Carrying = !asleep && TodHours >= 11.0 && TodHours < 12.0;
            var inp = MarchInputs(asleep, Marching, Carrying, TodHours);
            // Awake, a world-clock minute is a real minute; asleep, the world
            // clock runs twenty times faster, so a world-clock minute is three
            // real seconds. The step is always one world-clock minute.
            double RealSeconds = StepMinutes * 60.0
                / (asleep ? WorldClock.FactorSleepDilation : 1.0);
            worldClock.Advance(RealSeconds, asleep);
            var snap = bodyState.Step(inp, StepMinutes / 60.0);
            // The load columns carry what the body actually did this step —
            // the effort at the pace the caps left it — not the pace asked
            // for, which a capped march never walks.
            if (Marching || Carrying)
            {
                double[] GroupWatts = Energy.WattsPerGroup(snap.EffortWatts,
                    ActClass.Locomotion);
                for (int i = 0; i < 3; i++) WattsSum[i] += GroupWatts[i];
            }
            SpeedSumMps += snap.SpeedMps;
            Steps += 1.0;
            ElapsedWorldHours += StepMinutes / 60.0;
            ElapsedWorldHours = Math.Round(ElapsedWorldHours, 6);
        }

        bool IsMarching = !asleep
            && worldClock.DayHours >= 6.0 && worldClock.DayHours < 10.0;
        bool IsCarrying = !asleep
            && worldClock.DayHours >= 11.0 && worldClock.DayHours < 12.0;
        // The instant a block opens, no step has run yet, so the averages have
        // no samples: report the demand the opening moment is under instead.
        bool Sampled = Steps > 0.0;
        double[] Watts = Sampled
            ? new[] { WattsSum[0] / Steps, WattsSum[1] / Steps, WattsSum[2] / Steps }
            : GroupWattsFor(bodyState, asleep, IsMarching, IsCarrying,
                worldClock.DayHours);
        double SpeedKmh = Sampled
            ? SpeedSumMps / Steps * 3.6
            : IsMarching ? 1.8 * 3.6 : IsCarrying ? 1.1 * 3.6 : 0.0;
        int flags = 0;
        for (int i = 0; i < 3; i++)
            if (bodyState.ExhaustedOf((MuscleGroup)i)
                || bodyState.PaceCapHeldOf((MuscleGroup)i)) flags++;
        string doing = asleep ? "asleep"
            : IsMarching ? "marching"
            : IsCarrying ? "carrying"
            : "camp";
        lines.AppendLine($"| {LabelHours(worldClock.DayHours)} | {doing} | " +
                         $"{SpeedKmh:0.0} | " +
                         $"{bodyState.GlycogenStorePct:0.0} | " +
                         $"{Energy.CeilingPctFor(bodyState, MuscleGroup.Legs):0.0} | " +
                         $"{bodyState.EimdPct:0.0} | " +
                         $"{bodyState.ReserveLegsPct:0.0} | " +
                         $"{WattsAgainstLine(Watts[0], MuscleGroup.Legs)} | " +
                         $"{bodyState.ReserveArmsPct:0.0} | " +
                         $"{WattsAgainstLine(Watts[1], MuscleGroup.Arms)} | " +
                         $"{bodyState.ReserveTrunkPct:0.0} | " +
                         $"{WattsAgainstLine(Watts[2], MuscleGroup.Trunk)} | " +
                         $"{bodyState.StrengthLegsPct:0.0} | " +
                         $"{(flags > 0 ? flags.ToString() : "—")} |");
    }
}

/// <summary>The watts each group's share of the work came to over one step, in
/// the same terms the drain test uses: the group's share of the effort that the
/// metabolic cost of the movement implies. Zero when the body is not moving.</summary>
static double[] GroupWattsFor(BodyState bodyState, bool asleep, bool marching,
    bool carrying, double todHours)
{
    if (asleep || (!marching && !carrying)) return new double[3];
    double SpeedMps = marching ? 1.8 : 1.1;
    double LoadKg = marching ? 16.0 : 20.0;
    double EffortWatts = Energy.LocomotionWatts(Energy.MassKg, LoadKg, SpeedMps,
        0.0, 1.0, bodyState.EimdPct, 1.0);
    return Energy.WattsPerGroup(EffortWatts, ActClass.Locomotion);
}

/// <summary>A group's load as its watts against its own sustainable line, with
/// the line marked when the group is drawing on its tank.</summary>
static string WattsAgainstLine(double Watts, MuscleGroup Group)
{
    double LineWatts = Energy.GroupLineWatts[Group];
    string Mark = Watts > LineWatts ? "!" : "";
    return $"{Watts:0}/{LineWatts:0}{Mark}";
}

/// <summary>The march day's inputs at one moment: the 16 kg road march through
/// the four moving hours, the 20 kg water can carried one-handed from 11:00 to
/// 12:00, and standing camp otherwise. The force demands are the ones the
/// diary bills, so strength moves here exactly as it moves there.</summary>
static SimInputs MarchInputs(bool asleep, bool marching, bool carrying,
    double todHours) => new()
{
    SpeedMps = marching ? 1.8 : carrying ? 1.1 : 0.0,
    Surface = "road",
    LoadKg = marching ? 16.0 : carrying ? 20.0 : 16.0,
    Sleeping = asleep,
    TodHours = todHours,
    DemandPerGroupPct = marching
        ? (Energy.BilledDemandPct(ActKind.LoadedMarch, MuscleGroup.Legs),
            0.0,
            Energy.BilledDemandPct(ActKind.LoadedCarriage, MuscleGroup.Trunk))
        : carrying
        ? (Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs),
            Energy.BilledDemandPct(ActKind.OneHandCarry, MuscleGroup.Arms), 0.0)
        : (0.0, 0.0, 0.0),
};

/// <summary>Opens a timeline table: the heading and the column names.</summary>
static void WriteTimelineHeader(StringBuilder lines, string title)
{
    lines.AppendLine();
    lines.AppendLine($"**{title}**");
    lines.AppendLine();
    lines.AppendLine("| Time | Doing | km/h | Glycogen% | Ceiling% | EIMD% | " +
                     "Legs% | Legs load W/line | Arms% | Arms load W/line | " +
                     "Trunk% | Trunk load W/line | Strength% | Capped |");
    lines.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
}

public sealed record PanelVerdict(string Day, bool Plausible,
    List<string> ImplausibleElements, string Notes);
