using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>Result of a single footstep gait trigger evaluated by <see cref="FootstepGaitAudio"/>.</summary>
internal readonly record struct FootstepEvent(
    bool IsLeftFoot,
    AudioStream Clip,
    float VolumeDb,
    float PitchScale,
    float CutoffHz,
    bool PlayClothShift,
    float ClothVolumeDb,
    float ClothPitchScale);

/// <summary>Staggered post-heel-strike micro-detail clip ready to play.</summary>
internal readonly record struct MicroDetailEvent(
    AudioStream Clip,
    float VolumeDb,
    float PitchScale);

/// <summary>
/// Pure biomechanical footstep cadence scheduler (Hausdorff 1/f drift, Matthis et al. 2018 foothold
/// adjustment pairs, Voloshina 2013 &amp; Kowalsky 2021 terrain variability) and staggered micro-detail foley selector.
/// </summary>
internal sealed class FootstepGaitAudio
{
    public const double SnowBankDepthThresholdMeters = 0.045;

    private readonly record struct SurfaceGaitProfile(
        double MeanStepMeters,
        double BaseStepVariabilityFrac,
        double ObstaclePairProbability,
        float MinCutoffHz,
        float MaxCutoffHz);

    private static readonly Dictionary<string, SurfaceGaitProfile> GaitProfiles = new()
    {
        ["road"]   = new(0.73, 0.025, 0.00, 4600.0f, 11800.0f),
        ["dirt"]   = new(0.70, 0.065, 0.08, 3600.0f, 10800.0f),
        ["grass"]  = new(0.68, 0.095, 0.10, 3200.0f, 10200.0f),
        ["sand"]   = new(0.65, 0.105, 0.12, 3000.0f,  9600.0f),
        ["gravel"] = new(0.66, 0.135, 0.16, 4200.0f, 12200.0f),
        ["snow"]   = new(0.64, 0.140, 0.18, 3400.0f, 11000.0f),
        ["mud"]    = new(0.62, 0.165, 0.22, 2600.0f,  8400.0f),
        ["rock"]   = new(0.60, 0.185, 0.24, 4400.0f, 12500.0f),
    };

    private readonly Random _rng;
    private readonly Dictionary<string, List<int>> _shuffleBags = new();
    private readonly Dictionary<string, int> _lastClipIndex = new();
    private readonly double[] _pinkOctaves = new double[3];

    private bool _initialized;
    private bool _wasRealTimeGait = true;
    private double _lastOdometerMeters;
    private double _distanceAccumMeters;
    private double _nextStepTargetMeters = 0.68;
    private double _stepTimerSeconds;
    private bool _leftFoot;
    private int _stepCounter;
    private double _pendingCompensationScale = 1.0;
    private float _pendingImpactBoostDb;

    private double _pendingDetailDelaySeconds = -1.0;
    private AudioStream? _pendingDetailClip;
    private float _pendingDetailDb;
    private float _pendingDetailPitch;

    public FootstepGaitAudio(Random rng) => _rng = rng;

    public void ResetAfterSuppression(double currentOdometerMeters)
    {
        _initialized = false;
        _lastOdometerMeters = currentOdometerMeters;
        _distanceAccumMeters = 0.0;
        _stepTimerSeconds = 0.0;
        _pendingCompensationScale = 1.0;
        _pendingImpactBoostDb = 0.0f;
        _pendingDetailDelaySeconds = -1.0;
        _pendingDetailClip = null;
    }

    public bool TryPollMicroDetail(bool paused, double deltaSeconds, out MicroDetailEvent detailEvent)
    {
        detailEvent = default;
        if (paused || _pendingDetailDelaySeconds < 0.0)
            return false;

        _pendingDetailDelaySeconds -= deltaSeconds;
        if (_pendingDetailDelaySeconds > 0.0)
            return false;

        _pendingDetailDelaySeconds = -1.0;
        AudioStream? clip = _pendingDetailClip;
        _pendingDetailClip = null;
        if (clip == null)
            return false;

        detailEvent = new MicroDetailEvent(clip, _pendingDetailDb, _pendingDetailPitch);
        return true;
    }

