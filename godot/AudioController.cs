using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>
/// Real field- and studio-recorded audio engine for the Godot walk playground.
/// Implements biomechanics-grounded footstep cadence (Hausdorff 1/f drift,
/// Matthis et al. 2018 foothold adjustment pairs, Voloshina 2013 &amp; Kowalsky
/// 2021 terrain variability), multi-layer micro-detail foley, per-step L/R
/// spectral shaping, live exertion breathing/heartbeat, elevation- and
/// biome-aware weather/water ambience, a 4-phase diurnal soundscape, and
/// stereo-spatialized wilderness calls and timber creaks.
/// </summary>
public sealed partial class AudioController : Node
{
    private const float SilentDb = -72.0f;

    private readonly record struct SurfaceGaitProfile(
        double MeanStepMeters,
        double BaseCv,
        double ObstaclePairProb,
        float MinCutoffHz,
        float MaxCutoffHz);

    private static readonly Dictionary<string, SurfaceGaitProfile> GaitProfiles = new()
    {
        ["road"]   = new(0.73, 0.025, 0.00, 4600f, 11800f),
        ["dirt"]   = new(0.70, 0.065, 0.08, 3600f, 10800f),
        ["grass"]  = new(0.68, 0.095, 0.10, 3200f, 10200f),
        ["sand"]   = new(0.65, 0.105, 0.12, 3000f,  9600f),
        ["gravel"] = new(0.66, 0.135, 0.16, 4200f, 12200f),
        ["snow"]   = new(0.64, 0.140, 0.18, 3400f, 11000f),
        ["mud"]    = new(0.62, 0.165, 0.22, 2600f,  8400f),
        ["rock"]   = new(0.60, 0.185, 0.24, 4400f, 12500f),
    };

    private readonly Random _rng = new Random();
    private readonly Dictionary<string, AudioStream[]> _stepBanks = new Dictionary<string, AudioStream[]>();
    private readonly Dictionary<string, List<int>> _stepBags = new Dictionary<string, List<int>>();
    private readonly Dictionary<string, int> _lastStepIndex = new Dictionary<string, int>();

    private AudioStream[] _jumpClips = Array.Empty<AudioStream>();
    private AudioStream[] _breathSteady = Array.Empty<AudioStream>();
    private AudioStream[] _breathHeavy = Array.Empty<AudioStream>();
    private AudioStream[] _dayBirdCalls = Array.Empty<AudioStream>();
    private AudioStream[] _splashClips = Array.Empty<AudioStream>();
    private AudioStream[] _leafClips = Array.Empty<AudioStream>();
    private AudioStream[] _treeCreakClips = Array.Empty<AudioStream>();
    private AudioStream _owlCall;
    private AudioStream _ravenCall;
    private AudioStream _squirrelCall;
    private AudioStream _elkCall;
    private AudioStream _wolfCall;
    private AudioStream _coyoteCall;
    private AudioStream _grouseCall;
    private AudioStream _wingsClip;
    private AudioStreamWav _proceduralCloseThunder;
    private AudioStreamWav _proceduralDistantThunder;
    private AudioStreamWav _proceduralTimberCrack;
    private AudioStream _drinkClip;
    private AudioStream _eatClip;
    private AudioStream _clothClip;

    private AudioStreamPlayer _windLight = null!;
    private AudioStreamPlayer _windRidge = null!;
    private AudioStreamPlayer _windStorm = null!;
    private AudioStreamPlayer _rainOut = null!;
    private AudioStreamPlayer _streamValley = null!;
    private AudioStreamPlayer _dawnChorusBed = null!;
    private AudioStreamPlayer _birdsBed = null!;
    private AudioStreamPlayer _insectsDayBed = null!;
    private AudioStreamPlayer _frogsDuskBed = null!;
    private AudioStreamPlayer _cricketsBed = null!;
    private AudioStreamPlayer _heartbeat = null!;

    private AudioStreamPlayer _stepPlayerL = null!;
    private AudioStreamPlayer _stepPlayerR = null!;
    private AudioEffectLowPassFilter _lpfLeft;
    private AudioEffectLowPassFilter _lpfRight;
    private AudioEffectLowPassFilter _envOneShotLpf;
    private AudioEffectPanner _envOneShotPan;
    private AudioEffectLowPassFilter _envCreakLpf;
    private AudioEffectPanner _envCreakPan;
    private AudioEffectLowPassFilter _thunderLpf;
    private AudioEffectPanner _thunderPan;
    private AudioStreamPlayer _detailPlayer = null!;
    private AudioStreamPlayer _gearPlayer = null!;
    private AudioStreamPlayer _breathPlayer = null!;
    private AudioStreamPlayer _wildlifeCallPlayer = null!;
    private AudioStreamPlayer _envCreakPlayer = null!;
    private AudioStreamPlayer _thunderPlayer = null!;
    private AudioStreamPlayer _thunderPlayer2 = null!;
    private AudioStreamPlayer _foleyPlayer = null!;
    private bool _thunderVoiceToggle;

    private struct PendingThunderEvent
    {
        public double DelaySec;
        public float GainFrac;
        public float DistanceMeters;
        public float StereoPan;
        public float PeakCurrentKa;
        public bool HitTree;
    }

    private readonly List<PendingThunderEvent> _pendingThunder = new List<PendingThunderEvent>(8);

    // Biomechanical gait state
    private bool _initialized;
    private double _lastPositionM;
    private double _distanceAccumM;
    private double _nextStepTargetM = 0.68;
    private double _stepTimerSec;
    private bool _leftFoot;
    private int _stepCounter;
    private readonly double[] _pinkOctaves = new double[3];
    private double _pendingCompScale = 1.0;
    private float _pendingImpactBoostDb;

    // Staggered micro-detail trigger (15–55 ms after primary heel strike)
    private double _pendingDetailDelaySec = -1.0;
    private AudioStream _pendingDetailClip;
    private float _pendingDetailDb;
    private float _pendingDetailPitch;

    private double _breathTimerSec = 1.5;
    private int _lastBreathIdx = -1;
    private double _wildlifeTimerSec = 7.0;
    private double _creakTimerSec = 11.0;
    private double _flushWingsTimerSec = 26.0;

    public bool Muted { get; private set; }
    public bool SuppressSurvivorAudio { get; set; }
    public int LoadedAssetCount { get; private set; }
    public int MissingAssetCount { get; private set; }

    public override void _Ready()
    {
        SetupStepBuses();
        LoadAssets();
        BuildPlayers();
    }

    public bool ToggleMute()
    {
        Muted = !Muted;
        int master = AudioServer.GetBusIndex("Master");
        if (master >= 0) AudioServer.SetBusMute(master, Muted);
        return Muted;
    }

    public void PlayJump() => PlayFrom(_stepPlayerL, _jumpClips, -6.0f, 0.94f, 1.06f);
    public void PlayDrink() => PlayOneShot(_foleyPlayer, _drinkClip, -9.0f, 0.96f, 1.04f);
    public void PlayEat() => PlayOneShot(_foleyPlayer, _eatClip, -10.0f, 0.94f, 1.08f);
    public void PlayCloth() => PlayOneShot(_foleyPlayer, _clothClip, -11.0f, 0.92f, 1.08f);

