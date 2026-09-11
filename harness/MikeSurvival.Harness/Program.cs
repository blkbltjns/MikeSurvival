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
    void Tick(double Hoursgame, bool sleeping, double SpeedMps, double Pctgrade,
        string surface, double Kgload)
    {
        double HoursremainingGame = Hoursgame;
        while (HoursremainingGame > 0.0001)
        {
            double HoursstepGame = Math.Min(HoursremainingGame, 1.0 / 3600.0);
            var inp = new SimInputs
            {
                SpeedMps = sleeping ? 0.0 : SpeedMps,
                GradePct = Pctgrade,
                Surface = surface,
                LoadKg = Kgload,
                Sleeping = sleeping,
            };
            double ElapsedHours = climbClock.Advance(
                HoursstepGame * 3600.0 / WorldClock.FactorSleepDilation, sleeping);
            inp.TodHours = climbClock.DayHours;
            var snap = climbState.Step(inp, ElapsedHours);
            HoursremainingGame -= ElapsedHours;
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
    for (int hour = 0; hour < 3; hour++) Tick(1.0, false, 1.0, -15.0, "rock", 20.0);   // 11-14
    for (int hour = 0; hour < 4; hour++) Tick(1.0, false, 1.0, 0.0, "grass", 20.0);    // 14-18
    Tick(4.0, false, 0.0, 0.0, "grass", 20.0);                                         // 18-22 camp
    Tick(8.0, true, 0.0, 0.0, "grass", 20.0);                                          // sleep
    for (int hour = 0; hour < 10; hour++) Tick(1.0, false, 1.1, 0.0, "grass", 15.0);   // day 2
    return 0;
}

if (args.Length > 0 && args[0] == "check")
{
    string hashModel = ComputeModelHash();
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

static string ComputeModelHash()
{
    using var hashSha = SHA256.Create();
    var hashBytes = new List<byte>();
    foreach (var file in new[]
    {
        "src/MikeSurvival.Model/Energy.cs",
        "src/MikeSurvival.Model/Clock.cs",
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
/// are observable ("could run" / "holding pace" / "legs heavy" / "only
/// shuffling"); the thresholds mapping state to labels are rendering
/// choices, not model constants. This reads the reserve, so it is the
/// tiredness half of the report; <see cref="Force"/> is the force half.</summary>
static string Legs(BodyState bodyState) =>
    bodyState.GlycogenStorePct <= Energy.BonkFloorPct
        ? "legs empty — only shuffling"
    : bodyState.Exhausted ? "only shuffling"
    : bodyState.ReservePct >= 75.0 ? "fresh — could run"
    : bodyState.ReservePct >= 45.0 ? "holding pace"
    : "tired — legs heavy";

/// <summary>The force half of the report: what the body can still lift, what
/// its strength refuses, and which parts are failing. Strength loss and reserve
/// tiredness are different states, and the diary has to show both.</summary>
static string Force(BodyState bodyState) => Energy.CapabilityReport(bodyState);

static string Soreness(double Pcteimd) =>
    Pcteimd > 30 ? "legs badly sore, stiff"
    : Pcteimd > 10 ? "legs noticeably sore"
    : Pcteimd > 3 ? "mild leg ache"
    : "legs fine";

/// <summary>One rendered hour: aggregated observable facts only. The Legs
/// column is the capability at the END of the hour (what the character can
/// do now); soreness is the symptom afterwards.</summary>
static void Hour(StringBuilder diary, string timeLabel, string terrain,
    double Kgload, double DistanceKm, double movingMinutes, string food,
    string legs, string soreness, string note = "")
{
    double paceKmh = movingMinutes > 0
        ? DistanceKm / (movingMinutes / 60.0) : 0.0;
    diary.AppendLine($"| {timeLabel} | {terrain} | {Kgload:0} kg | " +
                     $"{(movingMinutes > 0 ? $"{paceKmh:0.0} km/h" : "—")} | " +
                     $"{DistanceKm:0.00} km " +
                     $"| {food} | {legs}{(note.Length > 0 ? $"; {note}" : "")} |");
}

/// <summary>One rendered hour with the force report appended, for the days
/// where the body's strength is what the judges are being asked about.</summary>
static void HourWithForce(StringBuilder diary, string timeLabel, string terrain,
    double Kgload, double DistanceKm, double movingMinutes, string food,
    string legs, string soreness, BodyState bodyState, string note = "")
{
    double paceKmh = movingMinutes > 0
        ? DistanceKm / (movingMinutes / 60.0) : 0.0;
    diary.AppendLine($"| {timeLabel} | {terrain} | {Kgload:0} kg | " +
                     $"{(movingMinutes > 0 ? $"{paceKmh:0.0} km/h" : "—")} | " +
                     $"{DistanceKm:0.00} km " +
                     $"| {food} | {legs}; {Force(bodyState)}" +
                     $"{(note.Length > 0 ? $"; {note}" : "")} |");
}

static double RunMove(BodyState bodyState, WorldClock worldClock,
    double SpeedMps, double Pctgrade, string surface, double Kgload,
    double fracEnergy, int runSeconds, double DemandPct = 0.0,
    (double Legs, double Arms, double Trunk)? DemandPerGroupPct = null)
{
    double DistanceKm = 0.0;
    for (int second = 0; second < runSeconds; second++)
    {
        var inp = new SimInputs
        {
            SpeedMps = SpeedMps,
            GradePct = Pctgrade,
            Surface = surface,
            LoadKg = Kgload,
            EnergyFrac = fracEnergy,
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
    double Kgload, double fracEnergy = 1.0)
{
    for (int second = 0; second < restSeconds; second++)
    {
        var inp = new SimInputs
        {
            SpeedMps = 0.0,
            LoadKg = Kgload,
            EnergyFrac = fracEnergy,
        };
        double ElapsedHours = worldClock.Advance(1.0);
        inp.TodHours = worldClock.DayHours;
        bodyState.Step(inp, ElapsedHours);
    }
}

static void MoveHours(BodyState bodyState, WorldClock worldClock,
    StringBuilder diary, double Hoursstart, double Hoursend, double SpeedMps,
    double Pctgrade, string surface, double Kgload, double fracEnergy = 1.0,
    string food = "—", Func<string>? sorenessFactory = null,
    double DemandPct = 0.0,
    (double Legs, double Arms, double Trunk)? DemandPerGroupPct = null)
{
    for (double hour = Hoursstart; hour < Hoursend; hour += 1.0)
    {
        double DistanceKm = RunMove(bodyState, worldClock, SpeedMps, Pctgrade,
            surface, Kgload, fracEnergy, 3600, DemandPct, DemandPerGroupPct);
        // Capability rendered from the end-of-hour state: what the character
        // can do now, not what they could do an hour ago. The Legs column is
        // the reserve reading and the force report follows it, because
        // tiredness and force loss are different states.
        Hour(diary, $"{LabelHours(hour)}–{LabelHours(hour + 1)}", surface,
            Kgload, DistanceKm, 60.0, food,
            $"{Legs(bodyState)}; {Force(bodyState)}",
            sorenessFactory?.Invoke() ?? Soreness(bodyState.EimdPct));
    }
}

static void Sleep(StringBuilder diary, BodyState bodyState,
    WorldClock worldClock, double Hoursfrom, double Hoursto, double Kgload)
{
    var target = (Hoursto - Hoursfrom + 24.0) % 24.0;
    double advanced = 0.0;
    while (advanced < target - 0.001)
    {
        var inp = new SimInputs
        {
            SpeedMps = 0.0,
            Sleeping = true,
            LoadKg = Kgload,
        };
        double ElapsedHours = worldClock.Advance(60.0, sleeping: true);
        inp.TodHours = worldClock.DayHours;
        bodyState.Step(inp, ElapsedHours);
        advanced += ElapsedHours;
    }
    diary.AppendLine($"| {LabelHours(Hoursfrom)}–{LabelHours(Hoursto)} | slept | " +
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
    diary.AppendLine("12 km hill walk on steep mixed terrain (pace ~2.4 km/h on the " +
                     "climbs), moving time ~5 h with breaks — out 06:15, back by 11:45. " +
                     "Load: 5 kg day pack. Breakfast 650 kcal at 06:00; packed lunch 750 kcal " +
                     "at 09:15; dinner 950 kcal at 18:00. Sleep 22:00–06:00.");
    diary.AppendLine();
    diary.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
    diary.AppendLine("|---|---|---|---|---|---|---|");
    Hour(diary, "06:00", "camp", 5.0, 0.0, 0.0, "breakfast 650 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct));
    MoveHours(bodyState, worldClock, diary, 6.25, 9.25, 0.67, 0.0, "hill trail", 5.0);
    Hour(diary, "09:15–09:45", "ridge", 5.0, 0.0, 0.0, "lunch 750 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct));
    RunRest(bodyState, worldClock, 1800, 5.0);
    MoveHours(bodyState, worldClock, diary, 9.75, 11.75, 0.67, 0.0, "hill trail", 5.0);
    Hour(diary, LabelHours(18), "home", 5.0, 0.0, 0.0, "dinner 950 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct),
        "12 km total for the day");
    RunRest(bodyState, worldClock, 21600, 5.0);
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
    diary.AppendLine("Training day with two loaded road marches and a water run. " +
                     "Morning: 13 km with a " +
                     "16 kg pack at 6.5 km/h (~2 h). Midday: 2 km carrying a 20 kg " +
                     "water can in one hand. Afternoon: 13 km with a 25 kg pack at " +
                     "6.5 km/h (~2 h). Breakfast 700 kcal at 06:00; midday ration 800 kcal " +
                     "at 12:00; dinner 900 kcal at 18:00. Sleep 22:00–06:00.");
    diary.AppendLine();
    diary.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
    diary.AppendLine("|---|---|---|---|---|---|---|");
    Hour(diary, "06:00", "camp", 16.0, 0.0, 0.0, "breakfast 700 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct));
    MoveHours(bodyState, worldClock, diary, 7, 8.5, 1.8, 0.0, "road", 16.0,
        DemandPerGroupPct: (Energy.BilledDemandPct(ActKind.LoadedMarch, MuscleGroup.Legs),
            0.0, Energy.BilledDemandPct(ActKind.LoadedCarriage, MuscleGroup.Trunk)));
    Hour(diary, LabelHours(12), "camp", 16.0, 0.0, 0.0, "midday ration 800 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct));
    RunRest(bodyState, worldClock, 3600, 16.0);
    MoveHours(bodyState, worldClock, diary, 12.25, 13.0, 1.1, 0.0, "road", 20.0,
        DemandPerGroupPct: (Energy.BilledDemandPct(ActKind.Walk, MuscleGroup.Legs),
            Energy.BilledDemandPct(ActKind.OneHandCarry, MuscleGroup.Arms), 0.0));
    MoveHours(bodyState, worldClock, diary, 13, 15, 1.8, 0.0, "road", 25.0,
        DemandPerGroupPct: (Energy.BilledDemandPct(ActKind.LoadedMarch, MuscleGroup.Legs),
            0.0, Energy.BilledDemandPct(ActKind.LoadedCarriage, MuscleGroup.Trunk)));
    Hour(diary, LabelHours(18), "camp", 25.0, 0.0, 0.0, "dinner 900 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct),
        "26 km total for the day");
    RunRest(bodyState, worldClock, 21600, 25.0);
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
    diary.AppendLine("A 20 kg pack over a steep mountain pass, then down a longer valley " +
                     "trail back to low ground, followed by an easy valley day. Breakfast " +
                     "and dinner each day; trail lunch at the summit.");
    diary.AppendLine();
    diary.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
    diary.AppendLine("|---|---|---|---|---|---|---|");
    MoveHours(bodyState, worldClock, diary, 6, 10, 0.9, 15.0, "rock", 20.0,
        food: "breakfast 800 kcal at 06:00",
        DemandPerGroupPct: (Energy.BilledDemandPct(ActKind.LoadedMarch, MuscleGroup.Legs),
            0.0, Energy.BilledDemandPct(ActKind.LoadedCarriage, MuscleGroup.Trunk)));
    Hour(diary, LabelHours(10), "summit", 20.0, 0.0, 0.0,
        "trail lunch 700 kcal — 1 h sit", Legs(bodyState),
        Soreness(bodyState.EimdPct));
    RunRest(bodyState, worldClock, 3600, 20.0);
    MoveHours(bodyState, worldClock, diary, 11, 13, 1.0, -15.0, "rock", 20.0);
    Hour(diary, "13:00–13:30", "rock", 20.0, 0.0, 0.0, "— 30 min break",
        Legs(bodyState), Soreness(bodyState.EimdPct));
    RunRest(bodyState, worldClock, 1800, 20.0);
    MoveHours(bodyState, worldClock, diary, 13.5, 15.5, 1.0, -10.0, "grass", 20.0,
        sorenessFactory: () => Soreness(bodyState.EimdPct));
    MoveHours(bodyState, worldClock, diary, 15.5, 17.5, 1.0, 0.0, "grass", 20.0,
        sorenessFactory: () => Soreness(bodyState.EimdPct));
    Hour(diary, LabelHours(17.5), "camp", 20.0, 0.0, 0.0, "dinner 1000 kcal",
        Legs(bodyState), Soreness(bodyState.EimdPct), "camp for the night");
    RunRest(bodyState, worldClock, 18000, 20.0);
    Sleep(diary, bodyState, worldClock, 22.0, 6.0, 20.0);
    diary.AppendLine();
    diary.AppendLine("**Day 2 after the descent** — an easy valley day on sore legs.");
    diary.AppendLine();
    diary.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
    diary.AppendLine("|---|---|---|---|---|---|---|");
    MoveHours(bodyState, worldClock, diary, 6, 8, 1.0, 0.0, "grass", 15.0,
        food: "breakfast 700 kcal",
        sorenessFactory: () => Soreness(bodyState.EimdPct));
    Hour(diary, "08:00–08:30", "trail", 15.0, 0.0, 0.0, "— 30 min sit",
        Legs(bodyState), Soreness(bodyState.EimdPct));
    RunRest(bodyState, worldClock, 1800, 15.0);
    MoveHours(bodyState, worldClock, diary, 8.5, 10, 1.0, 0.0, "grass", 15.0,
        sorenessFactory: () => Soreness(bodyState.EimdPct));
    Hour(diary, "10:30–11:30", "trail", 15.0, 0.0, 0.0,
        "lunch 600 kcal — 1 h sit", Legs(bodyState),
        Soreness(bodyState.EimdPct));
    RunRest(bodyState, worldClock, 3600, 15.0);
    MoveHours(bodyState, worldClock, diary, 11.5, 12.5, 1.0, 0.0, "grass", 15.0,
        sorenessFactory: () => Soreness(bodyState.EimdPct));
    Hour(diary, LabelHours(12.5), "camp", 15.0, 0.0, 0.0,
        "early dinner 900 kcal", Legs(bodyState), Soreness(bodyState.EimdPct),
        "short day — letting the legs recover");
    RunRest(bodyState, worldClock, 36000, 15.0);
    Sleep(diary, bodyState, worldClock, 22.0, 6.0, 15.0);
}

/// <summary>Three consecutive loaded march days on adequate food — modeled on
/// published repeated-day protocols: Vaananen et al. 1997 (Mil Med
/// 162:118-122, 185 km over four days) for the shape of the block, with each
/// day's marching following Blacker et al. 2013 (2 h at 6.5 km/h, 25 kg).
/// The question this day set puts to the judge: does the character degrade
/// across consecutive days the way real bodies do?</summary>
static void RenderConsecutiveMarches(BodyState bodyState, WorldClock worldClock,
    StringBuilder diary)
{
    diary.AppendLine();
    diary.AppendLine("---");
    diary.AppendLine();
    diary.AppendLine("# Days 4–6 — Three Consecutive March Days");
    diary.AppendLine();
    diary.AppendLine("Three days in a row of the same loaded march: 26 km with a 16 kg " +
                     "pack at 6.5 km/h (four moving hours each morning), adequate field " +
                     "rations each day (breakfast 700 kcal, midday ration 800 kcal, dinner " +
                     "900 kcal — ~2400 kcal/day), eight hours of sleep each night. The " +
                     "marches are identical by design.");
    for (int day = 1; day <= 3; day++)
    {
        diary.AppendLine();
        diary.AppendLine($"**March day {day} of 3**");
        diary.AppendLine();
        diary.AppendLine("| Time | Terrain | Load | Pace | Distance | Food | Legs |");
        diary.AppendLine("|---|---|---|---|---|---|---|");
        Hour(diary, "06:00", "camp", 16.0, 0.0, 0.0, "breakfast 700 kcal",
            Legs(bodyState), Soreness(bodyState.EimdPct));
        MoveHours(bodyState, worldClock, diary, 6 + 0.25, 10.25, 1.8, 0.0, "road", 16.0,
            DemandPerGroupPct: (Energy.BilledDemandPct(ActKind.LoadedMarch, MuscleGroup.Legs),
            0.0, Energy.BilledDemandPct(ActKind.LoadedCarriage, MuscleGroup.Trunk)));
        Hour(diary, "10:25–11:25", "camp", 16.0, 0.0, 0.0,
            "midday ration 800 kcal", Legs(bodyState),
            Soreness(bodyState.EimdPct));
        RunRest(bodyState, worldClock, 3600, 16.0);
        Hour(diary, LabelHours(12.5), "camp", 16.0, 0.0, 0.0, "—",
            Legs(bodyState), Soreness(bodyState.EimdPct),
            $"march {day} complete — 26.0 km");
        RunRest(bodyState, worldClock, 32400, 16.0);
        Sleep(diary, bodyState, worldClock, 22.0, 6.0, 16.0);
    }
}

public sealed record PanelVerdict(string Day, bool Plausible,
    List<string> ImplausibleElements, string Notes);
