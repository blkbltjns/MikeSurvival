using System.Text;
using System.Text.Json;
using MikeSurvival.Model;
using static MikeSurvival.AgentRun.Program;

namespace MikeSurvival.AgentRun;

/// <summary>The agent run's entry point: loads the frozen golden route,
/// hands the survivor to the LLM driver, and writes the diary. The
/// <c>write-route</c> argument writes the route once; <c>probe</c> walks
/// it at a fixed pace as a diagnostic; <c>unload</c> runs the driver's
/// day without the pack.</summary>
public static class Program
{
    public static double RouteMiles = 20.0;

    public static double RationsKcal = 80.0 * RouteMiles;

    /// <summary>The hours between driver decisions, world time.</summary>
    public const double DecisionHours = 2.0;

    /// <summary>The minutes inside one driver step, world time.</summary>
    public const double StepMinutes = 30.0;

    /// <summary>The run mode: no pack at all, the rations carried in the
    /// hands of the scenario that judges the day.</summary>
    public static bool UnloadedPack;

    internal const double MetersPerMile = 1609.344;

    /// <summary>The surfaces the route writer may name; anything else
    /// falls back to grass.</summary>
    public static readonly string[] SurfaceNames =
    {
        "road", "grass", "dirt", "rock", "stone", "gravel", "forest",
        "snow", "ice", "sand", "mud",
    };

    internal static double Num(Fraction Quantity) => Quantity.ToDisplayDouble();

    internal static double MilesOf(Meter PositionMeters)
        => Num(PositionMeters.Meters()) / MetersPerMile;

    public static async Task<int> Main(string[] args)
    {
        string GoldenPath =
            Path.Combine("artifacts", "agent", "golden-route.json");
        if (args.Length > 0 && args[0] == "write-route")
        {
            if (args.Length > 1
                && double.TryParse(args[1], out double Miles))
                RouteMiles = Miles;
            RationsKcal = 80.0 * RouteMiles;
            if (args.Length > 2
                && double.TryParse(args[2], out double Kcal))
                RationsKcal = Kcal;
            using var RouteLlm = new Llm(Llm.ApiKeyFromKeysFile());
            GoldenRoute Golden = await WriteRouteAsync(RouteLlm);
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenPath)!);
            File.WriteAllText(GoldenPath, Golden.ToJson());
            Console.WriteLine($"Golden route written to {GoldenPath}");
            Console.WriteLine(Golden.Breakdown());
            return 0;
        }
        if (!File.Exists(GoldenPath))
            throw new InvalidOperationException(
                "No golden route at " + GoldenPath +
                " — run `dotnet run --project harness/MikeSurvival.AgentRun" +
                " -- write-route` once to write it.");
        GoldenRoute Route = GoldenRoute.FromJson(File.ReadAllText(GoldenPath));
        if (args.Length > 0 && args[0] == "probe")
        {
            Probe.Run(Route.Build());
            return 0;
        }
        Console.WriteLine("Route: " + Route.Description);
        Console.WriteLine(Route.Breakdown());
        UnloadedPack = args.Length > 0 && args[0] == "unload";
        using var RunLlm = new Llm(Llm.ApiKeyFromKeysFile());
        var Run = new SurvivorRun(Route.Build(), Route.RationsKcal, RunLlm);
        await Run.RunAsync();
        string Dir = Path.GetDirectoryName(GoldenPath)!;
        string DiaryPath = Path.Combine(Dir, "diary.md");
        File.WriteAllText(DiaryPath, Run.DiaryText());
        Console.WriteLine($"Diary written to {DiaryPath}");
        Console.WriteLine(Run.SummaryLine());
        return 0;
    }

    /// <summary>Asks the model to write the route once, then scales the
    /// stretches so the miles land exactly on the route's own figure, keeps
    /// grades to plausible trail grades, and freezes the result into the
    /// fixture every later run loads.</summary>
    public static async Task<GoldenRoute> WriteRouteAsync(Llm Llm)
    {
        string System =
            "You are a wilderness route writer for a survival simulation. " +
            "You answer with JSON only — no prose outside it.";
        string User =
            $"Write one continuous wilderness route of exactly {RouteMiles:0} miles\n" +
            "for a survivor on foot. It must sound like real country: named\n" +
            "stretches a hiker would recognise, sensible order (valleys first,\n" +
            "high ground in the middle if there is a pass), grades a real trail\n" +
            "could hold. Answer with JSON of exactly this shape:\n" +
            "{\"description\": \"one sentence naming the country\",\n" +
            "  \"stretches\": [{\"miles\": 4.5, \"gradePct\": 2, \"surface\": \"dirt\",\n" +
            "                 \"note\": \"valley track along the creek\"}]}\n" +
            $"Rules: the miles must sum to {RouteMiles:0}; gradePct is the whole\n" +
            "stretch's average grade, between -15 and 20 (positive climbing in\n" +
            "the direction of travel); surface is one of\n" +
            $"{string.Join(", ", SurfaceNames)}; 4 to 8 stretches; every stretch\n" +
            "has a short note.";
        using var Doc = JsonDocument.Parse(ExtractJson(
            await Llm.CompleteAsync(System, User)));
        string Description =
            Doc.RootElement.GetProperty("description").GetString()
                ?? "unnamed country";
        var Scaled = new List<GoldenStretch>();
        double Total = 0.0;
        foreach (var El in Doc.RootElement.GetProperty("stretches")
            .EnumerateArray())
        {
            double StretchMiles = El.GetProperty("miles").GetDouble();
            double Grade = Math.Clamp(El.GetProperty("gradePct").GetDouble(),
                -15.0, 20.0);
            string Surface = El.GetProperty("surface").GetString() ?? "grass";
            if (!SurfaceNames.Contains(Surface)) Surface = "grass";
            string Note = El.TryGetProperty("note", out var N)
                ? N.GetString() ?? "" : "";
            Total += StretchMiles;
            Scaled.Add(new GoldenStretch(StretchMiles, Grade, Surface, Note));
        }
        double Scale = RouteMiles / Total;
        return new GoldenRoute(
            Stretches: Scaled.Select(S => S with
            {
                Miles = Math.Round(S.Miles * Scale, 3),
            }).ToList(),
            RouteMiles: RouteMiles, RationsKcal: RationsKcal,
            Description: Description);
    }

    /// <summary>The JSON object inside a reply that may carry prose around
    /// it.</summary>
    private static string ExtractJson(string Reply)
    {
        int Start = Reply.IndexOf('{');
        int End = Reply.LastIndexOf('}');
        if (Start < 0 || End <= Start)
            throw new InvalidOperationException(
                "The reply held no JSON object: " + Reply);
        return Reply.Substring(Start, End + 1 - Start);
    }
}

