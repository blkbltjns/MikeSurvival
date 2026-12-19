using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MikeSurvival.Harness;

/// <summary>Manual multi-judge verdict panel merger (<c>MikeSurvival.Harness check</c>):
/// verifies at least two independent judge files, checks day coverage, schema
/// consistency, and unanimity, and overwrites <c>verdicts-log.jsonl</c> with
/// the latest run.</summary>
public static class VerdictPanelChecker
{
    private const int MinimumJudgeCount = 2;

    public static int Run(string artifactsDirPath)
    {
        string? repoRoot = FindRepoRoot();
        if (repoRoot is null)
        {
            Console.WriteLine(
                "No model sources (src/MikeSurvival.Model/MikeSurvival.Model.csproj) found from the " +
                "harness location or the working directory — cannot stamp the model hash.");
            return 3;
        }

        string hashModel = ComputeModelHash(repoRoot);
        if (!Directory.Exists(artifactsDirPath))
        {
            Console.WriteLine($"Artifacts directory '{artifactsDirPath}' does not exist — the panel has not ruled yet.");
            return 2;
        }

        string[] judgeFiles = Directory.GetFiles(artifactsDirPath, "verdicts-judge-*.json");
        if (judgeFiles.Length < MinimumJudgeCount)
        {
            Console.WriteLine(
                $"Need at least {MinimumJudgeCount} verdicts-judge-*.json files for a panel check (found {judgeFiles.Length}).");
            return 2;
        }

        var judgePanel = new List<(string Judge, List<PanelVerdict> Verdicts)>();
        var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        foreach (string file in judgeFiles.OrderBy(path => path, StringComparer.Ordinal))
        {
            string fileName = Path.GetFileName(file);
            string judge = Path.GetFileNameWithoutExtension(file)["verdicts-".Length..];
            List<PanelVerdict>? verdicts;
            try
            {
                verdicts = JsonSerializer.Deserialize<List<PanelVerdict>>(
                    File.ReadAllText(file), jsonOptions);
            }
            catch (JsonException error)
            {
                Console.WriteLine($"Invalid JSON in {fileName}: {error.Message}");
                return 2;
            }

            if (verdicts is null || verdicts.Count == 0)
            {
                Console.WriteLine($"Empty or null verdict list in {fileName}.");
                return 2;
            }

            var seenDays = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PanelVerdict verdict in verdicts)
            {
                if (verdict is null)
                {
                    Console.WriteLine($"Null verdict entry in {fileName}.");
                    return 2;
                }
                if (string.IsNullOrWhiteSpace(verdict.Day))
                {
                    Console.WriteLine($"Missing day title in {fileName}.");
                    return 2;
                }
                if (verdict.ImplausibleElements is null)
                {
                    Console.WriteLine($"Missing implausibleElements array for '{verdict.Day}' in {fileName}.");
                    return 2;
                }
                if (!seenDays.Add(verdict.Day.Trim()))
                {
                    Console.WriteLine($"Duplicate day verdict '{verdict.Day}' in {fileName}.");
                    return 2;
                }
                bool consistent = verdict.Plausible == (verdict.ImplausibleElements.Count == 0);
                if (!consistent)
                {
                    Console.WriteLine(
                        $"Inconsistent verdict for '{verdict.Day}' in {fileName}: " +
                        $"plausible={verdict.Plausible} with {verdict.ImplausibleElements.Count} implausible element(s).");
                    return 2;
                }
            }

            judgePanel.Add((judge, verdicts));
        }

