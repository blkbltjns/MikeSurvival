#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Godot;

/// <summary>Shared render math, noise, hashing, calendar, and timing helpers for Godot scripts (strictly Godot-free).</summary>
public static class GodotMath
{
    private static readonly int[] CalendarMonthDayCounts = { 31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };

    public static ReadOnlySpan<int> CalendarMonthDays => CalendarMonthDayCounts;

    public static (int MonthIndex, int DayOfMonth) GetMonthAndDayFromDayOfYear(double dayOfYear)
    {
        if (!double.IsFinite(dayOfYear))
            return (0, 1);

        int dayOfMonth = Math.Clamp((int)Math.Floor(dayOfYear), 1, 365);
        int monthIndex = 0;
        while (monthIndex < 11 && dayOfMonth > CalendarMonthDayCounts[monthIndex])
        {
            dayOfMonth -= CalendarMonthDayCounts[monthIndex];
            monthIndex++;
        }
        return (monthIndex, dayOfMonth);
    }

    public static int GetMonthIndexFromDayOfYear(double dayOfYear) =>
        GetMonthAndDayFromDayOfYear(dayOfYear).MonthIndex;

    public static string Format12HourLabel(double hours24)
    {
        if (!double.IsFinite(hours24))
            return "12:00 AM";

        double wrapped = ((hours24 % 24.0) + 24.0) % 24.0;
        int totalMinutes = Math.Clamp((int)Math.Round(wrapped * 60.0), 0, 1439);
        int hour24 = totalMinutes / 60;
        int minute = totalMinutes % 60;
        string suffix = hour24 >= 12 ? "PM" : "AM";
        int hour12 = hour24 % 12;
        if (hour12 == 0) hour12 = 12;
        return string.Create(CultureInfo.InvariantCulture, $"{hour12}:{minute:00} {suffix}");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SmoothStep01(float edge0, float edge1, float x)
    {
        if (!float.IsFinite(edge0) || !float.IsFinite(edge1) || !float.IsFinite(x))
            return 0.0f;

        float denom = edge1 - edge0;
        if (MathF.Abs(denom) <= 1e-6f)
            return x >= edge1 ? 1.0f : 0.0f;
        float t = Math.Clamp((x - edge0) / denom, 0.0f, 1.0f);
        return t * t * (3.0f - 2.0f * t);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SmoothFalloff(float dist, float radius)
    {
        if (!float.IsFinite(dist) || !float.IsFinite(radius) || radius <= 0.0f || dist >= radius)
            return 0.0f;
        if (dist <= 0.0f)
            return 1.0f;
        float t = Math.Clamp(1.0f - dist / radius, 0.0f, 1.0f);
        return t * t * (3.0f - 2.0f * t);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte UnitFloatToByte(float v)
    {
        if (float.IsNaN(v) || v <= 0.0f)
            return 0;
        if (v >= 1.0f)
            return 255;
        return (byte)(int)(v * 255.0f + 0.5f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double StopwatchTicksToMilliseconds(long ticks) =>
        ticks * (1000.0 / Stopwatch.Frequency);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Lerp(float a, float b, float t) => a + (b - a) * t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SmoothMax(float a, float b, float blendRadius)
    {
        if (!float.IsFinite(blendRadius) || blendRadius <= 0.0f)
            return MathF.Max(a, b);
        float h = MathF.Max(blendRadius - MathF.Abs(a - b), 0.0f) / blendRadius;
        return MathF.Max(a, b) + h * h * blendRadius * 0.25f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int WrapModulo(int value, int period)
    {
        int remainder = value % period;
        return remainder < 0 ? remainder + period : remainder;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint MixHash(uint h)
    {
        unchecked
        {
            h ^= h >> 15;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return h;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint HashGridCoords2D(int x, int z, uint salt)
    {
        unchecked
        {
            uint h = (uint)x * 374761393u + (uint)z * 668265263u + salt;
            return MixHash(h);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float HashUnit(uint h) => (h & 0x00FFFFFFu) * (1.0f / 16777216.0f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Hash2D(int x, int z, uint seed) =>
        HashUnit(HashGridCoords2D(x, z, seed));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Hash2DDouble(int x, int z, uint seed) =>
        (HashGridCoords2D(x, z, seed) & 0x00FFFFFFu) * (1.0 / 16777216.0);

    public static double QuinticValueNoise2DDouble(double x, double z, uint seed)
    {
        int ix = (int)Math.Floor(x);
        int iz = (int)Math.Floor(z);
        double fx = x - ix;
        double fz = z - iz;
        double ux = fx * fx * fx * (fx * (fx * 6.0 - 15.0) + 10.0);
        double uz = fz * fz * fz * (fz * (fz * 6.0 - 15.0) + 10.0);
        double a = Hash2DDouble(ix, iz, seed);
        double b = Hash2DDouble(ix + 1, iz, seed);
        double c = Hash2DDouble(ix, iz + 1, seed);
        double d = Hash2DDouble(ix + 1, iz + 1, seed);
        double ab = a + (b - a) * ux;
        double cd = c + (d - c) * ux;
        return ab + (cd - ab) * uz;
    }

    /// <summary>Rotated multi-octave non-periodic quintic layered noise in [-1, 1] with configurable seed and octave count.</summary>
    public static float SampleLayeredNoiseSigned(double x, double z, uint seed = 0x9E3779B9u, int octaves = 3)
    {
        if (octaves <= 0)
            return 0.0f;

        double sum = 0.0;
        double amp = 0.5;
        double ampSum = 0.0;
        double px = x;
        double pz = z;
        for (int i = 0; i < octaves; i++)
        {
            double rx = 0.8 * px - 0.6 * pz + 11.3 * (i + 1);
            double rz = 0.6 * px + 0.8 * pz + 7.1 * (i + 1);
            double n = QuinticValueNoise2DDouble(rx, rz, seed + (uint)i * 0x9E3779B9u) * 2.0 - 1.0;
            sum += n * amp;
            ampSum += amp;
            double nextX = (0.8 * px - 0.6 * pz) * 2.07;
            double nextZ = (0.6 * px + 0.8 * pz) * 2.07;
            px = nextX;
            pz = nextZ;
            amp *= 0.5;
        }
        return ampSum > 0.0 ? (float)Math.Clamp(sum / ampSum, -1.0, 1.0) : 0.0f;
    }
}