/// <summary>One driven day: the world over the golden route, the driver
/// asked every two world hours for a plan of half-hour steps, the body's
/// refusals enforced, and everything the survivor lived through written
/// into the diary the judges read.</summary>
public sealed class SurvivorRun
{
    private readonly World _world;

    private readonly Llm _llm;

    private EnergyKcal _rationsKcal;

    private readonly StringBuilder _diary = new();

    private readonly StringBuilder _blocks = new();

    /// <summary>Moving hours inside the block being written.</summary>
    private double _blockMovedHours;

    public SurvivorRun(Route Route, double RationsKcal, Llm Llm)
    {
        _world = new World(Route);
        // Eating is an act here: the world feeds the body nothing
        // ambient, and the stomach is the only supply.
        _world.FoodFraction = FoodFraction.Fraction(0.0);
        _rationsKcal = EnergyKcal.Kcal(Fraction.Of(RationsKcal));
        _llm = Llm;
    }

    public async Task RunAsync()
    {
        _diary.AppendLine("# The " +
            $"{Program.MilesOf(_world.Route.TotalMeters):0}-mile walk");
        _diary.AppendLine();
        _diary.AppendLine("A survivor with dwindling food makes for the far " +
            "end of the route. Decisions every two hours, half-hour steps " +
            $"inside them. Rations: {_rationsKcal.Kcal():0} kcal at " +
            "the start.");
        _diary.AppendLine();

        WorldSeconds Horizon = WorldSeconds.Seconds(4.0 * 24.0 * 3600.0);
        WorldSeconds NextDecision = WorldSeconds.Zero;
        // The mark is met within display rounding: the last credited step
        // can land a fraction short of the route's own end.
        Meter FinishLineMeters = Meter.Create(
            Num(_world.Route.TotalMeters.Meters()) - 100.0);
        while (_world.State.ElapsedSeconds < Horizon
               && _world.State.PositionMeters < FinishLineMeters)
        {
            AdvanceTo(NextDecision);
            if (_world.State.PositionMeters >= FinishLineMeters)
                break;
            string Plan = await DecideAsync();
            ExecutePlan(Plan);
            NextDecision = WorldSeconds.Seconds(
                Num(NextDecision.Seconds())
                + Program.DecisionHours * 3600.0);
        }
        _diary.AppendLine();
        _diary.AppendLine("---");
        _diary.AppendLine();
        _diary.AppendLine("## The half-hour blocks");
        _diary.AppendLine();
        _diary.Append(_blocks);
    }

