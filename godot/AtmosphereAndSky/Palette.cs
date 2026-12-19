using System;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>
/// Scene sky, haze, directional light, and cloud color stops keyed to true solar elevation angle
/// from <c>RockiesWeatherModel</c>. Because stops are indexed by true solar altitude rather than
/// fixed wall-clock hours, winter 06:00 stays dark pre-dawn and June 19:30 stays warm late-afternoon light.
/// </summary>
public static class Palette
{
    /// <summary>One solar-elevation lighting stop and its scene colors.</summary>
    public readonly record struct Key(
        double SolarElevationDegrees,
        Color SkyTop,
        Color SkyMid,
        Color SkyHorizon,
        Color Haze,
        Color Light,
        Color Cloud);

    // Light RGB values > 1.0 on low/mid/high sun stops are intentional warm HDR multipliers
    // feeding DirectionalLight3D alongside dayEnergy (not sRGB clamping typos).
    private static readonly Key[] ElevationKeys =
    {
        // Deep night (astronomical darkness, sun <= -18 deg): moonlight only.
        new(-18.0, new Color(0.020f, 0.035f, 0.090f), new Color(0.040f, 0.065f, 0.150f),
            new Color(0.090f, 0.110f, 0.190f), new Color(0.070f, 0.095f, 0.180f),
            new Color(0.300f, 0.370f, 0.540f), new Color(0.090f, 0.120f, 0.220f)),
        // Nautical twilight (-10 deg): first grey light, stars still visible.
        new(-10.0, new Color(0.045f, 0.070f, 0.160f), new Color(0.110f, 0.130f, 0.240f),
            new Color(0.300f, 0.220f, 0.290f), new Color(0.170f, 0.190f, 0.290f),
            new Color(0.420f, 0.460f, 0.620f), new Color(0.220f, 0.220f, 0.320f)),
        // Civil twilight (-3.5 deg): warm horizon glow against deep cool cobalt zenith.
        new(-3.5, new Color(0.075f, 0.145f, 0.380f), new Color(0.220f, 0.280f, 0.500f),
            new Color(0.780f, 0.460f, 0.350f), new Color(0.480f, 0.380f, 0.440f),
            new Color(0.880f, 0.640f, 0.500f), new Color(0.480f, 0.370f, 0.440f)),
        // Golden hour / sunrise-sunset (+2.0 deg): warm ~3350K amber-peach beam, cool cerulean-cobalt sky.
        new(2.0, new Color(0.145f, 0.315f, 0.640f), new Color(0.360f, 0.540f, 0.800f),
            new Color(0.990f, 0.680f, 0.400f), new Color(0.820f, 0.650f, 0.540f),
            new Color(1.160f, 0.870f, 0.620f), new Color(0.940f, 0.690f, 0.540f)),
        // Low sun (+12.0 deg): warm early morning / late afternoon (~3800K-4100K) under alpine blue.
        new(12.0, new Color(0.210f, 0.460f, 0.810f), new Color(0.530f, 0.700f, 0.890f),
            new Color(0.920f, 0.840f, 0.720f), new Color(0.810f, 0.800f, 0.810f),
            new Color(1.090f, 0.945f, 0.775f), new Color(0.965f, 0.920f, 0.870f)),
        // Mid-angle daylight (+26.0 deg): crisp winter noon / morning-afternoon.
        new(26.0, new Color(0.270f, 0.510f, 0.800f), new Color(0.590f, 0.730f, 0.880f),
            new Color(0.860f, 0.900f, 0.900f), new Color(0.790f, 0.850f, 0.910f),
            new Color(1.060f, 1.000f, 0.950f), new Color(0.940f, 0.950f, 0.970f)),
        // High midday sun (+55.0 deg): bright alpine zenith.
        new(55.0, new Color(0.230f, 0.470f, 0.800f), new Color(0.530f, 0.710f, 0.910f),
            new Color(0.790f, 0.880f, 0.960f), new Color(0.760f, 0.840f, 0.930f),
            new Color(1.030f, 1.030f, 1.010f), new Color(0.980f, 0.985f, 1.000f)),
    };

