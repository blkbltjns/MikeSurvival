using System.Diagnostics;
using System.Text;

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

    private static readonly SemaphoreSlim BuildLock = new(1, 1);

    /// <summary>Runs the harness with the given arguments in a fresh temp
    /// working directory. The built binary is located from the repo root;
    /// when it is missing, the harness csproj — only that project — is
    /// built first.</summary>
    public static async Task<HarnessRun> RunAsync(string arguments)
    {
        string repoRoot = RepoRoot();
        string tempDir = Path.Combine(Path.GetTempPath(),
            "mikesurvival-e2e-judge", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string config = Configuration();
            string binary = HarnessBinaryPath(repoRoot, config);
            if (!File.Exists(binary))
            {
                await BuildHarnessAsync(repoRoot, config);
                if (!File.Exists(binary))
                    throw new InvalidOperationException(
                        "The harness build produced no binary at " + binary +
                        ". Build harness/MikeSurvival.Harness/" +
                        "MikeSurvival.Harness.csproj first.");
            }
            string fileName;
            string argumentsLine;
            if (binary.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                fileName = binary;
                argumentsLine = arguments;
            }
            else
            {
                string dll = Path.Combine(
                    Path.GetDirectoryName(binary)!,
                    "MikeSurvival.Harness.dll");
                fileName = "dotnet";
                argumentsLine = $"\"{dll}\" {arguments}".TrimEnd();
            }
            return await ExecuteAsync(tempDir, fileName, argumentsLine);
        }
        catch
        {
            TryDelete(tempDir);
            throw;
        }
    }

    /// <summary>The diaries file the default harness run writes, read and
    /// trimmed to the day logs. Fails plainly when the harness exited
    /// nonzero or wrote nothing.</summary>
    public string ReadDiaries()
    {
        if (ExitCode != 0)
            throw new InvalidOperationException(
                $"The harness exited {ExitCode}. Stderr: " +
                VerdictParser.TruncateForError(StdError) + " Stdout: " +
                VerdictParser.TruncateForError(StdOut));
        string path = Path.Combine(_tempDir, "artifacts", "plausibility",
            "diaries.md");
        if (!File.Exists(path))
            throw new InvalidOperationException(
                "The harness wrote no diaries at " + path + ". Stdout: " +
                VerdictParser.TruncateForError(StdOut));
        return JudgePrompt.ExtractDiaryArtifact(File.ReadAllText(path));
    }

    public void Dispose() => TryDelete(_tempDir);

    private static void TryDelete(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static async Task<HarnessRun> ExecuteAsync(string tempDir,
        string fileName, string argumentsLine)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = argumentsLine,
            WorkingDirectory = tempDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException(
                "The harness process did not start: " + fileName);
        Task<string> stdOut = process.StandardOutput.ReadToEndAsync();
        Task<string> stdError = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeoutMs);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw new TimeoutException(
                $"The harness did not exit within {TimeoutMs / 1000} s. " +
                "Stdout so far: " + VerdictParser.TruncateForError(await stdOut));
        }
        return new HarnessRun(tempDir, process.ExitCode,
            await stdOut, await stdError);
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (SystemException) { }
    }

    /// <summary>Builds the harness csproj into its own bin directory, when
    /// the built binary is missing. Only that project is built — never the
    /// whole solution.</summary>
    private static async Task BuildHarnessAsync(string repoRoot, string config)
    {
        await BuildLock.WaitAsync();
        try
        {
            if (File.Exists(HarnessBinaryPath(repoRoot, config))) return;
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"build " +
                    $"\"{Path.Combine(repoRoot, "harness", "MikeSurvival.Harness", "MikeSurvival.Harness.csproj")}\" " +
                    $"-c {config} --nologo -v minimal",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException(
                    "dotnet did not start — the harness binary is missing " +
                    "and it cannot be built here.");
            string output = await process.StandardOutput.ReadToEndAsync();
            string error = await process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeoutMs))
            {
                TryKill(process);
                throw new InvalidOperationException(
                    "Building the harness timed out.\n" + output + error);
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException(
                    $"Building the harness failed ({process.ExitCode}).\n" +
                    output + error);
        }
        finally
        {
            BuildLock.Release();
        }
    }

    /// <summary>The repo root, five levels up from the test assembly:
    /// bin/Config/net10.0 → project dir → tests → root.</summary>
    private static string RepoRoot() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", ".."));

    /// <summary>The build configuration the test assembly itself runs
    /// under, so the harness binary is looked for in the matching bin
    /// directory.</summary>
    private static string Configuration()
    {
        string tfmDir = AppContext.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.GetFileName(Path.GetDirectoryName(tfmDir)!);
    }

    private static string HarnessBinaryPath(string repoRoot, string config) =>
        Path.Combine(repoRoot, "harness", "MikeSurvival.Harness", "bin",
            config, "net10.0",
            OperatingSystem.IsWindows()
                ? "MikeSurvival.Harness.exe"
                : "MikeSurvival.Harness");
}
