using System;
using System.IO;
using System.Reflection;

namespace MikeSurvival.GpuCompute;

internal static class EmbeddedShaders
{
    public static string Load(string fileName)
    {
        Assembly asm = typeof(EmbeddedShaders).Assembly;
        string resourceName = $"MikeSurvival.GpuCompute.Shaders.{fileName}";
        using Stream? stream = asm.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            string available = string.Join(", ", asm.GetManifestResourceNames());
            throw new InvalidOperationException(
                $"Embedded compute shader resource '{resourceName}' not found. Available: [{available}]");
        }
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
