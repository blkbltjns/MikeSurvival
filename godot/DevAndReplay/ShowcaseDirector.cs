#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;

namespace MikeSurvival.Godot;

public sealed class ShowcaseScript
{
    [JsonPropertyName("doy")]
    public double? DayOfYear { get; set; }

    [JsonPropertyName("hour")]
    public double? HourOfDay { get; set; }

    [JsonPropertyName("weather")]
    public string? Weather { get; set; }

    [JsonPropertyName("weather_intensity")]
    public double? WeatherIntensity { get; set; }

    [JsonPropertyName("time_scale")]
    public double TimeScale { get; set; } = 1.0;

    [JsonPropertyName("settle_sec")]
    public double SettleSeconds { get; set; } = 2.5;

    [JsonPropertyName("duration_sec")]
    public double DurationSeconds { get; set; }

    [JsonPropertyName("skip_watershed")]
    public bool SkipWatershed { get; set; }

    [JsonPropertyName("stage1_only_watershed")]
    public bool Stage1OnlyWatershed { get; set; }

    [JsonPropertyName("min_clearance_m")]
    public double MinClearanceMeters { get; set; } = 1.5;

    [JsonPropertyName("lod_boost")]
    public bool LodBoost { get; set; } = true;

    [JsonPropertyName("real_trees_lod_m")]
    public float? RealTreesLodMeters { get; set; }

    [JsonPropertyName("plants_grass_lod_m")]
    public float? PlantsGrassLodMeters { get; set; }

    [JsonPropertyName("follow_terrain")]
    public bool FollowTerrain { get; set; }

    [JsonPropertyName("interpolation")]
    public string Interpolation { get; set; } = "catmull_rom";

    [JsonPropertyName("ease_endpoints")]
    public bool EaseEndpoints { get; set; } = true;

    [JsonPropertyName("preview_only")]
    public bool PreviewOnly { get; set; }

    [JsonPropertyName("preview_settle_frames")]
    public int PreviewSettleFrames { get; set; } = 16;

    [JsonPropertyName("keyframes")]
    public List<ShowcaseKeyframe> Keyframes { get; set; } = new();

    [JsonPropertyName("lightning_events")]
    public List<ShowcaseLightningEvent> LightningEvents { get; set; } = new();

    [JsonPropertyName("preview_frames")]
    public List<ShowcasePreviewFrame> PreviewFrames { get; set; } = new();
}

public sealed class ShowcaseKeyframe
{
    [JsonPropertyName("t_sec")]
    public double TimeSeconds { get; set; }

    [JsonPropertyName("x")]
    public double XMeters { get; set; }

    [JsonPropertyName("z")]
    public double ZMeters { get; set; }

    [JsonPropertyName("agl_m")]
    public double AglMeters { get; set; } = 2.0;

    [JsonPropertyName("y_world_m")]
    public double? YWorldMeters { get; set; }

    [JsonPropertyName("yaw_deg")]
    public double YawDegrees { get; set; }

    [JsonPropertyName("pitch_deg")]
    public double PitchDegrees { get; set; } = -10.0;

    [JsonPropertyName("fov_deg")]
    public double? FovDegrees { get; set; }
}

public sealed class ShowcaseLightningEvent
{
    [JsonPropertyName("t_sec")]
    public double TimeSeconds { get; set; }

    [JsonPropertyName("dx_m")]
    public double DeltaXMeters { get; set; }

    [JsonPropertyName("dz_m")]
    public double DeltaZMeters { get; set; }

    [JsonPropertyName("peak_ka")]
    public double? PeakCurrentKiloAmps { get; set; }

    [JsonPropertyName("hold_sec")]
    public double? HoldSeconds { get; set; }
}

public sealed class ShowcasePreviewFrame
{
    [JsonPropertyName("t_sec")]
    public double TimeSeconds { get; set; }

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";
}