    /// <summary>Returns the scene light colors interpolated at a true solar elevation angle in degrees.</summary>
    public static Key AtSolarElevation(double solarElevationDegrees)
    {
        if (double.IsNaN(solarElevationDegrees))
            solarElevationDegrees = 0.0;
        if (solarElevationDegrees <= ElevationKeys[0].SolarElevationDegrees)
            return ElevationKeys[0];
        Key last = ElevationKeys[ElevationKeys.Length - 1];
        if (solarElevationDegrees >= last.SolarElevationDegrees)
            return last;

        for (int i = 0; i + 1 < ElevationKeys.Length; i++)
        {
            Key from = ElevationKeys[i];
            Key to = ElevationKeys[i + 1];
            if (solarElevationDegrees < from.SolarElevationDegrees || solarElevationDegrees > to.SolarElevationDegrees)
                continue;
            float span = (float)(to.SolarElevationDegrees - from.SolarElevationDegrees);
            float t = span <= 0.0f ? 0.0f : (float)((solarElevationDegrees - from.SolarElevationDegrees) / span);
            return new Key(solarElevationDegrees,
                LerpLinear(from.SkyTop, to.SkyTop, t),
                LerpLinear(from.SkyMid, to.SkyMid, t),
                LerpLinear(from.SkyHorizon, to.SkyHorizon, t),
                LerpLinear(from.Haze, to.Haze, t),
                LerpLinear(from.Light, to.Light, t),
                LerpLinear(from.Cloud, to.Cloud, t));
        }
        return ElevationKeys[0];
    }

    /// <summary>Returns the scene light colors at a true solar elevation angle attenuated by overcast cover.</summary>
    public static Key AtSolarElevation(double solarElevationDegrees, float overcastFrac)
        => ApplyOvercast(AtSolarElevation(solarElevationDegrees), overcastFrac);

    private static Key ApplyOvercast(Key look, float overcastFrac)
    {
        float o = float.IsFinite(overcastFrac) ? Mathf.Clamp(overcastFrac, 0.0f, 1.0f) : 0.0f;
        if (o <= 0.001f)
            return look;

        // Scale the daytime overcast grey/white target down smoothly across twilight so overcast
        // nights stay physically dark instead of brightening toward midday cloud luminance.
        float dayWeight = GodotMath.SmoothStep01(-12.0f, 6.0f, (float)look.SolarElevationDegrees);
        var dayGrey = new Color(0.46f, 0.49f, 0.53f);
        Color dayCloudSky = look.Cloud.Lerp(dayGrey, 0.55f);

        static Color DesaturateNight(Color c, float darkFactor)
        {
            Color lin = c.SrgbToLinear();
            float luma = (0.2126f * lin.R + 0.7152f * lin.G + 0.0722f * lin.B) * darkFactor;
            return new Color(luma * 0.94f, luma * 0.98f, luma * 1.06f).LinearToSrgb();
        }

        Color targetTop = DesaturateNight(look.SkyTop, 0.92f).Lerp(dayCloudSky.Darkened(0.42f), dayWeight);
        Color targetMid = DesaturateNight(look.SkyMid, 0.92f).Lerp(dayCloudSky.Darkened(0.14f), dayWeight);
        Color targetHorizon = DesaturateNight(look.SkyHorizon, 0.92f).Lerp(dayCloudSky.Lerp(Colors.White, 0.28f), dayWeight);
        Color targetHaze = DesaturateNight(look.Haze, 0.92f).Lerp(dayCloudSky.Lerp(Colors.White, 0.10f), dayWeight);
        Color targetLight = DesaturateNight(look.Light, 0.85f).Lerp(new Color(0.64f, 0.66f, 0.68f), dayWeight);
        Color targetCloud = DesaturateNight(look.Cloud, 0.90f).Lerp(dayCloudSky.Darkened(0.18f), dayWeight);

        return new Key(look.SolarElevationDegrees,
            look.SkyTop.Lerp(targetTop, o),
            look.SkyMid.Lerp(targetMid, o),
            look.SkyHorizon.Lerp(targetHorizon, o),
            look.Haze.Lerp(targetHaze, o * 0.85f),
            look.Light.Lerp(targetLight, o * 0.72f),
            look.Cloud.Lerp(targetCloud, o));
    }

    private static Color LerpLinear(Color a, Color b, float t)
        => a.SrgbToLinear().Lerp(b.SrgbToLinear(), t).LinearToSrgb();
}
