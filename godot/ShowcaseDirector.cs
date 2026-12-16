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
    public double? Doy { get; set; }

    [JsonPropertyName("hour")]
    public double? Hour { get; set; }

    [JsonPropertyName("weather")]
    public string Weather { get; set; }

    [JsonPropertyName("weather_intensity")]
    public double? WeatherIntensity { get; set; }

    [JsonPropertyName("time_scale")]
    public double TimeScale { get; set; } = 1.0;

    [JsonPropertyName("settle_sec")]
    public double SettleSec { get; set; } = 2.5;

    [JsonPropertyName("duration_sec")]
    public double DurationSec { get; set; }

    [JsonPropertyName("skip_watershed")]
    public bool SkipWatershed { get; set; }

    [JsonPropertyName("stage1_only_watershed")]
    public bool Stage1OnlyWatershed { get; set; }

    [JsonPropertyName("min_clearance_m")]
    public double MinClearanceM { get; set; } = 1.5;

    [JsonPropertyName("lod_boost")]
    public bool LodBoost { get; set; } = true;

    [JsonPropertyName("real_trees_lod_m")]
    public float? RealTreesLodM { get; set; }

    [JsonPropertyName("plants_grass_lod_m")]
    public float? PlantsGrassLodM { get; set; }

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
    public List<ShowcaseKeyframe> Keyframes { get; set; } = new List<ShowcaseKeyframe>();

    [JsonPropertyName("lightning_events")]
    public List<ShowcaseLightningEvent> LightningEvents { get; set; } = new List<ShowcaseLightningEvent>();

    [JsonPropertyName("preview_frames")]
    public List<ShowcasePreviewFrame> PreviewFrames { get; set; } = new List<ShowcasePreviewFrame>();
}

public sealed class ShowcaseKeyframe
{
    [JsonPropertyName("t_sec")]
    public double TSec { get; set; }

    [JsonPropertyName("x")]
    public double X { get; set; }

    [JsonPropertyName("z")]
    public double Z { get; set; }

    [JsonPropertyName("agl_m")]
    public double AglM { get; set; } = 2.0;

    [JsonPropertyName("y_world_m")]
    public double? YWorldM { get; set; }

    [JsonPropertyName("yaw_deg")]
    public double YawDeg { get; set; }

    [JsonPropertyName("pitch_deg")]
    public double PitchDeg { get; set; } = -10.0;

    [JsonPropertyName("fov_deg")]
    public double? FovDeg { get; set; }
}

public sealed class ShowcaseLightningEvent
{
    [JsonPropertyName("t_sec")]
    public double TSec { get; set; }

    [JsonPropertyName("dx_m")]
    public double DxM { get; set; }

    [JsonPropertyName("dz_m")]
    public double DzM { get; set; }

    [JsonPropertyName("peak_ka")]
    public double? PeakKa { get; set; }

    [JsonPropertyName("hold_sec")]
    public double? HoldSec { get; set; }
}

public sealed class ShowcasePreviewFrame
{
    [JsonPropertyName("t_sec")]
    public double TSec { get; set; }

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";
}