    /// <summary>Advances the world in whole minutes until the given world
    /// time. Sleep dilates the clock inside Advance; the loop just keeps
    /// handing it real seconds. The route's end stops the miles, not the
    /// clock — the survivor can still eat, rest, and sleep at the mark.</summary>
    private void AdvanceTo(WorldSeconds Target)
    {
        while (_world.State.ElapsedSeconds < Target)
            _world.Advance(Second.Seconds(Fraction.Of(60.0)));
    }

    /// <summary>Asks the driver for the next two hours and returns its JSON
    /// text.</summary>
    private async Task<string> DecideAsync()
    {
        string Observation = ObservationJson();
        return await _llm.CompleteAsync(DriverSystemPrompt(), Observation);
    }

    /// <summary>Carries out the driver's plan: half-hour steps of walking,
    /// resting, eating, and sleeping, each advanced on the world's own
    /// clock with the body's refusals standing.</summary>
    private void ExecutePlan(string PlanJson)
    {
        double StartSeconds =
            Num(_world.State.ElapsedSeconds.Seconds());
        double StartMeters = Num(_world.State.PositionMeters.Meters());
        string FeltBefore = _world.Body.GetStatus().LegsFelt;
        _blocks.AppendLine(
            $"### decision at {_world.HourOfDay.Hours():00}:00, day " +
            $"{1 + (int)(StartSeconds / 86400.0)}");
        _blocks.AppendLine($"- legs before: {FeltBefore}");
        _blocks.AppendLine(
            "- muscle glycogen: " +
            $"{_world.Body.State.GlycogenStorePct.Percent():0}" +
            "% of a full store — the legs' fast fuel; body fat covers the" +
            " slower share (a full store is about " +
            $"{Energy.GlycogenStoreG * Energy.ChoKcalPerG:0} kcal)" +
            (_world.Body.State.FoodOnBoardKcal > EnergyKcal.Zero
                ? $", digesting {_world.Body.State.FoodOnBoardKcal.Kcal():0} kcal on board" : "") +
            ", leg strength " +
            $"{_world.Body.State.StrengthPctOf(GroupKind.Legs).Percent():0}" +
            "% of fresh" +
            (_world.Body.GetStatus().Hunger is { } Hunger
                ? $", hunger: {Hunger}" : ""));
        _blocks.AppendLine($"- rations: {_rationsKcal.Kcal():0} kcal");
        try
        {
            using var Doc = JsonDocument.Parse(JsonText(PlanJson));
            foreach (var Step in Doc.RootElement.GetProperty("steps")
                .EnumerateArray())
            {
                string Act = Step.GetProperty("act").GetString() ?? "rest";
                double Minutes = Step.TryGetProperty("minutes", out var M)
                    ? M.GetDouble() : Program.StepMinutes;
                string Note = Step.TryGetProperty("note", out var N)
                    ? N.GetString() ?? "" : "";
                switch (Act)
                {
                    case "walk":
                        double Kmh = Step.TryGetProperty("paceKmh",
                            out var P) ? P.GetDouble() : 4.0;
                        _world.SetIntent(new Locomotion(
                            SpeedMps.Mps(Fraction.Of(Kmh / 3.6)),
                            Direction: 1, LoadKg.Zero, PackNow()));
                        double MovedBeforeSeconds =
                            Num(_world.State.ElapsedSeconds.Seconds());
                        AdvanceBy(Minutes);
                        _blockMovedHours +=
                            (Num(_world.State.ElapsedSeconds.Seconds())
                            - MovedBeforeSeconds) / 3600.0;
                        AppendNote(Note);
                        break;
                    case "eat":
                        double Kcal = Step.TryGetProperty("kcal",
                            out var K) ? K.GetDouble() : 0.0;
                        double Eaten =
                            Math.Min(Kcal, Num(_rationsKcal.Kcal()));
                        if (Eaten > 0.0)
                        {
                            var Meal = EnergyKcal.Kcal(Fraction.Of(Eaten));
                            _world.Body.Perform(new Eat(Meal));
                            _rationsKcal -= Meal;
                            _world.SetIntent(new Idling(LoadKg.Zero));
                            AdvanceBy(Minutes);
                            _blocks.AppendLine(
                                $"- {_world.HourOfDay.Hours():00}:00 ate " +
                                $"{Eaten:0} kcal");
                            AppendNote(Note);
                        }
                        break;
                    case "sleep":
                        double Wake = Step.TryGetProperty("wakeHour",
                            out var W) ? W.GetDouble() : 6.0;
                        AppendNote(Note);
                        _world.SetIntent(new SleepingUntil(
                            HourOfDay.Hours(Wake), LoadKg.Zero));
                        AdvanceThroughSleep();
                        FinishBlock(StartMeters, StartSeconds);
                        return;
                    default:
                        _world.SetIntent(new Idling(LoadKg.Zero));
                        AdvanceBy(Minutes);
                        AppendNote(Note);
                        break;
                }
            }
        }
        catch (JsonException E)
        {
            _blocks.AppendLine($"- (unreadable plan — stood instead: " +
                $"{E.Message})");
            _world.SetIntent(new Idling(LoadKg.Zero));
            AdvanceBy(Program.DecisionHours * 60.0);
        }
        FinishBlock(StartMeters, StartSeconds);
    }

