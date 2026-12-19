using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace MikeSurvival.GpuCompute;

internal static class EmbeddedShaders
{
    private static readonly Dictionary<string, string> s_includeDirectives = new(StringComparer.Ordinal)
    {
        // Existing watershed shader snippets
        ["// @watershed_terrain"] = "watershed_terrain.glsl",
        ["// @watershed_profiles"] = "watershed_profiles.glsl",
        ["// @loss_ledger"] = "watershed_loss.glsl",
        ["// @watershed_amr_common"] = "watershed_amr_common.glsl",
        ["// @watershed_pages"] = "watershed_pages.glsl",

        // Stage B shared shader snippets
        ["// @clasts"] = "stageb_clasts.glsl",
        ["// @materials"] = "stageb_materials.glsl",
        ["// @stageb_common"] = "stageb_common.glsl",

        // Shared watershed shader snippets
        ["// @watershed_amr_access"] = "watershed_amr_access.glsl",
        ["// @watershed_bed_common"] = "watershed_bed_common.glsl",
        ["// @watershed_vert_common"] = "watershed_vert_common.glsl",
    };

    public static string Load(string fileName)
    {
        var activeStack = new HashSet<string>(StringComparer.Ordinal);
        return LoadCore(fileName, activeStack);
    }

    private static string LoadCore(string fileName, HashSet<string> activeStack)
    {
        if (!activeStack.Add(fileName))
            throw new InvalidOperationException($"Cyclic embedded shader include detected: '{fileName}'.");

        try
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
            string source = reader.ReadToEnd();
            if (!source.Contains("// @", StringComparison.Ordinal))
                return source;

            var sb = new StringBuilder(source.Length);
            int pos = 0;
            while (pos < source.Length)
            {
                int nl = source.IndexOf('\n', pos);
                int lineEnd = nl >= 0 ? nl : source.Length;
                ReadOnlySpan<char> line = source.AsSpan(pos, lineEnd - pos).Trim();
                if (line.StartsWith("// @", StringComparison.Ordinal))
                {
                    string directive = line.ToString();
                    if (!s_includeDirectives.TryGetValue(directive, out string? includeFile))
                        throw new InvalidOperationException(
                            $"Unknown embedded shader include directive '{directive}' in '{fileName}'.");

                    sb.Append(LoadCore(includeFile, activeStack));
                    if (nl > pos && source[nl - 1] == '\r')
                        sb.Append("\r\n");
                    else if (nl >= 0)
                        sb.Append('\n');
                }
                else
                {
                    int copyEnd = nl >= 0 ? nl + 1 : source.Length;
                    sb.Append(source, pos, copyEnd - pos);
                }
                pos = nl >= 0 ? nl + 1 : source.Length;
            }
            return sb.ToString();
        }
        finally
        {
            activeStack.Remove(fileName);
        }
    }
}
