using System;
using Godot;
using MikeSurvival.WalkSim;

namespace MikeSurvival.Godot;

/// <summary>Diurnal ambient wildlife loop target gains.</summary>
internal readonly record struct WildlifeBedGains(
    float DawnChorusGain,
    float DayBirdsGain,
    float DayInsectsGain,
    float DuskFrogsGain,
    float NightCricketsGain);

/// <summary>Spatialized one-shot wilderness call or timber creak scheduled by <see cref="WildlifeSoundscape"/>.</summary>
internal readonly record struct SpatialAudioCue(
    AudioStream Clip,
    float VolumeDb,
    float MinPitch,
    float MaxPitch,
    float DistanceFrac);

/// <summary>
/// Diurnal, temperature-, wind-, and precipitation-gated wildlife soundscape controller.
/// Suppresses warm-weather birds/elk/owls in freezing alpine winds and blizzards.
/// </summary>
internal sealed class WildlifeSoundscape
{
    private readonly Random _rng;
    private double _wildlifeTimerSeconds = 7.0;
    private double _creakTimerSeconds = 11.0;
    private double _flushWingsTimerSeconds = 26.0;

    public WildlifeSoundscape(Random rng) => _rng = rng;

    public WildlifeBedGains ComputeBedGains(
        WorldReadout readout,
        WeatherState weather,
        string surface,
        float alpineFrac,
        float riparianWaterFactor,
        double precipRateMmPerHour)
    {
        double hour = readout.HourOfDayHours;
        double tempC = readout.AmbientTempC;
        bool heavyPrecip = precipRateMmPerHour >= 1.5;
        bool calmWeather = !heavyPrecip
            && (weather.Kind == WeatherKind.Clear || weather.Kind == WeatherKind.Wind)
            && readout.WindSpeedMps < 8.0;
        bool isValleyWet = surface == "sand" || surface == "mud";

        float windMask = (float)Math.Clamp(1.0 - readout.WindSpeedMps / 11.0, 0.15, 1.0);
        float lowlandFrac = 1.0f - alpineFrac * 0.85f;

        float dawnWeight = SmoothWindow(hour, 4.75, 5.75, 8.0, 9.5);
        float dayWeight = SmoothWindow(hour, 6.25, 7.75, 18.0, 19.75);
        float middayLull = SmoothWindow(hour, 10.75, 12.25, 15.25, 16.75);
        float nightWeight = 1.0f - SmoothWindow(hour, 5.0, 6.5, 19.25, 20.75);
        float frogNightWeight = SmoothWindowWrap(hour, 18.5, 20.0, 3.5, 5.0);

        float tempBirds = tempC >= -3.0 ? 1.0f : tempC >= -8.0 ? 0.30f : 0.0f;
        float tempWarmInsects = (float)Math.Clamp((tempC - 16.0) / 6.0, 0.0, 1.0);
        float tempFrogs = (float)Math.Clamp((tempC - 6.5) / 4.5, 0.0, 1.0);
        float tempCrickets = (float)Math.Clamp((tempC - 5.5) / 4.0, 0.0, 1.0);

        float dawnGain = calmWeather ? dawnWeight * windMask * tempBirds * lowlandFrac : 0.0f;
        float dayBirdsGain = calmWeather ? dayWeight * (1.0f - 0.45f * middayLull) * windMask * tempBirds * lowlandFrac : 0.0f;
        float insectsGain = calmWeather ? SmoothWindow(hour, 9.75, 11.25, 16.0, 17.5) * tempWarmInsects * windMask * (1.0f - alpineFrac) : 0.0f;
        float frogHabitat = isValleyWet ? 1.0f : surface == "grass" ? 0.65f : MathF.Max(riparianWaterFactor * 0.85f, 0.20f * lowlandFrac);
        float frogsGain = calmWeather ? frogNightWeight * tempFrogs * windMask * frogHabitat * (1.0f - alpineFrac) : 0.0f;
        float cricketsGain = calmWeather ? nightWeight * tempCrickets * windMask * lowlandFrac : 0.0f;

        return new WildlifeBedGains(dawnGain, dayBirdsGain, insectsGain, frogsGain, cricketsGain);
    }