    public bool TryStep(
        WorldReadout readout,
        string effectiveSurface,
        bool moving,
        double timeScale,
        double deltaSeconds,
        double liquidRainRateMmPerHour,
        float localWetnessFrac,
        IReadOnlyDictionary<string, AudioStream[]> stepBanks,
        AudioStream[] splashClips,
        AudioStream[] leafClips,
        bool hasClothClip,
        bool clothPlaying,
        out FootstepEvent stepEvent)
    {
        stepEvent = default;
        if (!_initialized)
        {
            _initialized = true;
            _lastOdometerMeters = readout.OdometerMeters;
            _wasRealTimeGait = timeScale <= 2.0;
            _nextStepTargetMeters = SampleNextStepMeters(readout, effectiveSurface, out _);
        }

        double movedMeters = Math.Abs(readout.OdometerMeters - _lastOdometerMeters);
        _lastOdometerMeters = readout.OdometerMeters;

        if (!moving)
        {
            _distanceAccumMeters = 0.0;
            _stepTimerSeconds = 0.0;
            _pendingCompensationScale = 1.0;
            _pendingImpactBoostDb = 0.0f;
            return false;
        }

        bool realTimeGait = timeScale <= 2.0;
        if (realTimeGait != _wasRealTimeGait)
        {
            // Re-anchor stride timing immediately on real-time <-> fast-forward regime switch.
            _wasRealTimeGait = realTimeGait;
            _distanceAccumMeters = 0.0;
            _stepTimerSeconds = 0.0;
            _nextStepTargetMeters = SampleNextStepMeters(readout, effectiveSurface, out _pendingImpactBoostDb);
        }

        bool fireStep = false;
        if (realTimeGait)
        {
            _distanceAccumMeters += movedMeters;
            if (_distanceAccumMeters >= _nextStepTargetMeters)
            {
                _distanceAccumMeters -= _nextStepTargetMeters;
                if (_distanceAccumMeters > _nextStepTargetMeters) _distanceAccumMeters = 0.0;
                fireStep = true;
            }
        }
        else
        {
            _stepTimerSeconds -= deltaSeconds;
            if (_stepTimerSeconds <= 0.0)
            {
                double walkMps = Math.Clamp(readout.CreditedSpeedMps, 0.75, 2.30);
                double audioScale = Math.Min(1.25, 1.0 + Math.Log10(timeScale) * 0.14);
                _stepTimerSeconds = Math.Max(0.24, _nextStepTargetMeters / (walkMps * audioScale));
                fireStep = true;
            }
        }

        if (!fireStep)
            return false;

        if (!GaitProfiles.TryGetValue(effectiveSurface, out SurfaceGaitProfile profile))
            profile = GaitProfiles["dirt"];

        if (!stepBanks.TryGetValue(effectiveSurface, out AudioStream[]? bank) || bank.Length == 0)
            bank = stepBanks.TryGetValue("dirt", out AudioStream[]? fallback) ? fallback : Array.Empty<AudioStream>();
        if (bank.Length == 0)
            return false;

        _leftFoot = !_leftFoot;
        float stepImpactDb = _pendingImpactBoostDb;
        _nextStepTargetMeters = SampleNextStepMeters(readout, effectiveSurface, out _pendingImpactBoostDb);

        int idx = NextFromShuffleBag(effectiveSurface, bank.Length);

        // Acoustic shaping: pace, downhill heel braking, pack weight, L/R asymmetry, and fatigue.
        float paceScale = (float)Math.Clamp((readout.CreditedSpeedMps * 3.6) / 5.2, 0.50, 1.28);
        float downhillDb = readout.LiveGradePct < -3.0
            ? (float)Math.Min(2.4, (-readout.LiveGradePct - 3.0) * 0.25) : 0.0f;
        float loadBoostDb = (float)(Math.Min(readout.PackKg, 25.0) * 0.10 + (readout.IsCarryingInHands ? 1.4 : 0.0));
        float fastTimeSoftenDb = timeScale >= 20.0 ? -7.5f : timeScale > 5.0 ? -4.5f : timeScale > 2.0 ? -2.0f : 0.0f;

        float lrBiasDb = _leftFoot ? 0.45f : -0.45f;
        float lrBiasPitch = _leftFoot ? -0.012f : 0.012f;

        float randomDb = (float)(NextGaussian() * 1.45);
        float db = -11.5f + (paceScale - 0.85f) * 4.5f + downhillDb + loadBoostDb
            + stepImpactDb + lrBiasDb + fastTimeSoftenDb + randomDb;

        float pitchBase = 1.0f - (float)(Math.Min(readout.PackKg, 25.0) * 0.0032)
            - (readout.LiveGradePct > 4.0 ? 0.025f : 0.0f);
        float pitch = pitchBase + lrBiasPitch + (float)(NextGaussian() * 0.038);

        float tBright = (float)Math.Clamp(0.5 + NextGaussian() * 0.28 + (downhillDb * 0.06), 0.0, 1.0);
        float cutoffHz = Mathf.Lerp(profile.MinCutoffHz, profile.MaxCutoffHz, tBright);

        ScheduleMicroDetail(effectiveSurface, liquidRainRateMmPerHour, localWetnessFrac, db, fastTimeSoftenDb, stepBanks, splashClips, leafClips);

        bool heavyGear = readout.PackKg >= 10.0 || readout.IsCarryingInHands || readout.ClothingDryClo >= 2.0;
        bool playCloth = heavyGear && hasClothClip && !clothPlaying && _rng.NextDouble() < 0.22;
        float clothDb = Math.Clamp(-25.0f + loadBoostDb * 0.7f + fastTimeSoftenDb, -34.0f, -18.0f);
        float clothPitch = 0.86f + (float)(_rng.NextDouble() * 0.22);

        stepEvent = new FootstepEvent(
            _leftFoot,
            bank[idx],
            Math.Clamp(db, -30.0f, -2.5f),
            Math.Clamp(pitch, 0.84f, 1.16f),
            cutoffHz,
            playCloth,
            clothDb,
            clothPitch);
        return true;
    }

