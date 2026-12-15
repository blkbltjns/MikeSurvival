using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// The frozen Stage A flow map, indexed before live simulation storage is
/// partitioned. A query at a given outlet includes every contributing cell.
/// </summary>
public sealed class GeologicalWatershed
{
    private readonly long _west, _north;
    private readonly int _width;
    private readonly int[] _down, _start, _up, _outlet;
    private readonly Fraction[] _height;
    private const int Side = WorldGrid.Cells2mPerL3;
    private readonly ConcurrentDictionary<(long X,long Z),UnifiedSubBasinDescriptor> _domains = new();

    internal GeologicalWatershed(long west, long north, int width, int[] down, int[] start,
        int[] up, int[] outlet, Fraction[] height)
    {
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
            throw new ArgumentOutOfRangeException(nameof(x), "Outlet lies outside the Stage A survey.");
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
        int c = _down[Index(x,z)];
        return c < 0 ? null : (_west + c % _width, _north + c / _width);
    }

    public UnifiedSubBasinDescriptor AtOutlet(VoronoiRockiesTerrain survey, long x, long z)
        => _domains.GetOrAdd((x,z), point => Trace(survey,point.X,point.Z));

    private UnifiedSubBasinDescriptor Trace(VoronoiRockiesTerrain survey, long x, long z)
    {
        int outlet = Index(x,z);
        var cells = new List<(long Ix, long Iz)>();
        var todo = new Stack<int>();
        todo.Push(outlet);
        long minX = x, maxX = x, minZ = z, maxZ = z;
        Fraction low = _height[outlet], high = low;
        while (todo.Count != 0)
        {
            int c = todo.Pop();
            long ix = _west + c % _width, iz = _north + c / _width;
            minX = Math.Min(minX,ix);
            maxX = Math.Max(maxX,ix);
            minZ = Math.Min(minZ,iz);
            maxZ = Math.Max(maxZ,iz);
            low = Fraction.Min(low, _height[c]);
            high = Fraction.Max(high, _height[c]);
            cells.Add((ix,iz));
            for (int j = _start[c]; j < _start[c+1]; ++j) todo.Push(_up[j]);
        }

        long originX = minX-1, originZ = minZ-1;
        int Width(long span) => checked((int)(((span+3)*Side+15)/16*16));
        int width = Width(maxX-minX), height = Width(maxZ-minZ);
        Meter dx = WorldGrid.L0Meters;
        Meter westMeters = WorldGrid.CoordMinMeters(WorldGridLevel.L3,originX);
        Meter northMeters = WorldGrid.CoordMinMeters(WorldGridLevel.L3,originZ);
        int next = _down[outlet];
        int sx = next >= 0 ? next%_width-outlet%_width
            : outlet%_width == 0 ? -1 : outlet%_width == _width-1 ? 1 : 0;
        int sz = next >= 0 ? next/_width-outlet/_width
            : sx != 0 ? 0 : outlet/_width == 0 ? -1 : 1;
        if (Math.Abs(sx)+Math.Abs(sz)!=1)
            throw new InvalidOperationException("Survey outlet needs one exterior face.");

        int px = 0, pz = 0;
        Meter? controlAslMeters = null;
        Meter sillAslMeters = Meter.Zero;
        Meter throatAslMeters = Meter.Zero;
        for (int k=0; k<Side; k++)
        {
            int Face(int dir) => dir == 0 ? k : dir < 0 ? 0 : Side-1;
            int cx = checked((int)((x-originX)*Side)+Face(sx));
            int cz = checked((int)((z-originZ)*Side)+Face(sz));
            Meter mx = westMeters + dx*Fraction.Of(cx*2+1)/Fraction.Of(2);
            Meter mz = northMeters + dx*Fraction.Of(cz*2+1)/Fraction.Of(2);
            Meter inside = survey.SampleElevationAslMeters(mx,mz);
            Meter outside = survey.SampleElevationAslMeters(mx+dx*Fraction.Of(sx),mz+dx*Fraction.Of(sz));
            Meter sill = Meter.Max(inside,outside);
            if (controlAslMeters.HasValue && sill >= sillAslMeters) continue;
            px = cx;
            pz = cz;
            throatAslMeters = inside;
            sillAslMeters = sill;
            controlAslMeters = outside;
        }

        long count = (long)cells.Count * Side * Side;
        var area = StageBPhysicsConstants.CellAreaM2 * Fraction.Of(count);
        return new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(x,z),
            westMeters,northMeters,width,height,dx,area,area,count,px,pz,
            Meter.Min(Meter.Meters(low),throatAslMeters),Meter.Max(Meter.Meters(high),throatAslMeters),throatAslMeters,
            minX,maxX,minZ,maxZ,originX,originZ,cells.ToArray(),x,z,
            DischargeM3PerSec.FromRunoff(StageBPhysicsConstants.FormativeRunoffRateMps,area),
            outletControlAslMeters:controlAslMeters,outletControlDistanceMeters:dx,
            outletStepX:sx,outletStepZ:sz);
    }
}
