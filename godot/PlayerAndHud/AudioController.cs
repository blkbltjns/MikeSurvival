using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>
/// Godot audio node owning FX buses, stream players, and field-recorded OGG assets.
/// Delegates procedural thunder/timber synthesis to <see cref="ProceduralAudioSynth"/>,
/// biomechanical footstep cadence to <see cref="FootstepGaitAudio"/>, and diurnal
/// wildlife scheduling to <see cref="WildlifeSoundscape"/>.
/// </summary>
public sealed partial class AudioController : Node
{
    private const float SilentDb = -72.0f;

    private static readonly string[] StepSurfaces =
        { "grass", "dirt", "rock", "snow", "gravel", "road", "sand", "mud" };

    private static readonly string[] SongbirdCallAssets =
        { "wildlife/wren.ogg", "wildlife/lark.ogg" };

    private readonly Random _rng = new();
    private readonly FootstepGaitAudio _gait;
    private readonly WildlifeSoundscape _wildlife;
    private readonly Dictionary<string, AudioStream[]> _stepBanks = new();

    private AudioStream[] _jumpClips = Array.Empty<AudioStream>();
    private AudioStream[] _breathSteady = Array.Empty<AudioStream>();
    private AudioStream[] _breathHeavy = Array.Empty<AudioStream>();
    private AudioStream[] _songbirdCalls = Array.Empty<AudioStream>();
    private AudioStream[] _splashClips = Array.Empty<AudioStream>();
    private AudioStream[] _leafClips = Array.Empty<AudioStream>();
    private AudioStream[] _treeCreakClips = Array.Empty<AudioStream>();

    private AudioStream? _hawkCall;
    private AudioStream? _owlCall;
    private AudioStream? _ravenCall;
    private AudioStream? _squirrelCall;
    private AudioStream? _elkCall;
    private AudioStream? _wolfCall;
    private AudioStream? _coyoteCall;
    private AudioStream? _grouseCall;
    private AudioStream? _wingsClip;
    private AudioStreamWav? _proceduralCloseThunder;
    private AudioStreamWav? _proceduralDistantThunder;
    private AudioStreamWav? _proceduralTimberCrack;
    private AudioStream? _drinkClip;
    private AudioStream? _eatClip;
    private AudioStream? _clothClip;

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

    private AudioStreamPlayer _stepPlayerLeft = null!;
    private AudioStreamPlayer _stepPlayerRight = null!;
    private AudioEffectLowPassFilter? _lowPassLeft;
    private AudioEffectLowPassFilter? _lowPassRight;
    private AudioEffectLowPassFilter? _envOneShotLowPass;
    private AudioEffectPanner? _envOneShotPan;
    private AudioEffectLowPassFilter? _envCreakLowPass;
    private AudioEffectPanner? _envCreakPan;
    private AudioEffectLowPassFilter? _thunderLowPassA;
    private AudioEffectPanner? _thunderPanA;
    private AudioEffectLowPassFilter? _thunderLowPassB;
    private AudioEffectPanner? _thunderPanB;
    private AudioEffectLowPassFilter? _timberCrackLowPass;
    private AudioEffectPanner? _timberCrackPan;

    private AudioStreamPlayer _detailPlayer = null!;
    private AudioStreamPlayer _gearPlayer = null!;
    private AudioStreamPlayer _breathPlayer = null!;
    private AudioStreamPlayer _wildlifeCallPlayer = null!;
    private AudioStreamPlayer _envCreakPlayer = null!;
    private AudioStreamPlayer _timberCrackPlayer = null!;
    private AudioStreamPlayer _thunderPlayerA = null!;
    private AudioStreamPlayer _thunderPlayerB = null!;
    private AudioStreamPlayer _foleyPlayer = null!;
    private bool _thunderVoiceToggle;

    private struct PendingThunderEvent
    {
        public double DelaySeconds;
        public float GainFrac;
        public float DistanceMeters;
        public float StereoPan;
        public float PeakCurrentKiloAmps;
        public bool HitTree;
    }

    private readonly List<PendingThunderEvent> _pendingThunder = new(8);
    private double _breathTimerSeconds = 1.5;
    private int _lastBreathIndex = -1;

    public bool Muted { get; private set; }
    public bool SuppressSurvivorAudio { get; set; }

