using System;
using System.IO;

namespace MikeSurvival.GpuCompute;

internal static class TemporaryPublication
{
    public static FileStream Open(long bytes)
    {
        if (bytes <= 0L)
            throw new ArgumentOutOfRangeException(nameof(bytes), "Watershed temporary publication size must be positive.");

        string directory = Path.GetTempPath();
        CheckFreeSpace(directory, bytes);

        var options = new FileStreamOptions
        {
            Access = FileAccess.ReadWrite,
            Mode = FileMode.CreateNew,
            Share = FileShare.None,
            Options = FileOptions.DeleteOnClose,
            PreallocationSize = bytes,
            BufferSize = 1 << 20
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        var file = new FileStream(Path.Combine(directory, Path.GetRandomFileName()), options);
        try
        {
            if (OperatingSystem.IsWindows())
                File.SetAttributes(file.SafeFileHandle, FileAttributes.Temporary);
            file.SetLength(bytes);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static void CheckFreeSpace(string directory, long requiredBytes)
    {
        long availableBytes;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                string? root = Path.GetPathRoot(directory);
                // Skip DriveInfo for UNC roots (\\server\share) where DriveInfo throws ArgumentException.
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                    return;
                availableBytes = new DriveInfo(root).AvailableFreeSpace;
            }
            else
            {
                availableBytes = new DriveInfo(directory).AvailableFreeSpace;
            }
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (DriveNotFoundException)
        {
            return;
        }
        catch (IOException)
        {
            return;
        }

        if (availableBytes < requiredBytes)
            throw new IOException($"Watershed publication needs {requiredBytes} bytes of temporary storage ({availableBytes} available).");
    }
}
