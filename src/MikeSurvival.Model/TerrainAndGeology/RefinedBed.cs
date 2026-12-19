using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>Layer departures from a parent finite-volume mean in one erosion column.</summary>
public readonly struct BedDeparture
{
    public Meter RockMeters { get; }
    public Meter SoilMeters { get; }
    public Meter SurfaceMeters => RockMeters + SoilMeters;

    public BedDeparture(Meter rockMeters, Meter soilMeters)
    {
        RockMeters = rockMeters;
        SoilMeters = soilMeters;
    }

    public static BedDeparture operator +(BedDeparture a, BedDeparture b)
        => new(a.RockMeters + b.RockMeters, a.SoilMeters + b.SoilMeters);
    public static BedDeparture operator *(BedDeparture a, Fraction weight)
        => new(a.RockMeters * weight, a.SoilMeters * weight);
}

/// <summary>World-axis aligned, equal-area columns. The basis has zero support a half spacing (1 m) beyond the 2 m parent edge.</summary>
public sealed class RefinedBedPatch
{
    private readonly BedDeparture[] _columns;
    public int Side { get; }
    public Meter MissingSlopeXMeters { get; }
    public Meter MissingSlopeZMeters { get; }

    /// <summary>Water volume divided by projected parent area at the specified stage.</summary>
    public Meter StorageDepthMeters(Meter stageMeters, Meter meanBedMeters)
    {
        Meter headMeters = stageMeters - meanBedMeters;
        Meter sumMeters = Meter.Zero;
        for (int i = 0; i < _columns.Length; ++i)
            sumMeters += Meter.Max(Meter.Zero, headMeters - _columns[i].SurfaceMeters);
        return sumMeters / Fraction.Of(_columns.Length);
    }
    public BedDeparture this[int index] => _columns[index];

    public RefinedBedPatch(int side, BedDeparture[] columns)
        : this(side, columns, Meter.Zero, Meter.Zero)
    {
    }

    public RefinedBedPatch(int side, BedDeparture[] columns, Meter missingSlopeXMeters, Meter missingSlopeZMeters)
    {
        if ((side != 4 && side != 8) || columns.Length != side * side)
            throw new ArgumentException("Expected one 4×4 or 8×8 bed patch.", nameof(columns));
        Side = side;
        _columns = columns;
        MissingSlopeXMeters = missingSlopeXMeters;
        MissingSlopeZMeters = missingSlopeZMeters;
    }

    /// <summary>Centered minmod slope limiter in meters per 2 m parent cell.</summary>
    public static Meter Minmod(Meter backwardMeters, Meter forwardMeters)
    {
        Fraction backward = backwardMeters.Meters();
        Fraction forward = forwardMeters.Meters();
        if (backward > Fraction.Zero && forward > Fraction.Zero)
            return Meter.Meters(Fraction.Min(backward, forward));
        if (backward < Fraction.Zero && forward < Fraction.Zero)
            return Meter.Meters(Fraction.Max(backward, forward));
        return Meter.Zero;
    }

    /// <summary>
    /// Builds a patch carrying zero-mean, non-overshooting, exact-affine-preserving missing-macro-slope
    /// completion so flat or under-sloped axes reconstruct continuous parent slope while raw Stage B
    /// column departures and regolith thicknesses stay untouched.
    /// </summary>
    public static RefinedBedPatch WithMissingMacroSlope(
        int side,
        BedDeparture[] columns,
        Meter macroSlopeXMeters,
        Meter macroSlopeZMeters)
    {
        if ((side != 4 && side != 8) || columns.Length != side * side)
            throw new ArgumentException("Expected one 4×4 or 8×8 bed patch.", nameof(columns));

        Fraction n = Fraction.Of(side);
        Fraction half = Fraction.Of(0.5);
        Fraction denom = Fraction.Of(side * side - 1) / Fraction.Of(12);
        Meter sumX = Meter.Zero;
        Meter sumZ = Meter.Zero;
        for (int i = 0; i < columns.Length; i++)
        {
            Fraction lx = (Fraction.Of(i % side) + half) / n - half;
            Fraction lz = (Fraction.Of(i / side) + half) / n - half;
            Meter surfaceMeters = columns[i].SurfaceMeters;
            sumX += surfaceMeters * lx;
            sumZ += surfaceMeters * lz;
        }

        Meter patchSlopeXMeters = sumX / denom;
        Meter patchSlopeZMeters = sumZ / denom;
        Meter missingXMeters = ComputeMissingSlope(macroSlopeXMeters, patchSlopeXMeters);
        Meter missingZMeters = ComputeMissingSlope(macroSlopeZMeters, patchSlopeZMeters);
        return new RefinedBedPatch(side, columns, missingXMeters, missingZMeters);
    }