    public AudioController()
    {
        _gait = new FootstepGaitAudio(_rng);
        _wildlife = new WildlifeSoundscape(_rng);
    }

    public override void _Ready()
    {
        SetupFxBuses();
        LoadAssets();
        BuildPlayers();
    }

    public override void _ExitTree()
    {
        foreach (Node child in GetChildren())
        {
            if (child is AudioStreamPlayer player && IsInstanceValid(player))
            {
                player.Stop();
                player.Stream = null;
            }
        }

        if (_proceduralCloseThunder != null && IsInstanceValid(_proceduralCloseThunder))
            _proceduralCloseThunder.Dispose();
        if (_proceduralDistantThunder != null && IsInstanceValid(_proceduralDistantThunder))
            _proceduralDistantThunder.Dispose();
        if (_proceduralTimberCrack != null && IsInstanceValid(_proceduralTimberCrack))
            _proceduralTimberCrack.Dispose();
        _proceduralCloseThunder = null;
        _proceduralDistantThunder = null;
        _proceduralTimberCrack = null;

        string[] customBuses = { "FootstepL", "FootstepR", "EnvOneShot", "EnvCreak", "TimberCrack", "ThunderA", "ThunderB" };
        for (int i = 0; i < customBuses.Length; i++)
        {
            int idx = AudioServer.GetBusIndex(customBuses[i]);
            if (idx > 0)
                AudioServer.RemoveBus(idx);
        }
    }

    public bool ToggleMute()
    {
        Muted = !Muted;
        int master = AudioServer.GetBusIndex("Master");
        if (master >= 0) AudioServer.SetBusMute(master, Muted);
        return Muted;
    }

    // Play jump centered on Master rather than left-panned/LPF footstep bus.
    public void PlayJump() => PlayFrom(_foleyPlayer, _jumpClips, -6.0f, 0.94f, 1.06f);
    public void PlayDrink() => PlayOneShot(_foleyPlayer, _drinkClip, -9.0f, 0.96f, 1.04f);
    public void PlayEat() => PlayOneShot(_foleyPlayer, _eatClip, -10.0f, 0.94f, 1.08f);
    public void PlayCloth() => PlayOneShot(_foleyPlayer, _clothClip, -11.0f, 0.92f, 1.08f);

    /// <summary>
    /// Schedules acoustic thunder delayed by the Model's speed-of-sound propagation time
    /// and distance-attenuated gain.
    /// </summary>
    public void ScheduleLightningThunder(
        double delaySeconds,
        float gainFrac,
        float distanceMeters,
        float stereoPan,
        float peakCurrentKiloAmps,
        bool hitTree = false)
    {
        if (_pendingThunder.Count >= 12)
            _pendingThunder.RemoveAt(0);
        _pendingThunder.Add(new PendingThunderEvent
        {
            DelaySeconds = Math.Max(0.0, delaySeconds),
            GainFrac = Math.Clamp(gainFrac, 0.01f, 1.0f),
            DistanceMeters = MathF.Max(0.0f, distanceMeters),
            StereoPan = Math.Clamp(stereoPan, -0.85f, 0.85f),
            PeakCurrentKiloAmps = Math.Clamp(peakCurrentKiloAmps, 5.0f, 200.0f),
            HitTree = hitTree,
        });
    }

    public void ClearPendingThunder() => _pendingThunder.Clear();