    private double SampleNextStepMeters(WorldReadout readout, string surface, out float nextImpactBoostDb)
    {
        nextImpactBoostDb = 0.0f;
        if (!GaitProfiles.TryGetValue(surface, out SurfaceGaitProfile profile))
            profile = GaitProfiles["dirt"];

        double meanMeters = profile.MeanStepMeters;
        double variabilityFrac = profile.BaseStepVariabilityFrac;
        double obstacleProb = profile.ObstaclePairProbability;

        double grade = readout.LiveGradePct;
        if (grade < -3.0)
        {
            double drop = -grade - 3.0;
            variabilityFrac += Math.Min(0.08, drop * 0.008);
            meanMeters *= 1.0 - Math.Min(0.14, drop * 0.012);
            obstacleProb += Math.Min(0.10, drop * 0.010);
        }
        else if (grade > 4.0)
        {
            double climb = grade - 4.0;
            variabilityFrac += Math.Min(0.05, climb * 0.004);
            meanMeters *= 1.0 - Math.Min(0.12, climb * 0.010);
        }

        if (readout.LegsStrengthPct < 65.0)
            variabilityFrac += Math.Min(0.05, (65.0 - readout.LegsStrengthPct) * 0.0012);
        if (readout.PackKg >= 16.0)
            variabilityFrac += 0.02;

        double pinkDrift = 1.0 + SamplePinkDrift() * 0.032;

        double obstacleScale = 1.0;
        if (Math.Abs(_pendingCompensationScale - 1.0) > 0.001)
        {
            obstacleScale = _pendingCompensationScale;
            _pendingCompensationScale = 1.0;
        }
        else if (obstacleProb > 0.0 && _rng.NextDouble() < obstacleProb)
        {
            if (_rng.NextDouble() < 0.55)
            {
                obstacleScale = 0.62 + _rng.NextDouble() * 0.14;
                _pendingCompensationScale = 1.12 + _rng.NextDouble() * 0.12;
                nextImpactBoostDb = -0.8f;
            }
            else
            {
                obstacleScale = 1.20 + _rng.NextDouble() * 0.14;
                _pendingCompensationScale = 0.78 + _rng.NextDouble() * 0.10;
                nextImpactBoostDb = 1.4f;
            }
        }

        double gaussNoise = 1.0 + Math.Clamp(NextGaussian() * variabilityFrac, -0.32, 0.36);
        return Math.Clamp(meanMeters * pinkDrift * obstacleScale * gaussNoise, 0.34, 1.15);
    }

