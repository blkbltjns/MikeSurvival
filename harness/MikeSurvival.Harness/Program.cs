using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MikeSurvival.BodyBench;
using MikeSurvival.Model;

// Plausibility review (design/dev-plan.md): renders golden-day diaries in
// observable terms only — distance, pace, load, food in kcal, sleep, and
// what the person said they could do — never formulas, constants, or model
// vocabulary. A panel of formula-blind vision-enabled LLM judges reads the
// diaries and rules on realism; verdicts land in
// artifacts/plausibility/verdicts-judge-*.json. The check command merges the
// panel: a day passes only if every judge ruled it plausible; disagreement
// escalates. Every check run overwrites verdicts-log.jsonl with that run's
// timestamped, model-hash-stamped entry — the file holds the latest run
// only. Judges only report what seems implausible; the
// implementing agent diagnoses.

const string ArtifactsDirPath = "artifacts/plausibility";

var body = new Body();
var worldClock = new WorldClock(HourOfDay.Hours(6.0));
var diary = new StringBuilder();

RenderHillWalk(body, worldClock, diary);
Reset(body, worldClock, 6.0);
RenderMarchDay(body, worldClock, diary);
Reset(body, worldClock, 6.0);
RenderLoadedClimb(body, worldClock, diary);
Reset(body, worldClock, 6.0);
RenderConsecutiveMarches(body, worldClock, diary);

Directory.CreateDirectory(ArtifactsDirPath);
const string header = """
# Field Logs — Plausibility Review

These are day logs from a survival-simulation character. For each day, judge
as a physiologist: could a human do this day — at these weights, on this
food, at these paces, with this recovery? Point out anything implausible
(too fast, too far, too strong, too recovered, too little food, impossible
efforts) and say why it seems implausible.

The "Legs" column is what the person said they could do at the
end of each hour.

Output contract — return ONLY a JSON array, no prose before or after:
[
  {"day": "<day title>", "plausible": true, "problems": [],
   "notes": "<one paragraph; 'none' if nothing implausible>"}
]

""";
File.WriteAllText(Path.Combine(ArtifactsDirPath, "diaries.md"),
    header + diary.ToString());
Console.WriteLine($"Diaries written to {ArtifactsDirPath}/diaries.md");

