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
        var source = reader.ReadToEnd();
        const string terrain = "// @watershed_terrain";
        if (source.Contains(terrain)) source=source.Replace(terrain, Load("watershed_terrain.glsl"));
        const string profiles = "// @watershed_profiles";
        if (source.Contains(profiles)) source=source.Replace(profiles, Load("watershed_profiles.glsl"));
        const string active = "// @active_surface";
        if (source.Contains(active)) source=source.Replace(active, Load("watershed_active.glsl"));
        const string wet = "// @wet_records";
        if (source.Contains(wet)) source=source.Replace(wet,Load("watershed_records.glsl"));
        const string groundwater = "// @groundwater";
        if (source.Contains(groundwater))
            source = source.Replace(groundwater, Load("watershed_2m_groundwater.glsl"));
        const string loss = "// @loss_ledger";
        if (source.Contains(loss))
            source = source.Replace(loss, Load("watershed_loss.glsl"));
        const string amr = "// @watershed_amr_common";
        if (fileName != "watershed_amr_common.glsl" && source.Contains(amr))
            source = source.Replace(amr, Load("watershed_amr_common.glsl"));
        const string directory = "// @watershed_pages";
        return source.Contains(directory)
            ? source.Replace(directory, Load("watershed_pages.glsl"))
            : source;
    }
}