    /// <summary>The driver's own words for a step, into the diary.</summary>
    private void AppendNote(string Note)
    {
        if (!string.IsNullOrWhiteSpace(Note))
            _blocks.AppendLine($"- note: {Note.Trim()}");
    }

    /// <summary>Closes a decision block in the diary: what the two hours
    /// moved, over what ground, how the legs feel now, any refusal the
    /// body made.</summary>
    private void FinishBlock(double StartMeters, double StartSeconds)
    {
        double Miles = (Num(_world.State.PositionMeters.Meters())
            - StartMeters) / Program.MetersPerMile;
        double Hours = (Num(_world.State.ElapsedSeconds.Seconds())
            - StartSeconds) / 3600.0;
        Stretch Crossed =
            _world.Route.StretchAt(_world.State.PositionMeters);
        var Status = _world.Body.GetStatus();
        _blocks.AppendLine(
            $"- by {_world.HourOfDay.Hours():00}:00: {Miles:0.0} miles in " +
            $"{Hours:0.0} h ({_blockMovedHours:0.0} h moving, " +
            $"{Hours - _blockMovedHours:0.0} h stopped), now on " +
            $"{Crossed.SurfaceName} at " +
            $"{Crossed.GradePct.Percent():+0;-0;0}% — legs: {Status.LegsFelt}");
        _blockMovedHours = 0.0;
        if (_world.RefusalReason.Length > 0)
            _blocks.AppendLine($"- the body refused: {_world.RefusalReason}");
        _blocks.AppendLine();
    }

    /// <summary>The pack the survivor walks with: the rations themselves
    /// (dry food at 4 kcal a gram), 3 litres of water, and the rest of the
    /// kit a lone trekker needs — shelter layer, sleep bag, tools [D] at
    /// 7 kg. It lightens as the food is eaten.</summary>
    private LoadKg PackNow() => Program.UnloadedPack
        ? LoadKg.Zero
        : LoadKg.From(Kilogram.Create(
            Num(_rationsKcal.Kcal()) / 4.0 / 1000.0 + 3.0 + 7.0));

    /// <summary>Advances the world the given minutes, in whole minutes.</summary>
    private void AdvanceBy(double Minutes)
    {
        WorldSeconds Target = WorldSeconds.Seconds(
            Num(_world.State.ElapsedSeconds.Seconds()) + Minutes * 60.0);
        AdvanceTo(Target);
    }

    /// <summary>Advances until the sleep is over: real seconds in, the
    /// world's own dilation stretches them, and the activity ends itself
    /// at its hour.</summary>
    private void AdvanceThroughSleep()
    {
        while (_world.CurrentActivity is SleepingUntil)
            _world.Advance(Second.Seconds(Fraction.Of(30.0)));
    }

