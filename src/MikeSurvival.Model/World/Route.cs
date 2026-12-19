using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>One uniform stretch of the route: its length, its grade in route
/// order — rise over run, positive where the ground climbs as position
/// increases — and the surface name the body's terrain table is keyed by.</summary>
public sealed record Stretch(Meter LengthMeters, GradePct GradePct,
    string SurfaceName);

/// <summary>
/// The route the survivor travels: an ordered list of stretches from the
/// near end to the far end, with the ground's geometry over them — where a
/// position falls, how much stretch is left in a direction of travel, the
/// grade facing that direction, the surface underfoot, and the height the
/// grades put the ground at. The route is data: it never changes once
/// built, and nothing on it advances time. Position is meters from the near
/// end, held inside the route: a position past an end reads the end.
/// </summary>
public sealed class Route
{
    private readonly Stretch[] _stretches;
    private readonly Meter[] _starts;

    public Route(IReadOnlyList<Stretch> stretches)
    {
        if (stretches is null || stretches.Count == 0)
            throw new ArgumentException("A route needs at least one stretch.", nameof(stretches));
        _stretches = new Stretch[stretches.Count];
        _starts = new Meter[stretches.Count];
        Meter walkedMeters = Meter.Zero;
        for (int i = 0; i < stretches.Count; i++)
        {
            Stretch stretch = stretches[i]
                ?? throw new ArgumentException("Route stretches cannot contain null entries.", nameof(stretches));
            if (stretch.LengthMeters <= Meter.Zero)
                throw new ArgumentException("A stretch needs a positive length.", nameof(stretches));
            if (string.IsNullOrWhiteSpace(stretch.SurfaceName))
                throw new ArgumentException("A stretch needs a non-empty surface name.", nameof(stretches));
            _stretches[i] = stretch;
            _starts[i] = walkedMeters;
            walkedMeters += stretch.LengthMeters;
        }
        TotalMeters = walkedMeters;
    }

    public IReadOnlyList<Stretch> Stretches => _stretches;

    /// <summary>The whole route's length, near end to far end.</summary>
    public Meter TotalMeters { get; }

    /// <summary>Where a position falls: which stretch, and how far into it.
    /// Direction-aware at stretch boundaries so walking backwards (-1) onto a
    /// seam enters the preceding stretch rather than stalling at offset 0.</summary>
    public (int StretchIndex, Meter OffsetMeters) Locate(Meter positionMeters, int direction = 1)
    {
        Meter clampedMeters = positionMeters < Meter.Zero ? Meter.Zero
            : positionMeters > TotalMeters ? TotalMeters : positionMeters;
        if (direction < 0)
        {
            for (int i = _stretches.Length - 1; i >= 0; i--)
            {
                if (clampedMeters > _starts[i])
                    return (i, clampedMeters - _starts[i]);
            }
            return (0, Meter.Zero);
        }
        for (int i = _stretches.Length - 1; i >= 0; i--)
        {
            if (clampedMeters >= _starts[i])
                return (i, clampedMeters - _starts[i]);
        }
        return (0, Meter.Zero);
    }

    /// <summary>How much stretch is left ahead of a position traveling in a
    /// direction: +1 toward the far end, -1 back toward the near end, zero
    /// for a standing direction.</summary>
    public Meter DistanceToStretchEdgeMeters(Meter positionMeters, int direction)
    {
        if (direction == 0)
            return Meter.Zero;
        (int index, Meter offsetMeters) = Locate(positionMeters, direction);
        Meter remainingMeters = direction > 0
            ? _stretches[index].LengthMeters - offsetMeters
            : offsetMeters;
        return remainingMeters < Meter.Zero ? Meter.Zero : remainingMeters;
    }

    /// <summary>The grade of the ground underfoot, signed for the direction
    /// of travel: positive climbing, negative descending. When stationary
    /// (<paramref name="direction"/> == 0), returns 0% travel grade rather than
    /// local stretch slope steepness.</summary>
    public GradePct GradeFacingPct(Meter positionMeters, int direction)
    {
        if (direction == 0)
            return GradePct.Zero;
        (int index, _) = Locate(positionMeters, direction);
        GradePct gradePct = _stretches[index].GradePct;
        return direction > 0 ? gradePct : -gradePct;
    }

    /// <summary>The surface name underfoot, the body's terrain table's key.</summary>
    public string SurfaceAt(Meter positionMeters, int direction = 1)
    {
        (int index, _) = Locate(positionMeters, direction);
        return _stretches[index].SurfaceName;
    }

    /// <summary>The height of the ground above the near end, accumulated
    /// stretch by stretch from the grades.</summary>
    public Meter ElevationAtMeters(Meter positionMeters)
    {
        (int heldIndex, Meter intoMeters) = Locate(positionMeters);
        Meter riseMeters = Meter.Zero;
        for (int i = 0; i <= heldIndex; i++)
        {
            Meter runMeters = i < heldIndex ? _stretches[i].LengthMeters
                : intoMeters < _stretches[i].LengthMeters ? intoMeters
                : _stretches[i].LengthMeters;
            riseMeters += runMeters * _stretches[i].GradePct;
        }
        return riseMeters;
    }

    /// <summary>The stretch holding a position for the given direction of travel.</summary>
    public Stretch StretchAt(Meter positionMeters, int direction = 1)
    {
        (int index, _) = Locate(positionMeters, direction);
        return _stretches[index];
    }
}