public readonly struct ShowcasePose
{
    public readonly double XMeters;
    public readonly double ZMeters;
    public readonly double WorldYMeters;
    public readonly double AglMeters;
    public readonly double YawDegrees;
    public readonly double PitchDegrees;
    public readonly double FovDegrees;
    public readonly bool HasResolvedWorldY;

    public ShowcasePose(
        double xMeters,
        double zMeters,
        double worldYMeters,
        double aglMeters,
        double yawDegrees,
        double pitchDegrees,
        double fovDegrees,
        bool hasResolvedWorldY)
    {
        XMeters = xMeters;
        ZMeters = zMeters;
        WorldYMeters = worldYMeters;
        AglMeters = aglMeters;
        YawDegrees = yawDegrees;
        PitchDegrees = pitchDegrees;
        FovDegrees = fovDegrees;
        HasResolvedWorldY = hasResolvedWorldY;
    }
}

/// <summary>
/// Dev-only playerless cinematic camera &amp; event director loaded via --showcase-script.
/// Drives smooth shortest-angle Catmull-Rom / cubic Hermite camera trajectories, timed
/// lightning triggers, and optional preview still captures with zero gameplay impact when unused.
/// </summary>
public sealed class ShowcaseDirector
{
    private enum InterpolationMode : byte
    {
        CatmullRom = 0,
        Linear = 1,
        Cosine = 2,
    }

    private sealed class SplineChannel
    {
        public readonly double[] Values;
        public readonly double[] Tangents;

        public SplineChannel(double[] values, double[] times, bool easeEndpoints, bool computeTangents = true)
        {
            Values = values;
            Tangents = computeTangents ? ComputeTangents(times, values, easeEndpoints) : new double[values.Length];
        }

        public void RebuildTangents(double[] times, bool easeEndpoints)
        {
            double[] computed = ComputeTangents(times, Values, easeEndpoints);
            Array.Copy(computed, Tangents, computed.Length);
        }

        public double Evaluate(int seg, double dt, double u, InterpolationMode mode)
        {
            double v0 = Values[seg];
            double v1 = Values[seg + 1];

            if (mode == InterpolationMode.Linear)
                return v0 + (v1 - v0) * u;

            if (mode == InterpolationMode.Cosine)
            {
                double w = 0.5 - 0.5 * Math.Cos(Math.PI * u);
                return v0 + (v1 - v0) * w;
            }

            double u2 = u * u;
            double u3 = u2 * u;
            double h00 = 2.0 * u3 - 3.0 * u2 + 1.0;
            double h10 = u3 - 2.0 * u2 + u;
            double h01 = -2.0 * u3 + 3.0 * u2;
            double h11 = u3 - u2;
            return h00 * v0 + h10 * (Tangents[seg] * dt) + h01 * v1 + h11 * (Tangents[seg + 1] * dt);
        }
    }

    private const double DefaultFovDegrees = 62.0;
    private const double MaxFrameStepSeconds = 0.5;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly ShowcaseScript _script;
    private readonly InterpolationMode _interpolation;
    private readonly ShowcaseKeyframe[] _keyframes;
    private readonly double[] _timesSeconds;
    private readonly SplineChannel _xChannel;
    private readonly SplineChannel _zChannel;
    private readonly SplineChannel _aglChannel;
    private readonly SplineChannel _worldYChannel;
    private readonly SplineChannel _yawChannel;
    private readonly SplineChannel _pitchChannel;
    private readonly SplineChannel _fovChannel;

    private readonly ShowcaseLightningEvent[] _lightningEvents;
    private readonly bool[] _lightningFired;
    private readonly ShowcasePreviewFrame[] _previewFrames;
    private readonly bool[] _previewCaptured;

    private bool _heightsResolved;
    private double _elapsedSeconds;
    private double _lastPreviewMotionSeconds;
    private int _previewIndex;
    private int _previewSettleCounter;
    private int _renderedFrames;
    private bool _completed;

