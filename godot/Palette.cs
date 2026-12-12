using System;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>The walk's colour keyed to actual solar elevation angle from
/// RockiesWeatherModel: the sky's three-stop gradient, the sun's own colour,
/// the haze that separates distance, the light that falls on the ground and
/// the body, and the clouds. Because stops are indexed by true solar altitude
/// rather than fixed wall-clock hours, winter 06:00 stays dark pre-dawn and
/// June 19:30 stays warm late-afternoon light.</summary>
public static class Palette
{
    /// <summary>One keyframe of the day's light: the solar elevation angle (deg)
    /// it holds at and every colour the scene takes there.</summary>
    public readonly record struct Key(
        double SolarElevationDeg,
        Color SkyTop,
        Color SkyMid,
        Color SkyHorizon,
        Color Sun,
        Color Haze,
        Color Light,
        Color Cloud);

    private static readonly Key[] ElevationKeys =
    {
        // Deep night (astronomical darkness, sun <= -18 deg): moonlight only.
        new(-18.0, new Color(0.020f, 0.035f, 0.090f), new Color(0.040f, 0.065f, 0.150f),
            new Color(0.090f, 0.110f, 0.190f), new Color(0.780f, 0.830f, 0.950f),
            new Color(0.070f, 0.095f, 0.180f), new Color(0.300f, 0.370f, 0.540f),
            new Color(0.090f, 0.120f, 0.220f)),
        // Nautical twilight (-10 deg): first grey light, stars still up.
        new(-10.0, new Color(0.045f, 0.070f, 0.160f), new Color(0.110f, 0.130f, 0.240f),
            new Color(0.300f, 0.220f, 0.290f), new Color(0.850f, 0.780f, 0.780f),
            new Color(0.170f, 0.190f, 0.290f), new Color(0.420f, 0.460f, 0.620f),
            new Color(0.220f, 0.220f, 0.320f)),
        // Civil twilight (-3.5 deg): warm glow on the horizon, colour draining.
        new(-3.5, new Color(0.090f, 0.150f, 0.350f), new Color(0.280f, 0.270f, 0.460f),
            new Color(0.680f, 0.420f, 0.400f), new Color(0.950f, 0.550f, 0.420f),
            new Color(0.400f, 0.350f, 0.480f), new Color(0.700f, 0.620f, 0.720f),
            new Color(0.360f, 0.340f, 0.470f)),
        // Golden hour / sunrise-sunset (+2.0 deg): warm gold horizon, long light.
        new(2.0, new Color(0.170f, 0.320f, 0.600f), new Color(0.560f, 0.530f, 0.640f),
            new Color(0.970f, 0.670f, 0.420f), new Color(1.000f, 0.710f, 0.420f),
            new Color(0.780f, 0.630f, 0.600f), new Color(1.135f, 0.910f, 0.735f),
            new Color(0.900f, 0.670f, 0.580f)),
        // Low sun (+12.0 deg): warm early morning / late afternoon.
        new(12.0, new Color(0.250f, 0.480f, 0.790f), new Color(0.600f, 0.720f, 0.880f),
            new Color(0.900f, 0.870f, 0.790f), new Color(1.000f, 0.930f, 0.760f),
            new Color(0.800f, 0.820f, 0.870f), new Color(1.060f, 0.990f, 0.890f),
            new Color(0.950f, 0.930f, 0.920f)),
        // Mid-angle daylight (+26.0 deg): crisp winter noon / morning-afternoon.
        new(26.0, new Color(0.270f, 0.510f, 0.800f), new Color(0.590f, 0.730f, 0.880f),
            new Color(0.860f, 0.900f, 0.900f), new Color(1.000f, 0.950f, 0.840f),
            new Color(0.790f, 0.850f, 0.910f), new Color(1.060f, 1.000f, 0.950f),
            new Color(0.940f, 0.950f, 0.970f)),
        // High midday sun (+55.0 deg): bright alpine zenith.
        new(55.0, new Color(0.230f, 0.470f, 0.800f), new Color(0.530f, 0.710f, 0.910f),
            new Color(0.790f, 0.880f, 0.960f), new Color(1.000f, 0.985f, 0.940f),
            new Color(0.760f, 0.840f, 0.930f), new Color(1.030f, 1.030f, 1.010f),
            new Color(0.980f, 0.985f, 1.000f)),
    };