        var verdictDays = judgePanel
            .SelectMany(panel => panel.Verdicts.Select(verdict => verdict.Day.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var verdictResults = new List<object>();
        int dayFailures = 0;
        foreach (string day in verdictDays)
        {
            var dayVerdicts = new List<(string Judge, PanelVerdict Verdict)>();
            var missingJudges = new List<string>();
            foreach (var panel in judgePanel)
            {
                PanelVerdict? match = panel.Verdicts.FirstOrDefault(
                    v => string.Equals(v.Day.Trim(), day, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                    missingJudges.Add(panel.Judge);
                else
                    dayVerdicts.Add((panel.Judge, match));
            }

            bool anyMissing = missingJudges.Count > 0;
            bool anyImplausible = dayVerdicts.Any(r => !r.Verdict.Plausible || r.Verdict.ImplausibleElements.Count > 0);
            bool disagreement = !anyMissing
                && dayVerdicts.Select(r => r.Verdict.Plausible).Distinct().Count() > 1;
            string outcome = anyMissing ? "missing"
                : disagreement ? "disagreement"
                : anyImplausible ? "implausible"
                : "plausible";

            if (outcome != "plausible")
                dayFailures++;

            verdictResults.Add(new
            {
                day,
                outcome,
                missingJudges,
                rulings = dayVerdicts.Select(r => new
                {
                    judge = r.Judge,
                    r.Verdict.Plausible,
                    r.Verdict.ImplausibleElements,
                    r.Verdict.Notes,
                }),
            });

            if (anyMissing)
            {
                Console.WriteLine($"MISSING: {day} — omitted by: {string.Join(", ", missingJudges)}");
            }
            else if (disagreement)
            {
                Console.WriteLine($"DISAGREEMENT: {day} — " +
                    string.Join(" | ", dayVerdicts.Select(r => FormatRulingSummary(r.Judge, r.Verdict))));
            }
            else if (anyImplausible)
            {
                Console.WriteLine($"IMPLAUSIBLE: {day} — " +
                    string.Join(" | ", dayVerdicts
                        .Where(r => !r.Verdict.Plausible || r.Verdict.ImplausibleElements.Count > 0)
                        .Select(r => FormatRulingSummary(r.Judge, r.Verdict))));
            }
        }

        string logEntryJson = JsonSerializer.Serialize(new
        {
            timestamp = DateTime.UtcNow.ToString("o"),
            hashModel,
            verdictResults,
        });
        File.WriteAllText(
            Path.Combine(artifactsDirPath, "verdicts-log.jsonl"),
            logEntryJson + Environment.NewLine);

        Console.WriteLine(dayFailures == 0
            ? $"Check passed — all {verdictDays.Count} day(s) plausible across {judgePanel.Count} judge(s). Logged ({hashModel})."
            : $"Check failed — {dayFailures} day(s) need diagnosis. Logged ({hashModel}).");
        return dayFailures == 0 ? 0 : 1;
    }

    private static string FormatRulingSummary(string judge, PanelVerdict verdict)
    {
        if (verdict.Plausible && verdict.ImplausibleElements.Count == 0)
            return $"[{judge}] plausible";
        string elements = verdict.ImplausibleElements.Count > 0
            ? $" ({string.Join("; ", verdict.ImplausibleElements)})"
            : "";
        return $"[{judge}] implausible{elements}: {verdict.Notes}";
    }

    /// <summary>Locates the repository root: the nearest enclosing directory of
    /// the harness assembly's own location or of the working directory that
    /// holds the model's sources; null when neither finds them.</summary>
    private static string? FindRepoRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            string? dir = start;
            for (int depth = 0; depth < 12 && dir is not null; depth++)
            {
                if (File.Exists(Path.Combine(dir, "src", "MikeSurvival.Model", "MikeSurvival.Model.csproj")))
                    return dir;
                dir = Path.GetDirectoryName(dir);
            }
        }
        return null;
    }

    /// <summary>Hashes the model and units sources into every verdict log entry.</summary>
    private static string ComputeModelHash(string repoRoot)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendDirectorySources(sha, Path.Combine(repoRoot, "src", "MikeSurvival.Model"));
        AppendDirectorySources(sha, Path.Combine(repoRoot, "src", "MikeSurvival.Units"));
        return Convert.ToHexString(sha.GetHashAndReset())[..12].ToLowerInvariant();
    }

    private static void AppendDirectorySources(IncrementalHash sha, string rootDir)
    {
        foreach (string file in Directory.EnumerateFiles(rootDir, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
            {
                string rel = Path.GetRelativePath(rootDir, path).Replace('\\', '/');
                return !rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
                    && !rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(path) != "IsExternalInit.cs";
            })
            .OrderBy(path => Path.GetRelativePath(rootDir, path).Replace('\\', '/'), StringComparer.Ordinal))
        {
            sha.AppendData(File.ReadAllBytes(file));
        }
    }
}

public sealed record PanelVerdict(
    string Day,
    bool Plausible,
    [property: JsonPropertyName("implausibleElements")] List<string> ImplausibleElements,
    string Notes);
