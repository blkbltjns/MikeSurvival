using System.Globalization;
using System.Text.Json;
using MikeSurvival.Model;

namespace MikeSurvival.AgentRun;

/// <summary>The agent run's entry point: loads the frozen golden route,
/// hands the survivor to the LLM driver, and writes the diary. Supported
/// modes: default (loaded), <c>unload</c> (no pack), <c>write-route</c>,
/// and <c>probe</c> (fixed-pace diagnostic).</summary>
public static class Program
{
    public const double DefaultRouteMiles = 20.0;
    public const double DefaultRationsKcalPerMile = 80.0;

    /// <summary>Hours between driver decisions, world time.</summary>
    public const double DecisionHours = 2.0;

    /// <summary>Minutes inside one driver step, world time.</summary>
    public const double StepMinutes = 30.0;

    internal const double MetersPerMile = 1609.344;

    /// <summary>Surface names the route writer may choose; anything else
    /// falls back to grass.</summary>
    public static readonly string[] SurfaceNames =
    {
        "road", "grass", "dirt", "rock", "stone", "gravel", "forest",
        "snow", "ice", "sand", "mud",
    };

    private static readonly HashSet<string> ValidSurfaceNames =
        new(SurfaceNames, StringComparer.OrdinalIgnoreCase);

    internal static double Num(Fraction quantity) => quantity.ToDisplayDouble();

    internal static double MilesOf(Meter positionMeters)
        => Num(positionMeters.Meters()) / MetersPerMile;

    internal static string NormalizeSurfaceName(string? rawSurface)
    {
        string normalized = (rawSurface ?? "grass").Trim().ToLowerInvariant();
        return ValidSurfaceNames.Contains(normalized) ? normalized : "grass";
    }

    public static async Task<int> Main(string[] args)
    {
        string goldenPath = Path.Combine("artifacts", "agent", "golden-route.json");

        if (args.Length > 0)
        {
            switch (args[0])
            {
                case "write-route":
                    return await RunWriteRouteAsync(args, goldenPath);
                case "probe":
                    return RunProbe(args, goldenPath);
                case "unload":
                    if (args.Length != 1)
                        return UsageError($"Unexpected argument(s) for 'unload': {string.Join(" ", args[1..])}");
                    return await RunDrivenTrekAsync(goldenPath, carryPack: false);
                default:
                    return UsageError($"Unknown command or option '{args[0]}'.");
            }
        }

        return await RunDrivenTrekAsync(goldenPath, carryPack: true);
    }

    private static async Task<int> RunWriteRouteAsync(string[] args, string goldenPath)
    {
        if (args.Length > 3)
            return UsageError("Too many arguments for 'write-route'.");

        double routeMiles = DefaultRouteMiles;
        if (args.Length >= 2)
        {
            if (!TryParsePositiveFinite(args[1], out routeMiles))
                return UsageError($"Invalid route miles '{args[1]}'; expected a positive number.");
        }

        double rationsKcal = DefaultRationsKcalPerMile * routeMiles;
        if (args.Length == 3)
        {
            if (!TryParseNonNegativeFinite(args[2], out rationsKcal))
                return UsageError($"Invalid rations kcal '{args[2]}'; expected a non-negative number.");
        }

        using var routeLlm = new Llm(Llm.ApiKeyFromKeysFile());
        GoldenRoute golden = await WriteRouteAsync(routeLlm, routeMiles, rationsKcal);
        Directory.CreateDirectory(Path.GetDirectoryName(goldenPath)!);
        File.WriteAllText(goldenPath, golden.ToJson());
        Console.WriteLine($"Golden route written to {goldenPath}");
        Console.WriteLine(golden.Breakdown());
        return 0;
    }