    private void ScheduleMicroDetail(
        string surface,
        double liquidRainRateMmPerHour,
        float localWetnessFrac,
        float primaryDb,
        float fastSoftenDb,
        IReadOnlyDictionary<string, AudioStream[]> stepBanks,
        AudioStream[] splashClips,
        AudioStream[] leafClips)
    {
        // Gate splashes strictly on actual liquid rain or wet saturated ground (never dry powder blizzards).
        bool wetUnderfoot = liquidRainRateMmPerHour > 0.05 || localWetnessFrac >= 0.45f;
        AudioStream? detail = null;
        float relDb = -14.0f;

        AudioStream? PickBank(string key) =>
            stepBanks.TryGetValue(key, out AudioStream[]? b) && b.Length > 0 ? b[_rng.Next(b.Length)] : null;
        AudioStream? PickClip(AudioStream[] clips) =>
            clips.Length == 0 ? null : clips[_rng.Next(clips.Length)];

        double r = _rng.NextDouble();
        switch (surface)
        {
            case "grass":
                if (wetUnderfoot && r < 0.36) { detail = PickClip(splashClips); relDb = -13.0f; }
                else if (r < 0.32) { detail = PickBank("dirt"); relDb = -13.5f; }
                else if (r < 0.54) { detail = PickClip(leafClips); relDb = -15.0f; }
                break;
            case "dirt":
                if (wetUnderfoot && r < 0.36) { detail = PickClip(splashClips); relDb = -12.5f; }
                else if (r < 0.28) { detail = PickBank("gravel"); relDb = -14.5f; }
                else if (r < 0.44) { detail = PickClip(leafClips); relDb = -16.0f; }
                break;
            case "rock":
                if (r < 0.38) { detail = PickBank("gravel"); relDb = -13.0f; }
                else if (r < 0.58) { detail = PickBank("dirt"); relDb = -14.5f; }
                break;
            case "gravel":
                if (r < 0.26) { detail = PickBank("rock"); relDb = -13.5f; }
                else if (r < 0.48) { detail = PickBank("dirt"); relDb = -14.0f; }
                break;
            case "snow":
                if (r < 0.28) { detail = PickBank("sand"); relDb = -14.5f; }
                else if (r < 0.48) { detail = PickBank("dirt"); relDb = -15.5f; }
                break;
            case "sand":
                if (r < 0.20) { detail = PickBank("gravel"); relDb = -16.0f; }
                else if (r < 0.40) { detail = PickBank("dirt"); relDb = -14.5f; }
                break;
            case "mud":
                if (r < 0.55) { detail = PickClip(splashClips); relDb = -9.5f - (float)(_rng.NextDouble() * 6.0); }
                else if (r < 0.75) { detail = PickBank("dirt"); relDb = -13.0f; }
                break;
            case "road":
                if (wetUnderfoot && r < 0.30) { detail = PickClip(splashClips); relDb = -14.0f; }
                else if (r < 0.12) { detail = PickBank("gravel"); relDb = -17.5f; }
                break;
        }

        if (detail is null)
            return;

        _pendingDetailClip = detail;
        _pendingDetailDelaySeconds = 0.014 + _rng.NextDouble() * 0.042;
        _pendingDetailDb = Math.Clamp(primaryDb + relDb + fastSoftenDb * 0.3f + (float)(_rng.NextDouble() * 3.0 - 1.5), -36.0f, -9.0f);
        _pendingDetailPitch = 0.88f + (float)(_rng.NextDouble() * 0.24);
    }

    private double SamplePinkDrift()
    {
        _stepCounter++;
        _pinkOctaves[0] = NextGaussian() * 0.45;
        if ((_stepCounter & 3) == 0) _pinkOctaves[1] = NextGaussian() * 0.65;
        if ((_stepCounter & 15) == 0) _pinkOctaves[2] = NextGaussian() * 0.90;
        return Math.Clamp((_pinkOctaves[0] + _pinkOctaves[1] + _pinkOctaves[2]) / 2.0, -1.5, 1.5);
    }

    private double NextGaussian()
    {
        double u1 = Math.Max(1e-7, _rng.NextDouble());
        double u2 = _rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    private int NextFromShuffleBag(string key, int count)
    {
        if (count <= 1) return 0;
        if (!_shuffleBags.TryGetValue(key, out List<int>? bag))
        {
            bag = new List<int>(count);
            _shuffleBags[key] = bag;
        }
        if (bag.Count == 0)
        {
            for (int i = 0; i < count; i++) bag.Add(i);
            for (int i = bag.Count - 1; i > 0; i--)
            {
                int j = _rng.Next(i + 1);
                (bag[i], bag[j]) = (bag[j], bag[i]);
            }
            if (_lastClipIndex.TryGetValue(key, out int prev) && bag[bag.Count - 1] == prev)
                (bag[bag.Count - 1], bag[0]) = (bag[0], bag[bag.Count - 1]);
        }
        int next = bag[bag.Count - 1];
        bag.RemoveAt(bag.Count - 1);
        _lastClipIndex[key] = next;
        return next;
    }
}
