#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class LiveDevBridge
{
    private void HandleShaderCode(TcpClient client, JsonElement root)
    {
        string target = BridgeJson.GetString(root, "target", "");
        Shader? shader = _main.BridgeAssets.GetShaderByName(target);
        if (shader == null)
        {
            SendJson(client, 404, new { ok = false, error = $"Unknown shader target '{target}'." });
            return;
        }
        string code = BridgeJson.GetString(root, "code", "");
        string filePath = BridgeJson.GetString(root, "path", "");
        bool reloadFromDisk = BridgeJson.TryGetBool(root, "reload_from_disk", out bool rfd) && rfd;
        if (code.Length == 0 && filePath.Length == 0 && reloadFromDisk && !string.IsNullOrWhiteSpace(shader.ResourcePath))
            filePath = shader.ResourcePath;

        string? sourceDiskPath = null;
        if (code.Length == 0 && filePath.Length > 0)
        {
            if (!TryResolveValidatedShaderPath(filePath, null, out string validatedDiskPath, out string pathErr, out bool wasForbidden))
            {
                SendJson(client, wasForbidden ? 403 : 404, new { ok = false, error = pathErr });
                return;
            }
            sourceDiskPath = validatedDiskPath;
            code = File.ReadAllText(sourceDiskPath);
        }
        if (code.Length == 0)
        {
            SendJson(client, 400, new { ok = false, error = "Provide 'code', 'path', or 'reload_from_disk': true." });
            return;
        }

        string? baseDir = !string.IsNullOrEmpty(sourceDiskPath)
            ? Path.GetDirectoryName(sourceDiskPath)
            : ProjectSettings.GlobalizePath("res://Shaders");
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(sourceDiskPath))
            visited.Add(sourceDiskPath);
        try
        {
            code = InlineShaderIncludes(code, baseDir, visited, depth: 0);
        }
        catch (UnauthorizedAccessException ex)
        {
            SendJson(client, 403, new { ok = false, error = ex.Message });
            return;
        }

        shader.Code = code;
        SendJson(client, 200, new { ok = true, target, chars = code.Length });
    }

    private bool TryResolveValidatedShaderPath(
        string rawPath,
        string? baseDir,
        out string fullPath,
        out string error,
        out bool wasForbidden)
    {
        fullPath = "";
        error = "";
        wasForbidden = false;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = "Shader path is empty.";
            return false;
        }

        string p = rawPath.Trim();
        if (p.StartsWith("res://", StringComparison.OrdinalIgnoreCase)
            || Path.IsPathFullyQualified(p)
            || Path.IsPathRooted(p)
            || p.IndexOf(':') >= 0)
        {
            if (!TryValidateSandboxedPath(p, out string validated, out string sandboxErr, ShaderExtensions))
            {
                wasForbidden = true;
                error = sandboxErr;
                return false;
            }
            if (!File.Exists(validated))
            {
                error = $"Shader file not found: {rawPath}";
                return false;
            }
            fullPath = validated;
            return true;
        }

        // Validate every relative candidate against the sandbox BEFORE probing File.Exists.
        if (!string.IsNullOrEmpty(baseDir))
        {
            string relCandidate = Path.Combine(baseDir, p);
            if (!TryValidateSandboxedPath(relCandidate, out string validatedRel, out string relErr, ShaderExtensions))
            {
                wasForbidden = true;
                error = relErr;
                return false;
            }
            if (File.Exists(validatedRel))
            {
                fullPath = validatedRel;
                return true;
            }
        }

        string resCandidate = "res://" + p.TrimStart('/', '\\');
        if (!TryValidateSandboxedPath(resCandidate, out string validatedRes, out string resErr, ShaderExtensions))
        {
            wasForbidden = true;
            error = resErr;
            return false;
        }
        if (File.Exists(validatedRes))
        {
            fullPath = validatedRes;
            return true;
        }

        error = $"Shader file not found: {rawPath}";
        return false;
    }

    private string InlineShaderIncludes(string code, string? baseDir, HashSet<string> visited, int depth)
    {
        if (depth >= 8 || !code.Contains("#include", StringComparison.Ordinal))
            return code;

        var sb = new StringBuilder(code.Length + 1024);
        using var reader = new StringReader(code);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("#include", StringComparison.Ordinal))
            {
                int q1 = trimmed.IndexOf('"');
                int q2 = q1 >= 0 ? trimmed.IndexOf('"', q1 + 1) : -1;
                if (q1 >= 0 && q2 > q1 + 1)
                {
                    string incRaw = trimmed.Substring(q1 + 1, q2 - q1 - 1);
                    if (TryResolveValidatedShaderPath(incRaw, baseDir, out string fullInc, out string incErr, out bool wasForbidden))
                    {
                        if (!visited.Add(fullInc))
                            continue;
                        string incCode = InlineShaderIncludes(
                            File.ReadAllText(fullInc),
                            Path.GetDirectoryName(fullInc),
                            visited,
                            depth + 1);
                        sb.AppendLine(incCode);
                        continue;
                    }
                    if (wasForbidden)
                        throw new UnauthorizedAccessException($"Shader #include rejected: {incErr}");
                }
            }
            sb.AppendLine(line);
        }
        return sb.ToString();
    }

    private void HandleShaderSet(TcpClient client, JsonElement root)
    {
        string target = BridgeJson.GetString(root, "target", "");
        string param = BridgeJson.GetString(root, "param", "");
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(param) || !root.TryGetProperty("value", out JsonElement valEl))
        {
            SendJson(client, 400, new { ok = false, error = "Provide 'target', 'param', and 'value'." });
            return;
        }
        Variant value = BridgeJson.JsonToVariant(valEl);
        int updated = _main.BridgeAssets.SetShaderParam(target, param, value);
        SendJson(client, 200, new { ok = true, target, param, updated });
    }

    private void HandleAssetSwap(TcpClient client, JsonElement root)
    {
        var sw = Stopwatch.StartNew();
        string slot = BridgeJson.GetString(root, "slot", "");
        int index = BridgeJson.GetInt(root, "index", -1);
        int rebuildRadius = BridgeJson.GetInt(root, "rebuild_radius", 2);
        var paths = new List<string>();
        if (root.TryGetProperty("paths", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    SendJson(client, 400, new { ok = false, error = "'paths' elements must be strings." });
                    return;
                }
                string p = item.GetString() ?? "";
                if (p.Length > 0) paths.Add(p);
            }
        }
        else
        {
            string single = BridgeJson.GetString(root, "path", "");
            if (single.Length > 0) paths.Add(single);
        }

        if (string.IsNullOrWhiteSpace(slot) || paths.Count == 0)
        {
            SendJson(client, 400, new { ok = false, error = "Provide 'slot' and 'path' or 'paths'." });
            return;
        }

        var safePaths = new string[paths.Count];
        for (int i = 0; i < paths.Count; i++)
        {
            if (!TryValidateSandboxedPath(paths[i], out string safePath, out string pathErr, AssetMeshExtensions))
            {
                SendJson(client, 403, new { ok = false, error = pathErr });
                return;
            }
            safePaths[i] = safePath;
        }

        string msg = _main.BridgeAssets.SwapSlotAssets(slot, safePaths, index);
        int rebuilt = rebuildRadius >= 0 ? _main.BridgeRebuildCells(rebuildRadius, includeFar: false) : 0;
        sw.Stop();
        SendJson(client, 200, new { ok = true, message = msg, cells_rebuilt = rebuilt, elapsed_ms = sw.ElapsedMilliseconds });
    }

    private void HandleAssetMaterial(TcpClient client, JsonElement root)
    {
        string slot = BridgeJson.GetString(root, "slot", "");
        if (string.IsNullOrWhiteSpace(slot))
        {
            SendJson(client, 400, new { ok = false, error = "Missing 'slot'." });
            return;
        }

        bool hasAlbedo = BridgeJson.TryGetColor(root, "albedo_color", out Color albedo);
        bool hasRough = BridgeJson.TryGetFloat(root, "roughness", out float rough);
        bool hasSpec = BridgeJson.TryGetFloat(root, "specular", out float spec);
        bool hasBacklight = BridgeJson.TryGetColor(root, "backlight", out Color backlight);
        bool hasAlpha = BridgeJson.TryGetFloat(root, "alpha_scissor", out float alphaScissor);

        var shaderParams = new Dictionary<string, Variant>(StringComparer.Ordinal);
        if (root.TryGetProperty("shader_params", out JsonElement spEl) && spEl.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in spEl.EnumerateObject())
                shaderParams[prop.Name] = BridgeJson.JsonToVariant(prop.Value);
        }

        int updated = _main.BridgeAssets.ApplyMaterialOverrides(
            slot,
            hasAlbedo, albedo,
            hasRough, rough,
            hasSpec, spec,
            hasBacklight, backlight,
            hasAlpha, alphaScissor,
            shaderParams);

        SendJson(client, 200, new { ok = true, slot, surfaces_updated = updated });
    }

    private void HandleTerrainTexture(TcpClient client, JsonElement root)
    {
        int layer = BridgeJson.GetInt(root, "layer", -1);
        string albedoPath = BridgeJson.GetString(root, "albedo_path", "");
        string normalPath = BridgeJson.GetString(root, "normal_path", "");
        if (layer < 0 || (albedoPath.Length == 0 && normalPath.Length == 0))
        {
            SendJson(client, 400, new { ok = false, error = "Provide 'layer' (0..10) and 'albedo_path' and/or 'normal_path'." });
            return;
        }
        string safeAlbedo = "";
        if (albedoPath.Length > 0 && !TryValidateSandboxedPath(albedoPath, out safeAlbedo, out string albErr, TerrainTextureExtensions))
        {
            SendJson(client, 403, new { ok = false, error = albErr });
            return;
        }
        string safeNormal = "";
        if (normalPath.Length > 0 && !TryValidateSandboxedPath(normalPath, out safeNormal, out string nrmErr, TerrainTextureExtensions))
        {
            SendJson(client, 403, new { ok = false, error = nrmErr });
            return;
        }
        string msg = _main.BridgeAssets.ReloadTerrainLayer(layer, safeAlbedo, safeNormal);
        SendJson(client, 200, new { ok = true, message = msg });
    }

    private void HandleTuningSet(TcpClient client, JsonElement root)
    {
        if (_main.BridgeIsSnowBench)
        {
            SendJson(client, 400, new { ok = false, error = "/tuning is not available in --snow-bench mode." });
            return;
        }

        var sw = Stopwatch.StartNew();
        TerrainStreamer3D.PlacementTuning tuning = _main.BridgeGetTuning();
        BridgeJson.ApplyFloat(root, "conifer_root_min_height_m", v => tuning.ConiferRootMinHeightM = v);
        BridgeJson.ApplyFloat(root, "root_scale_mult", v => tuning.RootScaleMult = v);
        BridgeJson.ApplyFloat(root, "grass_spread_mult", v => tuning.GrassSpreadMult = v);
        BridgeJson.ApplyFloat(root, "grass_height_mult", v => tuning.GrassHeightMult = v);
        BridgeJson.ApplyFloat(root, "shrub_spread_mult", v => tuning.ShrubSpreadMult = v);
        BridgeJson.ApplyFloat(root, "shrub_height_mult", v => tuning.ShrubHeightMult = v);

        int rebuildRadius = BridgeJson.GetInt(root, "rebuild_radius", 2);
        bool includeFar = BridgeJson.TryGetBool(root, "include_far", out bool inf) && inf;
        int rebuilt = rebuildRadius >= 0 ? _main.BridgeRebuildCells(rebuildRadius, includeFar) : 0;
        sw.Stop();
        SendJson(client, 200, new { ok = true, tuning, cells_rebuilt = rebuilt, elapsed_ms = sw.ElapsedMilliseconds });
    }

    private void HandleSnowTracksTune(TcpClient client, JsonElement root)
    {
        var sw = Stopwatch.StartNew();
        SnowTrackVisualTuning tuning = _main.BridgeGetSnowTrackTuning();
        ApplySnowTrackTuningJson(tuning, root);

        _main.BridgeRefreshSnowTracks();
        sw.Stop();
        SendJson(client, 200, new
        {
            ok = true,
            elapsed_ms = sw.ElapsedMilliseconds,
            tuning = SerializeSnowTrackTuning(tuning),
        });
    }

    private void HandleBenchEnv(TcpClient client, JsonElement root)
    {
        if (!_main.BridgeIsSnowBench || _main.BridgeSnowBench == null)
        {
            SendJson(client, 400, new { ok = false, error = "/bench/env is only available in --snow-bench mode." });
            return;
        }
        var sw = Stopwatch.StartNew();
        BenchEnvPatch patch = ParseBenchEnvPatch(root);
        object env = _main.BridgeSnowBench.ApplyEnvOverrides(patch);
        sw.Stop();
        SendJson(client, 200, new
        {
            ok = true,
            elapsed_ms = sw.ElapsedMilliseconds,
            env,
        });
    }

    private static BenchEnvPatch ParseBenchEnvPatch(JsonElement root)
    {
        global::Godot.Environment.ToneMapper? tonemapMode = null;
        if (BridgeJson.TryGetString(root, "tonemap_mode", out string rawTonemap))
        {
            tonemapMode = rawTonemap.Trim().ToLowerInvariant() switch
            {
                "linear" => global::Godot.Environment.ToneMapper.Linear,
                "reinhardt" => global::Godot.Environment.ToneMapper.Reinhardt,
                "filmic" => global::Godot.Environment.ToneMapper.Filmic,
                "aces" => global::Godot.Environment.ToneMapper.Aces,
                "agx" => global::Godot.Environment.ToneMapper.Agx,
                _ => throw new ArgumentException($"Unknown tonemap_mode '{rawTonemap}'. Expected linear, reinhardt, filmic, aces, or agx."),
            };
        }

        global::Godot.Environment.AmbientSource? ambientSource = null;
        if (BridgeJson.TryGetString(root, "ambient_source", out string rawAmbient))
        {
            ambientSource = rawAmbient.Trim().ToLowerInvariant() switch
            {
                "color" => global::Godot.Environment.AmbientSource.Color,
                "bg" => global::Godot.Environment.AmbientSource.Bg,
                "disabled" => global::Godot.Environment.AmbientSource.Disabled,
                "sky" => global::Godot.Environment.AmbientSource.Sky,
                _ => throw new ArgumentException($"Unknown ambient_source '{rawAmbient}'. Expected color, bg, disabled, or sky."),
            };
        }

        return new BenchEnvPatch
        {
            Hour = BridgeJson.TryGetDouble(root, "hour", out double hour) ? hour : null,
            Exposure = BridgeJson.TryGetFloat(root, "exposure", out float exposure) ? MathF.Max(0.0f, exposure) : null,
            TonemapWhite = BridgeJson.TryGetFloat(root, "tonemap_white", out float tmWhite) ? tmWhite : null,
            TonemapMode = tonemapMode,
            LightEnergy = BridgeJson.TryGetFloat(root, "light_energy", out float lightEnergy) ? MathF.Max(0.0f, lightEnergy) : null,
            LightColor = BridgeJson.TryGetColor(root, "light_color", out Color lightColor) ? lightColor : null,
            AmbientSource = ambientSource,
            AmbientSkyContribution = BridgeJson.TryGetFloat(root, "ambient_sky_contrib", out float ambSky) ? ambSky : null,
            AmbientEnergy = BridgeJson.TryGetFloat(root, "ambient_energy", out float ambEnergy) ? ambEnergy : null,
            AmbientColor = BridgeJson.TryGetColor(root, "ambient_color", out Color ambColor) ? ambColor : null,
            SkyEnergy = BridgeJson.TryGetFloat(root, "sky_energy", out float skyEnergy) ? skyEnergy : null,
            ShadowBlur = BridgeJson.TryGetFloat(root, "shadow_blur", out float shadowBlur) ? shadowBlur : null,
            ShadowBias = BridgeJson.TryGetFloat(root, "shadow_bias", out float shadowBias) ? shadowBias : null,
            ShadowNormalBias = BridgeJson.TryGetFloat(root, "shadow_normal_bias", out float shadowNormalBias) ? shadowNormalBias : null,
            ShadowMaxDistanceMeters = BridgeJson.TryGetFloat(root, "shadow_max_dist", out float shadowMaxDist) ? shadowMaxDist : null,
            UseTaa = BridgeJson.TryGetBool(root, "use_taa", out bool useTaa) ? useTaa : null,
            ClodsEnabled = BridgeJson.TryGetBool(root, "clods_enabled", out bool clodsEnabled) ? clodsEnabled : null,
            DeformEnabled = BridgeJson.TryGetBool(root, "deform_enabled", out bool deformEnabled) ? deformEnabled : null,
            ShadowBlockEnabled = BridgeJson.TryGetBool(root, "shadow_block_enabled", out bool shadowBlockEnabled) ? shadowBlockEnabled : null,
            SnowFreshness = BridgeJson.TryGetFloat(root, "snow_freshness", out float snowFresh) ? snowFresh : null,
            SnowMelt = BridgeJson.TryGetFloat(root, "snow_melt", out float snowMelt) ? snowMelt : null,
            SunDirectFrac = BridgeJson.TryGetFloat(root, "sun_direct_frac", out float sunDirect) ? sunDirect : null,
            BillowAmplitudeMeters = BridgeJson.TryGetFloat(root, "billow_amp_m", out float billowAmp) ? billowAmp : null,
        };
    }

    private void HandleBenchRestamp(TcpClient client, JsonElement root)
    {
        if (!_main.BridgeIsSnowBench || _main.BridgeSnowBench == null)
        {
            SendJson(client, 400, new { ok = false, error = "/bench/restamp is only available in --snow-bench mode." });
            return;
        }

        var sw = Stopwatch.StartNew();
        bool? clodsEnabled = null;
        if (BridgeJson.TryGetBool(root, "clods_enabled", out bool topClodsEnabled))
            clodsEnabled = topClodsEnabled;
        if (root.TryGetProperty("clods", out JsonElement clodsSubObj) && clodsSubObj.ValueKind == JsonValueKind.Object)
        {
            if (BridgeJson.TryGetBool(clodsSubObj, "clods_enabled", out bool nestedCe))
                clodsEnabled = nestedCe;
            if (BridgeJson.TryGetBool(clodsSubObj, "enabled", out bool nestedEn))
                clodsEnabled = nestedEn;
        }

        BenchRestampSummary summary = _main.BridgeSnowBench.ApplyRestamp(
            (trackTuning, clodTuning, trailConfig) =>
            {
                ApplySnowTrackTuningJson(trackTuning, root);
                if (root.TryGetProperty("tracks", out JsonElement tracksObj) && tracksObj.ValueKind == JsonValueKind.Object)
                    ApplySnowTrackTuningJson(trackTuning, tracksObj);

                // Root level uses prefixed clod_* names only so bare keys never collide.
                ApplySnowClodTuningJson(clodTuning, root, allowBareNames: false);
                if (root.TryGetProperty("clods", out JsonElement clodsObj) && clodsObj.ValueKind == JsonValueKind.Object)
                    ApplySnowClodTuningJson(clodTuning, clodsObj, allowBareNames: true);

                ApplyBenchTrailConfigJson(trailConfig, root);
            },
            clodsEnabled);

        sw.Stop();
        SendJson(client, 200, new
        {
            ok = true,
            elapsed_ms = sw.ElapsedMilliseconds,
            active_tracks = summary.ActiveTracks,
            visible_clods = summary.VisibleClods,
            tracks_tuning = SerializeSnowTrackTuning(summary.TrackTuning),
            clods_tuning = SerializeSnowClodTuning(summary.ClodTuning),
            trail_config = SerializeBenchTrailConfig(summary.TrailConfig),
        });
    }

    private void HandleRebuildCells(TcpClient client, JsonElement root)
    {
        var sw = Stopwatch.StartNew();
        int radius = BridgeJson.GetInt(root, "radius_cells", 2);
        bool includeFar = BridgeJson.TryGetBool(root, "include_far", out bool inf) && inf;
        int rebuilt = _main.BridgeRebuildCells(radius, includeFar);
        sw.Stop();
        SendJson(client, 200, new { ok = true, cells_rebuilt = rebuilt, elapsed_ms = sw.ElapsedMilliseconds });
    }

    private static void ApplySnowTrackTuningJson(SnowTrackVisualTuning tuning, JsonElement root)
    {
        BridgeJson.ApplyFloat(root, "warp_amp", v => tuning.WarpAmp = v);
        BridgeJson.ApplyFloat(root, "drag_len_scale", v => tuning.DragLenScale = v);
        BridgeJson.ApplyFloat(root, "drag_depth_scale", v => tuning.DragDepthScale = v);
        BridgeJson.ApplyFloat(root, "fluffy_width_scale", v => tuning.FluffyWidthScale = v);
        BridgeJson.ApplyFloat(root, "fluffy_radius_m", v => tuning.FluffyRadiusM = v);
        BridgeJson.ApplyFloat(root, "fluffy_wall_inner", v => tuning.FluffyWallInner = v);
        BridgeJson.ApplyFloat(root, "fluffy_berm_height_m", v => tuning.FluffyBermHeightM = v);
        BridgeJson.ApplyFloat(root, "fluffy_berm_width_scale", v => tuning.FluffyBermWidthScale = v);
        BridgeJson.ApplyInt(root, "fluffy_blur_passes", v => tuning.FluffyBlurPasses = v);
        BridgeJson.ApplyFloat(root, "fluffy_edge_warp_m", v => tuning.FluffyEdgeWarpM = v);
        BridgeJson.ApplyFloat(root, "fluffy_pocket_depth_m", v => tuning.FluffyPocketDepthM = v);
        BridgeJson.ApplyFloat(root, "cohesive_width_scale", v => tuning.CohesiveWidthScale = v);
        BridgeJson.ApplyFloat(root, "cohesive_length_scale", v => tuning.CohesiveLengthScale = v);
        BridgeJson.ApplyFloat(root, "cohesive_wall_inner", v => tuning.CohesiveWallInner = v);
        BridgeJson.ApplyFloat(root, "cohesive_rim_height_scale", v => tuning.CohesiveRimHeightScale = v);
        BridgeJson.ApplyInt(root, "cohesive_blur_passes", v => tuning.CohesiveBlurPasses = v);
        BridgeJson.ApplyFloat(root, "cohesive_edge_noise", v => tuning.CohesiveEdgeNoise = v);
        BridgeJson.ApplyFloat(root, "cohesive_drag_scale", v => tuning.CohesiveDragScale = v);
        BridgeJson.ApplyFloat(root, "bench_wall_inner", v => tuning.BenchWallInner = v);
        BridgeJson.ApplyInt(root, "bench_blur_passes", v => tuning.BenchBlurPasses = v);
        BridgeJson.ApplyFloat(root, "bench_pocket_depth_m", v => tuning.BenchPocketDepthM = v);
        BridgeJson.ApplyFloat(root, "bench_edge_warp_m", v => tuning.BenchEdgeWarpM = v);
        BridgeJson.ApplyFloat(root, "bench_lip_height_scale", v => tuning.BenchLipHeightScale = v);
        BridgeJson.ApplyFloat(root, "sideslope_cut_scale", v => tuning.SideSlopeCutScale = v);
        BridgeJson.ApplyFloat(root, "sideslope_open_scale", v => tuning.SideSlopeOpenScale = v);
        BridgeJson.ApplyFloat(root, "sideslope_spill_scale", v => tuning.SideSlopeSpillScale = v);
        BridgeJson.ApplyFloat(root, "snow_freshness", v => tuning.SnowFreshness = v);
    }

    private static void ApplySnowClodTuningJson(SnowClodTuning clodTuning, JsonElement root, bool allowBareNames)
    {
        void ApplyPrefixedOrBare(string prefixedKey, string bareKey, Action<float> setter)
        {
            BridgeJson.ApplyFloat(root, prefixedKey, setter);
            if (allowBareNames)
                BridgeJson.ApplyFloat(root, bareKey, setter);
        }

        ApplyPrefixedOrBare("clod_count_scale", "count_scale", v => clodTuning.CountScale = v);
        ApplyPrefixedOrBare("clod_size_scale", "size_scale", v => clodTuning.SizeScale = v);
        ApplyPrefixedOrBare("clod_spread_scale", "spread_scale", v => clodTuning.SpreadScale = v);
        ApplyPrefixedOrBare("clod_downslope_spread_scale", "downslope_spread_scale", v => clodTuning.DownslopeSpreadScale = v);
        ApplyPrefixedOrBare("clod_slab_chance", "slab_chance", v => clodTuning.SlabChance = v);
        ApplyPrefixedOrBare("clod_embed_frac", "embed_frac", v => clodTuning.EmbedFrac = v);
        BridgeJson.ApplyFloat(root, "fluffy_clod_scale", v => clodTuning.FluffyClodScale = v);
        BridgeJson.ApplyFloat(root, "clod_fluffy_scale", v => clodTuning.FluffyClodScale = v);
    }

    private static void ApplyBenchTrailConfigJson(BenchTrailConfig config, JsonElement root)
    {
        BridgeJson.ApplyDouble(root, "fluffy_stride", v => config.FluffyStrideMeters = v);
        BridgeJson.ApplyDouble(root, "fluffy_stance", v => config.FluffyStanceHalfWidthMeters = v);
        BridgeJson.ApplyDouble(root, "fluffy_min_depth", v => config.FluffyMinDepthMeters = v);
        BridgeJson.ApplyDouble(root, "fluffy_max_depth", v => config.FluffyMaxDepthMeters = v);
        BridgeJson.ApplyDouble(root, "cohesive_stride", v => config.CohesiveStrideMeters = v);
        BridgeJson.ApplyDouble(root, "cohesive_stance", v => config.CohesiveStanceHalfWidthMeters = v);
        BridgeJson.ApplyDouble(root, "cohesive_min_depth", v => config.CohesiveMinDepthMeters = v);
        BridgeJson.ApplyDouble(root, "cohesive_max_depth", v => config.CohesiveMaxDepthMeters = v);
        BridgeJson.ApplyDouble(root, "bench_stride", v => config.BenchStrideMeters = v);
        BridgeJson.ApplyDouble(root, "bench_min_depth", v => config.BenchMinDepthMeters = v);
        BridgeJson.ApplyDouble(root, "bench_max_depth", v => config.BenchMaxDepthMeters = v);
        BridgeJson.ApplyBool(root, "bench_double_stamp", v => config.BenchDoubleStamp = v);
        BridgeJson.ApplyDouble(root, "seed_offset", v => config.SeedOffset = v);
    }

    private static object SerializeSnowTrackTuning(SnowTrackVisualTuning tuning) => new
    {
        warp_amp = tuning.WarpAmp,
        drag_len_scale = tuning.DragLenScale,
        drag_depth_scale = tuning.DragDepthScale,
        fluffy_width_scale = tuning.FluffyWidthScale,
        fluffy_radius_m = tuning.FluffyRadiusM,
        fluffy_wall_inner = tuning.FluffyWallInner,
        fluffy_berm_height_m = tuning.FluffyBermHeightM,
        fluffy_berm_width_scale = tuning.FluffyBermWidthScale,
        fluffy_blur_passes = tuning.FluffyBlurPasses,
        fluffy_edge_warp_m = tuning.FluffyEdgeWarpM,
        fluffy_pocket_depth_m = tuning.FluffyPocketDepthM,
        cohesive_width_scale = tuning.CohesiveWidthScale,
        cohesive_length_scale = tuning.CohesiveLengthScale,
        cohesive_wall_inner = tuning.CohesiveWallInner,
        cohesive_rim_height_scale = tuning.CohesiveRimHeightScale,
        cohesive_blur_passes = tuning.CohesiveBlurPasses,
        cohesive_edge_noise = tuning.CohesiveEdgeNoise,
        cohesive_drag_scale = tuning.CohesiveDragScale,
        bench_wall_inner = tuning.BenchWallInner,
        bench_blur_passes = tuning.BenchBlurPasses,
        bench_pocket_depth_m = tuning.BenchPocketDepthM,
        bench_edge_warp_m = tuning.BenchEdgeWarpM,
        bench_lip_height_scale = tuning.BenchLipHeightScale,
        sideslope_cut_scale = tuning.SideSlopeCutScale,
        sideslope_open_scale = tuning.SideSlopeOpenScale,
        sideslope_spill_scale = tuning.SideSlopeSpillScale,
        snow_freshness = tuning.SnowFreshness,
    };

    private static object SerializeSnowClodTuning(SnowClodTuning clodTuning) => new
    {
        enabled = clodTuning.Enabled,
        count_scale = clodTuning.CountScale,
        size_scale = clodTuning.SizeScale,
        spread_scale = clodTuning.SpreadScale,
        downslope_spread_scale = clodTuning.DownslopeSpreadScale,
        slab_chance = clodTuning.SlabChance,
        embed_frac = clodTuning.EmbedFrac,
        fluffy_clod_scale = clodTuning.FluffyClodScale,
    };

    private static object SerializeBenchTrailConfig(BenchTrailConfig config) => new
    {
        fluffy_stride = config.FluffyStrideMeters,
        fluffy_stance = config.FluffyStanceHalfWidthMeters,
        fluffy_min_depth = config.FluffyMinDepthMeters,
        fluffy_max_depth = config.FluffyMaxDepthMeters,
        cohesive_stride = config.CohesiveStrideMeters,
        cohesive_stance = config.CohesiveStanceHalfWidthMeters,
        cohesive_min_depth = config.CohesiveMinDepthMeters,
        cohesive_max_depth = config.CohesiveMaxDepthMeters,
        bench_stride = config.BenchStrideMeters,
        bench_min_depth = config.BenchMinDepthMeters,
        bench_max_depth = config.BenchMaxDepthMeters,
        bench_double_stamp = config.BenchDoubleStamp,
        seed_offset = config.SeedOffset,
    };
}