    /// <summary>What the driver sees: the survivor's own knowledge — the
    /// clock, the distance, the rations, the felt body, the ground ahead —
    /// and nothing of the model's meters.</summary>
    private string ObservationJson()
    {
        var Status = _world.Body.GetStatus();
        double PositionMiles = Program.MilesOf(_world.State.PositionMeters);
        double RouteMiles = Program.MilesOf(_world.Route.TotalMeters);
        int Day = 1 + (int)(Num(_world.State.ElapsedSeconds.Seconds())
            / 86400.0);
        Stretch Here =
            _world.Route.StretchAt(_world.State.PositionMeters);
        int HereIndex =
            _world.Route.Locate(_world.State.PositionMeters).StretchIndex;
        string Ahead = HereIndex + 1 < _world.Route.Stretches.Count
            ? $"next: {_world.Route.Stretches[HereIndex + 1].SurfaceName} " +
              $"{_world.Route.Stretches[HereIndex + 1].GradePct.Percent():+0;-0;0}%"
            : "no stretch after this one";
        string Refusal = _world.RefusalReason.Length > 0
            ? "- your last attempt was refused: " + _world.RefusalReason
            : "";
        return $$"""
            You are the survivor. Your goal: reach the {{RouteMiles:0}}-mile
            mark of this route. Your food is dwindling and there is no
            resupply.

            Time: day {{Day}}, {{_world.HourOfDay.Hours():00}}:00.
            Position: {{PositionMiles:0.0}} of {{RouteMiles:0}} miles.
            Rations left: {{_rationsKcal.Kcal():0}} kcal.
            Pack weight: {{PackNow().Kg():0.#}} kg — the food itself
            and the water; it lightens as you eat.
            Ground now: {{Here.SurfaceName}} at {{Here.GradePct.Percent():+0;-0;0}}%.
            {{Ahead}}
            Your body:
            - legs: {{Status.LegsFelt}}
            - arms: {{Status.ArmsFelt}}
            - back: {{Status.BackFelt}}
            - hunger: {{Status.Hunger ?? "not hungry — food is in you or recently was"}}
            - muscle glycogen: {{_world.Body.State.GlycogenStorePct.Percent():0}}% of a full store — the legs' fast fuel
            - leg strength: {{_world.Body.State.StrengthPctOf(GroupKind.Legs).Percent():0}}% of fresh
            - flags: {{Status.Flags}}
            - out of fuel: {{(Status.OutOfFuel ? "yes" : "no")}}
            {{Refusal}}

            Plan the next {{Program.DecisionHours:0}} hours as half-hour steps.
            Answer with JSON only, exactly this shape:
            {"steps": [{"minutes": 30, "act": "walk", "paceKmh": 4.5},
                       {"minutes": 30, "act": "rest"},
                       {"minutes": 30, "act": "eat", "kcal": 300},
                       {"minutes": 30, "act": "sleep", "wakeHour": 6.0}]}
            Acts: walk (paceKmh 2 to 6), rest, eat (kcal, at most what your
            rations allow), sleep (ends the day; wakeHour 4 to 8). Sleeping
            is the only way your body recovers much — night passes without
            decisions. Eating puts food in your stomach; it digests into
            your legs' fuel over the following hours, faster asleep. What
            you do not eat now you will not have later. Make four steps
            unless you sleep. Each step may carry a short "note" — a few
            words on why you chose it (the ground, the hour, your legs,
            your stomach) — and your notes go in your diary.
            """;
    }

    private static string DriverSystemPrompt()
        => "You are a survivor in a wilderness simulation. You think in " +
           "plain terms — distance, food, how your legs feel, the hour — " +
           "and you answer with JSON only, no prose outside it. You would " +
           "rather arrive than be comfortable, but a body that breaks " +
           "arrives never: pace yourself, eat when you must, sleep at night.";

    public string DiaryText() => _diary.ToString();

    /// <summary>The run's own one-line total: miles covered, world hours
    /// spent, rations left.</summary>
    public string SummaryLine()
    {
        double CoveredMiles = Program.MilesOf(_world.State.PositionMeters);
        double RouteMiles = Program.MilesOf(_world.Route.TotalMeters);
        double WorldHoursSpent =
            Num(_world.State.ElapsedSeconds.Seconds()) / 3600.0;
        return $"Covered {CoveredMiles:0.0} of {RouteMiles:0} miles in " +
            $"{WorldHoursSpent:0.0} world hours; rations left " +
            $"{_rationsKcal.Kcal():0} kcal.";
    }