    public ShowcaseScript Script => _script;
    public double SettleSeconds { get; }
    public double DurationSeconds { get; }
    public double TimeScale { get; }
    public double MinClearanceMeters { get; }
    public bool SkipWatershed => _script.SkipWatershed;
    public bool Stage1OnlyWatershed => _script.Stage1OnlyWatershed;
    public bool LodBoost => _script.LodBoost;
    public float RealTreesLodMeters => _script.RealTreesLodMeters ?? 486.0f;
    public float PlantsGrassLodMeters => _script.PlantsGrassLodMeters ?? 120.0f;
    public bool FollowTerrain => _script.FollowTerrain;
    public bool PreviewOnly => _script.PreviewOnly;
    public int RenderedFrames => _renderedFrames;
    public ShowcaseKeyframe InitialKeyframe => _keyframes[0];

    private ShowcaseDirector(ShowcaseScript script, string scriptPath)
    {
        _script = script;

        if (script.Keyframes == null || script.Keyframes.Count == 0)
            throw new InvalidDataException($"Showcase script '{scriptPath}' must define at least one keyframe.");

        ValidateFinite(script.SettleSeconds, "settle_sec", scriptPath);
        ValidateFinite(script.DurationSeconds, "duration_sec", scriptPath);
        ValidateFinite(script.TimeScale, "time_scale", scriptPath);
        ValidateFinite(script.MinClearanceMeters, "min_clearance_m", scriptPath);
        if (script.DayOfYear.HasValue) ValidateFinite(script.DayOfYear.Value, "doy", scriptPath);
        if (script.HourOfDay.HasValue) ValidateFinite(script.HourOfDay.Value, "hour", scriptPath);
        if (script.WeatherIntensity.HasValue) ValidateFinite(script.WeatherIntensity.Value, "weather_intensity", scriptPath);
        if (script.RealTreesLodMeters.HasValue) ValidateFinite(script.RealTreesLodMeters.Value, "real_trees_lod_m", scriptPath);
        if (script.PlantsGrassLodMeters.HasValue) ValidateFinite(script.PlantsGrassLodMeters.Value, "plants_grass_lod_m", scriptPath);
        if (script.SettleSeconds < 0.0 || script.DurationSeconds < 0.0 || script.TimeScale < 0.0)
            throw new InvalidDataException($"Showcase script '{scriptPath}' has negative timing values.");

        _interpolation = ParseInterpolationMode(script.Interpolation, scriptPath);

        var sortedKfs = new List<ShowcaseKeyframe>(script.Keyframes);
        for (int i = 0; i < sortedKfs.Count; i++)
        {
            ShowcaseKeyframe kf = sortedKfs[i];
            ValidateFinite(kf.TimeSeconds, $"keyframes[{i}].t_sec", scriptPath);
            ValidateFinite(kf.XMeters, $"keyframes[{i}].x", scriptPath);
            ValidateFinite(kf.ZMeters, $"keyframes[{i}].z", scriptPath);
            ValidateFinite(kf.AglMeters, $"keyframes[{i}].agl_m", scriptPath);
            if (kf.YWorldMeters.HasValue) ValidateFinite(kf.YWorldMeters.Value, $"keyframes[{i}].y_world_m", scriptPath);
            ValidateFinite(kf.YawDegrees, $"keyframes[{i}].yaw_deg", scriptPath);
            ValidateFinite(kf.PitchDegrees, $"keyframes[{i}].pitch_deg", scriptPath);
            if (kf.FovDegrees.HasValue) ValidateFinite(kf.FovDegrees.Value, $"keyframes[{i}].fov_deg", scriptPath);
        }
        sortedKfs.Sort((a, b) => a.TimeSeconds.CompareTo(b.TimeSeconds));
        _keyframes = sortedKfs.ToArray();

        int n = _keyframes.Length;
        _timesSeconds = new double[n];
        var xs = new double[n];
        var zs = new double[n];
        var agls = new double[n];
        var worldYs = new double[n];
        var unwrappedYaws = new double[n];
        var pitches = new double[n];
        var fovs = new double[n];

        for (int i = 0; i < n; i++)
        {
            ShowcaseKeyframe kf = _keyframes[i];
            _timesSeconds[i] = Math.Max(0.0, kf.TimeSeconds);
            if (i > 0 && _timesSeconds[i] < _timesSeconds[i - 1])
                _timesSeconds[i] = _timesSeconds[i - 1];
            xs[i] = kf.XMeters;
            zs[i] = kf.ZMeters;
            agls[i] = kf.AglMeters;
            worldYs[i] = kf.YWorldMeters ?? 0.0;
            pitches[i] = Math.Clamp(kf.PitchDegrees, -85.0, 85.0);
            fovs[i] = Math.Clamp(kf.FovDegrees ?? DefaultFovDegrees, 15.0, 120.0);
            unwrappedYaws[i] = i == 0
                ? kf.YawDegrees
                : unwrappedYaws[i - 1] + WrapDeltaDeg(kf.YawDegrees - unwrappedYaws[i - 1]);
        }

        _xChannel = new SplineChannel(xs, _timesSeconds, script.EaseEndpoints);
        _zChannel = new SplineChannel(zs, _timesSeconds, script.EaseEndpoints);
        _aglChannel = new SplineChannel(agls, _timesSeconds, script.EaseEndpoints);
        _worldYChannel = new SplineChannel(worldYs, _timesSeconds, script.EaseEndpoints, computeTangents: false);
        _yawChannel = new SplineChannel(unwrappedYaws, _timesSeconds, script.EaseEndpoints);
        _pitchChannel = new SplineChannel(pitches, _timesSeconds, script.EaseEndpoints);
        _fovChannel = new SplineChannel(fovs, _timesSeconds, script.EaseEndpoints);

        SettleSeconds = script.SettleSeconds;
        DurationSeconds = script.DurationSeconds > 0.0 ? script.DurationSeconds : _timesSeconds[n - 1];
        TimeScale = script.TimeScale;
        MinClearanceMeters = Math.Max(0.2, script.MinClearanceMeters);

        var sortedLightning = script.LightningEvents != null
            ? new List<ShowcaseLightningEvent>(script.LightningEvents)
            : new List<ShowcaseLightningEvent>();
        for (int i = 0; i < sortedLightning.Count; i++)
        {
            ShowcaseLightningEvent ev = sortedLightning[i];
            ValidateFinite(ev.TimeSeconds, $"lightning_events[{i}].t_sec", scriptPath);
            ValidateFinite(ev.DeltaXMeters, $"lightning_events[{i}].dx_m", scriptPath);
            ValidateFinite(ev.DeltaZMeters, $"lightning_events[{i}].dz_m", scriptPath);
            if (ev.PeakCurrentKiloAmps.HasValue) ValidateFinite(ev.PeakCurrentKiloAmps.Value, $"lightning_events[{i}].peak_ka", scriptPath);
            if (ev.HoldSeconds.HasValue) ValidateFinite(ev.HoldSeconds.Value, $"lightning_events[{i}].hold_sec", scriptPath);
        }
        sortedLightning.Sort((a, b) => a.TimeSeconds.CompareTo(b.TimeSeconds));
        _lightningEvents = sortedLightning.ToArray();
        _lightningFired = new bool[_lightningEvents.Length];

        var sortedPreviews = script.PreviewFrames != null
            ? new List<ShowcasePreviewFrame>(script.PreviewFrames)
            : new List<ShowcasePreviewFrame>();
        for (int i = 0; i < sortedPreviews.Count; i++)
            ValidateFinite(sortedPreviews[i].TimeSeconds, $"preview_frames[{i}].t_sec", scriptPath);
        sortedPreviews.Sort((a, b) => a.TimeSeconds.CompareTo(b.TimeSeconds));
        _previewFrames = sortedPreviews.ToArray();
        _previewCaptured = new bool[_previewFrames.Length];
    }