    public bool TryPollTreeCreak(
        double windSpeedMps,
        float alpineFrac,
        bool creakPlayerBusy,
        AudioStream[] treeCreakClips,
        double deltaSeconds,
        out SpatialAudioCue cue)
    {
        cue = default;
        if (windSpeedMps < 5.2 || alpineFrac >= 0.72f || treeCreakClips.Length == 0)
            return false;

        _creakTimerSeconds -= deltaSeconds;
        if (_creakTimerSeconds > 0.0 || creakPlayerBusy)
            return false;

        double windFactor = Math.Clamp((windSpeedMps - 5.0) / 8.0, 0.0, 1.0);
        _creakTimerSeconds = (14.0 - 5.0 * windFactor) + _rng.NextDouble() * (14.0 - 4.0 * windFactor);
        float dist = (float)_rng.NextDouble();
        cue = new SpatialAudioCue(
            treeCreakClips[_rng.Next(treeCreakClips.Length)],
            Mathf.Lerp(-13.5f, -20.5f, dist),
            0.88f,
            1.08f,
            dist);
        return true;
    }

    public bool TryPollWildernessCall(
        WorldReadout readout,
        WeatherState weather,
        string surface,
        float alpineFrac,
        bool moving,
        double precipRateMmPerHour,
        bool callPlayerBusy,
        AudioStream[] songbirdCalls,
        AudioStream? hawkCall,
        AudioStream? owlCall,
        AudioStream? ravenCall,
        AudioStream? squirrelCall,
        AudioStream? elkCall,
        AudioStream? wolfCall,
        AudioStream? coyoteCall,
        AudioStream? grouseCall,
        AudioStream? wingsClip,
        double deltaSeconds,
        out SpatialAudioCue cue)
    {
        cue = default;
        double hour = readout.HourOfDayHours;
        double tempC = readout.AmbientTempC;
        double windMps = readout.WindSpeedMps;
        bool heavyPrecip = precipRateMmPerHour >= 1.5;
        bool blizzard = (weather.Kind == WeatherKind.Snow || weather.Kind == WeatherKind.Storm) && (windMps >= 9.0 || heavyPrecip);
        bool calmWeather = !heavyPrecip
            && (weather.Kind == WeatherKind.Clear || weather.Kind == WeatherKind.Wind)
            && windMps < 8.0;
        bool mildWeather = !blizzard && !heavyPrecip && windMps < 11.0
            && (calmWeather || weather.Kind == WeatherKind.Snow);
        bool isWoodland = surface == "grass" || surface == "dirt";

        float dawnWeight = SmoothWindow(hour, 4.75, 5.75, 8.0, 9.5);
        float dayWeight = SmoothWindow(hour, 6.25, 7.75, 18.0, 19.75);
        float duskWeight = SmoothWindow(hour, 17.5, 18.75, 20.25, 21.5);
        float nightWeight = 1.0f - SmoothWindow(hour, 5.0, 6.5, 19.25, 20.75);

        // Startled wings flushing from brush while walking in warm/mild woodland
        if (moving && isWoodland && dayWeight > 0.30f && calmWeather && tempC >= -4.0 && wingsClip is not null)
        {
            _flushWingsTimerSeconds -= deltaSeconds;
            if (_flushWingsTimerSeconds <= 0.0 && !callPlayerBusy)
            {
                _flushWingsTimerSeconds = 32.0 + _rng.NextDouble() * 44.0;
                float dist = 0.15f + (float)(_rng.NextDouble() * 0.45);
                cue = new SpatialAudioCue(wingsClip, Mathf.Lerp(-15.5f, -21.5f, dist), 0.92f, 1.08f, dist);
                return true;
            }
        }

        if (!mildWeather)
            return false;

        _wildlifeTimerSeconds -= deltaSeconds;
        if (_wildlifeTimerSeconds > 0.0 || callPlayerBusy)
            return false;

        AudioStream? PickSongbird() => songbirdCalls.Length == 0 ? null : songbirdCalls[_rng.Next(songbirdCalls.Length)];

        // 1. High alpine rock/snow or freezing daytime: songbirds absent; hardy ravens & occasional soaring hawk.
        if (dayWeight > 0.30f && (alpineFrac >= 0.55f || tempC < -2.0))
        {
            bool allowHawk = calmWeather && tempC >= -10.0 && hawkCall is not null;
            AudioStream? call = (ravenCall is not null && (_rng.NextDouble() < 0.80 || !allowHawk))
                ? ravenCall
                : (allowHawk ? hawkCall : ravenCall);
            return EmitCall(18.0, 22.0, call, 0.35f, 0.60f, -16.5f, -23.5f, 0.93f, 1.06f, out cue);
        }

        // 2. Dawn (05:00-09:00): songbirds (above freezing), distant elk (above -12 C, calm/light wind), grouse, squirrel, raven.
        if (dawnWeight > 0.35f && calmWeather)
        {
            bool songbirdsActive = tempC >= -1.0;
            bool elkActive = tempC >= -12.0 && windMps < 7.5;
            double r = _rng.NextDouble();
            AudioStream? call = r < 0.46 && songbirdsActive ? PickSongbird()
                : r < 0.64 && elkActive ? elkCall
                : r < 0.78 && isWoodland ? grouseCall
                : r < 0.90 && isWoodland ? squirrelCall
                : ravenCall;
            bool farCall = call == elkCall || call == ravenCall;
            return EmitCall(10.0, 11.0, call, farCall ? 0.45f : 0.20f, farCall ? 0.50f : 0.65f, -16.5f, -23.5f, 0.94f, 1.06f, out cue);
        }

        // 3. Dusk (17:30-21:00): elk, ravens, coyotes, early owl (quiet in high wind or deep freeze).
        if (duskWeight > 0.35f)
        {
            bool elkActive = tempC >= -12.0 && windMps < 7.5;
            bool owlActive = tempC >= -12.0 && windMps < 6.5;
            double r = _rng.NextDouble();
            AudioStream? call = r < 0.32 && elkActive ? elkCall
                : r < 0.56 ? ravenCall
                : r < 0.78 ? coyoteCall
                : (owlActive ? owlCall : ravenCall);
            return EmitCall(14.0, 14.0, call, 0.45f, 0.50f, -17.0f, -24.0f, 0.93f, 1.05f, out cue);
        }

        // 4. Midday woodland (09:00-17:30)
        if (dayWeight > 0.35f && calmWeather)
        {
            bool songbirdsActive = tempC >= -1.0;
            double r = _rng.NextDouble();
            AudioStream? call = r < 0.45 && songbirdsActive ? PickSongbird()
                : r < 0.72 && isWoodland ? squirrelCall
                : r < 0.85 && isWoodland ? grouseCall
                : ravenCall;
            return EmitCall(16.0, 16.0, call, 0.25f, 0.65f, -17.5f, -24.0f, 0.94f, 1.06f, out cue);
        }

        // 5. Night: owls (calm/moderate cold), coyotes, and distant wolves.
        if (nightWeight > 0.40f)
        {
            bool coldNight = tempC < 6.0;
            bool owlActive = tempC >= -12.0 && windMps < 6.5;
            double r = _rng.NextDouble();
            AudioStream? call = coldNight
                ? (r < 0.42 ? wolfCall : (r < 0.76 && owlActive) ? owlCall : coyoteCall)
                : ((r < 0.48 && owlActive) ? owlCall : r < 0.82 ? coyoteCall : wolfCall);
            bool farCall = call == wolfCall || call == coyoteCall;
            return EmitCall(
                coldNight ? 24.0 : 19.0, coldNight ? 24.0 : 20.0,
                call, farCall ? 0.55f : 0.30f, farCall ? 0.42f : 0.55f,
                -17.0f, -24.5f, 0.92f, 1.04f, out cue);
        }

        _wildlifeTimerSeconds = 10.0;
        return false;
    }

