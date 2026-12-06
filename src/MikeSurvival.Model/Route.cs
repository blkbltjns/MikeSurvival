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
/// built, and nothing on it advances time. Position is metres from the near
/// end, held inside the route: a position past an end reads the end.
/// </summary>
public sealed class Route
{
    private readonly Stretch[] _stretches;
    private readonly Meter[] _starts;

    public Route(System.Collections.Generic.IReadOnlyList<Stretch> Stretches)
    {
        if (Stretches is null || Stretches.Count == 0)
            throw new System.ArgumentException(
                "A route needs at least one stretch.", nameof(Stretches));
        _stretches = new Stretch[Stretches.Count];
        _starts = new Meter[Stretches.Count];
        Meter Walked = Meter.Zero;
        for (int i = 0; i < Stretches.Count; i++)
        {
            Stretch Stretch = Stretches[i];
            if (Stretch.LengthMeters <= Meter.Zero)
                throw new System.ArgumentException(
                    "A stretch needs a positive length.", nameof(Stretches));
            _stretches[i] = Stretch;
            _starts[i] = Walked;
            Walked += Stretch.LengthMeters;
        }
        TotalMeters = Walked;
    }

    public System.Collections.Generic.IReadOnlyList<Stretch> Stretches => _stretches;

    /// <summary>The whole route's length, near end to far end.</summary>
    public Meter TotalMeters { get; }

    /// <summary>Where a position falls: which stretch, and how far into it.
    /// Direction-aware at stretch boundaries so walking backwards (-1) onto a
    /// seam enters the preceding stretch rather than stalling at offset 0.</summary>
    public (int StretchIndex, Meter OffsetMeters) Locate(Meter PositionMeters, int Direction = 1)
    {
        Meter Position = PositionMeters < Meter.Zero ? Meter.Zero
            : PositionMeters > TotalMeters ? TotalMeters : PositionMeters;
        if (Direction < 0)
        {
            for (int i = _stretches.Length - 1; i >= 0; i--)
            {
                if (Position > _starts[i])
                    return (i, Position - _starts[i]);
            }
            return (0, Meter.Zero);
        }
        for (int i = _stretches.Length - 1; i >= 0; i--)
        {
            if (Position >= _starts[i])
                return (i, Position - _starts[i]);
        }
        return (0, Meter.Zero);
    }

    /// <summary>The position the given stretch begins at.</summary>
    public Meter StartOfStretch(int StretchIndex)
        => _starts[StretchIndex];

    /// <summary>How much stretch is left ahead of a position travelling in a
    /// direction: +1 toward the far end, −1 back toward the near end, zero
    /// for a standing direction.</summary>
    public Meter DistanceToStretchEdge(Meter PositionMeters, int Direction)
    {
        if (Direction == 0)
            return Meter.Zero;
        (int Index, Meter Offset) = Locate(PositionMeters, Direction);
        Meter Left = Direction > 0
            ? _stretches[Index].LengthMeters - Offset
            : Offset;
        return Left < Meter.Zero ? Meter.Zero : Left;
    }

    /// <summary>The grade of the ground underfoot, signed for the direction
    /// of travel: positive climbing, negative descending.</summary>
    public GradePct GradeFacing(Meter PositionMeters, int Direction)
    {
        if (Direction == 0)
            return GradePct.Pct(0.0);
        (int Index, _) = Locate(PositionMeters, Direction);
        GradePct Grade = _stretches[Index].GradePct;
        return Direction > 0 ? Grade : -Grade;
    }

    /// <summary>The surface name underfoot, the body's terrain table's key.</summary>
    public string SurfaceAt(Meter PositionMeters, int Direction = 1)
    {
        (int Index, _) = Locate(PositionMeters, Direction);
        return _stretches[Index].SurfaceName;
    }

    /// <summary>The height of the ground above the near end, accumulated
    /// stretch by stretch from the grades.</summary>
    public Meter ElevationAt(Meter PositionMeters)
    {
        (int Held, Meter Into) = Locate(PositionMeters);
        Meter Rise = Meter.Zero;
        for (int i = 0; i <= Held; i++)
        {
            Meter Run = i < Held ? _stretches[i].LengthMeters
                : Into < _stretches[i].LengthMeters ? Into
                : _stretches[i].LengthMeters;
            Rise += Run * _stretches[i].GradePct.Fraction();
        }
        return Rise;
    }

    /// <summary>The stretch holding a position for the given direction of travel.</summary>
    public Stretch StretchAt(Meter PositionMeters, int Direction = 1)
    {
        (int Index, _) = Locate(PositionMeters, Direction);
        return _stretches[Index];
    }
}