    /// <summary>The scene's light at a true solar elevation angle in degrees
    /// (from RockiesWeatherModel.SunDirY), interpolated between keyframes.</summary>
    public static Key AtSolarElevation(double solarElevationDeg)
    {
        if (solarElevationDeg <= ElevationKeys[0].SolarElevationDeg)
            return ElevationKeys[0];
        Key last = ElevationKeys[ElevationKeys.Length - 1];
        if (solarElevationDeg >= last.SolarElevationDeg)
            return last;

        for (int i = 0; i + 1 < ElevationKeys.Length; i++)
        {
            Key from = ElevationKeys[i];
            Key to = ElevationKeys[i + 1];
            if (solarElevationDeg < from.SolarElevationDeg || solarElevationDeg > to.SolarElevationDeg)
                continue;
            float span = (float)(to.SolarElevationDeg - from.SolarElevationDeg);
            float t = span <= 0.0f ? 0.0f : (float)((solarElevationDeg - from.SolarElevationDeg) / span);
            return new Key(solarElevationDeg,
                from.SkyTop.Lerp(to.SkyTop, t),
                from.SkyMid.Lerp(to.SkyMid, t),
                from.SkyHorizon.Lerp(to.SkyHorizon, t),
                from.Sun.Lerp(to.Sun, t),
                from.Haze.Lerp(to.Haze, t),
                from.Light.Lerp(to.Light, t),
                from.Cloud.Lerp(to.Cloud, t));
        }
        return ElevationKeys[0];
    }

    /// <summary>The scene's light at a true solar elevation angle thinned by overcast.</summary>
    public static Key AtSolarElevation(double solarElevationDeg, float overcast)
        => ApplyOvercast(AtSolarElevation(solarElevationDeg), overcast);

    /// <summary>Convenience overload mapping an equinox hour-of-day to solar elevation (40 deg N).</summary>
    public static Key At(double hour)
    {
        double h = ((hour % 24.0) + 24.0) % 24.0;
        double haRad = (h - 12.0) * (Math.PI / 12.0);
        double sinElev = Math.Cos(40.0 * Math.PI / 180.0) * Math.Cos(haRad);
        double elevDeg = Math.Asin(Math.Clamp(sinElev, -1.0, 1.0)) * (180.0 / Math.PI);
        return AtSolarElevation(elevDeg);
    }

    /// <summary>Convenience overload mapping an equinox hour-of-day and overcast.</summary>
    public static Key At(double hour, float overcast)
        => ApplyOvercast(At(hour), overcast);

    private static Key ApplyOvercast(Key look, float overcast)
    {
        float o = Mathf.Clamp(overcast, 0.0f, 1.0f);
        if (o <= 0.001f) return look;
        var grey = new Color(0.46f, 0.49f, 0.53f);
        Color cloudSky = look.Cloud.Lerp(grey, 0.55f);
        return new Key(look.SolarElevationDeg,
            look.SkyTop.Lerp(cloudSky.Darkened(0.42f), o),
            look.SkyMid.Lerp(cloudSky.Darkened(0.14f), o),
            look.SkyHorizon.Lerp(cloudSky.Lerp(Colors.White, 0.28f), o),
            look.Sun.Lerp(grey, o * 0.80f),
            look.Haze.Lerp(cloudSky.Lerp(Colors.White, 0.10f), o * 0.85f),
            look.Light.Lerp(new Color(0.64f, 0.66f, 0.68f), o * 0.72f),
            look.Cloud.Lerp(cloudSky.Darkened(0.18f), o));
    }
}