    private static Meter ComputeMissingSlope(Meter macroSlopeMeters, Meter patchSlopeMeters)
    {
        Fraction macro = macroSlopeMeters.Meters();
        Fraction patch = patchSlopeMeters.Meters();
        if (macro > Fraction.Zero)
            return Meter.Meters(Fraction.Max(Fraction.Zero, macro - Fraction.Max(Fraction.Zero, patch)));
        if (macro < Fraction.Zero)
            return Meter.Meters(Fraction.Min(Fraction.Zero, macro - Fraction.Min(Fraction.Zero, patch)));
        return Meter.Zero;
    }

    /// <summary>Sub-cell departure with zero-mean missing-macro-slope completion added to bedrock only.</summary>
    public BedDeparture CompletedColumn(int index)
    {
        BedDeparture column = _columns[index];
        if (MissingSlopeXMeters.Meters() == Fraction.Zero && MissingSlopeZMeters.Meters() == Fraction.Zero)
            return column;

        Fraction n = Fraction.Of(Side);
        Fraction half = Fraction.Of(0.5);
        Fraction lx = (Fraction.Of(index % Side) + half) / n - half;
        Fraction lz = (Fraction.Of(index / Side) + half) / n - half;
        Meter rockDeltaMeters = MissingSlopeXMeters * lx + MissingSlopeZMeters * lz;
        return new BedDeparture(column.RockMeters + rockDeltaMeters, column.SoilMeters);
    }

    internal BedDeparture SampleClamped(Fraction lx, Fraction lz)
    {
        int maxIdx = Side - 1;
        Fraction n = Fraction.Of(Side);
        Fraction half = Fraction.Of(0.5);
        Fraction maxCoord = Fraction.Of(maxIdx);
        Fraction u = ((lx + half) * n - half).LimitTo(Fraction.Zero, maxCoord);
        Fraction v = ((lz + half) * n - half).LimitTo(Fraction.Zero, maxCoord);
        int ix0 = Math.Min(u.FloorToInt(), maxIdx - 1);
        int iz0 = Math.Min(v.FloorToInt(), maxIdx - 1);
        Fraction fx = u - Fraction.Of(ix0);
        Fraction fz = v - Fraction.Of(iz0);
        int row0 = iz0 * Side;
        int row1 = row0 + Side;
        BedDeparture a = _columns[row0 + ix0] * (Fraction.One - fx) + _columns[row0 + ix0 + 1] * fx;
        BedDeparture b = _columns[row1 + ix0] * (Fraction.One - fx) + _columns[row1 + ix0 + 1] * fx;
        BedDeparture raw = a * (Fraction.One - fz) + b * fz;
        if (MissingSlopeXMeters.Meters() == Fraction.Zero && MissingSlopeZMeters.Meters() == Fraction.Zero)
            return raw;

        Fraction clampedLx = (u + half) / n - half;
        Fraction clampedLz = (v + half) / n - half;
        Meter rockDeltaMeters = MissingSlopeXMeters * clampedLx + MissingSlopeZMeters * clampedLz;
        return new BedDeparture(raw.RockMeters + rockDeltaMeters, raw.SoilMeters);
    }
}

