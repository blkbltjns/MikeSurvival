using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// The frozen geological flow map, indexed before live simulation storage is
/// partitioned. A query at a given outlet includes every contributing cell.
/// </summary>
public sealed class GeologicalWatershed
{
    private readonly VoronoiRockiesTerrain _survey;
    private readonly long _west, _north;
    private readonly int _width;
    private readonly int[] _down, _start, _up, _outlet;
    private readonly Meter[] _height;
    private const int Side = WorldGrid.L0PerL3Axis;
    private readonly ConcurrentDictionary<(long X, long Z), UnifiedSubBasinDescriptor> _domains = new();

    internal GeologicalWatershed(
        VoronoiRockiesTerrain survey,
        long west,
        long north,
        int width,
        int[] down,
        int[] start,
        int[] up,
        int[] outlet,
        Meter[] height)
    {
        _survey = survey ?? throw new ArgumentNullException(nameof(survey));
        _west = west;
        _north = north;
        _width = width;
        _down = down;
        _start = start;
        _up = up;
        _outlet = outlet;
        _height = height;
    }

    private int Index(long x, long z)
    {
        long col = x - _west, row = z - _north;
        if ((ulong)col >= (ulong)_width || (ulong)row >= (ulong)(_down.Length / _width))
            throw new ArgumentOutOfRangeException(nameof(x), "Outlet lies outside the surveyed watershed grid.");
        return (int)(row * _width + col);
    }

    internal bool TryGetOutlet(long x, long z, out (long X, long Z) outlet)
    {
        long col = x - _west, row = z - _north;
        if ((ulong)col < (ulong)_width && (ulong)row < (ulong)(_down.Length / _width))
        {
            int c = _outlet[row * _width + col];
            if (c >= 0)
            {
                outlet = (_west + c % _width, _north + c / _width);
                return true;
            }
        }
        outlet = default;
        return false;
    }

    internal (long X, long Z)? Receiver(long x, long z)
    {
        int c = _down[Index(x, z)];
        return c < 0 ? null : (_west + c % _width, _north + c / _width);
    }

    public UnifiedSubBasinDescriptor AtOutlet(long x, long z)
        => _domains.GetOrAdd((x, z), point => Trace(point.X, point.Z));

    private Meter FindFaceLowestSill(
        long x,
        long z,
        long originX,
        long originZ,
        Meter westMeters,
        Meter northMeters,
        Meter dx,
        int sx,
        int sz,
        out int px,
        out int pz,
        out Meter throatAslMeters,
        out Meter? controlAslMeters)
    {
        px = 0;
        pz = 0;
        throatAslMeters = Meter.Zero;
        controlAslMeters = null;
        Meter sillAslMeters = Meter.Zero;
        for (int k = 0; k < Side; k++)
        {
            int Face(int dir) => dir == 0 ? k : dir < 0 ? 0 : Side - 1;
            int cx = checked((int)((x - originX) * Side) + Face(sx));
            int cz = checked((int)((z - originZ) * Side) + Face(sz));
            Meter mx = westMeters + dx * Fraction.Of(cx * 2 + 1) / Fraction.Of(2);
            Meter mz = northMeters + dx * Fraction.Of(cz * 2 + 1) / Fraction.Of(2);
            Meter inside = _survey.SampleElevationAslMeters(mx, mz);
            Meter outside = _survey.SampleElevationAslMeters(mx + dx * Fraction.Of(sx), mz + dx * Fraction.Of(sz));
            Meter sill = Meter.Max(inside, outside);
            if (controlAslMeters.HasValue && sill >= sillAslMeters) continue;
            px = cx;
            pz = cz;
            throatAslMeters = inside;
            sillAslMeters = sill;
            controlAslMeters = outside;
        }
        return sillAslMeters;
    }

    private UnifiedSubBasinDescriptor Trace(long x, long z)
    {
        int outlet = Index(x, z);
        var cells = new List<(long Ix, long Iz)>();
        var todo = new Stack<int>();
        todo.Push(outlet);
        long minX = x, maxX = x, minZ = z, maxZ = z;
        Meter low = _height[outlet], high = low;
        while (todo.Count != 0)
        {
            int c = todo.Pop();
            long ix = _west + c % _width, iz = _north + c / _width;
            minX = Math.Min(minX, ix);
            maxX = Math.Max(maxX, ix);
            minZ = Math.Min(minZ, iz);
            maxZ = Math.Max(maxZ, iz);
            low = Meter.Min(low, _height[c]);
            high = Meter.Max(high, _height[c]);
            cells.Add((ix, iz));
            for (int j = _start[c]; j < _start[c + 1]; ++j) todo.Push(_up[j]);
        }

        long originX = minX - 1, originZ = minZ - 1;
        static int GridSpan(long span) => checked((int)(((span + 3) * Side + 15) / 16 * 16));
        int width = GridSpan(maxX - minX), height = GridSpan(maxZ - minZ);
        Meter dx = WorldGrid.L0Meters;
        Meter westMeters = WorldGrid.CoordMinMeters(WorldGridLevel.L3, originX);
        Meter northMeters = WorldGrid.CoordMinMeters(WorldGridLevel.L3, originZ);

        int col = outlet % _width;
        int row = outlet / _width;
        int rows = _down.Length / _width;
        int next = _down[outlet];
        int sx, sz;
        if (next >= 0)
        {
            sx = next % _width - col;
            sz = next / _width - row;
        }
        else
        {
            int candSx = col == 0 ? -1 : col == _width - 1 ? 1 : 0;
            int candSz = row == 0 ? -1 : row == rows - 1 ? 1 : 0;
            if (candSx != 0 && candSz != 0)
            {
                Meter xSill = FindFaceLowestSill(x, z, originX, originZ, westMeters, northMeters, dx, candSx, 0,
                    out _, out _, out _, out _);
                Meter zSill = FindFaceLowestSill(x, z, originX, originZ, westMeters, northMeters, dx, 0, candSz,
                    out _, out _, out _, out _);
                if (zSill < xSill) { sx = 0; sz = candSz; }
                else { sx = candSx; sz = 0; }
            }
            else
            {
                sx = candSx;
                sz = candSz;
            }
        }
        if (Math.Abs(sx) + Math.Abs(sz) != 1)
            throw new InvalidOperationException("Survey outlet needs one exterior face.");

        FindFaceLowestSill(x, z, originX, originZ, westMeters, northMeters, dx, sx, sz,
            out int px, out int pz, out Meter throatAslMeters, out Meter? controlAslMeters);

        long count = (long)cells.Count * Side * Side;
        AreaM2 area = StageBPhysicsConstants.CellAreaM2 * Fraction.Of(count);
        var gridBounds = new UnifiedSubBasinGridBounds(westMeters, northMeters, width, height, dx);
        var l3Extent = new UnifiedSubBasinL3Extent(
            minX, maxX, minZ, maxZ, originX, originZ, x, z, cells.ToArray());
        var outletFaces = new[]
        {
            new UnifiedOutletFace(checked(pz * width + px), sx, sz, controlAslMeters, dx)
        };
        return new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(x, z),
            gridBounds,
            area,
            count,
            px,
            pz,
            Meter.Min(low, throatAslMeters),
            Meter.Max(high, throatAslMeters),
            throatAslMeters,
            outletFaces,
            l3Extent,
            DischargeM3PerSec.FromRunoff(StageBPhysicsConstants.FormativeRunoffRateMps, area));
    }
}