public readonly struct ShowcasePose
{
    public readonly double X;
    public readonly double Z;
    public readonly double WorldY;
    public readonly double AglM;
    public readonly double YawDeg;
    public readonly double PitchDeg;
    public readonly double FovDeg;
    public readonly bool HasResolvedWorldY;

    public ShowcasePose(
        double x,
        double z,
        double worldY,
        double aglM,
        double yawDeg,
        double pitchDeg,
        double fovDeg,
        bool hasResolvedWorldY)
    {
        X = x;
        Z = z;
        WorldY = worldY;
        AglM = aglM;
        YawDeg = yawDeg;
        PitchDeg = pitchDeg;
        FovDeg = fovDeg;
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
    private const double DefaultFovDeg = 62.0;

    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly ShowcaseScript _script;
    private readonly ShowcaseKeyframe[] _keyframes;
    private readonly double[] _times;
    private readonly double[] _xs;
    private readonly double[] _zs;
    private readonly double[] _agls;
    private readonly double[] _worldYs;
    private readonly double[] _unwrappedYaws;
    private readonly double[] _pitches;
    private readonly double[] _fovs;

    private readonly double[] _tx;
    private readonly double[] _tz;
    private readonly double[] _tagl;
    private readonly double[] _tworldY;
    private readonly double[] _tyaw;
    private readonly double[] _tpitch;
    private readonly double[] _tfov;

    private readonly ShowcaseLightningEvent[] _lightningEvents;
    private readonly bool[] _lightningFired;
    private readonly ShowcasePreviewFrame[] _previewFrames;
    private readonly bool[] _previewCaptured;

    private bool _heightsResolved;
    private double _elapsedSec;
    private double _lastPreviewMotionSec;
    private int _previewIndex;
    private int _previewSettleCounter;
    private int _renderedFrames;
    private bool _completed;

    public ShowcaseScript Script => _script;
    public string ScriptPath { get; }
    public double SettleSec { get; }
    public double DurationSec { get; }
    public double TotalDurationSec => SettleSec + DurationSec;
    public double TimeScale { get; }
    public double MinClearanceM { get; }
    public bool SkipWatershed => _script.SkipWatershed;
    public bool Stage1OnlyWatershed => _script.Stage1OnlyWatershed;
    public bool LodBoost => _script.LodBoost;
    public float RealTreesLodMeters => _script.RealTreesLodM ?? 486.0f;
    public float PlantsGrassLodMeters => _script.PlantsGrassLodM ?? 120.0f;
    public bool FollowTerrain => _script.FollowTerrain;
    public bool PreviewOnly => _script.PreviewOnly;
    public double ElapsedSec => _elapsedSec;
    public double MotionSec => Math.Max(0.0, _elapsedSec - SettleSec);
    public int RenderedFrames => _renderedFrames;
    public bool IsCompleted => _completed;
    public ShowcaseKeyframe InitialKeyframe => _keyframes[0];

    private ShowcaseDirector(ShowcaseScript script, string scriptPath)
    {
        _script = script;
        ScriptPath = scriptPath;

        if (script.Keyframes == null || script.Keyframes.Count == 0)
            throw new InvalidOperationException($"Showcase script '{scriptPath}' must define at least one keyframe.");

        var sortedKfs = new List<ShowcaseKeyframe>(script.Keyframes);
        sortedKfs.Sort((a, b) => a.TSec.CompareTo(b.TSec));
        _keyframes = sortedKfs.ToArray();

        int n = _keyframes.Length;
        _times = new double[n];
        _xs = new double[n];
        _zs = new double[n];
        _agls = new double[n];
        _worldYs = new double[n];
        _unwrappedYaws = new double[n];
        _pitches = new double[n];
        _fovs = new double[n];

        for (int i = 0; i < n; i++)
        {
            ShowcaseKeyframe kf = _keyframes[i];
            _times[i] = Math.Max(0.0, kf.TSec);
            if (i > 0 && _times[i] < _times[i - 1])
                _times[i] = _times[i - 1];
            _xs[i] = kf.X;
            _zs[i] = kf.Z;
            _agls[i] = kf.AglM;
            _worldYs[i] = kf.YWorldM ?? 0.0;
            _pitches[i] = Math.Clamp(kf.PitchDeg, -85.0, 85.0);
            _fovs[i] = Math.Clamp(kf.FovDeg ?? DefaultFovDeg, 15.0, 120.0);

            if (i == 0)
            {
                _unwrappedYaws[i] = kf.YawDeg;
            }
            else
            {
                double deltaYaw = WrapDeltaDeg(kf.YawDeg - _unwrappedYaws[i - 1]);
                _unwrappedYaws[i] = _unwrappedYaws[i - 1] + deltaYaw;
            }
        }

        _tx = ComputeTangents(_times, _xs, script.EaseEndpoints);
        _tz = ComputeTangents(_times, _zs, script.EaseEndpoints);
        _tagl = ComputeTangents(_times, _agls, script.EaseEndpoints);
        _tworldY = new double[n];
        _tyaw = ComputeTangents(_times, _unwrappedYaws, script.EaseEndpoints);
        _tpitch = ComputeTangents(_times, _pitches, script.EaseEndpoints);
        _tfov = ComputeTangents(_times, _fovs, script.EaseEndpoints);

        SettleSec = Math.Max(0.0, script.SettleSec);
        double maxKfTime = _times[n - 1];
        DurationSec = script.DurationSec > 0.0 ? script.DurationSec : maxKfTime;
        TimeScale = double.IsFinite(script.TimeScale) && script.TimeScale >= 0.0 ? script.TimeScale : 1.0;
        MinClearanceM = double.IsFinite(script.MinClearanceM) ? Math.Max(0.2, script.MinClearanceM) : 1.5;

        var sortedLightning = script.LightningEvents != null
            ? new List<ShowcaseLightningEvent>(script.LightningEvents)
            : new List<ShowcaseLightningEvent>();
        sortedLightning.Sort((a, b) => a.TSec.CompareTo(b.TSec));
        _lightningEvents = sortedLightning.ToArray();
        _lightningFired = new bool[_lightningEvents.Length];

        var sortedPreviews = script.PreviewFrames != null
            ? new List<ShowcasePreviewFrame>(script.PreviewFrames)
            : new List<ShowcasePreviewFrame>();
        sortedPreviews.Sort((a, b) => a.TSec.CompareTo(b.TSec));
        _previewFrames = sortedPreviews.ToArray();
        _previewCaptured = new bool[_previewFrames.Length];
    }

    public static ShowcaseDirector LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Showcase script path is empty.", nameof(path));

        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Showcase script not found: '{fullPath}'.", fullPath);

        string json = File.ReadAllText(fullPath);
        ShowcaseScript script = JsonSerializer.Deserialize<ShowcaseScript>(json, JsonOptions);
        if (script == null)
            throw new InvalidOperationException($"Failed to parse showcase script JSON: '{fullPath}'.");

        var director = new ShowcaseDirector(script, fullPath);
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"[Showcase] Loaded '{fullPath}': keyframes={director._keyframes.Length}, settle={director.SettleSec:F2}s, duration={director.DurationSec:F2}s, time_scale={director.TimeScale:F2}, doy={script.Doy?.ToString("F1", CultureInfo.InvariantCulture) ?? "default"}, hour={script.Hour?.ToString("F2", CultureInfo.InvariantCulture) ?? "default"}, weather={script.Weather ?? "default"}, skip_ws={director.SkipWatershed}, stage1_only={director.Stage1OnlyWatershed}, preview_only={director.PreviewOnly}"));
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
            if (kf.YWorldM.HasValue && double.IsFinite(kf.YWorldM.Value))
            {
                _worldYs[i] = kf.YWorldM.Value;
            }
            else
            {
                double surfaceY = sampleSurfaceYMeters(kf.X, kf.Z);
                _worldYs[i] = surfaceY + kf.AglM;
            }
        }

        double[] computed = ComputeTangents(_times, _worldYs, _script.EaseEndpoints);
        Array.Copy(computed, _tworldY, computed.Length);
        _heightsResolved = true;
    }

    public ShowcasePose EvaluateAtMotionTime(double motionSec)
    {
        int n = _keyframes.Length;
        if (n == 1 || motionSec <= _times[0])
        {
            return new ShowcasePose(
                _xs[0], _zs[0], _worldYs[0], _agls[0],
                _unwrappedYaws[0], _pitches[0], _fovs[0], _heightsResolved);
        }

        if (motionSec >= _times[n - 1])
        {
            int last = n - 1;
            return new ShowcasePose(
                _xs[last], _zs[last], _worldYs[last], _agls[last],
                _unwrappedYaws[last], _pitches[last], _fovs[last], _heightsResolved);
        }

        int seg = 0;
        for (int i = 0; i < n - 1; i++)
        {
            if (motionSec >= _times[i] && motionSec <= _times[i + 1])
            {
                seg = i;
                break;
            }
        }

        double dt = _times[seg + 1] - _times[seg];
        double u = dt > 1e-9 ? Math.Clamp((motionSec - _times[seg]) / dt, 0.0, 1.0) : 0.0;

        string mode = string.IsNullOrWhiteSpace(_script.Interpolation)
            ? "catmull_rom"
            : _script.Interpolation.Trim().ToLowerInvariant();

        double x = EvalChannel(_xs, _tx, seg, dt, u, mode);
        double z = EvalChannel(_zs, _tz, seg, dt, u, mode);
        double agl = EvalChannel(_agls, _tagl, seg, dt, u, mode);
        double worldY = _heightsResolved ? EvalChannel(_worldYs, _tworldY, seg, dt, u, mode) : 0.0;
        double yaw = EvalChannel(_unwrappedYaws, _tyaw, seg, dt, u, mode);
        double pitch = Math.Clamp(EvalChannel(_pitches, _tpitch, seg, dt, u, mode), -85.0, 85.0);
        double fov = Math.Clamp(EvalChannel(_fovs, _tfov, seg, dt, u, mode), 15.0, 120.0);

        return new ShowcasePose(x, z, worldY, agl, yaw, pitch, fov, _heightsResolved);
    }

    /// <summary>
    /// Advances the showcase director for one frame, returning the current camera pose,
    /// world simulation advance duration, any due lightning/preview triggers, and quit signal.
    /// </summary>
    public ShowcasePose StepFrame(
        double deltaSec,
        bool captureInFlight,
        List<ShowcaseLightningEvent> dueLightning,
        out ShowcasePreviewFrame duePreview,
        out double simAdvanceSec,
        out bool shouldQuit)
    {
        dueLightning.Clear();
        duePreview = null;
        simAdvanceSec = 0.0;
        shouldQuit = false;

        double safeDelta = Math.Max(0.0, deltaSec);

        if (_script.PreviewOnly)
        {
            return StepPreviewOnlyFrame(safeDelta, captureInFlight, dueLightning, out duePreview, out simAdvanceSec, out shouldQuit);
        }

        if (_completed || _elapsedSec >= TotalDurationSec - 1e-6)
        {
            _completed = true;
            shouldQuit = !captureInFlight;
            return EvaluateAtMotionTime(DurationSec);
        }

        double curElapsed = _elapsedSec;
        double motionSec = Math.Max(0.0, curElapsed - SettleSec);
        ShowcasePose pose = EvaluateAtMotionTime(motionSec);

        for (int i = 0; i < _lightningEvents.Length; i++)
        {
            if (!_lightningFired[i] && curElapsed >= SettleSec + _lightningEvents[i].TSec - 1e-6)
            {
                _lightningFired[i] = true;
                dueLightning.Add(_lightningEvents[i]);
            }
        }

        if (!captureInFlight)
        {
            for (int i = 0; i < _previewFrames.Length; i++)
            {
                if (!_previewCaptured[i] && curElapsed >= SettleSec + _previewFrames[i].TSec - 1e-6)
                {
                    _previewCaptured[i] = true;
                    duePreview = _previewFrames[i];
                    break;
                }
            }
        }

        simAdvanceSec = Math.Min(safeDelta, 0.5) * TimeScale;
        _elapsedSec += safeDelta;
        _renderedFrames++;
        return pose;
    }

    private ShowcasePose StepPreviewOnlyFrame(
        double safeDelta,
        bool captureInFlight,
        List<ShowcaseLightningEvent> dueLightning,
        out ShowcasePreviewFrame duePreview,
        out double simAdvanceSec,
        out bool shouldQuit)
    {
        duePreview = null;
        simAdvanceSec = 0.0;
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
            return EvaluateAtMotionTime(_previewFrames[holdIdx].TSec);
        }

        if (_previewIndex >= _previewFrames.Length)
        {
            _completed = true;
            shouldQuit = true;
            return EvaluateAtMotionTime(_previewFrames[_previewFrames.Length - 1].TSec);
        }

        ShowcasePreviewFrame target = _previewFrames[_previewIndex];
        int settleFrames = Math.Clamp(_script.PreviewSettleFrames, 4, 90);
        double targetT = Math.Max(0.0, target.TSec);

        if (_previewSettleCounter == 0)
        {
            double dtMotion = Math.Max(0.0, targetT - _lastPreviewMotionSec);
            _lastPreviewMotionSec = targetT;
            simAdvanceSec = dtMotion * TimeScale;
        }
        else
        {
            simAdvanceSec = Math.Min(safeDelta, 0.05) * Math.Min(TimeScale, 1.0);
        }

        // Fire any lightning event aligned with this preview timestamp right before capture so the bolt is visible.
        if (_previewSettleCounter == Math.Max(1, settleFrames - 2))
        {
            for (int i = 0; i < _lightningEvents.Length; i++)
            {
                if (!_lightningFired[i] && Math.Abs(_lightningEvents[i].TSec - targetT) <= 0.75)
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

    private static double EvalChannel(double[] v, double[] m, int seg, double dt, double u, string mode)
    {
        double v0 = v[seg];
        double v1 = v[seg + 1];

        if (mode == "linear")
            return v0 + (v1 - v0) * u;

        if (mode == "cosine")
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
        return h00 * v0 + h10 * (m[seg] * dt) + h01 * v1 + h11 * (m[seg + 1] * dt);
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
