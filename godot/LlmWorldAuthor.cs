using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Asynchronous LLM world-authoring client for mid-range ecological zone
/// generation and close-up feature inspection. Reads OPENROUTER_API_KEY from
/// gitignored secrets/api-keys.env, runs HTTP calls off the main thread,
/// validates and clamps all outputs onto real <see cref="TerrainField"/>
/// coordinates, and hands committed results back on the Godot main thread.
/// </summary>
public sealed class LlmWorldAuthor : IDisposable
{
    private const string DefaultBaseUrl = "https://openrouter.ai/api/v1";
    private const string DefaultModel = "deepseek/deepseek-v4.1-flash-1017";
    private const int MaxConcurrentZoneCalls = 3;
    private const int TimeoutSec = 35;

    private sealed record CompletedChunk(ChunkCoord Coord, ChunkState State, int StandCount);
    private sealed record CompletedInspection(
        ChunkCoord Coord, string FeatureId, string Detail,
        MassKg DryFuelKg, MassKg DampFuelKg, Fraction WindShelterFrac,
        Fraction RainShelterFrac, VolumeL WaterYieldL);

    private readonly System.Net.Http.HttpClient _http;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly HashSet<ChunkCoord> _requestedChunks = new();
    private readonly HashSet<string> _inspectingIds = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<CompletedChunk> _completedChunks = new();
    private readonly ConcurrentQueue<CompletedInspection> _completedInspections = new();
    private int _inFlightZones;
    private int _failedChunkCount;
    private string _lastError = "";
    private bool _disposed;

    public bool Available => _apiKey.Length > 0;
    public bool Enabled { get; set; } = true;
    public int InFlightZoneCalls => Volatile.Read(ref _inFlightZones);
    public int AuthoredChunkCount { get; private set; }
    public int FailedChunkCount => Volatile.Read(ref _failedChunkCount);
    public string LastError => Volatile.Read(ref _lastError);
    public string ModelName => _model;

