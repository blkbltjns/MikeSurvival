namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>One agent-run in a fresh temp working directory: the agent
/// binary runs with its working directory set there, with the frozen
/// golden route copied in and the API key placed in its temp secrets file,
/// so the repo holds nothing the run touched. The diary it writes comes
/// back; the directory is deleted on dispose.</summary>
public sealed class AgentRunRun : IDisposable
{
    /// <summary>The watchdog: the unloaded day takes six to ten driver
    /// decisions, each one model call, some of them minutes long.</summary>
    public const int TimeoutMs = 1_500_000;

    private const string ProjectName = "MikeSurvival.AgentRun";
    private static readonly SemaphoreSlim BuildLock = new(1, 1);
    private static readonly string[] WatchedProjects =
        { ProjectName, "MikeSurvival.Model", "MikeSurvival.Units" };

    private readonly string _tempDir;

    private AgentRunRun(string tempDir, int exitCode, string stdOut,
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

    /// <summary>Runs the agent's unloaded walk in a fresh temp working
    /// directory.</summary>
    public static async Task<AgentRunRun> RunUnloadedAsync()
    {
        string repoRoot = TempProcessHelper.RepoRoot();
        string tempDir = TempProcessHelper.CreateTempDir();
        Directory.CreateDirectory(Path.Combine(tempDir, "artifacts", "agent"));
        Directory.CreateDirectory(Path.Combine(tempDir, "secrets"));
        try
        {
            File.Copy(
                Path.Combine(repoRoot, "artifacts", "agent", "golden-route.json"),
                Path.Combine(tempDir, "artifacts", "agent", "golden-route.json"));
            // The keys file the agent's own walk-up finds: the same
            // secrets-file mechanism the repo uses, relocated into the
            // temp working directory, never passed by environment.
            string keyText = $"OPENROUTER_API_KEY={JudgeConfig.FromKeysFile().ApiKey}\n";
            File.WriteAllText(Path.Combine(tempDir, "secrets", "api-keys.env"), keyText);

            string config = TempProcessHelper.Configuration();
            await TempProcessHelper.EnsureBuiltAsync(
                BuildLock, repoRoot, ProjectName, "agent", config, TimeoutMs, WatchedProjects);
            string binary = TempProcessHelper.BinaryPath(repoRoot, ProjectName, config);
            var (fileName, argumentsLine) = TempProcessHelper.LaunchCommand(
                binary, $"{ProjectName}.dll", "unload");
            var (exitCode, stdOut, stdError) = await TempProcessHelper.ExecuteAsync(
                tempDir, fileName, argumentsLine, "agent run", TimeoutMs);
            return new AgentRunRun(tempDir, exitCode, stdOut, stdError);
        }
        catch
        {
            TempProcessHelper.TryDelete(tempDir);
            throw;
        }
    }

    /// <summary>The diary the agent run writes, read whole. Fails when the
    /// run exited nonzero or wrote nothing.</summary>
    public string ReadDiary()
    {
        if (ExitCode != 0)
            throw new InvalidOperationException(
                $"The agent run exited {ExitCode}. Stderr: " +
                VerdictParser.TruncateForError(StdError) + " Stdout: " +
                VerdictParser.TruncateForError(StdOut));
        string path = Path.Combine(_tempDir, "artifacts", "agent", "diary.md");
        if (!File.Exists(path))
            throw new InvalidOperationException(
                "The agent run wrote no diary at " + path + ". Stdout: " +
                VerdictParser.TruncateForError(StdOut));
        return File.ReadAllText(path);
    }

    public void Dispose() => TempProcessHelper.TryDelete(_tempDir);
}
