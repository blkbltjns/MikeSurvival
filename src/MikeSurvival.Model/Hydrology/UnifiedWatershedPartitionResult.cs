using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Catchments selected by a request. Each surveyed L7 sector has an independent
/// receiver map. Only its last in-sector outlets carry boundary conditions.
/// </summary>
public sealed class UnifiedWatershedPartitionResult
{
    private readonly GeologicalWatershed? _survey;
    private readonly Dictionary<(long X, long Z), UnifiedWatershedPartitionResult>? _sectors;
    private readonly UnifiedWatershedPartitionResult[]? _orderedSectors;
    private readonly Dictionary<UnifiedSubBasinId, UnifiedSubBasinDescriptor> _byId;
    private readonly (long Ix, long Iz)[]? _upslopeCells;
    private readonly (long Ix, long Iz)[]? _sideLeakCells;

    internal GeologicalWatershed Ground => _survey ??
        throw new InvalidOperationException("A single-sector watershed survey is required.");

    private UnifiedWatershedPartitionResult? Owner(long ix, long iz)
    {
        if (_sectors == null) return this;
        if (_sectors.TryGetValue(
            (WorldGrid.ParentCoord(ix, WorldGrid.LevelsL7ToL3),
             WorldGrid.ParentCoord(iz, WorldGrid.LevelsL7ToL3)),
            out var owner))
        {
            return owner;
        }
        if (_orderedSectors != null)
        {
            for (int i = 0; i < _orderedSectors.Length; i++)
            {
                var candidate = _orderedSectors[i];
                if (candidate._survey is { } survey && survey.TryGetOutlet(ix, iz, out _))
                    return candidate;
            }
        }
        return null;
    }

    /// <summary>Explicit pour-point delineation for diagnostic studies.</summary>
    public UnifiedSubBasinDescriptor WatershedAtOutlet(long ix, long iz)
        => (Owner(ix, iz) ?? throw new ArgumentOutOfRangeException(nameof(ix))).Ground.AtOutlet(ix, iz);

    public bool TryGetOutlet(long ix, long iz, out (long X, long Z) outlet)
    {
        outlet = default;
        return Owner(ix, iz)?._survey is { } survey && survey.TryGetOutlet(ix, iz, out outlet);
    }

    public (long X, long Z) Exterior(long ix, long iz)
        => TryGetOutlet(ix, iz, out var outlet) ? outlet :
            throw new ArgumentOutOfRangeException(nameof(ix), "Page does not contribute to the requested sector.");

    public UnifiedSubBasinDescriptor WatershedAt(long ix, long iz)
    {
        var (x, z) = Exterior(ix, iz);
        return WatershedAtOutlet(x, z);
    }

    public IReadOnlyList<UnifiedSubBasinDescriptor> SubBasins { get; }
    public UnifiedSubBasinDescriptor TargetSubBasin { get; }
    public AreaM2 FullWatershedAreaM2 { get; }
    public AreaM2 AreaConservationErrorM2 { get; }
    public int UpslopeEdgeCount { get; }
    public int SideLeakCount { get; }
    public long MaxDenseBBox2mCells { get; }

    internal UnifiedWatershedPartitionResult(
        IReadOnlyList<UnifiedSubBasinDescriptor> subBasins,
        UnifiedSubBasinDescriptor targetSubBasin,
        AreaM2 fullWatershedAreaM2,
        AreaM2 areaConservationErrorM2,
        int upslopeEdgeCount,
        int sideLeakCount,
        long maxDenseBBox2mCells,
        GeologicalWatershed? survey,
        Dictionary<(long X, long Z), UnifiedWatershedPartitionResult>? sectors = null,
        UnifiedWatershedPartitionResult[]? orderedSectors = null,
        (long Ix, long Iz)[]? upslopeCells = null,
        (long Ix, long Iz)[]? sideLeakCells = null)
    {
        _survey = survey;
        _sectors = sectors;
        _orderedSectors = orderedSectors;
        _upslopeCells = upslopeCells;
        _sideLeakCells = sideLeakCells;
        SubBasins = subBasins;
        TargetSubBasin = targetSubBasin;
        FullWatershedAreaM2 = fullWatershedAreaM2;
        AreaConservationErrorM2 = areaConservationErrorM2;
        UpslopeEdgeCount = upslopeEdgeCount;
        SideLeakCount = sideLeakCount;
        MaxDenseBBox2mCells = maxDenseBBox2mCells;

        _byId = new Dictionary<UnifiedSubBasinId, UnifiedSubBasinDescriptor>(subBasins.Count);
        foreach (var domain in subBasins)
            _byId.Add(domain.Id, domain);
    }