    /// <summary>
    /// Schedules physical acoustic thunder delayed by the Model's exact ideal-gas
    /// speed-of-sound propagation time (<c>distance / c_s(T_K)</c>) and distance-attenuated gain.
    /// </summary>
    public void ScheduleLightningThunder(
        double delaySeconds,
        float gainFrac,
        float distanceMeters,
        float stereoPan,
        float peakCurrentKa,
        bool hitTree = false)
    {
        if (_pendingThunder.Count >= 12)
            _pendingThunder.RemoveAt(0);
        _pendingThunder.Add(new PendingThunderEvent
        {
            DelaySec = Math.Max(0.0, delaySeconds),
            GainFrac = Math.Clamp(gainFrac, 0.01f, 1.0f),
            DistanceMeters = MathF.Max(0.0f, distanceMeters),
            StereoPan = Math.Clamp(stereoPan, -0.85f, 0.85f),
            PeakCurrentKa = Math.Clamp(peakCurrentKa, 5.0f, 200.0f),
            HitTree = hitTree,
        });
    }

    public void ClearPendingThunder() => _pendingThunder.Clear();

    public void UpdateAudio(WorldReadout readout, WeatherState weather, float windPhase,
        double timeScale, bool paused, double deltaSec, float nearbyStreamGain = 0.0f,
        double precipRateMmPerHour = 0.0, double rainFractionFrac = 1.0, float localWetnessFrac = 0.0f)
    {
        if (deltaSec <= 0.0) return;

        string surface = NormalizeSurface(readout.SurfaceName);
        if (!_initialized)
        {
            _initialized = true;
            _lastPositionM = readout.OdometerMeters;
            _nextStepTargetM = SampleNextStepMeters(readout, surface, out _);
        }

        // Flush staggered micro-detail foley (toe-roll / grit / splash / leaf)
        if (SuppressSurvivorAudio)
        {
            _pendingDetailDelaySec = -1.0;
            _pendingDetailClip = null;
            if (_heartbeat != null && _heartbeat.Playing) _heartbeat.Stop();
            if (_breathPlayer != null && _breathPlayer.Playing) _breathPlayer.Stop();
            if (_stepPlayerL != null && _stepPlayerL.Playing) _stepPlayerL.Stop();
            if (_stepPlayerR != null && _stepPlayerR.Playing) _stepPlayerR.Stop();
            if (_detailPlayer != null && _detailPlayer.Playing) _detailPlayer.Stop();
            if (_gearPlayer != null && _gearPlayer.Playing) _gearPlayer.Stop();
        }
        else if (_pendingDetailDelaySec >= 0.0 && !paused)
        {
            _pendingDetailDelaySec -= deltaSec;
            if (_pendingDetailDelaySec <= 0.0)
            {
                _pendingDetailDelaySec = -1.0;
                if (_pendingDetailClip is not null)
                {
                    _detailPlayer.Stream = _pendingDetailClip;
                    _detailPlayer.VolumeDb = _pendingDetailDb;
                    _detailPlayer.PitchScale = _pendingDetailPitch;
                    _detailPlayer.Play();
                }
            }
        }

        float pauseCutDb = paused ? -16.0f : 0.0f;
        bool moving = !SuppressSurvivorAudio && readout.CreditedPaceKmh > 0.15 && !paused;

        if (!SuppressSurvivorAudio)
        {
            // 1. Biomechanical footsteps (1/f drift, terrain/slope/fatigue CV, foothold pairs, multi-layer foley)
            UpdateFootsteps(readout, weather, surface, moving, timeScale, deltaSec);

            // 2. Exertion breathing & extreme-effort heartbeat
            UpdateBreathingAndHeart(readout, paused, pauseCutDb, deltaSec);
        }

        // 3. Elevation- and biome-aware wind, ridge swell, storm & valley stream (true Rockies ASL meters)
        bool isAlpineSurface = surface == "rock" || surface == "snow";
        float elevAlpine = (float)Math.Clamp((readout.ElevationAslMeters - 2850.0) / 800.0, 0.0, 1.0);
        float alpineFrac = Math.Clamp(elevAlpine + (isAlpineSurface ? 0.35f : 0.0f), 0.0f, 1.0f);

        double windMps = readout.WindSpeedMps;
        float gust = 0.84f + 0.16f * MathF.Sin(windPhase * 0.43f)
            + 0.08f * MathF.Sin(windPhase * 0.97f);

        float lightWindGain = (float)Math.Clamp((windMps + 0.4) / 7.5, 0.10, 1.0)
            * (1.0f - alpineFrac * 0.45f) * gust;
        float ridgeWindBase = (float)Math.Clamp((windMps + 0.8) / 8.5, 0.18, 1.0);
        float ridgeWindGain = alpineFrac * ridgeWindBase * gust;
        float stormWindGain = (float)Math.Clamp((windMps + alpineFrac * 2.0 - 4.5) / 9.0, 0.0, 1.0) * gust;
        if (weather.Kind == WeatherKind.Storm) stormWindGain = MathF.Max(stormWindGain, 0.65f * gust);

        SetLoopLevel(_windLight, LinearToTargetDb(lightWindGain, -14.5f) + pauseCutDb, deltaSec);
        SetLoopLevel(_windRidge, LinearToTargetDb(ridgeWindGain, -12.0f) + pauseCutDb, deltaSec);
        SetLoopLevel(_windStorm, LinearToTargetDb(stormWindGain, -9.5f) + pauseCutDb, deltaSec);

        // Moving watershed water and local turbulence supply the stream mix.
        // Riparian wildlife bed uses real nearby stream gain + WaterAt wetness + montane ASL band (2,450-2,850 m).
        float montaneBand = (float)Math.Clamp((2850.0 - readout.ElevationAslMeters) / 400.0, 0.0, 1.0);
        float lowValleyWater = MathF.Max(
            Math.Clamp(nearbyStreamGain, 0.0f, 1.0f),
            Math.Clamp(localWetnessFrac, 0.0f, 1.0f) * (0.45f + 0.55f * montaneBand));
        float streamDb = nearbyStreamGain > 0.01f
            ? LinearToTargetDb(Math.Clamp(nearbyStreamGain, 0.0f, 1.0f), -10.5f) + pauseCutDb
            : SilentDb;
        SetLoopLevel(_streamValley, streamDb, deltaSec);

        // 4. Rain + distant storm thunder (rain loop strictly from actual liquid precipitation rate — dry thunderstorms stay silent!)
        double rainRateMmH = Math.Max(0.0, precipRateMmPerHour) * Math.Clamp(rainFractionFrac, 0.0, 1.0);
        float rainAmt = rainRateMmH > 0.02
            ? (float)Math.Clamp(Math.Pow(rainRateMmH / 12.0, 0.55), 0.08, 1.0)
            : 0.0f;
        SetLoopLevel(_rainOut, LinearToTargetDb(rainAmt, -10.5f) + pauseCutDb, deltaSec);

        if (!paused && _pendingThunder.Count > 0)
        {
            for (int i = _pendingThunder.Count - 1; i >= 0; i--)
            {
                PendingThunderEvent ev = _pendingThunder[i];
                ev.DelaySec -= deltaSec;
                if (ev.DelaySec <= 0.0)
                {
                    _pendingThunder.RemoveAt(i);
                    PlayPhysicalThunder(ev);
                }
                else
                {
                    _pendingThunder[i] = ev;
                }
            }
        }

        // 5. Diurnal beds, biome-aware wildlife, timber creaks & spatialized wilderness calls
        UpdateWildlife(readout, weather, surface, alpineFrac, lowValleyWater, moving, paused, pauseCutDb, deltaSec);
    }