    /// <summary>The JSON object inside a driver reply that may carry prose
    /// around it; a reply with none plans nothing.</summary>
    private static string JsonText(string Reply)
    {
        int Start = Reply.IndexOf('{');
        int End = Reply.LastIndexOf('}');
        return Start < 0 || End <= Start
            ? "{}"
            : Reply.Substring(Start, End + 1 - Start);
    }
}

/// <summary>A throwaway diagnostic: walks the golden route at one fixed
/// pace and prints the body's own row every half hour — no driver, no
/// diary, just the meters across the day.</summary>
public static class Probe
{
    public static void Run(Route Route)
    {
        var World = new World(Route);
        Console.WriteLine("time  | miles | grade | kW   | kcal/h | " +
            "store% | legs% | str% | eimd% | legs");
        World.SetIntent(new Locomotion(
            SpeedMps.Mps(Fraction.Of(4.0 / 3.6)), Direction: 1,
            LoadKg.Zero, LoadKg.From(Kilogram.Create(2.4))));
        while (World.State.PositionMeters < Route.TotalMeters)
        {
            World.Advance(Second.Seconds(Fraction.Of(1800.0)));
            var Snap = World.LastTick;
            double KcalPerHour = Num(Snap!.EffortWatts.W()) * 0.860;
            double Grade = Num(Route.StretchAt(World.State.PositionMeters)
                .GradePct.Percent());
            var Status = World.Body.GetStatus();
            Console.WriteLine(
                $"{World.HourOfDay.Hours(),5:0.0} | " +
                $"{Program.MilesOf(World.State.PositionMeters),5:0.0} | " +
                $"{Grade,+4:0.#}% | " +
                $"{Num(Snap.EffortWatts.W()) / 1000.0,4:0.00} | " +
                $"{KcalPerHour,6:0} | " +
                $"{World.Body.State.GlycogenStorePct.Percent(),6:0} | " +
                $"{World.Body.State.ReservePctOf(GroupKind.Legs).Percent(),5:0} | " +
                $"{World.Body.State.StrengthPctOf(GroupKind.Legs).Percent(),5:0} | " +
                $"{World.Body.State.EimdPct.Percent(),5:0} | " +
                $"{Status.LegsFelt}");
        }
    }
}

/// <summary>The golden route: the terrain writer's output, frozen as the
/// fixture the runs load. JSON on disk, a Route in the world.</summary>
public sealed record GoldenRoute(double RouteMiles, double RationsKcal,
    string Description, IReadOnlyList<GoldenStretch> Stretches)
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
    };

    public Route Build() => new(Stretches.Select(S =>
        new Stretch(Meter.Meters(Fraction.Of(S.Miles * Program.MetersPerMile)),
            GradePct.Pct(S.GradePct), S.SurfaceName)).ToList());

    public string ToJson()
        => JsonSerializer.Serialize(new
        {
            routeMiles = RouteMiles,
            rationsKcal = RationsKcal,
            description = Description,
            stretches = Stretches.Select(S => new
            {
                miles = S.Miles,
                gradePct = S.GradePct,
                surface = S.SurfaceName,
                note = S.Note,
            }),
        }, IndentedJsonOptions);

    public static GoldenRoute FromJson(string Json)
    {
        using var Doc = JsonDocument.Parse(Json);
        var Root = Doc.RootElement;
        var Stretches = Root.GetProperty("stretches").EnumerateArray()
            .Select(El => new GoldenStretch(
                El.GetProperty("miles").GetDouble(),
                El.GetProperty("gradePct").GetDouble(),
                El.GetProperty("surface").GetString() ?? "grass",
                El.GetProperty("note").GetString() ?? "")).ToList();
        return new GoldenRoute(
            Root.GetProperty("routeMiles").GetDouble(),
            Root.GetProperty("rationsKcal").GetDouble(),
            Root.GetProperty("description").GetString() ?? "unnamed country",
            Stretches);
    }

    public string Breakdown()
        => string.Join(Environment.NewLine, Stretches.Select((S, I) =>
            $"  {I + 1}. {S.Miles:0.00} mi, " +
            $"{S.GradePct:+0.#;-0.#;0}% {S.SurfaceName} — {S.Note}"));
}

/// <summary>One named stretch of the golden route, as the route writer
/// wrote it.</summary>
public sealed record GoldenStretch(double Miles, double GradePct,
    string SurfaceName, string Note);
