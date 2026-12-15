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

/// <summary>World-axis aligned, equal-area columns. The basis has zero support a half spacing beyond the edge.</summary>
public sealed class RefinedBedPatch
{
    private readonly BedDeparture[] _columns;
    public int Side { get; }

    /// <summary>Water volume divided by projected parent area at the specified stage.</summary>
    public Meter StorageDepthMeters(Meter stageMeters, Meter meanBedMeters)
    {
        Meter headMeters = stageMeters - meanBedMeters;
        Meter sumMeters = Meter.Zero;
        for (int i=0; i<_columns.Length; ++i)
            sumMeters += Meter.Max(Meter.Zero, headMeters - _columns[i].SurfaceMeters);
        return sumMeters / Fraction.Of(_columns.Length);
    }
    public BedDeparture this[int index] => _columns[index];

    public RefinedBedPatch(int side, BedDeparture[] columns)
    {
        if ((side != 4 && side != 8) || columns.Length != side * side)
            throw new ArgumentException("Expected one 4×4 or 8×8 bed patch.", nameof(columns));
        Side = side;
        _columns = columns;
    }

    private BedDeparture At(int x, int z)
        => (uint)x < (uint)Side && (uint)z < (uint)Side ? _columns[z * Side + x] : default;

    internal BedDeparture Sample(Fraction x, Fraction z)
    {
        Fraction n = Fraction.Of(Side);
        Fraction half = Fraction.Of(0.5);
        Fraction u = (x + half) * n - half;
        Fraction v = (z + half) * n - half;
        int ix = u.FloorToInt(), iz = v.FloorToInt();
        if (ix < -1 || iz < -1 || ix >= Side || iz >= Side) return default;
        Fraction tx = u - Fraction.Of(ix), tz = v - Fraction.Of(iz);
        BedDeparture a = At(ix, iz) * (Fraction.One - tx) + At(ix + 1, iz) * tx;
        BedDeparture b = At(ix, iz + 1) * (Fraction.One - tx) + At(ix + 1, iz + 1) * tx;
        return a * (Fraction.One - tz) + b * tz;
    }
}

/// <summary>Sparse erosion columns indexed by parent cell in a rectangular output or a single L3 page.</summary>
public sealed class RefinedBed
{
    public static readonly RefinedBed Empty = new(new Dictionary<int, RefinedBedPatch>());
    public IReadOnlyDictionary<int, RefinedBedPatch> Patches { get; }
    public RefinedBed(Dictionary<int, RefinedBedPatch> patches) => Patches = patches;

    private BedDeparture At(int index, Fraction tx, Fraction tz)
        => Patches.TryGetValue(index, out var patch) ? patch.Sample(tx, tz) : default;

    internal BedDeparture Sample(int i00, int width, Fraction tx, Fraction tz)
    {
        if (Patches.Count == 0) return default;
        return At(i00, tx, tz) + At(i00 + 1, tx - Fraction.One, tz)
            + At(i00 + width, tx, tz - Fraction.One) + At(i00 + width + 1, tx - Fraction.One, tz - Fraction.One);
    }

    internal static BedDeparture SamplePages(
        StageBL3Container c00, int i00, StageBL3Container c10, int i10,
        StageBL3Container c01, int i01, StageBL3Container c11, int i11, Fraction tx, Fraction tz)
    {
        if (c00.Columns == Empty && c10.Columns == Empty && c01.Columns == Empty && c11.Columns == Empty)
            return default;
        return c00.Columns.At(i00, tx, tz) + c10.Columns.At(i10, tx - Fraction.One, tz)
            + c01.Columns.At(i01, tx, tz - Fraction.One) + c11.Columns.At(i11, tx - Fraction.One, tz - Fraction.One);
    }
}