/// <summary>Symmetric, exact-affine, C0-continuous 2×2 stencil over optional refined bed patches.</summary>
internal readonly struct RefinedBedStencil
{
    public readonly Fraction A00, A10, A01, A11;
    public readonly BedDeparture D00, D10, D01, D11;

    internal RefinedBedStencil(
        Fraction a00, Fraction a10, Fraction a01, Fraction a11,
        BedDeparture d00, BedDeparture d10, BedDeparture d01, BedDeparture d11)
    {
        A00 = a00;
        A10 = a10;
        A01 = a01;
        A11 = a11;
        D00 = d00;
        D10 = d10;
        D01 = d01;
        D11 = d11;
    }

    internal Meter SampleSurface(Meter s00, Meter s10, Meter s01, Meter s11, Meter minLocalSeaLevel)
    {
        Meter z = (s00 + D00.SurfaceMeters) * A00
                + (s10 + D10.SurfaceMeters) * A10
                + (s01 + D01.SurfaceMeters) * A01
                + (s11 + D11.SurfaceMeters) * A11;
        return Meter.Max(minLocalSeaLevel, z);
    }

    internal Meter SampleRegolith(Meter r00, Meter r10, Meter r01, Meter r11)
    {
        return Meter.Max(Meter.Zero, r00 + D00.SoilMeters) * A00
             + Meter.Max(Meter.Zero, r10 + D10.SoilMeters) * A10
             + Meter.Max(Meter.Zero, r01 + D01.SoilMeters) * A01
             + Meter.Max(Meter.Zero, r11 + D11.SoilMeters) * A11;
    }

    internal Meter SampleBedCarve(Meter c00, Meter c10, Meter c01, Meter c11)
    {
        Meter carve = (c00 - D00.SurfaceMeters) * A00
                    + (c10 - D10.SurfaceMeters) * A10
                    + (c01 - D01.SurfaceMeters) * A01
                    + (c11 - D11.SurfaceMeters) * A11;
        return Meter.Max(Meter.Zero, carve);
    }
}

/// <summary>Sparse erosion columns indexed by parent cell in a rectangular output or a single L3 page.</summary>
public sealed class RefinedBed
{
    public static readonly RefinedBed Empty = new(new Dictionary<int, RefinedBedPatch>());
    public IReadOnlyDictionary<int, RefinedBedPatch> Patches { get; }
    public RefinedBed(Dictionary<int, RefinedBedPatch> patches) => Patches = patches;

    internal RefinedBedStencil CreateStencil(int i00, int width, Fraction tx, Fraction tz)
    {
        if (Patches.Count == 0)
            return CreateStencil(null, null, null, null, tx, tz);
        Patches.TryGetValue(i00, out RefinedBedPatch? p00);
        Patches.TryGetValue(i00 + 1, out RefinedBedPatch? p10);
        Patches.TryGetValue(i00 + width, out RefinedBedPatch? p01);
        Patches.TryGetValue(i00 + width + 1, out RefinedBedPatch? p11);
        return CreateStencil(p00, p10, p01, p11, tx, tz);
    }

    internal static RefinedBedStencil CreateStencil(
        StageBL3Container c00, int i00,
        StageBL3Container c10, int i10,
        StageBL3Container c01, int i01,
        StageBL3Container c11, int i11,
        Fraction tx, Fraction tz)
    {
        RefinedBedPatch? p00 = null, p10 = null, p01 = null, p11 = null;
        if (c00.Columns.Patches.Count > 0) c00.Columns.Patches.TryGetValue(i00, out p00);
        if (c10.Columns.Patches.Count > 0) c10.Columns.Patches.TryGetValue(i10, out p10);
        if (c01.Columns.Patches.Count > 0) c01.Columns.Patches.TryGetValue(i01, out p01);
        if (c11.Columns.Patches.Count > 0) c11.Columns.Patches.TryGetValue(i11, out p11);
        return CreateStencil(p00, p10, p01, p11, tx, tz);
    }

