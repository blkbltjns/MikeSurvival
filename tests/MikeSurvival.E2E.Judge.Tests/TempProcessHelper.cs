using System.Diagnostics;
using System.Text;

namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>Shared process-execution, build-on-demand, and temp-directory
/// cleanup helpers for the E2E harness and agent runners.</summary>
internal static class TempProcessHelper
{
    public static string CreateTempDir()
    {
        string tempDir = Path.Combine(Path.GetTempPath(),
            "mikesurvival-e2e-judge", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        return tempDir;
    }

    public static void TryDelete(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (SystemException) { }
    }

    /// <summary>The repo root, five levels up from the test assembly:
    /// bin/Config/net10.0 -> project dir -> tests -> root.</summary>
    public static string RepoRoot() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", ".."));

    /// <summary>The build configuration the test assembly itself runs under.</summary>
    public static string Configuration()
    {
        string tfmDir = AppContext.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.GetFileName(Path.GetDirectoryName(tfmDir)!);
    }

    public static string BinaryPath(string repoRoot, string projectName, string config) =>
        Path.Combine(repoRoot, "harness", projectName, "bin", config, "net10.0",
            OperatingSystem.IsWindows() ? $"{projectName}.exe" : projectName);

    public static (string FileName, string ArgumentsLine) LaunchCommand(
        string binary, string dllName, string arguments)
    {
        if (binary.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return (binary, arguments);
        string dll = Path.Combine(Path.GetDirectoryName(binary)!, dllName);
        return ("dotnet", $"\"{dll}\" {arguments}".TrimEnd());
    }

    public static DateTime NewestSourceTime(string repoRoot, params string[] projects)
    {
        DateTime newest = DateTime.MinValue;
        string objSeg = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";
        string binSeg = $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}";
        foreach (string project in projects)
        {
            string dir = Path.Combine(repoRoot, "harness", project);
            if (!Directory.Exists(dir))
                dir = Path.Combine(repoRoot, "src", project);
            foreach (string file in Directory.EnumerateFiles(dir, "*.cs",
                         SearchOption.AllDirectories))
            {
                if (file.Contains(objSeg, StringComparison.OrdinalIgnoreCase)
                    || file.Contains(binSeg, StringComparison.OrdinalIgnoreCase))
                    continue;
                DateTime time = File.GetLastWriteTimeUtc(file);
                if (time > newest) newest = time;
            }
        }
        return newest;
    }

    public static async Task EnsureBuiltAsync(
        SemaphoreSlim buildLock,
        string repoRoot,
        string projectName,
        string label,
        string config,
        int timeoutMs,
        params string[] watchedProjects)
    {
        string binary = BinaryPath(repoRoot, projectName, config);
        bool IsStale() => !File.Exists(binary)
            || (watchedProjects.Length > 0
                && NewestSourceTime(repoRoot, watchedProjects) > File.GetLastWriteTimeUtc(binary));

        if (!IsStale()) return;

        await buildLock.WaitAsync();
        try
        {
            if (!IsStale()) return;
            string csproj = Path.Combine(repoRoot, "harness", projectName, $"{projectName}.csproj");
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"build \"{csproj}\" -c {config} --nologo -v minimal",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException(
                    $"dotnet did not start — the {label} binary is missing " +
                    "and it cannot be built here.");
            Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
            Task<string> errorTask = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(timeoutMs);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                throw new InvalidOperationException(
                    $"Building the {label} timed out.\n{await outputTask}{await errorTask}");
            }
            string output = await outputTask;
            string error = await errorTask;
            if (process.ExitCode != 0)
                throw new InvalidOperationException(
                    $"Building the {label} failed ({process.ExitCode}).\n{output}{error}");
            if (!File.Exists(binary))
                throw new InvalidOperationException(
                    $"The {label} build produced no binary at {binary}. Build {csproj} first.");
        }
        finally
        {
            buildLock.Release();
        }
    }

    public static async Task<(int ExitCode, string StdOut, string StdError)> ExecuteAsync(
        string workingDir, string fileName, string argumentsLine, string label, int timeoutMs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = argumentsLine,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException(
                $"The {label} process did not start: {fileName}");
        Task<string> stdOut = process.StandardOutput.ReadToEndAsync();
        Task<string> stdError = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(timeoutMs);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw new TimeoutException(
                $"The {label} did not exit within {timeoutMs / 1000} s. " +
                "Stdout so far: " + VerdictParser.TruncateForError(await stdOut));
        }
        return (process.ExitCode, await stdOut, await stdError);
    }
}
