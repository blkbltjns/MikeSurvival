using System;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>The walk's colour keyed to the world clock: the sky's three-stop
/// gradient, the sun's own colour and glow, the haze that separates distance,
/// the light that falls on the ground and the body, the clouds, and how many
/// stars show. One table of keyframes through the day, interpolated between;
/// every layer reads its colours from here, so the whole scene turns
/// together and dawn, noon, and dusk each read as themselves.</summary>
public static class Palette
{
    /// <summary>One keyframe of the day's light: the hour it holds at and
    /// every colour the scene takes there.</summary>
    public readonly record struct Key(
        double Hour,
        Color SkyTop,
        Color SkyMid,
        Color SkyHorizon,
        Color Sun,
        Color SunGlow,
        Color Haze,
        Color Light,
        Color Cloud,
        float StarAlpha);

    private static readonly Key[] Keys =
    {
        // Deep night: the sky nearly black, the ground lit by moonlight only.
        new(0.0, new Color(0.020f, 0.035f, 0.090f), new Color(0.040f, 0.065f, 0.150f),
            new Color(0.090f, 0.110f, 0.190f), new Color(0.780f, 0.830f, 0.950f),
            new Color(0.140f, 0.180f, 0.300f), new Color(0.070f, 0.095f, 0.180f),
            new Color(0.300f, 0.370f, 0.540f), new Color(0.090f, 0.120f, 0.220f), 1.00f),
        // The first grey light, with the stars still up.
        new(4.6, new Color(0.045f, 0.070f, 0.160f), new Color(0.110f, 0.130f, 0.240f),
            new Color(0.300f, 0.220f, 0.290f), new Color(0.850f, 0.780f, 0.780f),
            new Color(0.300f, 0.230f, 0.260f), new Color(0.170f, 0.190f, 0.290f),
            new Color(0.420f, 0.460f, 0.620f), new Color(0.220f, 0.220f, 0.320f), 0.55f),
        // Sunrise: the warm band along the horizon, the light long and gold.
        new(6.0, new Color(0.150f, 0.290f, 0.540f), new Color(0.520f, 0.500f, 0.620f),
            new Color(0.960f, 0.640f, 0.420f), new Color(1.000f, 0.720f, 0.440f),
            new Color(0.950f, 0.560f, 0.320f), new Color(0.700f, 0.600f, 0.620f),
            new Color(1.120f, 0.940f, 0.790f), new Color(0.880f, 0.640f, 0.560f), 0.00f),
        // Morning.
        new(7.8, new Color(0.270f, 0.510f, 0.800f), new Color(0.590f, 0.730f, 0.880f),
            new Color(0.860f, 0.900f, 0.900f), new Color(1.000f, 0.950f, 0.840f),
            new Color(0.900f, 0.880f, 0.820f), new Color(0.790f, 0.850f, 0.910f),
            new Color(1.060f, 1.000f, 0.950f), new Color(0.940f, 0.950f, 0.970f), 0.00f),
        // Midday: the flattest, brightest light of the day.
        new(12.0, new Color(0.230f, 0.470f, 0.800f), new Color(0.530f, 0.710f, 0.910f),
            new Color(0.790f, 0.880f, 0.960f), new Color(1.000f, 0.985f, 0.940f),
            new Color(0.930f, 0.930f, 0.900f), new Color(0.760f, 0.840f, 0.930f),
            new Color(1.030f, 1.030f, 1.010f), new Color(0.980f, 0.985f, 1.000f), 0.00f),
        // Afternoon, the light beginning to warm.
        new(16.0, new Color(0.250f, 0.480f, 0.790f), new Color(0.600f, 0.720f, 0.880f),
            new Color(0.900f, 0.870f, 0.790f), new Color(1.000f, 0.930f, 0.760f),
            new Color(0.920f, 0.850f, 0.740f), new Color(0.800f, 0.820f, 0.870f),
            new Color(1.060f, 0.990f, 0.890f), new Color(0.950f, 0.930f, 0.920f), 0.00f),
        // Golden hour.
        new(18.4, new Color(0.190f, 0.350f, 0.660f), new Color(0.600f, 0.560f, 0.660f),
            new Color(0.980f, 0.700f, 0.420f), new Color(1.000f, 0.700f, 0.400f),
            new Color(0.900f, 0.540f, 0.300f), new Color(0.850f, 0.660f, 0.570f),
            new Color(1.150f, 0.880f, 0.680f), new Color(0.920f, 0.700f, 0.600f), 0.00f),
        // Dusk: the last colour draining out of the west.
        new(20.0, new Color(0.090f, 0.150f, 0.350f), new Color(0.280f, 0.270f, 0.460f),
            new Color(0.680f, 0.420f, 0.400f), new Color(0.950f, 0.550f, 0.420f),
            new Color(0.500f, 0.320f, 0.360f), new Color(0.400f, 0.350f, 0.480f),
            new Color(0.700f, 0.620f, 0.720f), new Color(0.360f, 0.340f, 0.470f), 0.15f),
        // Night closing in.
        new(21.6, new Color(0.035f, 0.055f, 0.140f), new Color(0.070f, 0.095f, 0.195f),
            new Color(0.150f, 0.155f, 0.270f), new Color(0.800f, 0.840f, 0.950f),
            new Color(0.160f, 0.190f, 0.310f), new Color(0.130f, 0.150f, 0.260f),
            new Color(0.380f, 0.430f, 0.600f), new Color(0.140f, 0.160f, 0.270f), 0.75f),
        // Back to deep night, so the day wraps.
        new(24.0, new Color(0.020f, 0.035f, 0.090f), new Color(0.040f, 0.065f, 0.150f),
            new Color(0.090f, 0.110f, 0.190f), new Color(0.780f, 0.830f, 0.950f),
            new Color(0.140f, 0.180f, 0.300f), new Color(0.070f, 0.095f, 0.180f),
            new Color(0.300f, 0.370f, 0.540f), new Color(0.090f, 0.120f, 0.220f), 1.00f),
    };