    private bool EmitCall(
        double baseDelaySeconds, double jitterDelaySeconds, AudioStream? call,
        float minDist, float distSpan, float nearDb, float farDb, float minPitch, float maxPitch,
        out SpatialAudioCue cue)
    {
        _wildlifeTimerSeconds = baseDelaySeconds + _rng.NextDouble() * jitterDelaySeconds;
        if (call is null)
        {
            cue = default;
            return false;
        }
        float dist = minDist + (float)(_rng.NextDouble() * distSpan);
        cue = new SpatialAudioCue(call, Mathf.Lerp(nearDb, farDb, dist), minPitch, maxPitch, dist);
        return true;
    }

    private static float SmoothWindow(double hour, double riseStart, double riseEnd, double fallStart, double fallEnd)
    {
        if (hour < riseStart || hour >= fallEnd) return 0.0f;
        if (hour < riseEnd) return (float)((hour - riseStart) / (riseEnd - riseStart));
        if (hour <= fallStart) return 1.0f;
        return (float)((fallEnd - hour) / (fallEnd - fallStart));
    }

    private static float SmoothWindowWrap(double hour, double riseStart, double riseEnd, double fallStart, double fallEnd)
    {
        double h = hour < fallEnd ? hour + 24.0 : hour;
        return SmoothWindow(h, riseStart, riseEnd, fallStart + 24.0, fallEnd + 24.0);
    }
}
