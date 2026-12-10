using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>Shared render math, color, and timing helpers for Godot scripts.</summary>
internal static class GodotMath
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float SmoothStep01(float edge0, float edge1, float x)
    {
        float denom = edge1 - edge0;
        if (denom <= 1e-6f)
            return x >= edge1 ? 1.0f : 0.0f;
        float t = Math.Clamp((x - edge0) / denom, 0.0f, 1.0f);
        return t * t * (3.0f - 2.0f * t);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float SmoothFalloff(float dist, float radius)
    {
        if (dist >= radius) return 0f;
        float t = 1f - dist / Math.Max(0.001f, radius);
        return t * t * (3f - 2f * t);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte ClampByte(float v) =>
        (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Color ToLinearRgb(Color c) =>
        new(
            Mathf.Pow(Math.Max(c.R, 0f), 2.2f),
            Mathf.Pow(Math.Max(c.G, 0f), 2.2f),
            Mathf.Pow(Math.Max(c.B, 0f), 2.2f),
            1f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double TicksToMs(long ticks) =>
        ticks * (1000.0 / Stopwatch.Frequency);
}