    /// <summary>The day's light at an hour of the day, interpolated between
    /// the keyframes either side of it.</summary>
    public static Key At(double hour)
    {
        double H = ((hour % 24.0) + 24.0) % 24.0;
        for (int i = 0; i + 1 < Keys.Length; i++)
        {
            Key From = Keys[i];
            Key To = Keys[i + 1];
            if (H < From.Hour || H > To.Hour) continue;
            float Span = (float)(To.Hour - From.Hour);
            float T = Span <= 0.0f ? 0.0f : (float)((H - From.Hour) / Span);
            return new Key(H,
                From.SkyTop.Lerp(To.SkyTop, T),
                From.SkyMid.Lerp(To.SkyMid, T),
                From.SkyHorizon.Lerp(To.SkyHorizon, T),
                From.Sun.Lerp(To.Sun, T),
                From.SunGlow.Lerp(To.SunGlow, T),
                From.Haze.Lerp(To.Haze, T),
                From.Light.Lerp(To.Light, T),
                From.Cloud.Lerp(To.Cloud, T),
                Mathf.Lerp(From.StarAlpha, To.StarAlpha, T));
        }
        return Keys[0];
    }

    /// <summary>The day's light thinned by weather: an overcast takes the sun
    /// out, greys the sky toward its own cloud, thickens the haze, leaves the
    /// land lit flatly, and puts the stars out.</summary>
    public static Key At(double hour, float overcast)
    {
        Key Look = At(hour);
        float O = Mathf.Clamp(overcast, 0.0f, 1.0f);
        if (O <= 0.001f) return Look;
        var Grey = new Color(0.46f, 0.49f, 0.53f);
        Color CloudSky = Look.Cloud.Lerp(Grey, 0.55f);
        return new Key(Look.Hour,
            Look.SkyTop.Lerp(CloudSky.Darkened(0.42f), O),
            Look.SkyMid.Lerp(CloudSky.Darkened(0.14f), O),
            Look.SkyHorizon.Lerp(CloudSky.Lerp(Colors.White, 0.28f), O),
            Look.Sun.Lerp(Grey, O * 0.80f),
            Look.SunGlow.Lerp(Grey, O * 0.70f),
            Look.Haze.Lerp(CloudSky.Lerp(Colors.White, 0.10f), O * 0.85f),
            Look.Light.Lerp(new Color(0.64f, 0.66f, 0.68f), O * 0.72f),
            Look.Cloud.Lerp(CloudSky.Darkened(0.18f), O),
            Look.StarAlpha * (1.0f - O));
    }

    /// <summary>The sun's height, -1 at its lowest and +1 overhead: up from
    /// 06:00, over the top at noon, down by 18:00.</summary>
    public static float Elevation(double hour)
        => (float)Math.Sin(((((hour % 24.0) + 24.0) % 24.0) - 6.0) / 12.0 * Math.PI);

    /// <summary>Where the sun stands across the sky, 0 at the western edge
    /// and 1 at the eastern: up in the east at dawn, overhead at noon, down
    /// in the west at dusk.</summary>
    public static float Azimuth(double hour)
        => (float)(1.0 - ((((hour % 24.0) + 24.0) % 24.0) - 6.0) / 12.0);

    /// <summary>Whether the sun is up at all.</summary>
    public static bool SunIsUp(double hour) => Elevation(hour) > -0.02f;

    /// <summary>A surface colour as the day's light leaves it: the material's
    /// own colour times the hour's light.</summary>
    public static Color Lit(Color Surface, Key Look) => new(
        Surface.R * Look.Light.R,
        Surface.G * Look.Light.G,
        Surface.B * Look.Light.B,
        Surface.A);

    /// <summary>The same colour as distance washes it out: toward the haze by
    /// the given fraction, so far things sit back.</summary>
    public static Color Hazy(Color Surface, Key Look, float HazeFraction)
        => Surface.Lerp(Look.Haze, Mathf.Clamp(HazeFraction, 0.0f, 1.0f));
}
