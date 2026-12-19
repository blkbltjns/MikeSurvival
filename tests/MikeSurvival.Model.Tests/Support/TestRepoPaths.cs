using System;
using System.IO;

namespace MikeSurvival.Model.Tests;

internal static class TestRepoPaths
{
    public static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "MikeSurvival.slnx")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException($"Could not locate MikeSurvival.slnx above {AppContext.BaseDirectory}");
    }
}