    public bool TryGetSubBasin(UnifiedSubBasinId id, out UnifiedSubBasinDescriptor? descriptor)
        => _byId.TryGetValue(id, out descriptor);

    public bool TryGetSubBasinAtL3(long l3x, long l3z, out UnifiedSubBasinDescriptor? descriptor)
    {
        descriptor = null;
        return TryGetOutlet(l3x, l3z, out var outlet) &&
            TryGetSubBasin(UnifiedSubBasinId.FromPourPoint(outlet.X, outlet.Z), out descriptor);
    }

    /// <summary>
    /// Keep overlapping contributors in their own surveys while deduplicating
    /// multi-sector union area and diagnostic cell counts.
    /// </summary>
    internal static UnifiedWatershedPartitionResult Combine(
        Dictionary<(long X, long Z), UnifiedWatershedPartitionResult> sectors,
        long targetX,
        long targetZ)
    {
        var keys = new (long X, long Z)[sectors.Count];
        int ki = 0;
        foreach (var key in sectors.Keys) keys[ki++] = key;
        Array.Sort(keys, static (a, b) =>
        {
            int cmp = a.Z.CompareTo(b.Z);
            return cmp != 0 ? cmp : a.X.CompareTo(b.X);
        });

        var ordered = new UnifiedWatershedPartitionResult[keys.Length];
        var all = new List<UnifiedSubBasinDescriptor>();
        var uniqueCells = new HashSet<(long Ix, long Iz)>();
        HashSet<(long Ix, long Iz)>? uniqueUpslope = null;
        HashSet<(long Ix, long Iz)>? uniqueLeaks = null;
        AreaM2 error = AreaM2.Zero;
        long maxCells = 0;
        for (int i = 0; i < keys.Length; i++)
        {
            var part = sectors[keys[i]];
            ordered[i] = part;
            all.AddRange(part.SubBasins);
            foreach (var domain in part.SubBasins)
            {
                foreach (var cell in domain.InteriorL3Cells)
                    uniqueCells.Add(cell);
            }
            if (part._upslopeCells is { Length: > 0 } uCells)
            {
                uniqueUpslope ??= new HashSet<(long Ix, long Iz)>();
                foreach (var c in uCells) uniqueUpslope.Add(c);
            }
            if (part._sideLeakCells is { Length: > 0 } lCells)
            {
                uniqueLeaks ??= new HashSet<(long Ix, long Iz)>();
                foreach (var c in lCells) uniqueLeaks.Add(c);
            }
            error += part.AreaConservationErrorM2;
            maxCells = Math.Max(maxCells, part.MaxDenseBBox2mCells);
        }

        AreaM2 fullArea = UnifiedWatershedConstants.MacroCellAreaM2 * Fraction.Of(uniqueCells.Count);
        var owner = sectors[(
            WorldGrid.ParentCoord(targetX, WorldGrid.LevelsL7ToL3),
            WorldGrid.ParentCoord(targetZ, WorldGrid.LevelsL7ToL3))];
        return new UnifiedWatershedPartitionResult(
            all,
            owner.TargetSubBasin,
            fullArea,
            error,
            uniqueUpslope?.Count ?? 0,
            uniqueLeaks?.Count ?? 0,
            maxCells,
            survey: null,
            sectors: sectors,
            orderedSectors: ordered);
    }
}