    private void UpdateFootsteps(WorldReadout readout, WeatherState weather, string surface, bool moving,
        double timeScale, double deltaSec)
    {
        double movedM = Math.Abs(readout.OdometerMeters - _lastPositionM);
        _lastPositionM = readout.OdometerMeters;

        if (!moving)
        {
            _distanceAccumM = 0.0;
            _stepTimerSec = 0.0;
            _pendingCompScale = 1.0;
            _pendingImpactBoostDb = 0.0f;
            return;
        }

        bool fireStep = false;
        if (timeScale <= 2.0)
        {
            // Real-time / 2x: exact ground distance driven by biomechanical next-step length.
            _distanceAccumM += movedM;
            if (_distanceAccumM >= _nextStepTargetM)
            {
                _distanceAccumM -= _nextStepTargetM;
                if (_distanceAccumM > _nextStepTargetM) _distanceAccumM = 0.0;
                fireStep = true;
            }
        }
        else
        {
            // Fast-forward time scales: keep biomechanical cadence in real time so steps
            // still sound like uneven natural walking instead of a mechanical machine gun.
            _stepTimerSec -= deltaSec;
            if (_stepTimerSec <= 0.0)
            {
                double walkMps = Math.Clamp(readout.CreditedPaceKmh / 3.6, 0.75, 2.30);
                // Slightly brisker audio cadence at fast-forward while preserving full irregularity.
                double audioScale = Math.Min(1.25, 1.0 + Math.Log10(timeScale) * 0.14);
                _stepTimerSec = Math.Max(0.24, _nextStepTargetM / (walkMps * audioScale));
                fireStep = true;
            }
        }

        if (!fireStep) return;

        if (!GaitProfiles.TryGetValue(surface, out SurfaceGaitProfile profile))
            profile = GaitProfiles["dirt"];

        if (!_stepBanks.TryGetValue(surface, out AudioStream[] bank) || bank.Length == 0)
            bank = _stepBanks.TryGetValue("dirt", out AudioStream[] fallback) ? fallback : Array.Empty<AudioStream>();
        if (bank.Length == 0) return;

        // Flip left/right foot and compute next step's biomechanical spacing + impact nuance.
        _leftFoot = !_leftFoot;
        float stepImpactDb = _pendingImpactBoostDb;
        _nextStepTargetM = SampleNextStepMeters(readout, surface, out _pendingImpactBoostDb);

        int idx = NextFromShuffleBag(surface, bank.Length);

        // Acoustic shaping: pace, downhill heel braking, pack weight, L/R asymmetry, leg wound limp, fatigue.
        float paceScale = (float)Math.Clamp(readout.CreditedPaceKmh / 5.2, 0.50, 1.28);
        float downhillDb = readout.LiveGradePct < -3.0
            ? (float)Math.Min(2.4, (-readout.LiveGradePct - 3.0) * 0.25) : 0.0f;
        float loadBoostDb = (float)(Math.Min(readout.PackKg, 25.0) * 0.10 + (readout.Carrying ? 1.4 : 0.0));
        float fastTimeSoftenDb = timeScale >= 20.0 ? -7.5f : timeScale > 5.0 ? -4.5f : timeScale > 2.0 ? -2.0f : 0.0f;

        // Subtle left/right natural weight difference.
        float lrBiasDb = _leftFoot ? 0.45f : -0.45f;
        float lrBiasPitch = _leftFoot ? -0.012f : 0.012f;

        float randomDb = (float)(NextGaussian() * 1.45);
        float db = -11.5f + (paceScale - 0.85f) * 4.5f + downhillDb + loadBoostDb
            + stepImpactDb + lrBiasDb + fastTimeSoftenDb + randomDb;

        float pitchBase = 1.0f - (float)(Math.Min(readout.PackKg, 25.0) * 0.0032)
            - (readout.LiveGradePct > 4.0 ? 0.025f : 0.0f);
        float pitch = pitchBase + lrBiasPitch + (float)(NextGaussian() * 0.038);

        // Per-step spectral variation (duller heel thud vs crisper forefoot roll)
        float tBright = (float)Math.Clamp(0.5 + NextGaussian() * 0.28 + (downhillDb * 0.06), 0.0, 1.0);
        float cutoffHz = Mathf.Lerp(profile.MinCutoffHz, profile.MaxCutoffHz, tBright);

        AudioStreamPlayer player = _leftFoot ? _stepPlayerL : _stepPlayerR;
        AudioEffectLowPassFilter lpf = _leftFoot ? _lpfLeft : _lpfRight;
        if (lpf is not null) lpf.CutoffHz = cutoffHz;

        player.Stream = bank[idx];
        player.VolumeDb = Math.Clamp(db, -30.0f, -2.5f);
        player.PitchScale = Math.Clamp(pitch, 0.84f, 1.16f);
        player.Play();

        // Schedule staggered micro-detail layer (15–55 ms after heel strike) for organic non-uniformity.
        ScheduleMicroDetail(surface, weather, db, fastTimeSoftenDb);

        // Occasional subtle pack / heavy shell cloth shift on loaded or winter-clad steps.
        bool heavyGear = readout.PackKg >= 10.0 || readout.Carrying || readout.ClothingDryClo >= 2.0;
        if (heavyGear && _clothClip is not null && !_gearPlayer.Playing && _rng.NextDouble() < 0.22)
        {
            _gearPlayer.Stream = _clothClip;
            _gearPlayer.VolumeDb = Math.Clamp(-25.0f + loadBoostDb * 0.7f + fastTimeSoftenDb, -34.0f, -18.0f);
            _gearPlayer.PitchScale = 0.86f + (float)(_rng.NextDouble() * 0.22);
            _gearPlayer.Play();
        }
    }

