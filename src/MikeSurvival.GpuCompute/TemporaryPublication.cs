using System;
using System.IO;

namespace MikeSurvival.GpuCompute;

internal static class TemporaryPublication
{
    public static FileStream Open(long bytes)
    {
        string directory=Path.GetTempPath();
        if (OperatingSystem.IsWindows())
        {
            var drive=new DriveInfo(Path.GetPathRoot(directory)!);
            if (drive.AvailableFreeSpace<bytes)
                throw new IOException($"Watershed publication needs {bytes} bytes of temporary storage.");
        }
        var options=new FileStreamOptions
        {
            Access=FileAccess.ReadWrite,Mode=FileMode.CreateNew,Share=FileShare.None,
            Options=FileOptions.DeleteOnClose,PreallocationSize=bytes,BufferSize=1<<20
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
        var file=new FileStream(Path.Combine(directory,Path.GetRandomFileName()),options);
        try
        {
            if (OperatingSystem.IsWindows()) File.SetAttributes(file.SafeFileHandle,FileAttributes.Temporary);
            file.SetLength(bytes);
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}
