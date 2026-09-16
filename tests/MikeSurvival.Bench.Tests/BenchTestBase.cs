using MikeSurvival.BodyBench;

namespace MikeSurvival.Bench.Tests;

/// <summary>Shared plumbing for the bench tests: the repo root (for the
/// curated scripts) and executors pointed at per-test artifact directories
/// under the temp dir, so tests never write into the repo.</summary>
public static class BenchTestBase
{
    public static string RepoRoot()
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", ".."));

    public static string ScenariosDir()
        => Path.Combine(RepoRoot(), "scenarios");

    public static string MarchDayScriptPath()
        => Path.Combine(RepoRoot(), "scenarios", "march-day.bench");

    public static string CreateTempArtifacts(string Tag)
    {
        string Dir = Path.Combine(Path.GetTempPath(),
            "bench-tests", Tag, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
        return Dir;
    }

    public static Executor NewExecutor(string Tag)
    {
        var Executor = new Executor
        {
            ArtifactsDirectory = CreateTempArtifacts(Tag),
            ScenariosDirectory = ScenariosDir(),
        };
        return Executor;
    }
}