    private double SampleNextStepMeters(WorldReadout readout, string surface, out float nextImpactBoostDb)
    {
        nextImpactBoostDb = 0.0f;
        if (!GaitProfiles.TryGetValue(surface, out SurfaceGaitProfile profile))
            profile = GaitProfiles["dirt"];

        double meanM = profile.MeanStepMeters;
        double cv = profile.BaseCv;
        double obstacleProb = profile.ObstaclePairProb;

        // Grade effects: steep downhill increases reactive braking variability & shortens steps;
        // steep uphill shortens climbing stride and adds moderate effort variability.
        double grade = readout.LiveGradePct;
        if (grade < -3.0)
        {
            double drop = -grade - 3.0;
            cv += Math.Min(0.08, drop * 0.008);
            meanM *= 1.0 - Math.Min(0.14, drop * 0.012);
            obstacleProb += Math.Min(0.10, drop * 0.010);
        }
        else if (grade > 4.0)
        {
            double climb = grade - 4.0;
            cv += Math.Min(0.05, climb * 0.004);
            meanM *= 1.0 - Math.Min(0.12, climb * 0.010);
        }

        // Fatigue & heavy load erode rhythmic regularity (higher CV).
        if (readout.LegsStrengthPct < 65.0)
            cv += Math.Min(0.05, (65.0 - readout.LegsStrengthPct) * 0.0012);
        if (readout.PackKg >= 16.0)
            cv += 0.02;

        // 1/f slow cadence drift (Hausdorff 1995/2005)
        double pinkDrift = 1.0 + SamplePinkDrift() * 0.032;

        // Foothold adjustment pairs (Matthis et al. 2018: 2–3 step visual lookahead around rocks/roots/puddles)
        double obstacleScale = 1.0;
        if (Math.Abs(_pendingCompScale - 1.0) > 0.001)
        {
            obstacleScale = _pendingCompScale;
            _pendingCompScale = 1.0;
        }
        else if (obstacleProb > 0.0 && _rng.NextDouble() < obstacleProb)
        {
            if (_rng.NextDouble() < 0.55)
            {
                // Quick shorter placement step to clear an obstacle, followed by a slightly longer step.
                obstacleScale = 0.62 + _rng.NextDouble() * 0.14;
                _pendingCompScale = 1.12 + _rng.NextDouble() * 0.12;
                nextImpactBoostDb = -0.8f;
            }
            else
            {
                // Brief reach/hesitation stepping over a rock/puddle, followed by a firmer stabilizing plant.
                obstacleScale = 1.20 + _rng.NextDouble() * 0.14;
                _pendingCompScale = 0.78 + _rng.NextDouble() * 0.10;
                nextImpactBoostDb = 1.4f;
            }
        }

        double gaussNoise = 1.0 + Math.Clamp(NextGaussian() * cv, -0.32, 0.36);
        double stepM = meanM * pinkDrift * obstacleScale * gaussNoise;
        return Math.Clamp(stepM, 0.34, 1.15);
    }

    private void ScheduleMicroDetail(string surface, WeatherState weather, float primaryDb, float fastSoftenDb)
    {
        bool wetWeather = weather.Kind == WeatherKind.Rain || weather.Kind == WeatherKind.Storm;
        AudioStream detail = null;
        float relDb = -14.0f;

        double r = _rng.NextDouble();
        switch (surface)
        {
            case "grass":
                if (wetWeather && r < 0.36) { detail = PickAny(_splashClips); relDb = -13.0f; }
                else if (r < 0.32) { detail = PickBankClip("dirt"); relDb = -13.5f; }
                else if (r < 0.54) { detail = PickAny(_leafClips); relDb = -15.0f; }
                break;
            case "dirt":
                if (wetWeather && r < 0.36) { detail = PickAny(_splashClips); relDb = -12.5f; }
                else if (r < 0.28) { detail = PickBankClip("gravel"); relDb = -14.5f; }
                else if (r < 0.44) { detail = PickAny(_leafClips); relDb = -16.0f; }
                break;
            case "rock":
                if (r < 0.38) { detail = PickBankClip("gravel"); relDb = -13.0f; }
                else if (r < 0.58) { detail = PickBankClip("dirt"); relDb = -14.5f; }
                break;
            case "gravel":
                if (r < 0.26) { detail = PickBankClip("rock"); relDb = -13.5f; }
                else if (r < 0.48) { detail = PickBankClip("dirt"); relDb = -14.0f; }
                break;
            case "snow":
                if (r < 0.28) { detail = PickBankClip("sand"); relDb = -14.5f; }
                else if (r < 0.48) { detail = PickBankClip("dirt"); relDb = -15.5f; }
                break;
            case "sand":
                if (r < 0.20) { detail = PickBankClip("gravel"); relDb = -16.0f; }
                else if (r < 0.40) { detail = PickBankClip("dirt"); relDb = -14.5f; }
                break;
            case "mud":
                if (r < 0.55) { detail = PickAny(_splashClips); relDb = -9.5f - (float)(_rng.NextDouble() * 6.0); }
                else if (r < 0.75) { detail = PickBankClip("dirt"); relDb = -13.0f; }
                break;
            case "road":
                if (wetWeather && r < 0.30) { detail = PickAny(_splashClips); relDb = -14.0f; }
                else if (r < 0.12) { detail = PickBankClip("gravel"); relDb = -17.5f; }
                break;
        }

        if (detail is null) return;

        _pendingDetailClip = detail;
        _pendingDetailDelaySec = 0.014 + _rng.NextDouble() * 0.042; // 14–56 ms stagger
        _pendingDetailDb = Math.Clamp(primaryDb + relDb + fastSoftenDb * 0.3f + (float)(_rng.NextDouble() * 3.0 - 1.5), -36.0f, -9.0f);
        _pendingDetailPitch = 0.88f + (float)(_rng.NextDouble() * 0.24);
    }

    private AudioStream PickBankClip(string surface)
    {
        if (!_stepBanks.TryGetValue(surface, out AudioStream[] bank) || bank.Length == 0)
            return null;
        return bank[_rng.Next(bank.Length)];
    }

    private AudioStream PickAny(AudioStream[] clips)
        => clips.Length == 0 ? null : clips[_rng.Next(clips.Length)];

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

    private void UpdateBreathingAndHeart(WorldReadout readout, bool paused, float pauseCutDb, double deltaSec)
    {
        double breathBpm = readout.BreathingRateBpm;
        if (!paused && !readout.IsSleeping && breathBpm >= 18.5)
        {
            _breathTimerSec -= deltaSec;
            if (_breathTimerSec <= 0.0)
            {
                double periodSec = 60.0 / Math.Clamp(breathBpm, 18.0, 46.0);
                _breathTimerSec = periodSec * (0.92 + _rng.NextDouble() * 0.16);

                bool heavy = breathBpm >= 30.0 || readout.HeartRateBpm >= 152.0;
                AudioStream[] bank = heavy ? _breathHeavy : _breathSteady;
                if (bank.Length > 0)
                {
                    int idx = PickDifferentIndex(bank.Length, _lastBreathIdx);
                    _lastBreathIdx = idx;
                    float intensity = (float)Math.Clamp((breathBpm - 18.0) / 26.0, 0.0, 1.0);
                    float db = Mathf.Lerp(-26.0f, -9.5f, intensity) + (float)(_rng.NextDouble() * 1.5 - 0.75);
                    float pitch = (heavy ? 1.02f : 0.98f) + (float)(_rng.NextDouble() * 0.08 - 0.04);
                    _breathPlayer.Stream = bank[idx];
                    _breathPlayer.VolumeDb = db;
                    _breathPlayer.PitchScale = pitch;
                    _breathPlayer.Play();
                }
            }
        }
        else
        {
            _breathTimerSec = Math.Min(_breathTimerSec, 0.8);
        }

        // Subtle heartbeat under severe cardiac strain or tunnel vision.
        float hrStress = (float)Math.Clamp((readout.HeartRateBpm - 155.0) / 30.0, 0.0, 1.0);
        float tunnelStress = (float)Math.Clamp((readout.TunnelVisionFrac - 0.20) / 0.60, 0.0, 1.0);
        float heartGain = MathF.Max(hrStress, tunnelStress);
        _heartbeat.PitchScale = (float)Math.Clamp(readout.HeartRateBpm / 82.0, 0.85, 1.85);
        SetLoopLevel(_heartbeat, LinearToTargetDb(heartGain, -13.0f) + pauseCutDb, deltaSec);
    }

