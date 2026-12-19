using System;
using System.IO;

namespace MikeSurvival.Model.Tests;

/// <summary>Owns a unique temporary disk-cache file path and deletes it safely on disposal.</summary>
internal sealed class TempCacheFile : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(),
        $"ms-ws-{Guid.NewGuid():N}.bin");

    public static implicit operator string(TempCacheFile file) => file.Path;

    public void Dispose()
    {
        try
        {
            if (File.Exists(Path))
                File.Delete(Path);
        }
        catch
        {
            // Best-effort cleanup of temp file in tests.
        }
    }
}