    public void UpdateAudio(
        WorldReadout readout,
        WeatherState weather,
        float windPhase,
        double timeScale,
        bool paused,
        double deltaSeconds,
        float nearbyStreamGain = 0.0f,
        double precipRateMmPerHour = 0.0,
        double rainFractionFrac = 1.0,
        float localWetnessFrac = 0.0f,
        double groundSnowDepthMeters = 0.0,
        string surfaceOverride = "")
    {
        if (deltaSeconds <= 0.0)
            return;

        string baseSurface = NormalizeSurface(string.IsNullOrEmpty(surfaceOverride) ? readout.SurfaceName : surfaceOverride);
        string footstepSurface = groundSnowDepthMeters >= FootstepGaitAudio.SnowBankDepthThresholdMeters
            ? "snow"
            : baseSurface;
        double liquidRainRateMmPerHour = Math.Max(0.0, precipRateMmPerHour) * Math.Clamp(rainFractionFrac, 0.0, 1.0);

        if (SuppressSurvivorAudio)
        {
            _gait.ResetAfterSuppression(readout.OdometerMeters);
            if (_heartbeat.Playing) _heartbeat.Stop();
            _heartbeat.VolumeDb = SilentDb;
            if (_breathPlayer.Playing) _breathPlayer.Stop();
            if (_stepPlayerLeft.Playing) _stepPlayerLeft.Stop();
            if (_stepPlayerRight.Playing) _stepPlayerRight.Stop();
            if (_detailPlayer.Playing) _detailPlayer.Stop();
            if (_gearPlayer.Playing) _gearPlayer.Stop();
        }
        else if (_gait.TryPollMicroDetail(paused, deltaSeconds, out MicroDetailEvent detail))
        {
            _detailPlayer.Stream = detail.Clip;
            _detailPlayer.VolumeDb = detail.VolumeDb;
            _detailPlayer.PitchScale = detail.PitchScale;
            _detailPlayer.Play();
        }

        float pauseCutDb = paused ? -16.0f : 0.0f;
        bool moving = !SuppressSurvivorAudio && (readout.CreditedSpeedMps * 3.6) > 0.15 && !paused;

        if (!SuppressSurvivorAudio)
        {
            if (_gait.TryStep(
                readout, footstepSurface, moving, timeScale, deltaSeconds,
                liquidRainRateMmPerHour, localWetnessFrac, _stepBanks, _splashClips, _leafClips,
                _clothClip is not null, _gearPlayer.Playing, out FootstepEvent step))
            {
                AudioStreamPlayer player = step.IsLeftFoot ? _stepPlayerLeft : _stepPlayerRight;
                AudioEffectLowPassFilter? lpf = step.IsLeftFoot ? _lowPassLeft : _lowPassRight;
                if (lpf is not null) lpf.CutoffHz = step.CutoffHz;
                player.Stream = step.Clip;
                player.VolumeDb = step.VolumeDb;
                player.PitchScale = step.PitchScale;
                player.Play();

                if (step.PlayClothShift && _clothClip is not null)
                {
                    _gearPlayer.Stream = _clothClip;
                    _gearPlayer.VolumeDb = step.ClothVolumeDb;
                    _gearPlayer.PitchScale = step.ClothPitchScale;
                    _gearPlayer.Play();
                }
            }

            UpdateBreathingAndHeart(readout, paused, pauseCutDb, deltaSeconds);
        }

        // Elevation- and biome-aware wind, ridge swell, storm & valley stream
        bool isAlpineSurface = footstepSurface == "rock" || footstepSurface == "snow";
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

        SetLoopLevel(_windLight, LinearToTargetDb(lightWindGain, -14.5f) + pauseCutDb, deltaSeconds);
        SetLoopLevel(_windRidge, LinearToTargetDb(ridgeWindGain, -12.0f) + pauseCutDb, deltaSeconds);
        SetLoopLevel(_windStorm, LinearToTargetDb(stormWindGain, -9.5f) + pauseCutDb, deltaSeconds);

        float montaneBand = (float)Math.Clamp((2850.0 - readout.ElevationAslMeters) / 400.0, 0.0, 1.0);
        float riparianWaterFactor = MathF.Max(
            Math.Clamp(nearbyStreamGain, 0.0f, 1.0f),
            Math.Clamp(localWetnessFrac, 0.0f, 1.0f) * (0.45f + 0.55f * montaneBand));
        float streamDb = nearbyStreamGain > 0.01f
            ? LinearToTargetDb(Math.Clamp(nearbyStreamGain, 0.0f, 1.0f), -10.5f) + pauseCutDb
            : SilentDb;
        SetLoopLevel(_streamValley, streamDb, deltaSeconds);

        float rainAmt = liquidRainRateMmPerHour > 0.02
            ? (float)Math.Clamp(Math.Pow(liquidRainRateMmPerHour / 12.0, 0.55), 0.08, 1.0)
            : 0.0f;
        SetLoopLevel(_rainOut, LinearToTargetDb(rainAmt, -10.5f) + pauseCutDb, deltaSeconds);

        if (!paused && _pendingThunder.Count > 0)
        {
            for (int i = _pendingThunder.Count - 1; i >= 0; i--)
            {
                PendingThunderEvent ev = _pendingThunder[i];
                ev.DelaySeconds -= deltaSeconds;
                if (ev.DelaySeconds <= 0.0)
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

        WildlifeBedGains beds = _wildlife.ComputeBedGains(readout, weather, footstepSurface, alpineFrac, riparianWaterFactor, precipRateMmPerHour);
        SetLoopLevel(_dawnChorusBed, LinearToTargetDb(beds.DawnChorusGain, -19.0f) + pauseCutDb, deltaSeconds);
        SetLoopLevel(_birdsBed, LinearToTargetDb(beds.DayBirdsGain, -22.0f) + pauseCutDb, deltaSeconds);
        SetLoopLevel(_insectsDayBed, LinearToTargetDb(beds.DayInsectsGain, -26.0f) + pauseCutDb, deltaSeconds);
        SetLoopLevel(_frogsDuskBed, LinearToTargetDb(beds.DuskFrogsGain, -22.5f) + pauseCutDb, deltaSeconds);
        SetLoopLevel(_cricketsBed, LinearToTargetDb(beds.NightCricketsGain, -22.5f) + pauseCutDb, deltaSeconds);

        if (paused)
            return;

        if (_wildlife.TryPollTreeCreak(readout.WindSpeedMps, alpineFrac, _envCreakPlayer.Playing, _treeCreakClips, deltaSeconds, out SpatialAudioCue creakCue))
            PlaySpatialOneShot(_envCreakPlayer, _envCreakLowPass, _envCreakPan, creakCue);

        if (_wildlife.TryPollWildernessCall(
            readout, weather, footstepSurface, alpineFrac, moving, precipRateMmPerHour,
            _wildlifeCallPlayer.Playing, _songbirdCalls, _hawkCall, _owlCall, _ravenCall,
            _squirrelCall, _elkCall, _wolfCall, _coyoteCall, _grouseCall, _wingsClip,
            deltaSeconds, out SpatialAudioCue callCue))
        {
            PlaySpatialOneShot(_wildlifeCallPlayer, _envOneShotLowPass, _envOneShotPan, callCue);
        }
    }

    private void UpdateBreathingAndHeart(WorldReadout readout, bool paused, float pauseCutDb, double deltaSeconds)
    {
        double breathsPerMin = readout.BreathingRateBreathsPerMin;
        if (!paused && !readout.IsSleeping && breathsPerMin >= 18.5)
        {
            _breathTimerSeconds -= deltaSeconds;
            if (_breathTimerSeconds <= 0.0)
            {
                double periodSeconds = 60.0 / Math.Clamp(breathsPerMin, 18.0, 46.0);
                _breathTimerSeconds = periodSeconds * (0.92 + _rng.NextDouble() * 0.16);

                bool heavy = breathsPerMin >= 30.0 || readout.HeartRateBpm >= 152.0;
                AudioStream[] bank = heavy ? _breathHeavy : _breathSteady;
                if (bank.Length > 0)
                {
                    int idx = PickDifferentIndex(bank.Length, _lastBreathIndex);
                    _lastBreathIndex = idx;
                    float intensity = (float)Math.Clamp((breathsPerMin - 18.0) / 26.0, 0.0, 1.0);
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
            _breathTimerSeconds = Math.Min(_breathTimerSeconds, 0.8);
        }

        float hrStress = (float)Math.Clamp((readout.HeartRateBpm - 155.0) / 30.0, 0.0, 1.0);
        float tunnelStress = (float)Math.Clamp((readout.TunnelVisionPct / 100.0 - 0.20) / 0.60, 0.0, 1.0);
        float heartGain = MathF.Max(hrStress, tunnelStress);
        _heartbeat.PitchScale = (float)Math.Clamp(readout.HeartRateBpm / 82.0, 0.85, 1.85);
        SetLoopLevel(_heartbeat, LinearToTargetDb(heartGain, -13.0f) + pauseCutDb, deltaSeconds);
    }

    private void PlayPhysicalThunder(in PendingThunderEvent ev)
    {
        bool useVoiceB = _thunderVoiceToggle;
        _thunderVoiceToggle = !_thunderVoiceToggle;

        // Dedicated ThunderA / ThunderB FX buses keep overlapping thunderclaps independently panned and filtered.
        AudioStreamPlayer voice = useVoiceB ? _thunderPlayerB : _thunderPlayerA;
        AudioEffectLowPassFilter? lpf = useVoiceB ? _thunderLowPassB : _thunderLowPassA;
        AudioEffectPanner? panner = useVoiceB ? _thunderPanB : _thunderPanA;

        if (lpf is not null)
        {
            float cutoff = 340.0f + 9200.0f * MathF.Exp(-ev.DistanceMeters / 650.0f);
            lpf.CutoffHz = Math.Clamp(cutoff, 340.0f, 9600.0f);
        }
        if (panner is not null)
            panner.Pan = ev.StereoPan;

        float currentScale = Math.Clamp(0.78f + 0.0065f * ev.PeakCurrentKiloAmps, 0.80f, 1.35f);
        float linearGain = Math.Clamp(ev.GainFrac * currentScale, 0.04f, 1.0f);
        bool isCloseCrack = ev.DistanceMeters < 520.0f;
        float tDb = LinearToTargetDb(linearGain, isCloseCrack ? -0.5f : -1.5f);

        AudioStream clip = (isCloseCrack ? _proceduralCloseThunder : _proceduralDistantThunder)
            ?? throw new InvalidOperationException("Procedural thunder clip was not initialized.");

        float pitchBase = isCloseCrack ? 0.94f : 0.84f;
        PlayOneShot(voice, clip, tDb, pitchBase, pitchBase + 0.14f);

        if (ev.HitTree && ev.DistanceMeters < 220.0f && _proceduralTimberCrack is not null)
        {
            if (_timberCrackPan is not null)
                _timberCrackPan.Pan = ev.StereoPan;
            if (_timberCrackLowPass is not null)
                _timberCrackLowPass.CutoffHz = Math.Clamp(1600.0f + 7800.0f * MathF.Exp(-ev.DistanceMeters / 160.0f), 1600.0f, 9400.0f);
            float crackGain = Math.Clamp(1.0f - ev.DistanceMeters / 230.0f, 0.10f, 1.0f);
            PlayOneShot(_timberCrackPlayer, _proceduralTimberCrack, LinearToTargetDb(crackGain, -3.5f), 0.92f, 1.08f);
        }
    }

    private void SetupFxBuses()
    {
        (_lowPassLeft, _) = EnsureFxBus("FootstepL", -0.06f, 8500.0f);
        (_lowPassRight, _) = EnsureFxBus("FootstepR", 0.06f, 8500.0f);
        (_envOneShotLowPass, _envOneShotPan) = EnsureFxBus("EnvOneShot", 0.0f, 9000.0f);
        (_envCreakLowPass, _envCreakPan) = EnsureFxBus("EnvCreak", 0.0f, 7500.0f);
        (_timberCrackLowPass, _timberCrackPan) = EnsureFxBus("TimberCrack", 0.0f, 7500.0f);
        (_thunderLowPassA, _thunderPanA) = EnsureFxBus("ThunderA", 0.0f, 4500.0f);
        (_thunderLowPassB, _thunderPanB) = EnsureFxBus("ThunderB", 0.0f, 4500.0f);
    }

    private static (AudioEffectLowPassFilter? LowPass, AudioEffectPanner? Panner) EnsureFxBus(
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

        AudioEffectLowPassFilter? existingLpf = null;
        AudioEffectPanner? existingPan = null;
        for (int e = 0; e < AudioServer.GetBusEffectCount(idx); e++)
        {
            AudioEffect? fx = AudioServer.GetBusEffect(idx, e);
            if (fx is AudioEffectLowPassFilter f) existingLpf = f;
            else if (fx is AudioEffectPanner p) existingPan = p;
        }
        return (existingLpf, existingPan);
    }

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

        var songbirds = new AudioStream[SongbirdCallAssets.Length];
        for (int i = 0; i < SongbirdCallAssets.Length; i++)
            songbirds[i] = LoadOgg(SongbirdCallAssets[i], loop: false);
        _songbirdCalls = songbirds;

        _hawkCall = LoadOgg("wildlife/hawk.ogg", loop: false);
        _owlCall = LoadOgg("wildlife/owl.ogg", loop: false);
        _ravenCall = LoadOgg("wildlife/raven.ogg", loop: false);
        _squirrelCall = LoadOgg("wildlife/squirrel.ogg", loop: false);
        _elkCall = LoadOgg("wildlife/elk.ogg", loop: false);
        _wolfCall = LoadOgg("wildlife/wolf.ogg", loop: false);
        _coyoteCall = LoadOgg("wildlife/coyote.ogg", loop: false);
        _grouseCall = LoadOgg("wildlife/grouse.ogg", loop: false);
        _wingsClip = LoadOgg("wildlife/wings.ogg", loop: false);
        _proceduralCloseThunder = ProceduralAudioSynth.BuildThunderClip(closeCrack: true);
        _proceduralDistantThunder = ProceduralAudioSynth.BuildThunderClip(closeCrack: false);
        _proceduralTimberCrack = ProceduralAudioSynth.BuildTimberCrackClip();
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

        _stepPlayerLeft = MakeOneShotPlayer("FootstepL");
        _stepPlayerRight = MakeOneShotPlayer("FootstepR");
        _detailPlayer = MakeOneShotPlayer("Master");
        _gearPlayer = MakeOneShotPlayer("Master");
        _breathPlayer = MakeOneShotPlayer("Master");
        _wildlifeCallPlayer = MakeOneShotPlayer("EnvOneShot");
        _envCreakPlayer = MakeOneShotPlayer("EnvCreak");
        _timberCrackPlayer = MakeOneShotPlayer("TimberCrack");
        _thunderPlayerA = MakeOneShotPlayer("ThunderA");
        _thunderPlayerB = MakeOneShotPlayer("ThunderB");
        _foleyPlayer = MakeOneShotPlayer("Master");
    }

    private AudioStreamPlayer MakeLoopPlayer(string relPath)
    {
        var player = new AudioStreamPlayer
        {
            VolumeDb = SilentDb,
            Stream = LoadOgg(relPath, loop: true),
        };
        AddChild(player);
        return player;
    }

    private AudioStreamPlayer MakeOneShotPlayer(string busName)
    {
        var player = new AudioStreamPlayer { VolumeDb = -10.0f, Bus = busName };
        AddChild(player);
        return player;
    }

    private static AudioStream[] LoadSeries(string prefix, int count, bool stopOnMissing)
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

    private static AudioStreamOggVorbis LoadOgg(string relPath, bool loop)
    {
        string fullPath = ProjectSettings.GlobalizePath("res://audio/" + relPath);
        if (!System.IO.File.Exists(fullPath))
            throw new System.IO.FileNotFoundException($"AudioController: missing required audio file '{relPath}' ({fullPath}).", fullPath);
        AudioStreamOggVorbis? stream = AudioStreamOggVorbis.LoadFromFile(fullPath);
        if (stream is null)
            throw new InvalidOperationException($"AudioController: failed to decode required audio file '{relPath}' ({fullPath}).");
        stream.Loop = loop;
        return stream;
    }

    private static string NormalizeSurface(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "dirt";
        foreach (string candidate in StepSurfaces)
        {
            if (raw.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }
        return "dirt";
    }

    private void PlaySpatialOneShot(AudioStreamPlayer player, AudioEffectLowPassFilter? lpf,
        AudioEffectPanner? panner, in SpatialAudioCue cue)
    {
        float clampedDist = Math.Clamp(cue.DistanceFrac, 0.0f, 1.0f);
        if (lpf is not null)
            lpf.CutoffHz = Mathf.Lerp(11200.0f, 3400.0f, clampedDist);
        if (panner is not null)
        {
            float mag = 0.22f + (float)(_rng.NextDouble() * 0.46);
            panner.Pan = _rng.Next(2) == 0 ? -mag : mag;
        }
        PlayOneShot(player, cue.Clip, cue.VolumeDb, cue.MinPitch, cue.MaxPitch);
    }

    private static void SetLoopLevel(AudioStreamPlayer player, float targetDb, double deltaSeconds)
    {
        if (player.Stream is null) return;
        float clamped = Math.Clamp(targetDb, SilentDb, -1.0f);
        float rate = (float)(1.0 - Math.Exp(-deltaSeconds / 0.45));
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

    private void PlayOneShot(AudioStreamPlayer player, AudioStream? clip, float db, float minPitch, float maxPitch)
    {
        if (clip is null) return;
        player.Stream = clip;
        player.VolumeDb = db;
        player.PitchScale = minPitch + (float)(_rng.NextDouble() * (maxPitch - minPitch));
        player.Play();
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
}