if (args.Length > 0 && args[0] == "debug-climb")
{
    var climbBody = new Body();
    var climbClock = new WorldClock(HourOfDay.Hours(6.0));
    double DistanceKm = 0.0;
    Console.WriteLine("hour  glycogen  legs  arms  back  refill cap  damage  exhausted  out of fuel  km");
    void Tick(double TickHours, bool sleeping, double speedMps, double gradePct,
        string surface, double LoadKg)
    {
        double HoursRemaining = TickHours;
        while (HoursRemaining > 0.0001)
        {
            double HoursStep = Math.Min(HoursRemaining, 1.0 / 3600.0);
            Second RealSeconds = Second.Create(
                HoursStep * 3600.0 / WorldClock.FactorSleepDilation);
            WorldHours ElapsedHours = climbClock.Advance(RealSeconds, sleeping);
            var Ctx = new SimContext
            {
                SurfaceName = surface,
                HourOfDay = climbClock.HourOfDay,
            };
            PerformResult Snap = sleeping
                ? climbBody.Perform(new Stand(), Ctx, ElapsedHours)
                : climbBody.Perform(
                    new Walk(Mps(speedMps), MikeSurvival.Model.GradePct.Pct(gradePct),
                        Kg(LoadKg)), Ctx, ElapsedHours);
            HoursRemaining -= ElapsedHours.Value;
            DistanceKm += Snap.Tick!.SpeedMps.Value * ElapsedHours.Value * 3600.0 / 1000.0;
        }
        Console.WriteLine(
            $"{climbClock.HourOfDay.Value,5:0.0}  {climbBody.State.GlycogenStorePct.Value,5:0.0}  " +
            $"{climbBody.State.ReserveLegsPct.Value,5:0.0}  {climbBody.State.ReserveArmsPct.Value,5:0.0}  " +
            $"{climbBody.State.ReserveBackPct.Value,5:0.0}  " +
            $"{climbBody.State.CeilingPct(GroupKind.Legs).Value,5:0.0}  " +
            $"{climbBody.State.EimdPct.Value,5:0.0}  {climbBody.State.Exhausted}  " +
            $"{climbBody.State.Glycogen.OutOfFuel}  {DistanceKm,6:0.00}");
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
    File.WriteAllText(Path.Combine(ArtifactsDirPath, "verdicts-log.jsonl"),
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

/// <summary>The model's design-bearing sources, stamped into every verdict
/// log entry: the energy system (constants and laws), the act vocabulary,
/// the body and its state, the muscle groups and their felt tables, the
/// felt prose, the typed units, and the world clock. IsExternalInit.cs is a
/// compiler shim and carries no design.</summary>
static string ComputeModelHash(string RepoRoot)
{
    using var hashSha = SHA256.Create();
    var hashBytes = new List<byte>();
    foreach (var file in new[]
    {
        Path.Combine(RepoRoot, "src", "MikeSurvival.Model", "Energy.cs"),
        Path.Combine(RepoRoot, "src", "MikeSurvival.Model", "Acts.cs"),
        Path.Combine(RepoRoot, "src", "MikeSurvival.Model", "Body.cs"),
        Path.Combine(RepoRoot, "src", "MikeSurvival.Model", "BodyState.cs"),
        Path.Combine(RepoRoot, "src", "MikeSurvival.Model", "MuscleGroup.cs"),
        Path.Combine(RepoRoot, "src", "MikeSurvival.Model", "FeltProse.cs"),
        Path.Combine(RepoRoot, "src", "MikeSurvival.Model", "Units.cs"),
        Path.Combine(RepoRoot, "src", "MikeSurvival.Model", "Clock.cs"),
    })
        hashBytes.AddRange(File.ReadAllBytes(file));
    return Convert.ToHexString(hashSha.ComputeHash(hashBytes.ToArray()))[..12].ToLower();
}

static void Reset(Body body, WorldClock worldClock, double hourOfDay)
{
    foreach (GroupKind Group in BodyState.AllGroups)
    {
        body.State.ReservePctOf(Group, ReserveTankPct.Pct(100.0));
        body.State.ReserveRefillFastPctOf(Group, ReserveTankPct.Zero);
        body.State.ReserveRefillSlowPctOf(Group, ReserveTankPct.Zero);
        body.State.StrengthPctOf(Group, Energy.StrengthFreshPct);
        body.State.SetExhausted(Group, false);
        body.State.SetCoupling(Group, false, WorldMinutes.FromRaw(0.0));
    }
    body.State.GlycogenStorePct = GlycogenPct.Pct(100.0);
    body.State.EimdPct = EimdPct.Zero;
    worldClock.HourOfDay = HourOfDay.Hours(hourOfDay);
}

static SpeedMps Mps(double MetresPerSecond)
    => MikeSurvival.Model.SpeedMps.Create(Meter.Create(MetresPerSecond),
        Second.Create(1.0));

static LoadKg Kg(double kilograms)
    => MikeSurvival.Model.LoadKg.From(Kilogram.Create(kilograms));

/// <summary>The world facts a scenario step hands the body: the surface, the
/// fuel gate, and the hour the clock has stamped.</summary>
static SimContext ActContext(string surface, FoodFraction foodFraction,
    HourOfDay hourOfDay)
    => new SimContext
    {
        SurfaceName = surface,
        FoodFraction = foodFraction,
        HourOfDay = hourOfDay,
    };

static double RunWalk(Body body, WorldClock worldClock, double SpeedMps,
    double GradePct, string surface, LoadKg PackKg, FoodFraction foodFraction,
    int runSeconds)
{
    Walk Act = new(Mps(SpeedMps), MikeSurvival.Model.GradePct.Pct(GradePct),
        PackKg);
    return RunMoveTicks(body, worldClock, Act, surface, foodFraction, runSeconds);
}

static double RunMarch(Body body, WorldClock worldClock, double SpeedMps,
    double GradePct, string surface, LoadKg PackKg, FoodFraction foodFraction,
    int runSeconds)
{
    March Act = new(Mps(SpeedMps), MikeSurvival.Model.GradePct.Pct(GradePct),
        PackKg);
    return RunMarchTicks(body, worldClock, Act, surface, foodFraction, runSeconds);
}

static double RunCarry(Body body, WorldClock worldClock, double SpeedMps,
    double GradePct, string surface, LoadKg CarriedKg, FoodFraction foodFraction,
    int runSeconds)
{
    HandCarry Act = new(Mps(SpeedMps), MikeSurvival.Model.GradePct.Pct(GradePct),
        CarriedKg);
    return RunCarryTicks(body, worldClock, Act, surface, foodFraction, runSeconds);
}

/// <summary>The move loop, one simulated second per step: the act named per
/// step, the credited pace accumulating the distance. A refusal at
/// initiation stops the move — a refused attempt advances no world time. The
/// loop is per act type, because the model dispatches the act at compile
/// time by its record type.</summary>
static double RunMoveTicks(Body body, WorldClock worldClock, Walk Act,
    string surface, FoodFraction foodFraction, int runSeconds)
{
    double DistanceKm = 0.0;
    for (int second = 0; second < runSeconds; second++)
    {
        if (body.RefusalReason(Act).Length > 0) break;
        WorldHours ElapsedHours = worldClock.Advance(Second.Create(1.0));
        PerformResult Tick = body.Perform(Act,
            ActContext(surface, foodFraction, worldClock.HourOfDay), ElapsedHours);
        DistanceKm += Tick.Tick!.SpeedMps.Value * ElapsedHours.Value * 3600.0 / 1000.0;
    }
    return DistanceKm;
}

static double RunMarchTicks(Body body, WorldClock worldClock, March Act,
    string surface, FoodFraction foodFraction, int runSeconds)
{
    double DistanceKm = 0.0;
    for (int second = 0; second < runSeconds; second++)
    {
        if (body.RefusalReason(Act).Length > 0) break;
        WorldHours ElapsedHours = worldClock.Advance(Second.Create(1.0));
        PerformResult Tick = body.Perform(Act,
            ActContext(surface, foodFraction, worldClock.HourOfDay), ElapsedHours);
        DistanceKm += Tick.Tick!.SpeedMps.Value * ElapsedHours.Value * 3600.0 / 1000.0;
    }
    return DistanceKm;
}

static double RunCarryTicks(Body body, WorldClock worldClock, HandCarry Act,
    string surface, FoodFraction foodFraction, int runSeconds)
{
    double DistanceKm = 0.0;
    for (int second = 0; second < runSeconds; second++)
    {
        if (body.RefusalReason(Act).Length > 0) break;
        WorldHours ElapsedHours = worldClock.Advance(Second.Create(1.0));
        PerformResult Tick = body.Perform(Act,
            ActContext(surface, foodFraction, worldClock.HourOfDay), ElapsedHours);
        DistanceKm += Tick.Tick!.SpeedMps.Value * ElapsedHours.Value * 3600.0 / 1000.0;
    }
    return DistanceKm;
}

static void RunRest(Body body, WorldClock worldClock, int restSeconds,
    FoodFraction foodFraction)
{
    for (int second = 0; second < restSeconds; second++)
    {
        WorldHours ElapsedHours = worldClock.Advance(Second.Create(1.0));
        body.Perform(new Stand(),
            ActContext("grass", foodFraction, worldClock.HourOfDay), ElapsedHours);
    }
}

static double MoveWholeHours(Body body, WorldClock worldClock,
    StringBuilder diary, double fromHour, double toHour, double SpeedMps,
    double GradePct, string surface, double LoadKg, FoodFraction foodFraction,
    string food = "—", MoveAct Act = MoveAct.Walk)
{
    // Whole hours only: one simulated hour is one labelled hour, so the day's
    // clock and its rows agree. A fractional block would bill a whole hour and
    // print a shorter span, which reads back as two activities at once.
    if (Math.Abs(toHour - fromHour) < 0.001
        || Math.Abs((toHour - fromHour) - Math.Round(toHour - fromHour)) > 0.001)
        throw new ArgumentException(
            $"MoveWholeHours takes whole hours; got {fromHour}-{toHour}.");

    double DistanceKm = 0.0;
    for (double hour = fromHour; hour < toHour - 0.001; hour += 1.0)
    {
        // The meal shows on its hour — the block's first — and the hours
        // after read as an em-dash: a repeated meal text on every row reads
        // as a claim the character ate it four times.
        int HourOfBlock = (int)(hour - fromHour);
        // The hour's own distance, not a running total: the column says
        // Distance and a judge reads pace against it.
        double HourKm = Act switch
        {
            MoveAct.March => RunMarch(body, worldClock, SpeedMps, GradePct,
                surface, Kg(LoadKg), foodFraction, 3600),
            MoveAct.Carry => RunCarry(body, worldClock, SpeedMps, GradePct,
                surface, Kg(LoadKg), foodFraction, 3600),
            _ => RunWalk(body, worldClock, SpeedMps, GradePct, surface,
                Kg(LoadKg), foodFraction, 3600),
        };
        DistanceKm += HourKm;
        // Capability rendered from the end-of-hour state: what the character
        // can do now, not what they could do an hour ago. The Legs column is
        // the reserve reading and the force report follows it, because
        // tiredness and force loss are different states.
        DiaryTable.Hour(diary, $"{PlainWords.LabelHours(HourOfDay.Hours(hour))}–{PlainWords.LabelHours(HourOfDay.Hours(hour + 1))}", surface,
            LoadKg, HourKm, 60.0, DiaryTable.FoodFor(food, HourOfBlock),
            $"{PlainWords.Legs(body.State)}; {PlainWords.Capability(body.State)}");
    }
    return DistanceKm;
}

static void Sleep(StringBuilder diary, Body body,
    WorldClock worldClock, double HoursFrom, double HoursTo,
    FoodFraction foodFraction, bool HasYesterday, bool DescentSoreness,
    int MarchesCompleted)
{
    var target = (HoursTo - HoursFrom + 24.0) % 24.0;
    double advanced = 0.0;
    while (advanced < target - 0.001)
    {
        WorldHours ElapsedHours = worldClock.Advance(Second.Create(60.0), sleeping: true);
        body.Perform(new Stand(), new SimContext
        {
            FoodFraction = foodFraction,
            Sleeping = true,
            HourOfDay = worldClock.HourOfDay,
        }, ElapsedHours);
        advanced += ElapsedHours.Value;
    }
    // The night's row renders the wake state's own morning line — the same
    // composed prose the next morning's 06:00 row opens with — and nothing
    // else: one felt statement, so no second quantity reads against it. The
    // morning voice knows what yesterday did to the legs (a descent, the
    // marches already in them) and whether the body woke fed, and it guards
    // a first morning: no yesterday, no descent or march named.
    DiaryTable.SleepRow(diary, PlainWords.LabelHours(HourOfDay.Hours(HoursFrom)),
        PlainWords.LabelHours(HourOfDay.Hours(HoursTo)),
        PlainWords.Morning(body.State, HasYesterday, DescentSoreness,
            MarchesCompleted));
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

static void RenderHillWalk(Body body, WorldClock worldClock,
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
    // Fuel availability from the stated rations: declared intake against the
    // day's rough total demand (effort plus resting metabolism), rounded to a
    // tenth. Day 1: 2350 kcal against ~3400 → 0.7. [D]
    FoodFraction foodFraction = FoodFraction.Fraction(0.7);
    diary.AppendLine();
    DiaryTable.OpenTable(diary);
    DiaryTable.Hour(diary, "06:00", "camp", 5.0, 0.0, 0.0, "breakfast 650 kcal",
        PlainWords.Morning(body.State, HasYesterday: false,
            DescentSoreness: false, MarchesCompleted: 0));
    double dayKm = 0.0;
    dayKm += MoveWholeHours(body, worldClock, diary, 6, 9, 0.67, 15.0,
        "hill trail", 5.0, foodFraction);
    RunRest(body, worldClock, 3600, foodFraction);
    DiaryTable.Hour(diary, "09:00–10:00", "ridge", 5.0, 0.0, 0.0, "lunch 750 kcal",
        PlainWords.Legs(body.State));
    dayKm += MoveWholeHours(body, worldClock, diary, 10, 12, 0.67, -15.0,
        "hill trail", 5.0, foodFraction);
    RunRest(body, worldClock, 21600, foodFraction);
    DiaryTable.Hour(diary, PlainWords.LabelHours(HourOfDay.Hours(18)), "home", 5.0, 0.0, 0.0, "dinner 950 kcal",
        PlainWords.Legs(body.State),
        $"{dayKm:0.0} km total for the day");
    RunRest(body, worldClock, 14400, foodFraction);
    Sleep(diary, body, worldClock, 22.0, 6.0, foodFraction,
        HasYesterday: true, DescentSoreness: true, MarchesCompleted: 0);
}

static void RenderMarchDay(Body body, WorldClock worldClock,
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
    // Fuel availability: 2400 kcal of rations against ~4400 kcal of demand
    // (two marches, a carry, resting metabolism) → 0.55. [D]
    FoodFraction foodFraction = FoodFraction.Fraction(0.55);
    diary.AppendLine();
    DiaryTable.OpenTable(diary);
    DiaryTable.Hour(diary, "06:00", "camp", 16.0, 0.0, 0.0, "breakfast 700 kcal",
        PlainWords.Morning(body.State, HasYesterday: true,
            DescentSoreness: true, MarchesCompleted: 0));
    double dayKm = 0.0;
    dayKm += MoveWholeHours(body, worldClock, diary, 6, 8, 1.8, 0.0, "road", 16.0,
        foodFraction, Act: MoveAct.March);
    RunRest(body, worldClock, 3600, foodFraction);
    dayKm += MoveWholeHours(body, worldClock, diary, 9, 10, 1.1, 0.0, "road", 20.0,
        foodFraction, Act: MoveAct.Carry);
    RunRest(body, worldClock, 3600, foodFraction);
    DiaryTable.Hour(diary, "11:00–12:00", "camp", 20.0, 0.0, 0.0, "midday ration 800 kcal",
        PlainWords.Legs(body.State));
    dayKm += MoveWholeHours(body, worldClock, diary, 12, 14, 1.8, 0.0, "road", 25.0,
        foodFraction, Act: MoveAct.March);
    RunRest(body, worldClock, 14400, foodFraction);
    DiaryTable.Hour(diary, PlainWords.LabelHours(HourOfDay.Hours(18)), "camp", 25.0, 0.0, 0.0, "dinner 900 kcal",
        PlainWords.Legs(body.State),
        $"{dayKm:0.0} km total for the day");
    RunRest(body, worldClock, 14400, foodFraction);
    Sleep(diary, body, worldClock, 22.0, 6.0, foodFraction,
        HasYesterday: true, DescentSoreness: false, MarchesCompleted: 0);
}

static void RenderLoadedClimb(Body body, WorldClock worldClock,
    StringBuilder diary)
{
    diary.AppendLine();
    diary.AppendLine("---");
    diary.AppendLine();
    diary.AppendLine("# Day 3 — The Loaded Climb (two days)");
    diary.AppendLine();
    diary.AppendLine("A 20 kg pack over a steep mountain pass, then a two-hour " +
                     "descent into the valley, followed by a second day in the valley. " +
                     "Whole hours only, 06:00 to 18:00 both days. Breakfast and dinner each " +
                     "day; trail lunch at the summit at 10:00.");
    diary.AppendLine();
    // Fuel availability: climb day 2500 kcal against ~4500 kcal of demand
    // (a 15% pass at load, resting metabolism), valley day 2200 against
    // ~3300 → 0.55 climbing, 0.65 on the recovery day. [D]
    FoodFraction ClimbFrac = FoodFraction.Fraction(0.55);
    FoodFraction ValleyFrac = FoodFraction.Fraction(0.65);
    DiaryTable.OpenTable(diary);
    double climbKm = 0.0;
    climbKm += MoveWholeHours(body, worldClock, diary, 6, 10, 0.9, 15.0, "rock", 20.0,
        ClimbFrac,
        food: "breakfast 800 kcal at 06:00", Act: MoveAct.March);
    DiaryTable.Hour(diary, PlainWords.LabelHours(HourOfDay.Hours(10)), "summit", 20.0, 0.0, 0.0,
        "trail lunch 700 kcal — 1 h sit", PlainWords.Legs(body.State));
    RunRest(body, worldClock, 3600, ClimbFrac);
    climbKm += MoveWholeHours(body, worldClock, diary, 11, 12, 1.0, -15.0, "rock", 20.0,
        ClimbFrac);
    climbKm += MoveWholeHours(body, worldClock, diary, 12, 13, 1.0, -10.0, "grass", 20.0,
        ClimbFrac);
    RunRest(body, worldClock, 18000, ClimbFrac);
    DiaryTable.Hour(diary, PlainWords.LabelHours(HourOfDay.Hours(18)), "camp", 20.0, 0.0, 0.0, "dinner 1000 kcal",
        PlainWords.Legs(body.State),
        $"{climbKm:0.0} km total for the climb day; camp for the night");
    RunRest(body, worldClock, 14400, ClimbFrac);
    Sleep(diary, body, worldClock, 22.0, 6.0, ClimbFrac,
        HasYesterday: true, DescentSoreness: true, MarchesCompleted: 0);
    diary.AppendLine();
    diary.AppendLine("**Day 2 after the descent** — a second day in the valley, " +
                     "06:00 to 18:00.");
    diary.AppendLine();
    DiaryTable.OpenTable(diary);
    double valleyKm = 0.0;
    valleyKm += MoveWholeHours(body, worldClock, diary, 6, 8, 1.0, 0.0, "grass", 15.0,
        ValleyFrac,
        food: "breakfast 700 kcal");
    RunRest(body, worldClock, 7200, ValleyFrac);
    DiaryTable.Hour(diary, "10:00–11:00", "trail", 15.0, 0.0, 0.0,
        "lunch 600 kcal — 1 h sit", PlainWords.Legs(body.State));
    valleyKm += MoveWholeHours(body, worldClock, diary, 11, 13, 1.0, 0.0, "grass", 15.0,
        ValleyFrac);
    RunRest(body, worldClock, 18000, ValleyFrac);
    DiaryTable.Hour(diary, PlainWords.LabelHours(HourOfDay.Hours(18)), "camp", 15.0, 0.0, 0.0,
        "dinner 900 kcal", PlainWords.Legs(body.State),
        $"{valleyKm:0.0} km total — short day, letting the legs recover");
    RunRest(body, worldClock, 14400, ValleyFrac);
    Sleep(diary, body, worldClock, 22.0, 6.0, ValleyFrac,
        HasYesterday: true, DescentSoreness: false, MarchesCompleted: 0);
}

/// <summary>Three consecutive loaded march days on adequate food — modeled on
/// published repeated-day protocols: Vaananen et al. 1997 (Mil Med
/// 162:118-122, 185 km over four days) for the shape of the block, with each
/// day's marching following Blacker et al. 2013 (2 h at 6.5 km/h, 25 kg).
/// Each day also hauls its water: the 20 kg can goes 11:00 to 12:00, the same
/// one-hand carry the training day runs. The question this day set puts to
/// the judge: does the character degrade across consecutive days the way real
/// bodies do?</summary>
static void RenderConsecutiveMarches(Body body, WorldClock worldClock,
    StringBuilder diary)
{
    diary.AppendLine();
    diary.AppendLine("---");
    diary.AppendLine();
    diary.AppendLine("# Days 4–6 — Three Consecutive March Days");
    diary.AppendLine();
    diary.AppendLine("Three days in a row of the same day: a four-hour loaded march " +
                     "with a 16 kg pack, 06:00 to 10:00 each morning; the midday ration; " +
                     "then an hour hauling the 20 kg water can in one hand, 11:00 to " +
                     "12:00. Food each day: breakfast 700 kcal, midday ration 800 kcal, " +
                     "dinner 900 kcal. Sleep eight hours each night. Each day's distance " +
                     "row is what the character actually covered.");
    for (int day = 1; day <= 3; day++) MarchDay(body, worldClock, diary, day);
}

/// <summary>One march day of the three, as the diary renders it.</summary>
static void MarchDay(Body body, WorldClock worldClock,
    StringBuilder diary, int day)
{
    // Fuel availability: 2400 kcal of rations against ~4000 kcal of demand
    // (four hours of loaded marching, the carry, resting metabolism) → 0.6.
    // Partial feeding — the march block's whole point. [D]
    FoodFraction foodFraction = FoodFraction.Fraction(0.6);
    diary.AppendLine();
    diary.AppendLine($"**March day {day} of 3**");
    diary.AppendLine();
    DiaryTable.OpenTable(diary);
    DiaryTable.Hour(diary, "06:00", "camp", 16.0, 0.0, 0.0, "breakfast 700 kcal",
        PlainWords.Morning(body.State, HasYesterday: true,
            DescentSoreness: false, MarchesCompleted: day - 1));
    double marchKm = MoveWholeHours(body, worldClock, diary, 6, 10, 1.8, 0.0,
        "road", 16.0, foodFraction, Act: MoveAct.March);
    DiaryTable.Hour(diary, "10:00–11:00", "camp", 16.0, 0.0, 0.0,
        "midday ration 800 kcal", PlainWords.Legs(body.State));
    RunRest(body, worldClock, 3600, foodFraction);
    double waterKm = MoveWholeHours(body, worldClock, diary, 11, 12, 1.1, 0.0,
        "road", 20.0, foodFraction, Act: MoveAct.Carry);
    RunRest(body, worldClock, 21600, foodFraction);
    DiaryTable.Hour(diary, PlainWords.LabelHours(HourOfDay.Hours(18)), "camp", 20.0, 0.0, 0.0, "dinner 900 kcal",
        PlainWords.Legs(body.State),
        $"march day {day} complete — {marchKm + waterKm:0.0} km day total " +
        $"({marchKm:0.0} km marching)");
    RunRest(body, worldClock, 14400, foodFraction);
    Sleep(diary, body, worldClock, 22.0, 6.0, foodFraction,
        HasYesterday: true, DescentSoreness: false, MarchesCompleted: day);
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
    var body = new Body();
    var worldClock = new WorldClock(HourOfDay.Hours(6.0));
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
                     "arms 5 kJ, back 2 kJ), so the three are not comparable to each " +
                     "other: one percent of the legs is 130 J and one percent of the " +
                     "back is 20 J. Load is the group's share of the work actually " +
                     "performed in watts against its own sustainable limit, averaged over " +
                     "the fifteen minutes; a line marked ! means the group was drawing on " +
                     "its tank. The arms and back carry weight, not watts, on a march: " +
                     "their shares stay far under their limits, so their tanks never " +
                     "drain.");
    lines.AppendLine();
    lines.AppendLine("While the fuel store is what limits the tanks, every tank sits at " +
                     "the refill cap, so the tank columns repeat the refill cap and the fuel " +
                     "figures behind it. They part company where a group is over its " +
                     "line (a climb) or where damage cuts one group's ceiling and not " +
                     "the others (a descent).");
    lines.AppendLine();
    lines.AppendLine("Capped counts the groups whose pace or act is capped: a group " +
                     "that reached the 2% exhaustion threshold, or one whose held cap " +
                     "the latch armed, which keeps the cap past the 10% recovery until " +
                     "the body next stops. Glycogen at or below 20% is the out-of-fuel floor, " +
                     "which shuffles the pace.");
    lines.AppendLine();

    for (int day = 1; day <= 3; day++)
    {
        SampleMarchHours(lines, body, worldClock,
            $"March day {day} of 3 — 06:00 to 22:00",
            fromElapsed: 24.0 * (day - 1), toElapsed: 24.0 * (day - 1) + 16.0,
            asleep: false, ElapsedWorldHours: ref ElapsedWorldHours);
        SampleMarchHours(lines, body, worldClock,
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
/// own sustainable limit, and the line is what decides whether the tank drains
/// at all. The tanks alone cannot say this: every tank sits at the fuel
/// ceiling while the work is under the group's line, so all three read the
/// same figure as the fuel store.</summary>
static void SampleMarchHours(StringBuilder lines, Body body,
    WorldClock worldClock, string title, double fromElapsed, double toElapsed,
    bool asleep, ref double ElapsedWorldHours)
{
    TimelineTable.OpenTable(lines, title);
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
            double hourOfDay = worldClock.HourOfDay.Value;
            bool Marching = !asleep && hourOfDay >= 6.0 && hourOfDay < 10.0;
            bool Carrying = !asleep && hourOfDay >= 11.0 && hourOfDay < 12.0;
            // A refusal at initiation stops the sampling: a refused attempt
            // advances no world time. The march day's prescribed inputs never
            // refuse — the legs' strength holds above the march's demand.
            if (Marching && body.RefusalReason(new March(Mps(1.8),
                    GradePct.Pct(0.0), Kg(16.0))).Length > 0)
                break;
            if (Carrying && body.RefusalReason(new HandCarry(Mps(1.1),
                    GradePct.Pct(0.0), Kg(20.0))).Length > 0)
                break;
            // Awake, a world-clock minute is a real minute; asleep, the world
            // clock runs twenty times faster, so a world-clock minute is three
            // real seconds. The step is always one world-clock minute, and the
            // hour stamped into the context is the pre-step hour.
            Second RealSeconds = WorldClock.RealSecondsFor(
                WorldSeconds.Seconds(StepMinutes * 60.0), asleep);
            worldClock.Advance(RealSeconds, asleep);
            var Ctx = new SimContext
            {
                SurfaceName = "road",
                Sleeping = asleep,
                HourOfDay = HourOfDay.Hours(hourOfDay),
            };
            WorldHours StepWorldHours = WorldHours.FromRaw(StepMinutes / 60.0);
            PerformResult Tick = asleep
                ? body.Perform(new Stand(), Ctx, StepWorldHours)
                : Marching
                    ? body.Perform(
                        new March(Mps(1.8), GradePct.Pct(0.0),
                            Kg(16.0)), Ctx, StepWorldHours)
                    : Carrying
                        ? body.Perform(
                            new HandCarry(Mps(1.1), GradePct.Pct(0.0),
                                Kg(20.0)), Ctx, StepWorldHours)
                        : body.Perform(new Stand(), Ctx, StepWorldHours);
            var snap = Tick.Tick!;
            // The load columns carry what the body actually did this step —
            // the effort at the pace the caps left it — not the pace asked
            // for, which a capped march never walks.
            if (Marching || Carrying)
            {
                PowerW[] GroupWatts = BodyState.SplitWatts(snap.EffortWatts,
                    Carrying ? ActClass.HandCarry : ActClass.Locomotion);
                for (int i = 0; i < 3; i++) WattsSum[i] += GroupWatts[i].Value;
            }
            SpeedSumMps += snap.SpeedMps.Value;
            Steps += 1.0;
            ElapsedWorldHours += StepMinutes / 60.0;
            ElapsedWorldHours = Math.Round(ElapsedWorldHours, 6);
        }

        bool IsMarching = !asleep
            && worldClock.HourOfDay.Value >= 6.0 && worldClock.HourOfDay.Value < 10.0;
        bool IsCarrying = !asleep
            && worldClock.HourOfDay.Value >= 11.0 && worldClock.HourOfDay.Value < 12.0;
        // The instant a block opens, no step has run yet, so the averages have
        // no samples: report the demand the opening moment is under instead.
        bool Sampled = Steps > 0.0;
        double[] Watts = Sampled
            ? new[] { WattsSum[0] / Steps, WattsSum[1] / Steps, WattsSum[2] / Steps }
            : GroupWattsFor(body.State, asleep, IsMarching, IsCarrying,
                worldClock.HourOfDay.Value);
        double SpeedKmh = Sampled
            ? SpeedSumMps / Steps * 3.6
            : IsMarching ? 1.8 * 3.6 : IsCarrying ? 1.1 * 3.6 : 0.0;
        int cappedGroupCount = 0;
        for (int i = 0; i < 3; i++)
            if (body.State.ExhaustedOf((GroupKind)i)
                || body.State.PaceCapHeldOf((GroupKind)i)) cappedGroupCount++;
        string doing = asleep ? "asleep"
            : IsMarching ? "marching"
            : IsCarrying ? "carrying"
            : "camp";
        TimelineTable.Row(lines, PlainWords.LabelHours(worldClock.HourOfDay), doing,
            SpeedKmh, body.State.GlycogenStorePct.Value,
            body.State.CeilingPct(GroupKind.Legs).Value, body.State.EimdPct.Value,
            body.State.ReserveLegsPct.Value, Watts[0],
            body.State.ReserveArmsPct.Value, Watts[1],
            body.State.ReserveBackPct.Value, Watts[2],
            body.State.StrengthLevelLegsPct.Value, cappedGroupCount);
    }
}

/// <summary>The watts each group's share of the work came to over one step, in
/// the same terms the drain test uses: the group's share of the effort that the
/// metabolic cost of the movement implies, split by the act's own allocation —
/// a carry splits by the hand-carry shares. Zero when the body is not moving.</summary>
static double[] GroupWattsFor(BodyState bodyState, bool asleep, bool marching,
    bool carrying, double hourOfDay)
{
    if (asleep || (!marching && !carrying)) return new double[3];
    SpeedMps SpeedMps = MikeSurvival.Model.SpeedMps.Create(
        Meter.Create(marching ? 1.8 : 1.1), Second.Create(1.0));
    LoadKg LoadKg = MikeSurvival.Model.LoadKg.From(Kilogram.Create(marching ? 16.0 : 20.0));
    PowerW EffortWatts = Gait.CostW(Energy.MassKg, LoadKg, SpeedMps,
        GradePct.Pct(0.0), EimdPct: bodyState.EimdPct);
    PowerW[] GroupWatts = BodyState.SplitWatts(EffortWatts,
        carrying ? ActClass.HandCarry : ActClass.Locomotion);
    return new[] { GroupWatts[0].Value, GroupWatts[1].Value, GroupWatts[2].Value };
}

/// <summary>Which act an hourly move block performs: the walk, the loaded
/// march, or the one-hand carry.</summary>
enum MoveAct { Walk, March, Carry }

public sealed record PanelVerdict(string Day, bool Plausible,
    List<string> ImplausibleElements, string Notes);