    private static int RunProbe(string[] args, string goldenPath)
    {
        if (!File.Exists(goldenPath))
            throw MissingGoldenRouteException(goldenPath);

        GoldenRoute route = GoldenRoute.FromJson(File.ReadAllText(goldenPath));
        LoadKg? packLoadKg = null;
        FoodFraction? foodFraction = null;
        bool ambientHydration = true;

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "unload":
                    packLoadKg = LoadKg.Zero;
                    break;
                case "--pack-kg":
                    if (i + 1 >= args.Length || !TryParseNonNegativeFinite(args[++i], out double packKg))
                        return UsageError("Invalid value for --pack-kg; expected a non-negative number.");
                    packLoadKg = LoadKg.Kg(packKg);
                    break;
                case "--food-frac":
                    if (i + 1 >= args.Length || !TryParseNonNegativeFinite(args[++i], out double foodFrac) || foodFrac > 1.0)
                        return UsageError("Invalid value for --food-frac; expected a number in [0, 1].");
                    foodFraction = FoodFraction.Fraction(foodFrac);
                    break;
                case "--no-ambient-hydration":
                    ambientHydration = false;
                    break;
                default:
                    return UsageError($"Unknown probe option '{args[i]}'.");
            }
        }

        Probe.Run(route.Build(), packLoadKg, foodFraction, ambientHydration);
        return 0;
    }

    private static async Task<int> RunDrivenTrekAsync(string goldenPath, bool carryPack)
    {
        if (!File.Exists(goldenPath))
            throw MissingGoldenRouteException(goldenPath);

        GoldenRoute route = GoldenRoute.FromJson(File.ReadAllText(goldenPath));
        Console.WriteLine("Route: " + route.Description);
        Console.WriteLine(route.Breakdown());
        using var runLlm = new Llm(Llm.ApiKeyFromKeysFile());
        var run = new SurvivorRun(route.Build(), route.RationsKcal, runLlm, carryPack);
        await run.RunAsync();
        string dir = Path.GetDirectoryName(goldenPath)!;
        string diaryPath = Path.Combine(dir, "diary.md");
        File.WriteAllText(diaryPath, run.DiaryText());
        Console.WriteLine($"Diary written to {diaryPath}");
        Console.WriteLine(run.SummaryLine());
        return 0;
    }

    private static InvalidOperationException MissingGoldenRouteException(string goldenPath)
        => new("No golden route at " + goldenPath +
            " — run `dotnet run --project harness/MikeSurvival.AgentRun -- write-route` once to write it.");

    private static int UsageError(string message)
    {
        Console.Error.WriteLine(message);
        Console.Error.WriteLine("Usage:");
        Console.Error.WriteLine("  MikeSurvival.AgentRun                             Run loaded trek");
        Console.Error.WriteLine("  MikeSurvival.AgentRun unload                      Run unloaded trek");
        Console.Error.WriteLine("  MikeSurvival.AgentRun write-route [miles] [kcal]  Generate golden-route.json");
        Console.Error.WriteLine("  MikeSurvival.AgentRun probe [unload] [--pack-kg <kg>] [--food-frac <0..1>] [--no-ambient-hydration]");
        return 2;
    }

    private static bool TryParsePositiveFinite(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value)
            && value > 0.0;

    private static bool TryParseNonNegativeFinite(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value)
            && value >= 0.0;

    /// <summary>Asks the model to write the route once, validates and scales
    /// stretches so rounded miles sum exactly to <paramref name="routeMiles"/>,
    /// clamps grades to trail bounds, and returns the frozen route.</summary>
    public static async Task<GoldenRoute> WriteRouteAsync(
        Llm llm,
        double routeMiles = DefaultRouteMiles,
        double? rationsKcal = null)
    {
        if (!double.IsFinite(routeMiles) || routeMiles <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(routeMiles), "Route miles must be positive and finite.");
        double resolvedRationsKcal = rationsKcal ?? DefaultRationsKcalPerMile * routeMiles;
        if (!double.IsFinite(resolvedRationsKcal) || resolvedRationsKcal < 0.0)
            throw new ArgumentOutOfRangeException(nameof(rationsKcal), "Rations kcal must be finite and non-negative.");

        string routeMilesText = routeMiles.ToString("0.##", CultureInfo.InvariantCulture);
        string systemPrompt =
            "You are a wilderness route writer for a survival simulation. " +
            "You answer with JSON only — no prose outside it.";
        string userPrompt =
            $"Write one continuous wilderness route of exactly {routeMilesText} miles\n" +
            "for a survivor on foot. It must sound like real country: named\n" +
            "stretches a hiker would recognize, sensible order (valleys first,\n" +
            "high ground in the middle if there is a pass), grades a real trail\n" +
            "could hold. Answer with JSON of exactly this shape:\n" +
            "{\"description\": \"one sentence naming the country\",\n" +
            "  \"stretches\": [{\"miles\": 4.5, \"gradePct\": 2, \"surface\": \"dirt\",\n" +
            "                 \"note\": \"valley track along the creek\"}]}\n" +
            $"Rules: the miles must sum to {routeMilesText}; gradePct is the whole\n" +
            "stretch's average grade, between -15 and 20 (positive climbing in\n" +
            "the direction of travel); surface is one of\n" +
            $"{string.Join(", ", SurfaceNames)}; 4 to 8 stretches; every stretch\n" +
            "has a short note.";

        using var doc = JsonDocument.Parse(ExtractJson(
            await llm.CompleteAsync(systemPrompt, userPrompt)));
        string description =
            doc.RootElement.TryGetProperty("description", out var descEl)
            && descEl.ValueKind == JsonValueKind.String
                ? descEl.GetString() ?? "unnamed country"
                : "unnamed country";

        var rawStretches = new List<GoldenStretch>();
        double totalMiles = 0.0;
        foreach (JsonElement element in doc.RootElement.GetProperty("stretches").EnumerateArray())
        {
            double stretchMiles = element.GetProperty("miles").GetDouble();
            if (!double.IsFinite(stretchMiles) || stretchMiles <= 0.0)
                throw new InvalidOperationException(FormattableString.Invariant(
                    $"Route writer returned non-positive or non-finite stretch miles ({stretchMiles})."));

            double rawGradePct = element.GetProperty("gradePct").GetDouble();
            if (!double.IsFinite(rawGradePct))
                throw new InvalidOperationException(FormattableString.Invariant(
                    $"Route writer returned non-finite gradePct ({rawGradePct})."));
            double gradePct = Math.Clamp(rawGradePct, -15.0, 20.0);

            string surface = NormalizeSurfaceName(element.GetProperty("surface").GetString());
            string note = element.TryGetProperty("note", out var noteEl)
                && noteEl.ValueKind == JsonValueKind.String
                ? noteEl.GetString() ?? ""
                : "";

            totalMiles += stretchMiles;
            rawStretches.Add(new GoldenStretch(stretchMiles, gradePct, surface, note));
        }

        if (rawStretches.Count == 0 || !double.IsFinite(totalMiles) || totalMiles <= 0.0)
            throw new InvalidOperationException(FormattableString.Invariant(
                $"Route writer returned invalid stretch list (count={rawStretches.Count}, total={totalMiles})."));

        double targetMiles = Math.Round(routeMiles, 3);
        if (targetMiles < 0.001 * rawStretches.Count)
            throw new InvalidOperationException(FormattableString.Invariant(
                $"Route target {targetMiles:0.###} miles is too short for {rawStretches.Count} stretches."));

        double scale = targetMiles / totalMiles;
        var scaledStretches = new List<GoldenStretch>(rawStretches.Count);
        double runningSum = 0.0;
        for (int i = 0; i < rawStretches.Count; i++)
        {
            double roundedMiles;
            if (i < rawStretches.Count - 1)
            {
                double maxAllowed = Math.Round(
                    targetMiles - runningSum - 0.001 * (rawStretches.Count - 1 - i), 3);
                roundedMiles = Math.Clamp(
                    Math.Round(rawStretches[i].Miles * scale, 3), 0.001, Math.Max(0.001, maxAllowed));
                runningSum = Math.Round(runningSum + roundedMiles, 3);
            }
            else
            {
                roundedMiles = Math.Round(targetMiles - runningSum, 3);
            }
            scaledStretches.Add(rawStretches[i] with { Miles = roundedMiles });
        }

        return new GoldenRoute(targetMiles, resolvedRationsKcal, description, scaledStretches);
    }

    /// <summary>The JSON object inside a reply that may carry prose around
    /// it; when <paramref name="fallback"/> is null, throws if none is found.</summary>
    internal static string ExtractJson(string reply, string? fallback = null)
    {
        int start = reply.IndexOf('{');
        int end = reply.LastIndexOf('}');
        if (start < 0 || end <= start)
            return fallback ?? throw new InvalidOperationException(
                "The reply held no JSON object: " + reply);
        return reply.Substring(start, end + 1 - start);
    }
}
