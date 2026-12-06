namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>One harness run in a fresh temp working directory: the built
/// harness binary runs with its working directory set there, its stdout and
/// stderr come back, and the directory is deleted on dispose. The harness
/// writes its artifacts relative to the working directory, so nothing
/// lands in the repo.</summary>
public sealed class HarnessRun : IDisposable
{
    /// <summary>The watchdog, not part of what any test asserts: a hung
    /// harness run fails instead of hanging the suite.</summary>
    public const int TimeoutMs = 300_000;

    private const string ProjectName = "MikeSurvival.Harness";
    private static readonly SemaphoreSlim BuildLock = new(1, 1);
    private static readonly string[] WatchedProjects =
        { ProjectName, "MikeSurvival.Model", "MikeSurvival.Units" };

    private readonly string _tempDir;

    private HarnessRun(string tempDir, int exitCode, string stdOut,
        string stdError)
    {
        _tempDir = tempDir;
        ExitCode = exitCode;
        StdOut = stdOut;
        StdError = stdError;
    }

    public int ExitCode { get; }
    public string StdOut { get; }
    public string StdError { get; }

    /// <summary>Runs the harness with the given arguments in a fresh temp
    /// working directory. The built binary is located from the repo root;
    /// when missing or stale, the harness csproj is built first.</summary>
    public static async Task<HarnessRun> RunAsync(string arguments)
    {
        string repoRoot = TempProcessHelper.RepoRoot();
        string tempDir = TempProcessHelper.CreateTempDir();
        try
        {
            string config = TempProcessHelper.Configuration();
            await TempProcessHelper.EnsureBuiltAsync(
                BuildLock, repoRoot, ProjectName, "harness", config, TimeoutMs, WatchedProjects);
            string binary = TempProcessHelper.BinaryPath(repoRoot, ProjectName, config);
            var (fileName, argumentsLine) = TempProcessHelper.LaunchCommand(
                binary, $"{ProjectName}.dll", arguments);
            var (exitCode, stdOut, stdError) = await TempProcessHelper.ExecuteAsync(
                tempDir, fileName, argumentsLine, "harness", TimeoutMs);
            return new HarnessRun(tempDir, exitCode, stdOut, stdError);
        }
        catch
        {
            TempProcessHelper.TryDelete(tempDir);
            throw;
        }
    }

    /// <summary>The diaries file the default harness run writes, read and
    /// trimmed to the day logs. Fails plainly when the harness exited
    /// nonzero or wrote nothing.</summary>
    public string ReadDiaries() => ReadArtifact("diaries.md", "diaries");

    /// <summary>The vitals diaries written by <c>MikeSurvival.Harness vitals</c>,
    /// trimmed to the day headings.</summary>
    public string ReadVitalsDiaries() => ReadArtifact("vitals-diaries.md", "vitals diaries");

    /// <summary>The short-timescale diaries written by <c>MikeSurvival.Harness short</c>,
    /// trimmed to the day headings.</summary>
    public string ReadShortDiaries() => ReadArtifact("short-diaries.md", "short-timescale diaries");

    private string ReadArtifact(string fileName, string label)
    {
        if (ExitCode != 0)
            throw new InvalidOperationException(
                $"The harness exited {ExitCode}. Stderr: " +
                VerdictParser.TruncateForError(StdError) + " Stdout: " +
                VerdictParser.TruncateForError(StdOut));
        string path = Path.Combine(_tempDir, "artifacts", "plausibility", fileName);
        if (!File.Exists(path))
            throw new InvalidOperationException(
                $"The harness wrote no {label} at {path}. Stdout: " +
                VerdictParser.TruncateForError(StdOut));
        return JudgePrompt.ExtractDiaryArtifact(File.ReadAllText(path));
    }

    public void Dispose() => TempProcessHelper.TryDelete(_tempDir);
}