    private static void ValidateFinite(double value, string fieldName, string scriptPath)
    {
        if (!double.IsFinite(value))
            throw new InvalidDataException($"Showcase script '{scriptPath}' has non-finite '{fieldName}'.");
    }

    private static InterpolationMode ParseInterpolationMode(string? raw, string scriptPath)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return InterpolationMode.CatmullRom;
        return raw.Trim().ToLowerInvariant() switch
        {
            "catmull_rom" => InterpolationMode.CatmullRom,
            "linear" => InterpolationMode.Linear,
            "cosine" => InterpolationMode.Cosine,
            _ => throw new InvalidDataException(
                $"Showcase script '{scriptPath}' has unknown interpolation '{raw}'. Expected catmull_rom, linear, or cosine."),
        };
    }

    public static ShowcaseDirector LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Showcase script path is empty.", nameof(path));

        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Showcase script not found: '{fullPath}'.", fullPath);

        string json = File.ReadAllText(fullPath);
        ShowcaseScript? script = JsonSerializer.Deserialize<ShowcaseScript>(json, JsonOptions);
        if (script == null)
            throw new InvalidDataException($"Failed to parse showcase script JSON: '{fullPath}'.");

        var director = new ShowcaseDirector(script, fullPath);
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"[Showcase] Loaded '{fullPath}': keyframes={director._keyframes.Length}, settle={director.SettleSeconds:F2} s, duration={director.DurationSeconds:F2} s, time_scale={director.TimeScale:F2}x, doy={script.DayOfYear?.ToString("F1", CultureInfo.InvariantCulture) ?? "default"}, hour={script.HourOfDay?.ToString("F2", CultureInfo.InvariantCulture) ?? "default"}, weather={script.Weather ?? "default"}, skip_ws={director.SkipWatershed}, stage1_only={director.Stage1OnlyWatershed}, preview_only={director.PreviewOnly}"));
        return director;
    }

    /// <summary>
    /// Resolves each keyframe's world-space Y coordinate once after terrain &amp; snowpack bootstrap,
    /// ensuring smooth spline vertical motion with zero per-frame grid bumpiness.
    /// </summary>
    public void ResolveKeyframeHeights(Func<double, double, double> sampleSurfaceYMeters)
    {
        if (sampleSurfaceYMeters == null)
            throw new ArgumentNullException(nameof(sampleSurfaceYMeters));

        for (int i = 0; i < _keyframes.Length; i++)
        {
            ShowcaseKeyframe kf = _keyframes[i];
            _worldYChannel.Values[i] = kf.YWorldMeters.HasValue
                ? kf.YWorldMeters.Value
                : sampleSurfaceYMeters(kf.XMeters, kf.ZMeters) + kf.AglMeters;
        }

        _worldYChannel.RebuildTangents(_timesSeconds, _script.EaseEndpoints);
        _heightsResolved = true;
    }

    public ShowcasePose EvaluateAtMotionTime(double motionSeconds)
    {
        int n = _keyframes.Length;
        if (n == 1 || motionSeconds <= _timesSeconds[0])
        {
            return new ShowcasePose(
                _xChannel.Values[0], _zChannel.Values[0], _worldYChannel.Values[0], _aglChannel.Values[0],
                _yawChannel.Values[0], _pitchChannel.Values[0], _fovChannel.Values[0], _heightsResolved);
        }

        if (motionSeconds >= _timesSeconds[n - 1])
        {
            int last = n - 1;
            return new ShowcasePose(
                _xChannel.Values[last], _zChannel.Values[last], _worldYChannel.Values[last], _aglChannel.Values[last],
                _yawChannel.Values[last], _pitchChannel.Values[last], _fovChannel.Values[last], _heightsResolved);
        }

        int seg = 0;
        for (int i = 0; i < n - 1; i++)
        {
            if (motionSeconds >= _timesSeconds[i] && motionSeconds <= _timesSeconds[i + 1])
            {
                seg = i;
                break;
            }
        }

        double dt = _timesSeconds[seg + 1] - _timesSeconds[seg];
        double u = dt > 1e-9 ? Math.Clamp((motionSeconds - _timesSeconds[seg]) / dt, 0.0, 1.0) : 0.0;

        double x = _xChannel.Evaluate(seg, dt, u, _interpolation);
        double z = _zChannel.Evaluate(seg, dt, u, _interpolation);
        double agl = _aglChannel.Evaluate(seg, dt, u, _interpolation);
        double worldY = _heightsResolved ? _worldYChannel.Evaluate(seg, dt, u, _interpolation) : 0.0;
        double yaw = _yawChannel.Evaluate(seg, dt, u, _interpolation);
        double pitch = Math.Clamp(_pitchChannel.Evaluate(seg, dt, u, _interpolation), -85.0, 85.0);
        double fov = Math.Clamp(_fovChannel.Evaluate(seg, dt, u, _interpolation), 15.0, 120.0);

        return new ShowcasePose(x, z, worldY, agl, yaw, pitch, fov, _heightsResolved);
    }

    /// <summary>
    /// Advances the showcase director for one frame, returning the current camera pose,
    /// world simulation advance duration, any due lightning/preview triggers, and quit signal.
    /// </summary>
    public ShowcasePose StepFrame(
        double deltaSeconds,
        bool captureInFlight,
        List<ShowcaseLightningEvent> dueLightning,
        out ShowcasePreviewFrame? duePreview,
        out double simAdvanceSeconds,
        out bool shouldQuit)
    {
        dueLightning.Clear();
        duePreview = null;
        simAdvanceSeconds = 0.0;
        shouldQuit = false;

        double frameDelta = Math.Min(Math.Max(0.0, double.IsFinite(deltaSeconds) ? deltaSeconds : 0.0), MaxFrameStepSeconds);

        if (_script.PreviewOnly)
            return StepPreviewOnlyFrame(captureInFlight, dueLightning, out duePreview, out simAdvanceSeconds, out shouldQuit);

        double totalDurationSeconds = SettleSeconds + DurationSeconds;
        double curElapsed = Math.Min(_elapsedSeconds, totalDurationSeconds);
        double motionSeconds = Math.Clamp(curElapsed - SettleSeconds, 0.0, DurationSeconds);
        ShowcasePose pose = EvaluateAtMotionTime(motionSeconds);

        // Always trigger due lightning and preview frames up to and including t_sec == DurationSeconds BEFORE quitting.
        for (int i = 0; i < _lightningEvents.Length; i++)
        {
            if (!_lightningFired[i]
                && _lightningEvents[i].TimeSeconds <= DurationSeconds + 1e-6
                && curElapsed >= SettleSeconds + _lightningEvents[i].TimeSeconds - 1e-6)
            {
                _lightningFired[i] = true;
                dueLightning.Add(_lightningEvents[i]);
            }
        }

        if (!captureInFlight)
        {
            for (int i = 0; i < _previewFrames.Length; i++)
            {
                if (!_previewCaptured[i]
                    && _previewFrames[i].TimeSeconds <= DurationSeconds + 1e-6
                    && curElapsed >= SettleSeconds + _previewFrames[i].TimeSeconds - 1e-6)
                {
                    _previewCaptured[i] = true;
                    duePreview = _previewFrames[i];
                    break;
                }
            }
        }

        bool anyDuePreviewPending = duePreview != null;
        if (!anyDuePreviewPending)
        {
            for (int i = 0; i < _previewFrames.Length; i++)
            {
                if (!_previewCaptured[i] && _previewFrames[i].TimeSeconds <= DurationSeconds + 1e-6)
                {
                    anyDuePreviewPending = true;
                    break;
                }
            }
        }

        if (_completed || _elapsedSeconds >= totalDurationSeconds - 1e-6)
        {
            _completed = true;
            shouldQuit = !captureInFlight && !anyDuePreviewPending;
            return pose;
        }

        simAdvanceSeconds = frameDelta * TimeScale;
        _elapsedSeconds += frameDelta;
        _renderedFrames++;
        return pose;
    }

    private ShowcasePose StepPreviewOnlyFrame(
        bool captureInFlight,
        List<ShowcaseLightningEvent> dueLightning,
        out ShowcasePreviewFrame? duePreview,
        out double simAdvanceSeconds,
        out bool shouldQuit)
    {
        duePreview = null;
        simAdvanceSeconds = 0.0;
        shouldQuit = false;

        if (_previewFrames.Length == 0)
        {
            _completed = true;
            shouldQuit = !captureInFlight;
            return EvaluateAtMotionTime(0.0);
        }

        if (captureInFlight)
        {
            int holdIdx = Math.Clamp(_previewIndex - 1, 0, _previewFrames.Length - 1);
            return EvaluateAtMotionTime(_previewFrames[holdIdx].TimeSeconds);
        }

        if (_previewIndex >= _previewFrames.Length)
        {
            _completed = true;
            shouldQuit = true;
            return EvaluateAtMotionTime(_previewFrames[_previewFrames.Length - 1].TimeSeconds);
        }

        ShowcasePreviewFrame target = _previewFrames[_previewIndex];
        int settleFrames = Math.Clamp(_script.PreviewSettleFrames, 4, 90);
        double targetT = Math.Max(0.0, target.TimeSeconds);
        _elapsedSeconds = SettleSeconds + targetT;

        // Advance simulation strictly by the exact delta between preview timestamps so settle frames never accumulate drift.
        if (_previewSettleCounter == 0)
        {
            double dtMotion = Math.Max(0.0, targetT - _lastPreviewMotionSeconds);
            _lastPreviewMotionSeconds = targetT;
            simAdvanceSeconds = dtMotion * TimeScale;
        }

        // Fire any lightning event aligned with this preview timestamp right before capture so the bolt is visible.
        if (_previewSettleCounter == Math.Max(1, settleFrames - 2))
        {
            for (int i = 0; i < _lightningEvents.Length; i++)
            {
                if (!_lightningFired[i] && Math.Abs(_lightningEvents[i].TimeSeconds - targetT) <= 0.75)
                {
                    _lightningFired[i] = true;
                    dueLightning.Add(_lightningEvents[i]);
                }
            }
        }

        ShowcasePose pose = EvaluateAtMotionTime(targetT);
        _previewSettleCounter++;
        _renderedFrames++;

        if (_previewSettleCounter >= settleFrames)
        {
            _previewCaptured[_previewIndex] = true;
            duePreview = target;
            _previewIndex++;
            _previewSettleCounter = 0;
        }

        return pose;
    }

    private static double[] ComputeTangents(double[] t, double[] v, bool easeEndpoints)
    {
        int n = v.Length;
        var m = new double[n];
        if (n < 2)
            return m;

        if (n == 2)
        {
            double dt = t[1] - t[0];
            double slope = dt > 1e-9 ? (v[1] - v[0]) / dt : 0.0;
            m[0] = easeEndpoints ? 0.0 : slope;
            m[1] = easeEndpoints ? 0.0 : slope;
            return m;
        }

        for (int i = 1; i < n - 1; i++)
        {
            double dtPrev = t[i] - t[i - 1];
            double dtNext = t[i + 1] - t[i];
            if (dtPrev <= 1e-9 || dtNext <= 1e-9)
            {
                m[i] = 0.0;
                continue;
            }
            double sPrev = (v[i] - v[i - 1]) / dtPrev;
            double sNext = (v[i + 1] - v[i]) / dtNext;
            // Weighted parabolic tangent for smooth non-uniform Catmull-Rom curves.
            m[i] = (dtNext * sPrev + dtPrev * sNext) / (dtPrev + dtNext);
        }

        double dt0 = t[1] - t[0];
        double dtLast = t[n - 1] - t[n - 2];
        m[0] = easeEndpoints || dt0 <= 1e-9 ? 0.0 : (v[1] - v[0]) / dt0;
        m[n - 1] = easeEndpoints || dtLast <= 1e-9 ? 0.0 : (v[n - 1] - v[n - 2]) / dtLast;
        return m;
    }

    private static double WrapDeltaDeg(double deltaDeg)
    {
        double w = ((deltaDeg + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
        return w <= -180.0 ? w + 360.0 : w;
    }
}