    private void UpdateWildlife(WorldReadout readout, WeatherState weather, string surface,
        float alpineFrac, float posWater, bool moving, bool paused, float pauseCutDb, double deltaSec)
    {
        double hour = readout.HourOfDay;
        double tempC = readout.AmbientTempC;
        // Fauna go quiet in strong local wind even when the weather kind reads as clear or breezy (e.g. a windy ridge).
        bool calmWeather = (weather.Kind == WeatherKind.Clear || weather.Kind == WeatherKind.Wind)
            && readout.WindSpeedMps < 8.0;
        bool mildWeather = calmWeather || weather.Kind == WeatherKind.Snow;
        bool isWoodland = surface == "grass" || surface == "dirt";
        bool isValleyWet = surface == "sand" || surface == "mud";

        float windMask = (float)Math.Clamp(1.0 - readout.WindSpeedMps / 11.0, 0.15, 1.0);
        float lowlandFrac = 1.0f - alpineFrac * 0.85f;

        // 4-phase diurnal curve: dawn chorus -> midday lull -> dusk transition -> night
        float dawnWeight = SmoothWindow(hour, 4.75, 5.75, 8.0, 9.5);
        float dayWeight = SmoothWindow(hour, 6.25, 7.75, 18.0, 19.75);
        float middayLull = SmoothWindow(hour, 10.75, 12.25, 15.25, 16.75);
        float duskWeight = SmoothWindow(hour, 17.5, 18.75, 20.25, 21.5);
        float nightWeight = 1.0f - SmoothWindow(hour, 5.0, 6.5, 19.25, 20.75);
        float frogNightWeight = SmoothWindowWrap(hour, 18.5, 20.0, 3.5, 5.0);

        float tempBirds = tempC >= -3.0 ? 1.0f : tempC >= -8.0 ? 0.30f : 0.0f;
        float tempWarmInsects = (float)Math.Clamp((tempC - 16.0) / 6.0, 0.0, 1.0);
        float tempFrogs = (float)Math.Clamp((tempC - 6.5) / 4.5, 0.0, 1.0);
        float tempCrickets = (float)Math.Clamp((tempC - 5.5) / 4.0, 0.0, 1.0);

        float dawnGain = calmWeather ? dawnWeight * windMask * tempBirds * lowlandFrac : 0.0f;
        float dayBirdsGain = calmWeather ? dayWeight * (1.0f - 0.45f * middayLull) * windMask * tempBirds * lowlandFrac : 0.0f;
        float insectsGain = calmWeather ? SmoothWindow(hour, 9.75, 11.25, 16.0, 17.5) * tempWarmInsects * windMask * (1.0f - alpineFrac) : 0.0f;
        float frogHabitat = isValleyWet ? 1.0f : surface == "grass" ? 0.65f : MathF.Max(posWater * 0.85f, 0.20f * lowlandFrac);
        float frogsGain = calmWeather ? frogNightWeight * tempFrogs * windMask * frogHabitat * (1.0f - alpineFrac) : 0.0f;
        float cricketsGain = calmWeather ? nightWeight * tempCrickets * windMask * lowlandFrac : 0.0f;

        SetLoopLevel(_dawnChorusBed, LinearToTargetDb(dawnGain, -19.0f) + pauseCutDb, deltaSec);
        SetLoopLevel(_birdsBed, LinearToTargetDb(dayBirdsGain, -22.0f) + pauseCutDb, deltaSec);
        SetLoopLevel(_insectsDayBed, LinearToTargetDb(insectsGain, -26.0f) + pauseCutDb, deltaSec);
        SetLoopLevel(_frogsDuskBed, LinearToTargetDb(frogsGain, -22.5f) + pauseCutDb, deltaSec);
        SetLoopLevel(_cricketsBed, LinearToTargetDb(cricketsGain, -22.5f) + pauseCutDb, deltaSec);

        if (paused) return;

        // Independent wind-creak timer: tall timber groans in strong wind below the alpine treeline
        if (readout.WindSpeedMps >= 5.2 && alpineFrac < 0.72f && _treeCreakClips.Length > 0)
        {
            _creakTimerSec -= deltaSec;
            if (_creakTimerSec <= 0.0)
            {
                double windFactor = Math.Clamp((readout.WindSpeedMps - 5.0) / 8.0, 0.0, 1.0);
                _creakTimerSec = (14.0 - 5.0 * windFactor) + _rng.NextDouble() * (14.0 - 4.0 * windFactor);
                float dist = (float)_rng.NextDouble();
                float db = Mathf.Lerp(-13.5f, -20.5f, dist);
                PlaySpatialOneShot(_envCreakPlayer, _envCreakLpf, _envCreakPan,
                    PickAny(_treeCreakClips), db, 0.88f, 1.08f, dist);
            }
        }

        // Occasional startled wings flushing from brush while walking in woodland grass/dirt
        if (moving && isWoodland && dayWeight > 0.30f && calmWeather && _wingsClip is not null)
        {
            _flushWingsTimerSec -= deltaSec;
            if (_flushWingsTimerSec <= 0.0 && !_wildlifeCallPlayer.Playing)
            {
                _flushWingsTimerSec = 32.0 + _rng.NextDouble() * 44.0;
                float dist = 0.15f + (float)(_rng.NextDouble() * 0.45);
                float db = Mathf.Lerp(-15.5f, -21.5f, dist);
                PlaySpatialOneShot(_wildlifeCallPlayer, _envOneShotLpf, _envOneShotPan,
                    _wingsClip, db, 0.92f, 1.08f, dist);
                return;
            }
        }

        if (!mildWeather) return;

        _wildlifeTimerSec -= deltaSec;
        if (_wildlifeTimerSec > 0.0 || _wildlifeCallPlayer.Playing) return;

        // 1. High alpine rock/snow or frigid daytime: songbirds absent, distant ravens & occasional hawk
        if (dayWeight > 0.30f && (alpineFrac >= 0.55f || tempC < -2.0))
        {
            AudioStream call = (_ravenCall is not null && (_rng.NextDouble() < 0.80 || !calmWeather))
                ? _ravenCall
                : (_dayBirdCalls.Length > 0 ? _dayBirdCalls[_dayBirdCalls.Length - 1] : _ravenCall);
            DispatchWildlifeCall(18.0, 22.0, call, 0.35f, 0.60f, -16.5f, -23.5f, 0.93f, 1.06f);
            return;
        }

        // 2. Dawn (05:00–09:00): liveliest mix — songbirds, distant elk bugle, grouse drumming, squirrel, raven
        if (dawnWeight > 0.35f && calmWeather)
        {
            double r = _rng.NextDouble();
            AudioStream call = r < 0.46 ? PickAny(_dayBirdCalls)
                : r < 0.64 ? _elkCall
                : r < 0.78 && isWoodland ? _grouseCall
                : r < 0.90 && isWoodland ? _squirrelCall
                : _ravenCall;
            bool farCall = call == _elkCall || call == _ravenCall;
            DispatchWildlifeCall(10.0, 11.0, call, farCall ? 0.45f : 0.20f, farCall ? 0.50f : 0.65f, -16.5f, -23.5f, 0.94f, 1.06f);
            return;
        }

        // 3. Dusk (17:30–21:00): elk bugles, ravens settling, early coyotes, first owl
        if (duskWeight > 0.35f)
        {
            double r = _rng.NextDouble();
            AudioStream call = r < 0.32 ? _elkCall
                : r < 0.56 ? _ravenCall
                : r < 0.78 ? _coyoteCall
                : _owlCall;
            DispatchWildlifeCall(14.0, 14.0, call, 0.45f, 0.50f, -17.0f, -24.0f, 0.93f, 1.05f);
            return;
        }

        // 4. Midday woodland (09:00–17:30): sparser birds, pine red squirrels, occasional grouse/raven
        if (dayWeight > 0.35f && calmWeather)
        {
            double r = _rng.NextDouble();
            AudioStream call = r < 0.45 ? PickAny(_dayBirdCalls)
                : r < 0.72 && isWoodland ? _squirrelCall
                : r < 0.85 && isWoodland ? _grouseCall
                : _ravenCall;
            DispatchWildlifeCall(16.0, 16.0, call, 0.25f, 0.65f, -17.5f, -24.0f, 0.94f, 1.06f);
            return;
        }

        // 5. Night (warm & cold): owls, distant coyotes, and haunting wolf pack howls on cold/clear nights
        if (nightWeight > 0.40f)
        {
            bool coldNight = tempC < 6.0;
            double r = _rng.NextDouble();
            AudioStream call = coldNight
                ? (r < 0.42 ? _wolfCall : r < 0.76 ? _owlCall : _coyoteCall)
                : (r < 0.48 ? _owlCall : r < 0.82 ? _coyoteCall : _wolfCall);
            bool farCall = call == _wolfCall || call == _coyoteCall;
            DispatchWildlifeCall(
                coldNight ? 24.0 : 19.0, coldNight ? 24.0 : 20.0,
                call, farCall ? 0.55f : 0.30f, farCall ? 0.42f : 0.55f,
                -17.0f, -24.5f, 0.92f, 1.04f);
            return;
        }

        _wildlifeTimerSec = 10.0;
    }