    // Each refined parent owns an inner plateau extending to its outermost sub-column center
    // (radius r = 0.5 - 0.5 / Side in parent-cell units; r = 0 for an unrefined parent center).
    // Clamping each corner's effective coordinate to its plateau produces exact affine ramps across
    // mixed refined/unrefined neighbors without creating stair-steps at patch seams. Averaging the
    // Z-first and X-first separable passes restores exact X/Z symmetry on asymmetric corner patterns.
    internal static RefinedBedStencil CreateStencil(
        RefinedBedPatch? p00, RefinedBedPatch? p10,
        RefinedBedPatch? p01, RefinedBedPatch? p11,
        Fraction tx, Fraction tz)
    {
        Fraction f1 = Fraction.One;
        if (p00 is null && p10 is null && p01 is null && p11 is null)
        {
            Fraction invTx = f1 - tx;
            Fraction invTz = f1 - tz;
            return new RefinedBedStencil(
                invTx * invTz, tx * invTz, invTx * tz, tx * tz,
                default, default, default, default);
        }

        Fraction f05 = Fraction.Of(0.5);
        Fraction r00 = p00 is null ? Fraction.Zero : f05 - f05 / Fraction.Of(p00.Side);
        Fraction r10 = p10 is null ? Fraction.Zero : f05 - f05 / Fraction.Of(p10.Side);
        Fraction r01 = p01 is null ? Fraction.Zero : f05 - f05 / Fraction.Of(p01.Side);
        Fraction r11 = p11 is null ? Fraction.Zero : f05 - f05 / Fraction.Of(p11.Side);

        Fraction x00 = Fraction.Min(tx, r00);
        Fraction x01 = Fraction.Min(tx, r01);
        Fraction x10 = Fraction.Max(tx, f1 - r10);
        Fraction x11 = Fraction.Max(tx, f1 - r11);

        Fraction z00 = Fraction.Min(tz, r00);
        Fraction z10 = Fraction.Min(tz, r10);
        Fraction z01 = Fraction.Max(tz, f1 - r01);
        Fraction z11 = Fraction.Max(tz, f1 - r11);

        // Z-first pass
        Fraction wz0 = ((tz - z00) / (z01 - z00)).Limit01();
        Fraction wz1 = ((tz - z10) / (z11 - z10)).Limit01();
        Fraction xL = (f1 - wz0) * x00 + wz0 * x01;
        Fraction xR = (f1 - wz1) * x10 + wz1 * x11;
        Fraction wx = ((tx - xL) / (xR - xL)).Limit01();
        Fraction az00 = (f1 - wx) * (f1 - wz0);
        Fraction az01 = (f1 - wx) * wz0;
        Fraction az10 = wx * (f1 - wz1);
        Fraction az11 = wx * wz1;

        // X-first pass
        Fraction wx0 = ((tx - x00) / (x10 - x00)).Limit01();
        Fraction wx1 = ((tx - x01) / (x11 - x01)).Limit01();
        Fraction zT = (f1 - wx0) * z00 + wx0 * z10;
        Fraction zB = (f1 - wx1) * z01 + wx1 * z11;
        Fraction wz = ((tz - zT) / (zB - zT)).Limit01();
        Fraction ax00 = (f1 - wz) * (f1 - wx0);
        Fraction ax10 = (f1 - wz) * wx0;
        Fraction ax01 = wz * (f1 - wx1);
        Fraction ax11 = wz * wx1;

        Fraction a00 = (az00 + ax00) * f05;
        Fraction a10 = (az10 + ax10) * f05;
        Fraction a01 = (az01 + ax01) * f05;
        Fraction a11 = (az11 + ax11) * f05;

        BedDeparture d00 = p00 is not null && a00 > Fraction.Zero ? p00.SampleClamped(tx, tz) : default;
        BedDeparture d10 = p10 is not null && a10 > Fraction.Zero ? p10.SampleClamped(tx - f1, tz) : default;
        BedDeparture d01 = p01 is not null && a01 > Fraction.Zero ? p01.SampleClamped(tx, tz - f1) : default;
        BedDeparture d11 = p11 is not null && a11 > Fraction.Zero ? p11.SampleClamped(tx - f1, tz - f1) : default;

        return new RefinedBedStencil(a00, a10, a01, a11, d00, d10, d01, d11);
    }
}