    public LlmWorldAuthor()
    {
        (_apiKey, _model) = LoadConfigFromKeysFile();
        _http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(TimeoutSec) };
    }

    public void Dispose()
    {
        _disposed = true;
        _http.Dispose();
    }

    /// <summary>Queues an async LLM zone authoring call for an uncommitted chunk
    /// ahead of the survivor if enabled, under concurrency cap, and not in fast-forward.</summary>
    public bool RequestChunkIfEligible(
        TerrainField terrain, WorldChunkStore store, ChunkCoord coord,
        double timeScale, string weatherDesc, double airTempC)
    {
        if (!Available || !Enabled || _disposed || timeScale > 5.0)
            return false;
        if (store.TryGet(coord, out ChunkState existing) && existing.DetailLevel == ChunkDetailLevel.LlmAuthored)
            return false;
        if (_requestedChunks.Contains(coord))
            return false;
        if (Volatile.Read(ref _inFlightZones) >= MaxConcurrentZoneCalls)
            return false;

        _requestedChunks.Add(coord);
        Interlocked.Increment(ref _inFlightZones);

        string telemetry = store.DescribeChunkTelemetry(terrain, coord);
        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();
        double chunkSize = WorldChunkStore.ChunkSizeMeters.Meters().ToDisplayDouble();

        _ = Task.Run(async () =>
        {
            try
            {
                string reply = await SendChatAsync(ZoneSystemPrompt,
                    BuildZoneUserPrompt(telemetry, weatherDesc, airTempC), maxTokens: 2600);
                (ChunkState parsed, int standCount) = ParseZoneReply(
                    terrain, coord, minX, minZ, chunkSize, reply, weatherDesc, airTempC);
                if (parsed is not null)
                    _completedChunks.Enqueue(new CompletedChunk(coord, parsed, standCount));
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _failedChunkCount);
                Volatile.Write(ref _lastError, ex.Message);
                GD.PrintErr($"[LlmWorldAuthor] Zone ({coord.ChunkX},{coord.ChunkZ}) failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Decrement(ref _inFlightZones);
            }
        });
        return true;
    }

    /// <summary>Requests a focused close-up survival inspection of a nearby feature,
    /// committing the fine details permanently once resolved.</summary>
    public void RequestInspection(
        TerrainField terrain, WorldChunkStore store, ChunkCoord coord,
        WorldFeature feature, string weatherDesc, double airTempC, Action<string> onImmediateText)
    {
        if (feature.IsInspected)
        {
            onImmediateText(FormatInspectionBanner(feature));
            return;
        }

        if (!Available || !Enabled || _disposed)
        {
            string offlineDetail = BuildOfflineInspection(feature, weatherDesc, airTempC);
            store.RecordInspection(coord, feature.Id, offlineDetail,
                feature.DryFuelKg, feature.DampFuelKg, feature.WindShelterFrac,
                feature.RainShelterFrac, feature.WaterYieldL);
            onImmediateText(FormatInspectionBanner(feature));
            return;
        }

        if (!_inspectingIds.Add(feature.Id))
        {
            onImmediateText($"inspecting {PrettyKind(feature.Kind)}...");
            return;
        }

        onImmediateText($"inspecting {PrettyKind(feature.Kind)}...");

        string surface = terrain.SurfaceAt(feature.XMeters, feature.ZMeters);
        double elev = terrain.ElevationAt(feature.XMeters, feature.ZMeters).Meters().ToDisplayDouble();
        double slope = terrain.SteepnessPctAt(feature.XMeters, feature.ZMeters).Percent().ToDisplayDouble();
        string aspect = terrain.AspectAt(feature.XMeters, feature.ZMeters);

        string prompt =
            $"Feature: {feature.Kind}, height {feature.HeightMeters.Meters().ToDisplayDouble():0.1} m, " +
            $"deadness {feature.DeadnessFrac.ToDisplayDouble():0.00}, lean {feature.LeanFrac.ToDisplayDouble():0.00}. " +
            $"Prior note: \"{feature.Summary}\". " +
            $"Ground: {surface}, elev {elev:0.0} m, slope {slope:0}%, {aspect}. " +
            $"Weather: {weatherDesc}, air {airTempC:+0;-0;0} C. " +
            $"Current rough estimates: dry_fuel_kg={feature.DryFuelKg.Kg().ToDisplayDouble():0.1}, " +
            $"damp_fuel_kg={feature.DampFuelKg.Kg().ToDisplayDouble():0.1}, " +
            $"wind_shelter={feature.WindShelterFrac.ToDisplayDouble():0.2}, " +
            $"rain_shelter={feature.RainShelterFrac.ToDisplayDouble():0.2}, " +
            $"water_l={feature.WaterYieldL.Litres().ToDisplayDouble():0.1}.";

        _ = Task.Run(async () =>
        {
            try
            {
                string reply = await SendChatAsync(InspectSystemPrompt, prompt, maxTokens: 768);
                CompletedInspection result = ParseInspectionReply(coord, feature, reply);
                _completedInspections.Enqueue(result);
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _lastError, ex.Message);
                GD.PrintErr($"[LlmWorldAuthor] Inspect {feature.Id} failed: {ex.Message}");
                string fallback = BuildOfflineInspection(feature, weatherDesc, airTempC);
                _completedInspections.Enqueue(new CompletedInspection(
                    coord, feature.Id, fallback,
                    feature.DryFuelKg, feature.DampFuelKg, feature.WindShelterFrac,
                    feature.RainShelterFrac, feature.WaterYieldL));
            }
        });
    }

    /// <summary>Applies finished async LLM chunks and inspections on the Godot main thread.</summary>
    public void DrainCompleted(
        TerrainField terrain,
        WorldChunkStore store,
        Action<string> onNotice,
        Action<string> onWorldEvent,
        Func<ChunkCoord, bool> isChunkLoadedNear = null!)
    {
        while (_completedChunks.TryDequeue(out CompletedChunk done))
        {
            // Never swap features underneath an already-loaded near LOD1/LOD2 chunk the player can see.
            if (isChunkLoadedNear != null && isChunkLoadedNear(done.Coord))
                continue;

            // Never replace a forested procedural chunk with an empty-tree state when the LLM returned no stands/trees.
            if (store.TryGet(done.Coord, out ChunkState existing))
            {
                int existingTrees = CountTrees(existing.Features);
                int authoredTrees = CountTrees(done.State.Features);
                if (existingTrees > 0 && (done.StandCount == 0 || authoredTrees == 0))
                    PreserveProceduralTrees(existing.Features, done.State.Features);
            }

            store.Commit(done.State);
            AuthoredChunkCount++;
            LogCommittedChunk(terrain, done.State, done.StandCount);
            if (done.State.ZoneSummary.Length > 0)
                onWorldEvent($"ahead ({done.Coord.ChunkX},{done.Coord.ChunkZ}): {done.State.ZoneSummary}");
        }

        while (_completedInspections.TryDequeue(out CompletedInspection insp))
        {
            _inspectingIds.Remove(insp.FeatureId);
            store.RecordInspection(insp.Coord, insp.FeatureId, insp.Detail,
                insp.DryFuelKg, insp.DampFuelKg, insp.WindShelterFrac,
                insp.RainShelterFrac, insp.WaterYieldL);
            if (store.TryGet(insp.Coord, out ChunkState chunk))
            {
                foreach (WorldFeature f in chunk.Features)
                {
                    if (f.Id == insp.FeatureId)
                    {
                        string text = FormatInspectionBanner(f);
                        onNotice(text);
                        onWorldEvent($"inspected {PrettyKind(f.Kind)}: {insp.Detail}");
                        break;
                    }
                }
            }
        }
    }

    private static int CountTrees(List<WorldFeature> features)
    {
        int count = 0;
        for (int i = 0; i < features.Count; i++)
        {
            FeatureKind kind = features[i].Kind;
            if (kind == FeatureKind.ConiferTree || kind == FeatureKind.DeciduousTree)
                count++;
        }
        return count;
    }

    private static void PreserveProceduralTrees(List<WorldFeature> existingFeatures, List<WorldFeature> targetFeatures)
    {
        const double minSepSqM2 = 1.5 * 1.5;
        int initialTargetCount = targetFeatures.Count;
        for (int i = 0; i < existingFeatures.Count; i++)
        {
            WorldFeature candidate = existingFeatures[i];
            if (candidate.Kind != FeatureKind.ConiferTree && candidate.Kind != FeatureKind.DeciduousTree)
                continue;

            double cx = candidate.XMeters.Meters().ToDisplayDouble();
            double cz = candidate.ZMeters.Meters().ToDisplayDouble();
            bool overlaps = false;
            for (int j = 0; j < initialTargetCount; j++)
            {
                WorldFeature other = targetFeatures[j];
                if (other.Kind != FeatureKind.ConiferTree && other.Kind != FeatureKind.DeciduousTree)
                    continue;
                double dx = cx - other.XMeters.Meters().ToDisplayDouble();
                double dz = cz - other.ZMeters.Meters().ToDisplayDouble();
                if (dx * dx + dz * dz < minSepSqM2)
                {
                    overlaps = true;
                    break;
                }
            }
            if (!overlaps)
                targetFeatures.Add(candidate);
        }
    }

    public static string PrettyKind(FeatureKind kind) => kind switch
    {
        FeatureKind.ConiferTree => "conifer tree",
        FeatureKind.DeciduousTree => "deciduous tree",
        FeatureKind.DeadfallLog => "deadfall log",
        FeatureKind.Boulder => "boulder",
        FeatureKind.RockOverhang => "rock overhang",
        FeatureKind.BrushPatch => "brush patch",
        FeatureKind.WaterSeep => "water seep",
        FeatureKind.TrailCairn => "trail cairn",
        FeatureKind.AnimalSign => "animal sign",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private static string FormatInspectionBanner(WorldFeature f)
    {
        var tags = new List<string>();
        double dry = f.DryFuelKg.Kg().ToDisplayDouble();
        double damp = f.DampFuelKg.Kg().ToDisplayDouble();
        double water = f.WaterYieldL.Litres().ToDisplayDouble();
        double wind = f.WindShelterFrac.ToDisplayDouble();
        double rain = f.RainShelterFrac.ToDisplayDouble();
        if (dry >= 0.2) tags.Add($"{dry:0.#} kg dry wood");
        if (damp >= 0.2) tags.Add($"{damp:0.#} kg damp wood");
        if (water >= 0.1) tags.Add($"{water:0.#} L water");
        if (wind >= 0.25 || rain >= 0.25) tags.Add($"shelter {wind * 100:0}% wind / {rain * 100:0}% rain");
        string suffix = tags.Count > 0 ? $" [{string.Join(", ", tags)}]" : "";
        return $"{f.InspectionDetail}{suffix}";
    }

    private static string BuildOfflineInspection(WorldFeature f, string weatherDesc, double airTempC)
    {
        bool wet = weatherDesc is "rain" or "storm";
        bool freezing = airTempC <= 0.0;
        return f.Kind switch
        {
            FeatureKind.WaterSeep => freezing
                ? "Thin crust of ice over a slow dark trickle; needs breaking or melting."
                : "Clear cold seepage collecting in silty gravel.",
            FeatureKind.RockOverhang =>
                "Cold stone ledge blocking wind and overhead precipitation; bare rock floor draws heat.",
            FeatureKind.DeadfallLog => wet
                ? "Soggy outer bark, with drier split wood tucked along the sheltered underside."
                : "Weathered fallen trunk with loose bark and usable dry heartwood.",
            FeatureKind.ConiferTree => f.DeadnessFrac.ToDisplayDouble() > 0.6
                ? "Standing dead spruce with brittle, resinous lower twigs ready to snap."
                : "Live conifer boughs shading dry duff and needle litter around the trunk.",
            _ => f.Summary.Length > 0 ? f.Summary : $"Examined {PrettyKind(f.Kind)} closely.",
        };
    }

    private static void LogCommittedChunk(TerrainField terrain, ChunkState state, int standCount)
    {
        var byKind = new Dictionary<FeatureKind, Dictionary<string, int>>();
        foreach (WorldFeature f in state.Features)
        {
            string surface = terrain.SurfaceAt(f.XMeters, f.ZMeters);
            if (!byKind.TryGetValue(f.Kind, out Dictionary<string, int> surfCounts))
            {
                surfCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                byKind[f.Kind] = surfCounts;
            }
            surfCounts[surface] = surfCounts.TryGetValue(surface, out int c) ? c + 1 : 1;
        }

        var kindParts = new List<string>();
        foreach (FeatureKind kind in Enum.GetValues<FeatureKind>())
        {
            if (!byKind.TryGetValue(kind, out Dictionary<string, int> surfCounts)) continue;
            int total = 0;
            var surfParts = new List<string>();
            foreach (KeyValuePair<string, int> kv in surfCounts)
            {
                total += kv.Value;
                surfParts.Add($"{kv.Key}:{kv.Value}");
            }
            surfParts.Sort(StringComparer.Ordinal);
            kindParts.Add($"{kind}:{total} ({string.Join(", ", surfParts)})");
        }

        string breakdown = kindParts.Count > 0 ? string.Join(", ", kindParts) : "none";
        GD.Print(
            $"[LlmWorldAuthor] Committed ({state.Coord.ChunkX},{state.Coord.ChunkZ}) | " +
            $"summary: \"{state.ZoneSummary}\" | stands: {standCount} | features: {state.Features.Count}\n" +
            $"  {breakdown}");
    }

    private async Task<string> SendChatAsync(string systemPrompt, string userPrompt, int maxTokens)
    {
        bool useMinimalEffort = _model.Contains("gemini", StringComparison.OrdinalIgnoreCase)
            || _model.Contains("gpt-5-nano", StringComparison.OrdinalIgnoreCase)
            || _model.Contains("gpt-6.1", StringComparison.OrdinalIgnoreCase)
            || _model.Contains("gpt-6.2", StringComparison.OrdinalIgnoreCase)
            || _model.Contains("-sol", StringComparison.OrdinalIgnoreCase)
            || _model.Contains("-astra", StringComparison.OrdinalIgnoreCase)
            || _model.Contains("-terra", StringComparison.OrdinalIgnoreCase);
        object reasoning = useMinimalEffort
            ? new { effort = "minimal" }
            : new { enabled = false };

        var payload = new
        {
            model = _model,
            temperature = 0.4,
            max_tokens = maxTokens,
            reasoning = reasoning,
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt },
            },
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, DefaultBaseUrl + "/chat/completions");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using HttpResponseMessage resp = await _http.SendAsync(req);
        string body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");

        using JsonDocument doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("choices", out JsonElement choices)
            || choices.GetArrayLength() == 0)
            throw new InvalidOperationException("No choices returned by LLM");

        JsonElement choice = choices[0];
        string finishReason = choice.TryGetProperty("finish_reason", out JsonElement frEl)
            && frEl.ValueKind == JsonValueKind.String
            ? frEl.GetString()!
            : "";

        if (!choice.TryGetProperty("message", out JsonElement msgEl)
            || !msgEl.TryGetProperty("content", out JsonElement contentEl)
            || contentEl.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException($"Missing message content (finish_reason={finishReason})");

        string text = contentEl.GetString() ?? "";
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException($"Empty LLM content (finish_reason={finishReason})");
        if (string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Truncated LLM output (finish_reason=length)");

        return text;
    }

    private static (ChunkState State, int StandCount) ParseZoneReply(
        TerrainField terrain, ChunkCoord coord, double minX, double minZ, double size,
        string raw, string weatherDesc, double airTempC)
    {
        string json = ExtractJsonObject(raw);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string summary = ReadTrimmedString(root, "zone_summary", "");

        var state = new ChunkState(coord, ChunkDetailLevel.LlmAuthored, summary);

        if (TryGetArray(root, "items", out JsonElement arr) || TryGetArray(root, "features", out arr))
        {
            var kindCounts = new Dictionary<FeatureKind, int>();
            int index = 0;
            foreach (JsonElement item in arr.EnumerateArray())
            {
                if (state.Features.Count >= 60) break;

                FeatureKind kind;
                double height;
                double deadness;
                bool isObject = item.ValueKind == JsonValueKind.Object;

                if (item.ValueKind == JsonValueKind.Array)
                {
                    if (item.GetArrayLength() < 3) continue;
                    string code = item[0].ValueKind == JsonValueKind.String ? item[0].GetString()! : "";
                    if (!TryParseFeatureCode(code, out kind)) continue;
                    height = Math.Clamp(ReadArrayDouble(item, 3, DefaultHeight(kind)), 0.12, 16.0);
                    deadness = Math.Clamp(ReadArrayDouble(item, 4, 0.15), 0.0, 1.0);
                }
                else if (isObject)
                {
                    if (!item.TryGetProperty("kind", out JsonElement kindEl)
                        || kindEl.ValueKind != JsonValueKind.String
                        || !TryParseFeatureCode(kindEl.GetString()!, out kind))
                        continue;
                    height = Math.Clamp(ReadDouble(item, "height_m", DefaultHeight(kind)), 0.12, 16.0);
                    deadness = Math.Clamp(ReadDouble(item, "deadness", 0.15), 0.0, 1.0);
                }
                else
                {
                    continue;
                }

                if (!TryReadOffsetXZ(item, 1, 3.0, size - 3.0, out double ox, out double oz))
                    continue;

                Meter xm = Meter.Create(minX + ox);
                Meter zm = Meter.Create(minZ + oz);

                // Keep road tread clear of trees/boulders and enforce ground-surface & riparian ecological rules.
                string surf = terrain.SurfaceAt(xm, zm);
                double slopePct = terrain.SteepnessPctAt(xm, zm).Percent().ToDisplayDouble();
                if (surf == "road" && kind is not (FeatureKind.TrailCairn or FeatureKind.AnimalSign))
                    continue;
                if (kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.BrushPatch
                    && WorldChunkStore.IsWaterOrCarvedBedForWoody(terrain, xm, zm))
                    continue;
                if (kind == FeatureKind.DeciduousTree)
                {
                    double elevM = terrain.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                    if (surf is "gravel" or "rock" or "snow" or "road" or "mud" or "sand"
                        || slopePct >= 24.0
                        || elevM < 8.0 || elevM > 102.0
                        || !WorldChunkStore.IsAspenSiteClearOfRockslide(terrain, xm, zm)
                        || WorldChunkStore.SampleClonalAspenAffinity(terrain, xm, zm) < WorldChunkStore.ClonalAspenThreshold)
                        continue;
                }
                else if (kind == FeatureKind.ConiferTree)
                {
                    if (surf is "rock" or "snow" or "road" or "mud" or "sand")
                        continue;
                    if (surf == "gravel")
                    {
                        if (slopePct >= 20.0)
                            continue;
                        height = Math.Min(height, 4.5);
                        deadness = Math.Max(deadness, 0.25);
                    }
                }
                else if (kind is FeatureKind.DeadfallLog or FeatureKind.BrushPatch
                    && surf is "rock" or "snow" or "road")
                    continue;
                if (kind == FeatureKind.WaterSeep && surf is not ("mud" or "sand"))
                    continue;
                if (kind == FeatureKind.RockOverhang
                    && (surf != "rock" || slopePct < 18.0))
                    continue;

                int maxForKind = kind switch
                {
                    FeatureKind.RockOverhang => 1,
                    FeatureKind.TrailCairn => 2,
                    FeatureKind.AnimalSign => 3,
                    FeatureKind.WaterSeep => 2,
                    _ => int.MaxValue,
                };
                kindCounts.TryGetValue(kind, out int existingCount);
                if (existingCount >= maxForKind)
                    continue;

                // Enforce minimum 2.8 m spacing so items never stack on top of each other.
                bool tooClose = false;
                foreach (WorldFeature existing in state.Features)
                {
                    double dx = existing.XMeters.Meters().ToDisplayDouble() - (minX + ox);
                    double dz = existing.ZMeters.Meters().ToDisplayDouble() - (minZ + oz);
                    if (dx * dx + dz * dz < 7.84) { tooClose = true; break; }
                }
                if (tooClose) continue;

                (double scale, double lean, double yaw, double windShelter, double rainShelter,
                 double dryFuel, double dampFuel, double waterL, string fSum) =
                    DeriveSurvivalProperties(kind, height, deadness, surf, weatherDesc, airTempC, index, ox, oz);

                if (isObject)
                {
                    scale = Math.Clamp(ReadDouble(item, "scale", scale), 0.5, 2.2);
                    lean = Math.Clamp(ReadDouble(item, "lean", lean), 0.0, 0.55);
                    yaw = Math.Clamp(ReadDouble(item, "yaw_rad", yaw), 0.0, Math.PI * 2.0);
                    windShelter = Math.Clamp(ReadDouble(item, "wind_shelter", windShelter), 0.0, 0.90);
                    rainShelter = Math.Clamp(ReadDouble(item, "rain_shelter", rainShelter), 0.0, 0.90);
                    dryFuel = Math.Clamp(ReadDouble(item, "dry_fuel_kg", dryFuel), 0.0, 15.0);
                    dampFuel = Math.Clamp(ReadDouble(item, "damp_fuel_kg", dampFuel), 0.0, 15.0);
                    waterL = Math.Clamp(ReadDouble(item, "water_l", waterL), 0.0, 10.0);
                    fSum = ReadTrimmedString(item, "summary", fSum);
                }

                if (kind == FeatureKind.ConiferTree && surf == "gravel")
                {
                    height = Math.Min(height, 4.5);
                    scale = Math.Clamp(height / 7.5, 0.45, 0.72);
                    lean = Math.Max(lean, 0.35);
                    deadness = Math.Max(deadness, 0.25);
                }

                kindCounts[kind] = existingCount + 1;
                state.Features.Add(new WorldFeature
                {
                    Id = $"{coord.ChunkX}_{coord.ChunkZ}_llm_{index++}",
                    Kind = kind,
                    XMeters = xm,
                    ZMeters = zm,
                    ScaleFrac = Fraction.Of(scale),
                    HeightMeters = Meter.Create(height),
                    YawRadians = Fraction.Of(yaw),
                    LeanFrac = Fraction.Of(lean),
                    DeadnessFrac = Fraction.Of(deadness),
                    WindShelterFrac = Fraction.Of(windShelter),
                    RainShelterFrac = Fraction.Of(rainShelter),
                    DryFuelKg = MassKg.From(Kilogram.Create(dryFuel)),
                    DampFuelKg = MassKg.From(Kilogram.Create(dampFuel)),
                    WaterYieldL = VolumeL.L(waterL),
                    Summary = fSum,
                });
            }
        }

        List<ForestStand> stands = ParseStands(terrain, minX, minZ, root, size);
        List<ForestClearing> clearings = ParseClearings(root, size);

        if (stands.Count > 0)
            WorldChunkStore.ExpandForestStands(terrain, state, stands, clearings);

        return (state, stands.Count);
    }

    private static List<ForestStand> ParseStands(TerrainField terrain, double minX, double minZ, JsonElement root, double size)
    {
        var stands = new List<ForestStand>();
        if (!TryGetArray(root, "stands", out JsonElement arr))
            return stands;

        foreach (JsonElement el in arr.EnumerateArray())
        {
            if (stands.Count >= 10) break;
            if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() < 4)
                continue;
            if (!TryReadOffsetXZ(el, 0, 0.0, size, out double ox, out double oz))
                continue;

            double radiusM;
            double stemsPerHa;
            double coniferFrac;
            double minH;
            double maxH;
            double deadFrac;
            string sSummary = "";

            if (el.ValueKind == JsonValueKind.Array)
            {
                radiusM = Math.Clamp(ReadArrayDouble(el, 2, 16.0), 5.0, 28.0);
                stemsPerHa = Math.Clamp(ReadArrayDouble(el, 3, 950.0), 0.0, 1450.0);
                coniferFrac = Math.Clamp(ReadArrayDouble(el, 4, 0.75), 0.0, 1.0);
                minH = Math.Clamp(ReadArrayDouble(el, 5, 7.5), 4.0, 12.0);
                maxH = Math.Clamp(ReadArrayDouble(el, 6, Math.Max(minH + 4.0, 14.0)), minH + 1.0, 16.5);
                deadFrac = Math.Clamp(ReadArrayDouble(el, 7, 0.15), 0.0, 0.6);
            }
            else
            {
                radiusM = Math.Clamp(ReadDouble(el, "radius_m", "radius", 16.0), 5.0, 28.0);
                stemsPerHa = Math.Clamp(ReadDouble(el, "stems_per_ha", "density", 950.0), 0.0, 1450.0);
                coniferFrac = Math.Clamp(ReadDouble(el, "conifer_frac", 0.75), 0.0, 1.0);
                minH = Math.Clamp(ReadDouble(el, "min_h", "min_height_m", 7.5), 4.0, 12.0);
                maxH = Math.Clamp(ReadDouble(el, "max_h", "max_height_m", Math.Max(minH + 4.0, 14.0)), minH + 1.0, 16.5);
                deadFrac = Math.Clamp(ReadDouble(el, "dead_frac", "deadness", 0.15), 0.0, 0.6);
                sSummary = ReadTrimmedString(el, "summary", "");
            }

            if (stemsPerHa <= 0.0) continue;

            // Enforce macro-scale Colorado clonal aspen grove mask on LLM stands:
            // pure conifer outside clonal patches; cohesive clonal aspen groves inside moist gentle patches.
            double standWx = minX + ox;
            double standWz = minZ + oz;
            double aspenAff = WorldChunkStore.SampleClonalAspenAffinity(terrain, Meter.Create(standWx), Meter.Create(standWz)).ToDisplayDouble();
            double thresh = WorldChunkStore.ClonalAspenThreshold.ToDisplayDouble();
            if (aspenAff < thresh)
            {
                coniferFrac = 1.0;
            }
            else
            {
                double groveT = Math.Clamp((aspenAff - thresh) / 0.055, 0.0, 1.0);
                coniferFrac = Math.Min(coniferFrac, 1.0 - 0.85 * groveT);
            }

            stands.Add(new ForestStand
            {
                OffsetXMeters = Meter.Create(ox),
                OffsetZMeters = Meter.Create(oz),
                RadiusMeters = Meter.Create(radiusM),
                StemsPerHectare = (int)Math.Round(stemsPerHa),
                ConiferFrac = Fraction.Of(coniferFrac),
                MinHeightMeters = Meter.Create(minH),
                MaxHeightMeters = Meter.Create(maxH),
                DeadnessFrac = Fraction.Of(deadFrac),
                Summary = sSummary,
            });
        }
        return stands;
    }

    private static List<ForestClearing> ParseClearings(JsonElement root, double size)
    {
        var clearings = new List<ForestClearing>();
        if (!TryGetArray(root, "clearings", out JsonElement arr))
            return clearings;

        foreach (JsonElement el in arr.EnumerateArray())
        {
            if (clearings.Count >= 4) break;
            if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() < 3)
                continue;
            if (!TryReadOffsetXZ(el, 0, 0.0, size, out double ox, out double oz))
                continue;

            double radiusM;
            string cSummary = "";

            if (el.ValueKind == JsonValueKind.Array)
            {
                radiusM = Math.Clamp(ReadArrayDouble(el, 2, 5.5), 3.5, 9.5);
            }
            else
            {
                radiusM = Math.Clamp(ReadDouble(el, "radius_m", "radius", 5.5), 3.5, 9.5);
                cSummary = ReadTrimmedString(el, "summary", "");
            }

            clearings.Add(new ForestClearing
            {
                OffsetXMeters = Meter.Create(ox),
                OffsetZMeters = Meter.Create(oz),
                RadiusMeters = Meter.Create(radiusM),
                Summary = cSummary,
            });
        }
        return clearings;
    }

    private static bool TryReadOffsetXZ(
        JsonElement el, int arrayStartIdx, double minCoord, double maxCoord, out double ox, out double oz)
    {
        if (el.ValueKind == JsonValueKind.Array)
        {
            ox = Math.Clamp(ReadArrayDouble(el, arrayStartIdx, 32.0), minCoord, maxCoord);
            oz = Math.Clamp(ReadArrayDouble(el, arrayStartIdx + 1, 32.0), minCoord, maxCoord);
            return true;
        }
        if (el.ValueKind == JsonValueKind.Object)
        {
            ox = Math.Clamp(ReadDouble(el, "offset_x", "x", 32.0), minCoord, maxCoord);
            oz = Math.Clamp(ReadDouble(el, "offset_z", "z", 32.0), minCoord, maxCoord);
            return true;
        }
        ox = 0.0;
        oz = 0.0;
        return false;
    }

    private static string ReadTrimmedString(JsonElement el, string name, string fallback)
    {
        if (el.TryGetProperty(name, out JsonElement sEl)
            && sEl.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(sEl.GetString()))
        {
            return sEl.GetString()!.Trim();
        }
        return fallback;
    }

    private static double ReadDouble(JsonElement el, string primary, string secondary, double fallback)
        => ReadDouble(el, primary, ReadDouble(el, secondary, fallback));

    private static bool TryGetArray(JsonElement root, string name, out JsonElement array)
    {
        if (root.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Array)
        {
            array = el;
            return true;
        }
        array = default;
        return false;
    }

    private static bool TryParseFeatureCode(string code, out FeatureKind kind)
    {
        switch (code.Trim().ToUpperInvariant())
        {
            case "C": kind = FeatureKind.ConiferTree; return true;
            case "D": kind = FeatureKind.DeciduousTree; return true;
            case "L": kind = FeatureKind.DeadfallLog; return true;
            case "B": kind = FeatureKind.Boulder; return true;
            case "O": kind = FeatureKind.RockOverhang; return true;
            case "R": kind = FeatureKind.BrushPatch; return true;
            case "W": kind = FeatureKind.WaterSeep; return true;
            case "T": kind = FeatureKind.TrailCairn; return true;
            case "A": kind = FeatureKind.AnimalSign; return true;
            default: return Enum.TryParse(code, ignoreCase: true, out kind);
        }
    }

    private static (double Scale, double Lean, double Yaw, double WindShelter, double RainShelter,
        double DryFuelKg, double DampFuelKg, double WaterYieldL, string Summary)
        DeriveSurvivalProperties(
            FeatureKind kind, double height, double deadness, string surf,
            string weatherDesc, double airTempC, int index, double ox, double oz)
    {
        double h01 = Hash01(index, ox, oz);
        double yaw = h01 * Math.PI * 2.0;
        bool isWet = weatherDesc.Contains("rain", StringComparison.OrdinalIgnoreCase)
            || weatherDesc.Contains("storm", StringComparison.OrdinalIgnoreCase)
            || weatherDesc.Contains("wet", StringComparison.OrdinalIgnoreCase);
        bool isSnow = weatherDesc.Contains("snow", StringComparison.OrdinalIgnoreCase) || surf == "snow";
        bool isDampGround = surf is "mud" or "sand";
        double dryMult = isWet ? 0.25 : isSnow ? 0.45 : isDampGround ? 0.40 : 1.0;
        bool isFreezing = airTempC <= 0.0;

        switch (kind)
        {
            case FeatureKind.ConiferTree:
            {
                double scale = Math.Clamp(height / 7.5, 0.55, 1.85);
                double lean = (surf is "rock" or "gravel") ? 0.35 + 0.18 * h01 : 0.03 + 0.09 * h01;
                double wind = Math.Clamp(0.18 + (1.0 - deadness) * 0.28 * Math.Min(1.2, scale), 0.10, 0.55);
                double rain = Math.Clamp((1.0 - deadness) * 0.34 * (isSnow ? 0.85 : 1.0), 0.0, 0.45);
                double wood = (1.5 + deadness * 6.5) * Math.Clamp(scale, 0.6, 1.6);
                double dry = Math.Clamp(wood * dryMult * (0.35 + 0.65 * deadness), 0.1, 12.0);
                double damp = Math.Clamp(wood * (1.0 - dryMult * 0.6), 0.2, 12.0);
                string sum = deadness > 0.65
                    ? "Standing dead spruce snag with brittle lower branches."
                    : surf == "gravel"
                        ? "Stunted conifer gripping rocky soil."
                        : "Conifer tree with dense lower boughs.";
                return (scale, lean, yaw, wind, rain, dry, damp, 0.0, sum);
            }
            case FeatureKind.DeciduousTree:
            {
                double scale = Math.Clamp(height / 6.5, 0.55, 1.75);
                double lean = 0.03 + 0.10 * h01;
                double wind = Math.Clamp(0.10 + (1.0 - deadness) * 0.16, 0.05, 0.35);
                double rain = Math.Clamp((1.0 - deadness) * 0.18, 0.0, 0.25);
                double wood = (1.8 + deadness * 5.0) * Math.Clamp(scale, 0.6, 1.5);
                double dry = Math.Clamp(wood * dryMult * (0.30 + 0.60 * deadness), 0.1, 10.0);
                double damp = Math.Clamp(wood * (1.0 - dryMult * 0.5), 0.3, 10.0);
                string sum = deadness > 0.65
                    ? "Dead birch trunk with peeling outer bark."
                    : "Hardy deciduous tree on the woodland bench.";
                return (scale, lean, yaw, wind, rain, dry, damp, 0.0, sum);
            }
            case FeatureKind.DeadfallLog:
            {
                double scale = Math.Clamp(0.75 + height * 0.9, 0.65, 1.85);
                double wind = Math.Clamp(0.15 + 0.15 * scale, 0.10, 0.35);
                double wood = (3.5 + deadness * 4.5) * scale;
                double dry = Math.Clamp(wood * dryMult * 0.75, 0.2, 12.0);
                double damp = Math.Clamp(wood * (isWet || isDampGround ? 0.85 : 0.45), 0.2, 12.0);
                string sum = isWet || isDampGround
                    ? "Damp fallen log with drier wood tucked underneath."
                    : "Weathered deadfall trunk with split bark.";
                return (scale, 0.0, yaw, wind, 0.0, dry, damp, 0.0, sum);
            }
            case FeatureKind.Boulder:
            {
                double scale = Math.Clamp(height / 1.25, 0.55, 2.0);
                double wind = Math.Clamp(0.22 + 0.20 * scale, 0.15, 0.55);
                string sum = surf == "snow"
                    ? "Wind-scoured boulder breaking through snow."
                    : "Angular boulder settled into the slope.";
                return (scale, 0.0, yaw, wind, 0.0, 0.0, 0.0, 0.0, sum);
            }
            case FeatureKind.RockOverhang:
            {
                double scale = Math.Clamp(height / 2.4, 0.75, 1.9);
                double wind = Math.Clamp(0.55 + 0.25 * Math.Min(1.2, scale), 0.45, 0.88);
                double rain = Math.Clamp(0.50 + 0.30 * Math.Min(1.2, scale), 0.40, 0.88);
                return (scale, 0.0, yaw, wind, rain, 0.0, 0.0, 0.0,
                    "Fractured rock overhang offering partial overhead shelter.");
            }
            case FeatureKind.BrushPatch:
            {
                double scale = Math.Clamp(height / 1.1, 0.65, 1.8);
                double kindling = (1.0 + deadness * 1.6) * scale;
                double dry = Math.Clamp(kindling * dryMult * (0.40 + 0.60 * deadness), 0.1, 4.0);
                double damp = Math.Clamp(kindling * (1.0 - dryMult * 0.6), 0.1, 4.0);
                string sum = deadness > 0.5
                    ? "Dry scrub and brittle twigs for kindling."
                    : "Tangled brush patch gripping the ground.";
                return (scale, 0.0, yaw, 0.08, 0.0, dry, damp, 0.0, sum);
            }
            case FeatureKind.WaterSeep:
            {
                double scale = Math.Clamp(0.85 + 0.7 * h01, 0.75, 1.7);
                double baseWater = 1.6 + 2.6 * h01;
                double water = isFreezing
                    ? Math.Clamp(baseWater * (airTempC < -6.0 ? 0.15 : 0.35), 0.1, 1.5)
                    : Math.Clamp(baseWater, 0.5, 6.0);
                string sum = isFreezing
                    ? "Crust of ice over a slow dark meltwater seep."
                    : "Shallow cold water seep pooling in silty ground.";
                return (scale, 0.0, yaw, 0.0, 0.0, 0.0, 0.0, water, sum);
            }
            case FeatureKind.TrailCairn:
            {
                double scale = Math.Clamp(height / 1.0, 0.7, 1.5);
                return (scale, 0.0, yaw, 0.08, 0.0, 0.0, 0.0, 0.0,
                    "Stacked stone trail cairn marking the route.");
            }
            default:
            {
                string sum = surf is "mud" or "sand"
                    ? "Fresh tracks pressed into soft bank ground."
                    : "Scuffed tracks and disturbed ground along the slope.";
                return (1.0, 0.0, yaw, 0.0, 0.0, 0.0, 0.0, 0.0, sum);
            }
        }
    }

    private static double Hash01(int index, double ox, double oz)
    {
        double s = Math.Sin(ox * 12.9898 + oz * 78.233 + index * 37.719) * 43758.5453;
        return s - Math.Floor(s);
    }

    private static double ReadArrayDouble(JsonElement arr, int index, double fallback)
    {
        if (index >= arr.GetArrayLength()) return fallback;
        JsonElement el = arr[index];
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double v) && double.IsFinite(v))
            return v;
        return fallback;
    }

    private static CompletedInspection ParseInspectionReply(ChunkCoord coord, WorldFeature f, string raw)
    {
        string json = ExtractJsonObject(raw);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string detail = ReadTrimmedString(root, "detail", f.Summary);

        double dry = Math.Clamp(ReadDouble(root, "dry_fuel_kg", f.DryFuelKg.Kg().ToDisplayDouble()), 0.0, 15.0);
        double damp = Math.Clamp(ReadDouble(root, "damp_fuel_kg", f.DampFuelKg.Kg().ToDisplayDouble()), 0.0, 15.0);
        double wind = Math.Clamp(ReadDouble(root, "wind_shelter", f.WindShelterFrac.ToDisplayDouble()), 0.0, 0.90);
        double rain = Math.Clamp(ReadDouble(root, "rain_shelter", f.RainShelterFrac.ToDisplayDouble()), 0.0, 0.90);
        double water = Math.Clamp(ReadDouble(root, "water_l", f.WaterYieldL.Litres().ToDisplayDouble()), 0.0, 10.0);

        return new CompletedInspection(
            coord, f.Id, detail,
            MassKg.From(Kilogram.Create(dry)),
            MassKg.From(Kilogram.Create(damp)),
            Fraction.Of(wind),
            Fraction.Of(rain),
            VolumeL.L(water));
    }

    private static double DefaultHeight(FeatureKind kind) => kind switch
    {
        FeatureKind.ConiferTree => 7.5,
        FeatureKind.DeciduousTree => 6.5,
        FeatureKind.RockOverhang => 2.4,
        FeatureKind.Boulder => 1.3,
        FeatureKind.BrushPatch => 1.1,
        FeatureKind.TrailCairn => 1.0,
        FeatureKind.DeadfallLog => 0.55,
        _ => 0.25,
    };

    private static double ReadDouble(JsonElement el, string name, double fallback)
    {
        if (!el.TryGetProperty(name, out JsonElement prop)) return fallback;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out double v) && double.IsFinite(v))
            return v;
        return fallback;
    }

    private static string ExtractJsonObject(string raw)
    {
        int start = raw.IndexOf('{');
        int end = raw.LastIndexOf('}');
        if (start >= 0 && end > start)
            return raw[start..(end + 1)];
        return raw;
    }

    private static (string ApiKey, string Model) LoadConfigFromKeysFile()
    {
        var roots = new List<string>();
        try { roots.Add(ProjectSettings.GlobalizePath("res://")); } catch { }
        roots.Add(Directory.GetCurrentDirectory());
        roots.Add(AppContext.BaseDirectory);

        foreach (string root in roots)
        {
            for (string dir = root; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                string path = Path.Combine(dir, "secrets", "api-keys.env");
                if (!File.Exists(path)) continue;
                string apiKey = "";
                string model = DefaultModel;
                foreach (string line in File.ReadAllText(path).Replace("\r\n", "\n").Split('\n'))
                {
                    string entry = line.Trim();
                    if (entry.Length == 0 || entry.StartsWith('#')) continue;
                    int eq = entry.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = entry[..eq].Trim();
                    string v = entry[(eq + 1)..].Trim().Trim('"', '\'');
                    if (k == "OPENROUTER_API_KEY" && v.Length > 0) apiKey = v;
                    else if (k == "WORLD_AUTHOR_MODEL" && v.Length > 0) model = v;
                }
                if (apiKey.Length > 0)
                    return (apiKey, model);
            }
        }
        return ("", DefaultModel);
    }

    private static string BuildZoneUserPrompt(string telemetry, string weatherDesc, double airTempC) =>
        $"{telemetry}\nCurrent weather: {weatherDesc}, air {airTempC:+0;-0;0} C.\n" +
        "Return JSON {\"zone_summary\":\"6-14 plain words\"," +
        "\"stands\":[[x, z, radius_m, stems_per_ha, conifer_frac, min_h, max_h, dead_frac], ...]," +
        "\"clearings\":[[x, z, radius_m], ...]," +
        "\"items\":[[\"L\"|\"B\"|\"O\"|\"R\"|\"W\"|\"T\"|\"A\"|\"C\"|\"D\", x, z, height_m, deadness], ...]} " +
        "with 3-8 overlapping forest stands (empty [] on bare rock/snow), 0-3 natural clearings, and 22-42 individual landmarks/understory items across the 64 m × 64 m chunk matching the 4x4 terrain grid.";

    private const string ZoneSystemPrompt =
        "You are an ecological terrain author for a harsh, realistic wilderness survival simulator. " +
        "Return strict JSON only with keys: \"zone_summary\" (6-14 plain words), \"stands\", \"clearings\", and \"items\". " +
        "1) \"stands\": 3-8 overlapping circular forest stands as [x, z, radius_m, stems_per_ha, conifer_frac, min_h, max_h, dead_frac] (the engine expands these into dense multi-age non-overlapping trees): " +
        "- Closed northern/montane woodland on grass/dirt below 135 m: stems_per_ha 900-1400, radius_m 12-22, min_h 7-9, max_h 13-16, conifer_frac 0.90-1.0 across pure conifer forest (only use low conifer_frac 0.10-0.25 inside localized clonal aspen groves on moist gentle benches), dead_frac 0.10-0.25. " +
        "- Subalpine or gravel transition (135-170 m or steeper slopes): stems_per_ha 250-650, radius_m 10-18, min_h 3-4.5, max_h 4.5-8, conifer_frac 1.0, dead_frac 0.25-0.40. " +
        "- Bare alpine rock/snow chunks above 175 m: \"stands\": []. " +
        "2) \"clearings\": 0-3 natural windthrow/meadow gaps as [x, z, radius_m] with radius_m 3.5-9.0. " +
        "3) \"items\": 22-42 individual landmarks and understory features as [kind_code, x, z, height_m, deadness] (x, z in 3..61, spacing >= 3 m): " +
        "L=DeadfallLog, B=Boulder, O=RockOverhang (at most 1, ONLY on rock slope >= 20%), R=BrushPatch, W=WaterSeep (at most 2, ONLY on mud/sand), T=TrailCairn (at most 2), A=AnimalSign (at most 3), plus optional hero C=ConiferTree or D=DeciduousTree snags/trees. " +
        "Strict surface rules: trees (C, D) and BrushPatch (R) NEVER in water/creek beds or on bare rock, snow, road, mud, or sand; D (aspen) NEVER on gravel or slopes >= 24%; DeadfallLog (L) NEVER on bare rock, snow, or road; keep road cells clear except occasional TrailCairn (T) or AnimalSign (A).";

    private const string InspectSystemPrompt =
        "You are a harsh, realistic survival inspection resolver. " +
        "Return strict JSON only with keys: detail (one plain concrete sentence of what close hands-on inspection reveals), " +
        "dry_fuel_kg, damp_fuel_kg, wind_shelter, rain_shelter, water_l. Be honest about wet bark, frozen seeps, and meager yields.";
}