    private void DispatchWildlifeCall(
        double baseDelaySec, double jitterDelaySec, AudioStream call,
        float minDist, float distSpan, float nearDb, float farDb, float minPitch, float maxPitch)
    {
        _wildlifeTimerSec = baseDelaySec + _rng.NextDouble() * jitterDelaySec;
        float dist = minDist + (float)(_rng.NextDouble() * distSpan);
        PlaySpatialOneShot(_wildlifeCallPlayer, _envOneShotLpf, _envOneShotPan,
            call, Mathf.Lerp(nearDb, farDb, dist), minPitch, maxPitch, dist);
    }

    private static string NormalizeSurface(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "dirt";
        foreach (string candidate in StepSurfaces)
        {
            if (raw.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }
        return "dirt";
    }

    private void PlaySpatialOneShot(AudioStreamPlayer player, AudioEffectLowPassFilter lpf,
        AudioEffectPanner panner, AudioStream clip, float db, float minPitch, float maxPitch, float dist01)
    {
        if (clip is null) return;
        float clampedDist = Math.Clamp(dist01, 0.0f, 1.0f);
        if (lpf is not null)
            lpf.CutoffHz = Mathf.Lerp(11200f, 3400f, clampedDist);
        if (panner is not null)
        {
            // Keep stereo placement off dead-center so wilderness calls feel out in the landscape
            float mag = 0.22f + (float)(_rng.NextDouble() * 0.46);
            panner.Pan = _rng.Next(2) == 0 ? -mag : mag;
        }
        PlayOneShot(player, clip, db, minPitch, maxPitch);
    }

    private void SetupStepBuses()
    {
        (_lpfLeft, _) = EnsureFxBus("FootstepL", -0.06f, 8500f);
        (_lpfRight, _) = EnsureFxBus("FootstepR", 0.06f, 8500f);
        (_envOneShotLpf, _envOneShotPan) = EnsureFxBus("EnvOneShot", 0.0f, 9000f);
        (_envCreakLpf, _envCreakPan) = EnsureFxBus("EnvCreak", 0.0f, 7500f);
        (_thunderLpf, _thunderPan) = EnsureFxBus("Thunder", 0.0f, 4500f);
    }

    private void PlayPhysicalThunder(in PendingThunderEvent ev)
    {
        // Bass et al. (1995) atmospheric absorption: close bolts carry sharp high-frequency N-wave crack,
        // distant bolts roll off above ~380-1200 Hz into a deep valley rumble.
        if (_thunderLpf is not null)
        {
            float cutoff = 340.0f + 9200.0f * MathF.Exp(-ev.DistanceMeters / 650.0f);
            _thunderLpf.CutoffHz = Math.Clamp(cutoff, 340.0f, 9600.0f);
        }
        if (_thunderPan is not null)
            _thunderPan.Pan = ev.StereoPan;

        float currentScale = Math.Clamp(0.78f + 0.0065f * ev.PeakCurrentKa, 0.80f, 1.35f);
        float linearGain = Math.Clamp(ev.GainFrac * currentScale, 0.04f, 1.0f);
        bool isCloseCrack = ev.DistanceMeters < 520.0f;
        float tDb = LinearToTargetDb(linearGain, isCloseCrack ? -0.5f : -1.5f);

        AudioStream clip = isCloseCrack
            ? _proceduralCloseThunder
            : _proceduralDistantThunder;
        if (clip is null)
            throw new InvalidOperationException("Procedural thunder clip was not initialized.");

        AudioStreamPlayer voice = _thunderVoiceToggle ? _thunderPlayer2 : _thunderPlayer;
        _thunderVoiceToggle = !_thunderVoiceToggle;
        float pitchBase = isCloseCrack ? 0.94f : 0.84f;
        PlayOneShot(voice, clip, tDb, pitchBase, pitchBase + 0.14f);

        if (ev.HitTree && ev.DistanceMeters < 220.0f && _proceduralTimberCrack is not null)
        {
            if (_envCreakPan is not null)
                _envCreakPan.Pan = ev.StereoPan;
            if (_envCreakLpf is not null)
                _envCreakLpf.CutoffHz = Math.Clamp(1600.0f + 7800.0f * MathF.Exp(-ev.DistanceMeters / 160.0f), 1600.0f, 9400.0f);
            float crackGain = Math.Clamp(1.0f - ev.DistanceMeters / 230.0f, 0.10f, 1.0f);
            PlayOneShot(_envCreakPlayer, _proceduralTimberCrack, LinearToTargetDb(crackGain, -3.5f), 0.92f, 1.08f);
        }
    }

    private static AudioStreamWav BuildProceduralThunderClip(bool closeCrack)
    {
        const int sampleRate = 22050;
        float durationSec = closeCrack ? 4.4f : 5.4f;
        int samples = (int)(sampleRate * durationSec);
        byte[] pcm = new byte[samples * 2];

        ulong rng = closeCrack ? 0x7468756E64657231UL : 0x7468756E64657232UL;
        double lp1 = 0.0;
        double lp2 = 0.0;
        double lpSub = 0.0;
        double dt = 1.0 / sampleRate;

        for (int i = 0; i < samples; i++)
        {
            double t = i * dt;
            rng += 0x9E3779B97F4A7C15UL;
            ulong z = rng;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            double white = ((z ^ (z >> 31)) >> 11) * (2.0 / (1UL << 53)) - 1.0;

            // Low-pass filtered rumble layers (Bass et al. 1995 thunder spectrum ~35-180 Hz peak).
            lp1 += 0.050 * (white - lp1);
            lp2 += 0.015 * (lp1 - lp2);
            lpSub += 0.0052 * (lp2 - lpSub);

            // Multi-ridge mountain valley echo modulation swells.
            double echo = 0.68
                + 0.30 * Math.Sin(t * 2.7 + 0.4) * Math.Exp(-t * 0.38)
                + 0.24 * Math.Sin(t * 5.9 + 1.7) * Math.Exp(-t * 0.65)
                + 0.16 * Math.Sin(t * 1.45 - 0.6) * Math.Exp(-t * 0.28);

            double sig;
            if (closeCrack)
            {
                // Sharp N-wave shock crack (0..130 ms) + tearing leader rip + booming sub-bass canyon roll.
                double crackEnv = Math.Exp(-t * 21.0) * (1.0 - Math.Exp(-t * 520.0));
                double ripEnv = Math.Exp(-Math.Pow((t - 0.16) / 0.11, 2.0)) * 0.55;
                double rollEnv = (1.0 - Math.Exp(-t * 16.0)) * Math.Exp(-t * 0.72);
                sig = white * (crackEnv * 1.15 + ripEnv * 0.35)
                    + (lp1 * 0.75 + lp2 * 1.60 + lpSub * 2.10) * rollEnv * echo;
            }
            else
            {
                double swellEnv = (1.0 - Math.Exp(-t * 2.2)) * Math.Exp(-t * 0.52);
                sig = (lp1 * 0.28 + lp2 * 1.45 + lpSub * 2.45) * swellEnv * echo;
            }

            // Soft limiter + 16-bit signed PCM pack (zero hard clipping).
            double clamped = Math.Tanh(sig * 1.40) * 0.92;
            short s16 = (short)Math.Clamp((int)(clamped * 32767.0), -32767, 32767);
            pcm[i * 2] = (byte)(s16 & 0xFF);
            pcm[i * 2 + 1] = (byte)((s16 >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Data = pcm,
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = sampleRate,
            Stereo = false,
            LoopMode = AudioStreamWav.LoopModeEnum.Disabled,
        };
    }

    private static AudioStreamWav BuildProceduralTimberCrackClip()
    {
        const int sampleRate = 22050;
        const float durationSec = 1.65f;
        int samples = (int)(sampleRate * durationSec);
        byte[] pcm = new byte[samples * 2];

        ulong rng = 0x54494D4245523131UL;
        double bp = 0.0;
        double lp = 0.0;
        double dt = 1.0 / sampleRate;

        for (int i = 0; i < samples; i++)
        {
            double t = i * dt;
            rng += 0x9E3779B97F4A7C15UL;
            ulong z = rng;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            double white = ((z ^ (z >> 31)) >> 11) * (2.0 / (1UL << 53)) - 1.0;

            bp += 0.22 * (white - bp);
            lp += 0.025 * (white - lp);

            // Rapid splintering fiber snaps (0..0.45 s) followed by heavy trunk fall thump (~1.05 s).
            double snap1 = Math.Exp(-t * 38.0);
            double snap2 = Math.Exp(-Math.Pow((t - 0.14) / 0.032, 2.0)) * 0.85;
            double snap3 = Math.Exp(-Math.Pow((t - 0.28) / 0.045, 2.0)) * 0.65;
            double fiber = (white * 0.55 + bp * 0.90) * (snap1 + snap2 + snap3);
            double thump = lp * 2.2 * Math.Exp(-Math.Pow((t - 1.05) / 0.16, 2.0));
            double sig = Math.Tanh((fiber + thump) * 1.35) * 0.90;

            short s16 = (short)Math.Clamp((int)(sig * 32767.0), -32767, 32767);
            pcm[i * 2] = (byte)(s16 & 0xFF);
            pcm[i * 2 + 1] = (byte)((s16 >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Data = pcm,
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = sampleRate,
            Stereo = false,
            LoopMode = AudioStreamWav.LoopModeEnum.Disabled,
        };
    }

    private static (AudioEffectLowPassFilter Lpf, AudioEffectPanner Panner) EnsureFxBus(
        string busName, float pan, float cutoffHz)
    {
        int idx = AudioServer.GetBusIndex(busName);
        if (idx < 0)
        {
            idx = AudioServer.BusCount;
            AudioServer.AddBus(idx);
            AudioServer.SetBusName(idx, busName);
            AudioServer.SetBusSend(idx, "Master");

            var lpf = new AudioEffectLowPassFilter { CutoffHz = cutoffHz, Resonance = 0.5f };
            var panner = new AudioEffectPanner { Pan = pan };
            AudioServer.AddBusEffect(idx, lpf);
            AudioServer.AddBusEffect(idx, panner);
            return (lpf, panner);
        }
        AudioEffectLowPassFilter existingLpf = null;
        AudioEffectPanner existingPan = null;
        for (int e = 0; e < AudioServer.GetBusEffectCount(idx); e++)
        {
            AudioEffect fx = AudioServer.GetBusEffect(idx, e);
            if (fx is AudioEffectLowPassFilter f) existingLpf = f;
            else if (fx is AudioEffectPanner p) existingPan = p;
        }
        return (existingLpf, existingPan);
    }

    private static readonly string[] StepSurfaces =
        { "grass", "dirt", "rock", "snow", "gravel", "road", "sand", "mud" };

    private static readonly string[] DayBirdCallAssets =
        { "wildlife/wren.ogg", "wildlife/lark.ogg", "wildlife/hawk.ogg" };

    private void LoadAssets()
    {
        foreach (string surf in StepSurfaces)
            _stepBanks[surf] = LoadSeries($"steps/{surf}", 16, stopOnMissing: true);

        _jumpClips = LoadSeries("steps/jump", 8, stopOnMissing: true);
        _breathSteady = LoadSeries("breath/steady", 4, stopOnMissing: false);
        _breathHeavy = LoadSeries("breath/heavy", 4, stopOnMissing: false);
        _splashClips = LoadSeries("foley/splash", 8, stopOnMissing: true);
        _leafClips = LoadSeries("foley/leaf", 4, stopOnMissing: true);
        _treeCreakClips = LoadSeries("ambience/tree_creak", 4, stopOnMissing: true);

        var dayCalls = new List<AudioStream>();
        foreach (string name in DayBirdCallAssets)
        {
            AudioStream s = LoadOgg(name, loop: false);
            if (s is not null) dayCalls.Add(s);
        }
        _dayBirdCalls = dayCalls.ToArray();

        _owlCall = LoadOgg("wildlife/owl.ogg", loop: false);
        _ravenCall = LoadOgg("wildlife/raven.ogg", loop: false);
        _squirrelCall = LoadOgg("wildlife/squirrel.ogg", loop: false);
        _elkCall = LoadOgg("wildlife/elk.ogg", loop: false);
        _wolfCall = LoadOgg("wildlife/wolf.ogg", loop: false);
        _coyoteCall = LoadOgg("wildlife/coyote.ogg", loop: false);
        _grouseCall = LoadOgg("wildlife/grouse.ogg", loop: false);
        _wingsClip = LoadOgg("wildlife/wings.ogg", loop: false);
        _proceduralCloseThunder = BuildProceduralThunderClip(closeCrack: true);
        _proceduralDistantThunder = BuildProceduralThunderClip(closeCrack: false);
        _proceduralTimberCrack = BuildProceduralTimberCrackClip();
        _drinkClip = LoadOgg("foley/drink.ogg", loop: false);
        _eatClip = LoadOgg("foley/eat.ogg", loop: false);
        _clothClip = LoadOgg("foley/cloth.ogg", loop: false);
    }

    private void BuildPlayers()
    {
        _windLight = MakeLoopPlayer("ambience/wind_light.ogg");
        _windRidge = MakeLoopPlayer("ambience/wind_ridge.ogg");
        _windStorm = MakeLoopPlayer("ambience/wind_storm.ogg");
        _rainOut = MakeLoopPlayer("ambience/rain_out.ogg");
        _streamValley = MakeLoopPlayer("ambience/stream_valley.ogg");
        _dawnChorusBed = MakeLoopPlayer("wildlife/dawn_chorus.ogg");
        _birdsBed = MakeLoopPlayer("wildlife/birds_day.ogg");
        _insectsDayBed = MakeLoopPlayer("wildlife/insects_day.ogg");
        _frogsDuskBed = MakeLoopPlayer("wildlife/frogs_dusk.ogg");
        _cricketsBed = MakeLoopPlayer("wildlife/crickets_night.ogg");
        _heartbeat = MakeLoopPlayer("breath/heartbeat.ogg");

        _stepPlayerL = MakeOneShotPlayer("FootstepL");
        _stepPlayerR = MakeOneShotPlayer("FootstepR");
        _detailPlayer = MakeOneShotPlayer("Master");
        _gearPlayer = MakeOneShotPlayer("Master");
        _breathPlayer = MakeOneShotPlayer("Master");
        _wildlifeCallPlayer = MakeOneShotPlayer("EnvOneShot");
        _envCreakPlayer = MakeOneShotPlayer("EnvCreak");
        _thunderPlayer = MakeOneShotPlayer("Thunder");
        _thunderPlayer2 = MakeOneShotPlayer("Thunder");
        _foleyPlayer = MakeOneShotPlayer("Master");
    }

    private AudioStreamPlayer MakeLoopPlayer(string relPath)
    {
        var player = new AudioStreamPlayer { VolumeDb = SilentDb };
        AudioStream stream = LoadOgg(relPath, loop: true);
        if (stream is not null)
            player.Stream = stream;
        AddChild(player);
        return player;
    }

    private AudioStreamPlayer MakeOneShotPlayer(string busName)
    {
        var player = new AudioStreamPlayer { VolumeDb = -10.0f, Bus = busName };
        AddChild(player);
        return player;
    }

    private AudioStream[] LoadSeries(string prefix, int count, bool stopOnMissing)
    {
        var list = new List<AudioStream>(count);
        for (int i = 0; i < count; i++)
        {
            string relPath = $"{prefix}_{i}.ogg";
            if (stopOnMissing && !System.IO.File.Exists(ProjectSettings.GlobalizePath("res://audio/" + relPath)))
                break;
            list.Add(LoadOgg(relPath, loop: false));
        }
        if (list.Count == 0)
            throw new System.IO.FileNotFoundException($"AudioController: no audio clips found for series '{prefix}_*.ogg'.");
        return list.ToArray();
    }

    private AudioStreamOggVorbis LoadOgg(string relPath, bool loop)
    {
        string fullPath = ProjectSettings.GlobalizePath("res://audio/" + relPath);
        if (!System.IO.File.Exists(fullPath))
        {
            MissingAssetCount++;
            throw new System.IO.FileNotFoundException($"AudioController: missing required audio file '{relPath}' ({fullPath}).", fullPath);
        }
        AudioStreamOggVorbis stream = AudioStreamOggVorbis.LoadFromFile(fullPath);
        if (stream is null)
        {
            MissingAssetCount++;
            throw new InvalidOperationException($"AudioController: failed to decode required audio file '{relPath}' ({fullPath}).");
        }
        stream.Loop = loop;
        LoadedAssetCount++;
        return stream;
    }

    private static void SetLoopLevel(AudioStreamPlayer player, float targetDb, double deltaSec)
    {
        if (player.Stream is null) return;
        float clamped = Math.Clamp(targetDb, SilentDb, -1.0f);
        float rate = (float)(1.0 - Math.Exp(-deltaSec / 0.45));
        player.VolumeDb = Mathf.Lerp(player.VolumeDb, clamped, rate);

        if (player.VolumeDb > SilentDb + 2.0f)
        {
            if (!player.Playing) player.Play();
        }
        else if (player.Playing && clamped <= SilentDb + 0.5f)
        {
            player.Stop();
        }
    }

    private void PlayFrom(AudioStreamPlayer player, AudioStream[] clips, float db, float minPitch, float maxPitch)
    {
        if (clips.Length == 0) return;
        PlayOneShot(player, clips[_rng.Next(clips.Length)], db, minPitch, maxPitch);
    }

    private void PlayOneShot(AudioStreamPlayer player, AudioStream clip, float db, float minPitch, float maxPitch)
    {
        if (clip is null) return;
        player.Stream = clip;
        player.VolumeDb = db;
        player.PitchScale = minPitch + (float)(_rng.NextDouble() * (maxPitch - minPitch));
        player.Play();
    }

    private int NextFromShuffleBag(string key, int count)
    {
        if (count <= 1) return 0;
        if (!_stepBags.TryGetValue(key, out List<int> bag))
        {
            bag = new List<int>(count);
            _stepBags[key] = bag;
        }
        if (bag.Count == 0)
        {
            for (int i = 0; i < count; i++) bag.Add(i);
            for (int i = bag.Count - 1; i > 0; i--)
            {
                int j = _rng.Next(i + 1);
                (bag[i], bag[j]) = (bag[j], bag[i]);
            }
            if (_lastStepIndex.TryGetValue(key, out int prev) && bag[bag.Count - 1] == prev)
                (bag[bag.Count - 1], bag[0]) = (bag[0], bag[bag.Count - 1]);
        }
        int next = bag[bag.Count - 1];
        bag.RemoveAt(bag.Count - 1);
        _lastStepIndex[key] = next;
        return next;
    }

    private int PickDifferentIndex(int count, int previous)
    {
        if (count <= 1) return 0;
        int idx = _rng.Next(count);
        if (idx == previous) idx = (idx + 1 + _rng.Next(count - 1)) % count;
        return idx;
    }

    private static float LinearToTargetDb(float linear01, float maxDb)
    {
        if (linear01 <= 0.005f) return SilentDb;
        return maxDb + 20.0f * MathF.Log10(Math.Clamp(linear01, 0.005f, 1.0f));
    }

    private static float SmoothWindow(double hour, double riseStart, double riseEnd,
        double fallStart, double fallEnd)
    {
        if (hour < riseStart || hour >= fallEnd) return 0.0f;
        if (hour < riseEnd) return (float)((hour - riseStart) / (riseEnd - riseStart));
        if (hour <= fallStart) return 1.0f;
        return (float)((fallEnd - hour) / (fallEnd - fallStart));
    }

    private static float SmoothWindowWrap(double hour, double riseStart, double riseEnd,
        double fallStart, double fallEnd)
    {
        double h = hour < fallEnd ? hour + 24.0 : hour;
        return SmoothWindow(h, riseStart, riseEnd, fallStart + 24.0, fallEnd + 24.0);
    }
}
