using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Catchments selected by a request. Each surveyed L7 sector has an independent
/// receiver map. Only its last in-sector outlets carry boundary conditions.
/// </summary>
public sealed class UnifiedWatershedPartitionResult
{
    private readonly GeologicalWatershed? _survey;
    internal GeologicalWatershed Ground => _survey ??
        throw new InvalidOperationException("A single Stage A survey is required.");
    private readonly Dictionary<(long X,long Z),UnifiedWatershedPartitionResult>? _sectors;
    private UnifiedWatershedPartitionResult? Owner(long ix,long iz)
    {
        if (_sectors == null) return this;
        _sectors.TryGetValue((WorldGrid.ParentCoord(ix,WorldGrid.LevelsL7ToL3),WorldGrid.ParentCoord(iz,WorldGrid.LevelsL7ToL3)),out var owner);
        return owner;
    }

    /// <summary>Explicit pour-point delineation for diagnostic studies.</summary>
    public UnifiedSubBasinDescriptor WatershedAtOutlet(VoronoiRockiesTerrain terrain, long ix, long iz)
        => (Owner(ix,iz) ?? throw new ArgumentOutOfRangeException(nameof(ix))).Ground.AtOutlet(terrain,ix,iz);

    public bool TryGetOutlet(long ix,long iz,out (long X,long Z) outlet)
    {
        outlet = default;
        return Owner(ix,iz)?._survey is { } survey && survey.TryGetOutlet(ix,iz,out outlet);
    }

    public (long X,long Z) Exterior(long ix,long iz)
        => TryGetOutlet(ix,iz,out var outlet) ? outlet :
            throw new ArgumentOutOfRangeException(nameof(ix), "Page does not contribute to the requested sector.");

    public UnifiedSubBasinDescriptor WatershedAt(VoronoiRockiesTerrain survey, long ix, long iz)
    {
        var (x,z) = Exterior(ix,iz);
        return WatershedAtOutlet(survey,x,z);
    }

    private readonly Dictionary<UnifiedSubBasinId, UnifiedSubBasinDescriptor> _byId;

    public IReadOnlyList<UnifiedSubBasinDescriptor> SubBasins { get; }
    public UnifiedSubBasinDescriptor TargetSubBasin { get; }
    public UnifiedSubBasinId[] CoveringSubBasinIds { get; }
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
        UnifiedSubBasinId[] coveringSubBasinIds, GeologicalWatershed? survey,
        Dictionary<(long X,long Z),UnifiedWatershedPartitionResult>? sectors = null)
    {
        _survey = survey;
        _sectors = sectors;
        SubBasins = subBasins;
        TargetSubBasin = targetSubBasin;
        CoveringSubBasinIds = coveringSubBasinIds;
        FullWatershedAreaM2 = fullWatershedAreaM2;
        AreaConservationErrorM2 = areaConservationErrorM2;
        UpslopeEdgeCount = upslopeEdgeCount;
        SideLeakCount = sideLeakCount;
        MaxDenseBBox2mCells = maxDenseBBox2mCells;

        _byId = new Dictionary<UnifiedSubBasinId, UnifiedSubBasinDescriptor>(subBasins.Count);
        foreach (var domain in subBasins)
            _byId.Add(domain.Id,domain);
    }

    public bool TryGetSubBasin(UnifiedSubBasinId id, out UnifiedSubBasinDescriptor? descriptor)
        => _byId.TryGetValue(id, out descriptor);

    public bool TryGetSubBasinAtL3(long l3x, long l3z, out UnifiedSubBasinDescriptor? descriptor)
    {
        descriptor = null;
        return TryGetOutlet(l3x,l3z,out var outlet) &&
            TryGetSubBasin(UnifiedSubBasinId.FromPourPoint(outlet.X,outlet.Z),out descriptor);
    }

    /// <summary>
    /// Keep overlapping contributors in their own surveys. For a world-page
    /// lookup only the sector containing that page owns the result.
    /// </summary>
    internal static UnifiedWatershedPartitionResult Combine(
        Dictionary<(long X,long Z),UnifiedWatershedPartitionResult> sectors,long targetX,long targetZ)
    {
        var all = new List<UnifiedSubBasinDescriptor>();
        var ids = new List<UnifiedSubBasinId>();
        Fraction area = Fraction.Zero, error = Fraction.Zero;
        int upslope = 0, leaks = 0;
        long maxCells = 0;
        foreach (var part in sectors.Values)
        {
            all.AddRange(part.SubBasins);
            ids.AddRange(part.CoveringSubBasinIds);
            area += part.FullWatershedAreaM2.SquareMeters();
            error += part.AreaConservationErrorM2.SquareMeters();
            upslope += part.UpslopeEdgeCount;
            leaks += part.SideLeakCount;
            maxCells = Math.Max(maxCells,part.MaxDenseBBox2mCells);
        }
        var owner = sectors[(WorldGrid.ParentCoord(targetX,WorldGrid.LevelsL7ToL3),WorldGrid.ParentCoord(targetZ,WorldGrid.LevelsL7ToL3))];
        return new UnifiedWatershedPartitionResult(all,owner.TargetSubBasin,AreaM2.SquareMeters(area),
            AreaM2.SquareMeters(error),upslope,leaks,maxCells,ids.ToArray(),null,sectors);
    }
}

/// <summary>
/// Four-face drainage on a fixed L7 sector and its surveyed L6 collar. The
/// physical boundary is the last in-sector page on each drainage path.
/// </summary>
public static class UnifiedWatershedPartition
{
    private const int CollarL6InL3Cells = WorldGrid.L3PerL6Axis; // L6 (1,458 m) / L3 (54 m) = 27 L3 cells per side
    private const int LevelsL7ToL3 = WorldGrid.LevelsL7ToL3;     // 3^4 = 81 L3 cells per L7 sector axis

    private static readonly int[] Dx8 = { -1, 0, 1, -1, 1, -1, 0, 1 };
    private static readonly int[] Dz8 = { -1, -1, -1, 0, 0, 1, 1, 1 };
    private static readonly int[] Cardinal = { 1, 3, 4, 6 };
    private static readonly Fraction MacroCellSizeF = UnifiedWatershedConstants.MacroCellSizeMeters.Meters();
    private static readonly Fraction MacroCellAreaF = MacroCellSizeF * MacroCellSizeF;


    private static readonly Fraction F0 = Fraction.Zero;
    private static readonly Fraction F1 = Fraction.One;
    private static readonly Fraction F0_04 = Fraction.Of(0.04);
    private static readonly Fraction F0_25 = Fraction.Of(0.25);
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F2 = Fraction.Of(2.0);
    private static readonly Fraction F3 = Fraction.Of(3.0);
    private static readonly Fraction Inv3 = Fraction.Of(1.0 / 3.0);
    private static readonly Fraction F0_45 = Fraction.Of(0.45);
    private static readonly Fraction PriorityFloodEps = Fraction.Of(1.0e-4);


    /// <summary>
    /// Selects the catchment containing the default spawn (0, 0)
    /// directly from <see cref="TerrainField"/> without triggering Stage B locks.
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionAroundSpawn(TerrainField terrainField)
    {
        if (terrainField is null) throw new ArgumentNullException(nameof(terrainField));
        return PartitionAroundPoint(terrainField.VoronoiTerrain, Meter.Zero, Meter.Zero);
    }

    /// <summary>
    /// Partitions the natural watershed draining past (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>)
    /// directly from <see cref="TerrainField"/>.
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionAroundPoint(
        TerrainField terrainField,
        Meter centerXMeters,
        Meter centerZMeters)
    {
        if (terrainField is null) throw new ArgumentNullException(nameof(terrainField));
        return PartitionAroundPoint(terrainField.VoronoiTerrain, centerXMeters, centerZMeters);
    }

    /// <summary>
    /// Selects the catchment containing the default spawn (0, 0).
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionAroundSpawn(VoronoiRockiesTerrain terrain)
        => PartitionAroundPoint(terrain, Meter.Zero, Meter.Zero);

    /// <summary>
    /// Partitions the natural watershed draining past (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>)
    /// on a canonical L7-sector + L6-collar L3 (54 m) four-neighbor lattice.
    /// Strictly observer-independent: any two points inside the same L7 sector share the exact same canonical L3 analysis grid.
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionAroundPoint(
        VoronoiRockiesTerrain terrain,
        Meter centerXMeters,
        Meter centerZMeters)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));

        long sx = WorldGrid.WorldToCoordLong(WorldGridLevel.L7, centerXMeters);
        long sz = WorldGrid.WorldToCoordLong(WorldGridLevel.L7, centerZMeters);

        long centerIx = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, centerXMeters);
        long centerIz = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, centerZMeters);

        return PartitionCanonicalCore(
            terrain,
            minSx: sx, maxSx: sx, minSz: sz, maxSz: sz,
            queryMinL3Ix: centerIx, queryMaxL3Ix: centerIx,
            queryMinL3Iz: centerIz, queryMaxL3Iz: centerIz,
            targetL3Ix: centerIx, targetL3Iz: centerIz);
    }

    /// <summary>
    /// Observer-independent canonical coverage partitioner: snaps the L3 (54 m) analysis domain strictly to
    /// canonical L7 world sectors covering [<paramref name="minXMeters"/>, <paramref name="maxXMeters"/>] x
    /// [<paramref name="minZMeters"/>, <paramref name="maxZMeters"/>] plus a fixed L6 (1,458 m = 27 L3 cells)
    /// collar. Each sector selects its own contributing domains with <c>CoveringSubBasinIds</c>
    /// listing every sub-basin overlapping the box.
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionCoverageBox(
        VoronoiRockiesTerrain terrain,
        Meter minXMeters,
        Meter maxXMeters,
        Meter minZMeters,
        Meter maxZMeters)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));

        Meter loX = Meter.Min(minXMeters, maxXMeters);
        Meter hiX = Meter.Max(minXMeters, maxXMeters);
        Meter loZ = Meter.Min(minZMeters, maxZMeters);
        Meter hiZ = Meter.Max(minZMeters, maxZMeters);

        long minSx = WorldGrid.WorldToCoordLong(WorldGridLevel.L7, loX);
        long maxSx = WorldGrid.WorldToCoordLong(WorldGridLevel.L7, hiX);
        long minSz = WorldGrid.WorldToCoordLong(WorldGridLevel.L7, loZ);
        long maxSz = WorldGrid.WorldToCoordLong(WorldGridLevel.L7, hiZ);

        long qMinIx = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, loX);
        long qMaxIx = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, hiX);
        long qMinIz = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, loZ);
        long qMaxIz = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, hiZ);

        Meter midX = (loX + hiX) * F0_5;
        Meter midZ = (loZ + hiZ) * F0_5;
        long targetIx = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, midX);
        long targetIz = WorldGrid.WorldToCoordLong(WorldGridLevel.L3, midZ);

        return PartitionCanonicalCore(
            terrain,
            minSx, maxSx, minSz, maxSz,
            qMinIx, qMaxIx, qMinIz, qMaxIz,
            targetIx, targetIz);
    }

    /// <summary>
    /// Partitions ALL natural watersheds intersecting the canonical L7 sector rectangle
    /// [<paramref name="minSx"/>..<paramref name="maxSx"/>] x [<paramref name="minSz"/>..<paramref name="maxSz"/>],
    /// guaranteeing 100% L3 cell coverage across every included L7 sector with zero observer dependence.
    /// </summary>
    internal static UnifiedWatershedPartitionResult PartitionCanonicalL7Sectors(
        VoronoiRockiesTerrain terrain,
        long minSx,
        long maxSx,
        long minSz,
        long maxSz)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));

        long qMinIx = WorldGrid.FirstDescendantCoord(minSx, LevelsL7ToL3);
        long qMaxIx = WorldGrid.FirstDescendantCoord(maxSx + 1L, LevelsL7ToL3) - 1L;
        long qMinIz = WorldGrid.FirstDescendantCoord(minSz, LevelsL7ToL3);
        long qMaxIz = WorldGrid.FirstDescendantCoord(maxSz + 1L, LevelsL7ToL3) - 1L;

        long targetIx = (qMinIx + qMaxIx) / 2L;
        long targetIz = (qMinIz + qMaxIz) / 2L;

        return PartitionCanonicalCore(
            terrain,
            minSx, maxSx, minSz, maxSz,
            qMinIx, qMaxIx, qMinIz, qMaxIz,
            targetIx, targetIz);
    }

    private static UnifiedWatershedPartitionResult PartitionCanonicalCore(
        VoronoiRockiesTerrain terrain,
        long minSx,
        long maxSx,
        long minSz,
        long maxSz,
        long queryMinL3Ix,
        long queryMaxL3Ix,
        long queryMinL3Iz,
        long queryMaxL3Iz,
        long targetL3Ix,
        long targetL3Iz)
    {
        if (minSx != maxSx || minSz != maxSz)
        {
            var sectors = new Dictionary<(long X,long Z),UnifiedWatershedPartitionResult>();
            for (long z = minSz; z <= maxSz; z++)
            for (long x = minSx; x <= maxSx; x++)
            {
                long loX = Math.Max(queryMinL3Ix,WorldGrid.FirstDescendantCoord(x,LevelsL7ToL3));
                long hiX = Math.Min(queryMaxL3Ix,WorldGrid.FirstDescendantCoord(x+1,LevelsL7ToL3)-1);
                long loZ = Math.Max(queryMinL3Iz,WorldGrid.FirstDescendantCoord(z,LevelsL7ToL3));
                long hiZ = Math.Min(queryMaxL3Iz,WorldGrid.FirstDescendantCoord(z+1,LevelsL7ToL3)-1);
                sectors.Add((x,z),PartitionCanonicalCore(terrain,x,x,z,z,loX,hiX,loZ,hiZ,
                    Math.Clamp(targetL3Ix,loX,hiX),Math.Clamp(targetL3Iz,loZ,hiZ)));
            }
            return UnifiedWatershedPartitionResult.Combine(sectors,targetL3Ix,targetL3Iz);
        }

        long coreMinIx = WorldGrid.FirstDescendantCoord(minSx, LevelsL7ToL3);
        long coreMaxIx = WorldGrid.FirstDescendantCoord(maxSx + 1L, LevelsL7ToL3) - 1L;
        long coreMinIz = WorldGrid.FirstDescendantCoord(minSz, LevelsL7ToL3);
        long coreMaxIz = WorldGrid.FirstDescendantCoord(maxSz + 1L, LevelsL7ToL3) - 1L;

        long startIx = coreMinIx - CollarL6InL3Cells;
        long endIx = coreMaxIx + CollarL6InL3Cells;
        long startIz = coreMinIz - CollarL6InL3Cells;
        long endIz = coreMaxIz + CollarL6InL3Cells;

        int gridW = (int)(endIx - startIx + 1L);
        int gridH = (int)(endIz - startIz + 1L);
        int n = gridW * gridH;

        Meter minX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, startIx);
        Meter maxX = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, endIx);
        Meter minZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, startIz);
        Meter maxZ = WorldGrid.CoordMaxMeters(WorldGridLevel.L3, endIz);
        terrain.WarmupRegion(minX, maxX, minZ, maxZ);

        var elev = new Fraction[n];
        Parallel.For(0, gridH, gz =>
        {
            long wiz = startIz + gz;
            Meter wz = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, wiz);
            int row = gz * gridW;
            for (int gx = 0; gx < gridW; gx++)
            {
                long wix = startIx + gx;
                Meter wx = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, wix);
                elev[row + gx] = terrain.SampleElevationAslMeters(wx, wz).Meters();
            }
        });

        // 1. Exact Priority-Flood + four-face steepest-descent receiver tree with canonical global tie-break
        var filled = new Fraction[n];
        var visited = new bool[n];
        var breachParent = new int[n];
        var popOrder = new int[n];
        Array.Fill(breachParent, -1);
        var heap = new FastMinHeap(n);

        for (int x = 0; x < gridW; x++)
        {
            Push(x, startIx + x, startIz, elev, filled, visited, heap);
            int botIdx = (gridH - 1) * gridW + x;
            Push(botIdx, startIx + x, startIz + (gridH - 1), elev, filled, visited, heap);
        }
        for (int z = 1; z < gridH - 1; z++)
        {
            int leftIdx = z * gridW;
            Push(leftIdx, startIx, startIz + z, elev, filled, visited, heap);
            int rightIdx = leftIdx + (gridW - 1);
            Push(rightIdx, startIx + (gridW - 1), startIz + z, elev, filled, visited, heap);
        }

        int popCount = 0;
        while (heap.Count > 0)
        {
            int cur = heap.Pop(out Fraction curE);
            popOrder[popCount++] = cur;
            int cx = cur % gridW, cz = cur / gridW;
            foreach (int d in Cardinal)
            {
                int nx = cx + Dx8[d], nz = cz + Dz8[d];
                if ((uint)nx >= (uint)gridW || (uint)nz >= (uint)gridH) continue;
                int nb = nz * gridW + nx;
                if (visited[nb]) continue;
                visited[nb] = true;
                breachParent[nb] = cur;
                Fraction minFill = curE + PriorityFloodEps;
                Fraction fn = elev[nb] < minFill ? minFill : elev[nb];
                filled[nb] = fn;
                long tie = PackGlobalTie(startIx + nx, startIz + nz);
                heap.Push(nb, fn, tie);
            }
        }

        var recv = new int[n];
        Array.Fill(recv, -1);
        Parallel.For(1, gridH - 1, cz =>
        {
            int row = cz * gridW;
            for (int cx = 1; cx < gridW - 1; cx++)
            {
                int i = row + cx;
                Fraction e0 = filled[i];
                Fraction bestS = F0;
                int bestR = -1;
                foreach (int d in Cardinal)
                {
                    int nb = (cz + Dz8[d]) * gridW + (cx + Dx8[d]);
                    Fraction drop = e0 - filled[nb];
                    if (drop <= F0) continue;
                    Fraction slp = drop / MacroCellSizeF;
                    if (slp > bestS) { bestS = slp; bestR = nb; }
                }
                recv[i] = bestR >= 0 ? bestR : breachParent[i];
            }
        });

        // A receiver is strictly lower on the filled surface. Its last
        // in-core page is therefore already known when visiting its donors.
        var outlet = new int[n];
        Array.Fill(outlet,-1);
        var childCount = new int[n];
        var requested = new SortedSet<int>();
        for (int p = 0; p < popCount; p++)
        {
            int i = popOrder[p], r = recv[i];
            long x = startIx + i % gridW, z = startIz + i / gridW;
            if (r >= 0)
            {
                childCount[r]++;
                outlet[i] = outlet[r];
            }
            if (x < coreMinIx || x > coreMaxIx || z < coreMinIz || z > coreMaxIz) continue;
            if (outlet[i] < 0) outlet[i] = i;
            if (x >= queryMinL3Ix && x <= queryMaxL3Ix && z >= queryMinL3Iz && z <= queryMaxL3Iz)
                requested.Add(outlet[i]);
        }

        var childOffset = new int[n + 1];
        for (int i = 0; i < n; i++) childOffset[i + 1] = childOffset[i] + childCount[i];
        var children = new int[childOffset[n]];
        var writePos = new int[n];
        Array.Copy(childOffset, writePos, n);
        for (int i = 0; i < n; i++)
        {
            int r = recv[i];
            if (r >= 0) children[writePos[r]++] = i;
        }

        var survey = new GeologicalWatershed(startIx,startIz,gridW,recv,childOffset,children,outlet,elev);
        var descriptors = new List<UnifiedSubBasinDescriptor>(requested.Count);
        var coveringIds = new List<UnifiedSubBasinId>(requested.Count);
        var included = new bool[n];
        long maxDense = 0;
        Fraction area = Fraction.Zero;
        foreach (int i in requested)
        {
            var descriptor = survey.AtOutlet(terrain,startIx + i % gridW,startIz + i / gridW);
            included[i] = true;
            descriptors.Add(descriptor);
            coveringIds.Add(descriptor.Id);
            area += descriptor.DrainageAreaM2.SquareMeters();
            maxDense = Math.Max(maxDense,(long)descriptor.GridWidth * descriptor.GridHeight);
        }

        int counted = 0, upslope = 0, leaks = 0;
        for (int i = 0; i < n; i++)
        {
            if (outlet[i] < 0 || !included[outlet[i]]) continue;
            counted++;
            int r = recv[i];
            if (r >= 0 && filled[r] >= filled[i]) upslope++;
            if (i != outlet[i] && (r < 0 || outlet[i] != outlet[r])) leaks++;
        }
        int target = outlet[checked((int)((targetL3Iz-startIz)*gridW+targetL3Ix-startIx))];
        var active = survey.AtOutlet(terrain,startIx + target % gridW,startIz + target / gridW);
        Fraction full = Fraction.Of(counted) * MacroCellAreaF;
        return new UnifiedWatershedPartitionResult(descriptors,active,AreaM2.SquareMeters(full),
            AreaM2.SquareMeters((area-full).Abs()),upslope,leaks,maxDense,coveringIds.ToArray(),survey);
    }

    /// <summary>
    /// Dense diagnostic view of a complete drainage, including its private contributors.
    /// A survey without a historical backend describes only the initial Stage A surface.
    /// </summary>
    public static UnifiedBasinStaticGrid BuildStatic2mBasinGrid(
        TerrainField terrainField,
        UnifiedSubBasinDescriptor descriptor)
    {
        if (terrainField is null) throw new ArgumentNullException(nameof(terrainField));
        if (descriptor is null) throw new ArgumentNullException(nameof(descriptor));
        if (!terrainField.LocalFluvialErosion.StageBCoverage.HasGpuCompute)
            return BuildStatic2mBasinGrid(terrainField.VoronoiTerrain, terrainField.Geology,
                descriptor, terrainField.TryGetEcohydrologyIfCreated());

        var compact = BuildRoutingGrid(terrainField, descriptor);
        var cells = new UnifiedCell2mStatic[checked(descriptor.GridWidth * descriptor.GridHeight)];
        Parallel.For(0, compact.Count, i => cells[compact.Logical(i)] = compact.GetCell(i));
        var patches = new Dictionary<int, RefinedBedPatch>();
        foreach (var patch in compact.Columns.Patches)
            patches.Add(compact.Logical(patch.Key), patch.Value);
        return new UnifiedBasinStaticGrid(descriptor, cells, new RefinedBed(patches))
            { SurfaceBlocks = compact.SurfaceBlocks };
    }

    /// <summary>
    /// Fast parallel 2 m static grid builder directly over <see cref="VoronoiRockiesTerrain"/> and
    /// <see cref="RockiesGeologyField"/> (zero Stage B solve bottleneck).
    /// </summary>
    public static UnifiedBasinStaticGrid BuildStatic2mBasinGrid(
        VoronoiRockiesTerrain voronoi,
        RockiesGeologyField geology,
        UnifiedSubBasinDescriptor descriptor,
        EcohydrologyField? ecohydrology = null)
    {
        if (voronoi is null) throw new ArgumentNullException(nameof(voronoi));
        if (geology is null) throw new ArgumentNullException(nameof(geology));
        if (descriptor is null) throw new ArgumentNullException(nameof(descriptor));

        int w2 = descriptor.GridWidth;
        int h2 = descriptor.GridHeight;
        int total2 = w2 * h2;
        long originL3Ix = descriptor.OriginL3Ix;
        long originL3Iz = descriptor.OriginL3Iz;
        const int cellsPerL3 = UnifiedWatershedConstants.Cells2mPerL3;

        // Warm covering Voronoi sectors in parallel up front
        Meter maxX = descriptor.OriginXMeters + descriptor.CellSizeMeters * Fraction.Of(w2);
        Meter maxZ = descriptor.OriginZMeters + descriptor.CellSizeMeters * Fraction.Of(h2);
        voronoi.WarmupRegion(descriptor.OriginXMeters, maxX, descriptor.OriginZMeters, maxZ);

        // Collect interior + 1-ring halo L3 cells (ensures exact central-diff normals)
        (long Ix, long Iz)[] interior = descriptor.InteriorL3Cells;
        int maxL3CountX = w2 / cellsPerL3;
        int maxL3CountZ = h2 / cellsPerL3;
        var activeSet = new HashSet<(long Ix, long Iz)>(interior.Length * 2);
        for (int i = 0; i < interior.Length; i++)
        {
            (long ix, long iz) = interior[i];
            activeSet.Add((ix, iz));
            for (int d = 0; d < 8; d++)
            {
                long nx = ix + Dx8[d];
                long nz = iz + Dz8[d];
                if (nx >= originL3Ix && nx < originL3Ix + maxL3CountX &&
                    nz >= originL3Iz && nz < originL3Iz + maxL3CountZ)
                {
                    activeSet.Add((nx, nz));
                }
            }
        }

        var inBasinMask = new bool[total2];
        Parallel.For(0, interior.Length, i =>
        {
            (long ix, long iz) = interior[i];
            int bx = (int)((ix - originL3Ix) * cellsPerL3);
            int bz = (int)((iz - originL3Iz) * cellsPerL3);
            for (int lz = 0; lz < cellsPerL3; lz++)
            {
                int row = (bz + lz) * w2 + bx;
                for (int lx = 0; lx < cellsPerL3; lx++)
                    inBasinMask[row + lx] = true;
            }
        });

        var elevAsl = new Fraction[total2];
        var regDepth = new Fraction[total2];
        var d50 = new Meter[total2];
        var hasElev = new bool[total2];
        var activeTiles = new (long Ix, long Iz)[activeSet.Count];
        activeSet.CopyTo(activeTiles);

        // 1. Parallel 2 m Voronoi elevation extraction across active L3 tiles (interior + 1-ring halo)
        Meter step2 = UnifiedWatershedConstants.CellSizeMeters;
        Parallel.For(0, activeTiles.Length, ti =>
        {
            (long ix, long iz) = activeTiles[ti];
            int bx = (int)((ix - originL3Ix) * cellsPerL3);
            int bz = (int)((iz - originL3Iz) * cellsPerL3);
            Meter x0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, ix);
            Meter z0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, iz);

            for (int lz = 0; lz < cellsPerL3; lz++)
            {
                Meter wz = z0 + step2 * (Fraction.Of(lz) + F0_5);
                int row = (bz + lz) * w2 + bx;
                for (int lx = 0; lx < cellsPerL3; lx++)
                {
                    Meter wx = x0 + step2 * (Fraction.Of(lx) + F0_5);
                    int idx = row + lx;
                    elevAsl[idx] = voronoi.SampleElevationAslMeters(wx, wz).Meters();
                    hasElev[idx] = true;
                }
            }
        });

        // 2. Parallel 6 m -> 2 m regolith extraction using precomputed 2 m Voronoi surface + culled tile lithology
        PopulateRegolithForL3Tiles(
            activeTiles,
            geology,
            voronoi.ValleyDatumAslMeters.Meters(),
            originL3Ix,
            originL3Iz,
            w2,
            h2,
            elevAsl,
            hasElev,
            regDepth, d50);

        return FinalizeStaticCellsFromElevationAndRegolith(descriptor, elevAsl, regDepth, d50, inBasinMask, hasElev, ecohydrology);
    }

    private static void PopulateRegolithForL3Tiles(
        IReadOnlyList<(long Ix, long Iz)> tiles,
        RockiesGeologyField geology,
        Fraction valleyDatumF,
        long originL3Ix,
        long originL3Iz,
        int w2,
        int h2,
        Fraction[] elevAsl,
        bool[] hasElev,
        Fraction[] regDepth, Meter[] d50)
    {
        const int cellsPerL3 = UnifiedWatershedConstants.Cells2mPerL3;
        Meter step6 = WorldGrid.L1Meters; // 6 m = 3 * 2 m (27 / 3 = 9 exact intervals per L3 cell!)
        Meter l3SpanM = WorldGrid.L3Meters;

        Parallel.For(0, tiles.Count, ti =>
        {
            (long ix, long iz) = tiles[ti];
            int bx = (int)((ix - originL3Ix) * cellsPerL3);
            int bz = (int)((iz - originL3Iz) * cellsPerL3);
            Meter x0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, ix);
            Meter z0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, iz);
            RockiesGeologyField.TileLithologyContext tileCtx = geology.CreateTileLithologyContext(
                x0, z0, x0 + l3SpanM, z0 + l3SpanM);

            var regCoarse = new Fraction[10 * 10];
            var grainCoarse = new Meter[10 * 10];
            for (int cz = 0; cz <= 9; cz++)
            {
                int gz = bz + (cz < 9 ? cz * 3 : cellsPerL3 - 1);
                Meter wz = z0 + step6 * Fraction.Of(cz);
                int gzU = gz > 0 ? gz - 1 : gz;
                int gzD = gz + 1 < h2 ? gz + 1 : gz;
                for (int cx = 0; cx <= 9; cx++)
                {
                    int gx = bx + (cx < 9 ? cx * 3 : cellsPerL3 - 1);
                    Meter wx = x0 + step6 * Fraction.Of(cx);
                    int gxL = gx > 0 ? gx - 1 : gx;
                    int gxR = gx + 1 < w2 ? gx + 1 : gx;

                    int idx = gz * w2 + gx;
                    int idxL = gz * w2 + gxL;
                    int idxR = gz * w2 + gxR;
                    int idxU = gzU * w2 + gx;
                    int idxD = gzD * w2 + gx;
                    Fraction hC = elevAsl[idx];
                    Fraction hL = hasElev[idxL] ? elevAsl[idxL] : hC;
                    Fraction hR = hasElev[idxR] ? elevAsl[idxR] : hC;
                    Fraction hU = hasElev[idxU] ? elevAsl[idxU] : hC;
                    Fraction hD = hasElev[idxD] ? elevAsl[idxD] : hC;

                    Fraction dxSlp = (hR - hL) * F0_25;
                    Fraction dzSlp = (hD - hU) * F0_25;
                    Fraction slopeSq = dxSlp * dxSlp + dzSlp * dzSlp;
                    Fraction slopeMag = slopeSq.Sqrt();
                    Fraction lap = (hR + hL + hU + hD - (F2 + F2) * hC) * F0_25;
                    Fraction northness = dzSlp / (slopeSq + F0_04).Sqrt();
                    Meter localElevM = Meter.Meters(hC - valleyDatumF);

                    geology.SampleTileGeologyFast(
                        tileCtx, wx, wz, localElevM, slopeMag, lap, northness,
                        out _, out Meter regM, out _, out _, out grainCoarse[cz * 10 + cx], out _, out _, out _);
                    regCoarse[cz * 10 + cx] = regM.Meters();
                }
            }

            for (int lz = 0; lz < cellsPerL3; lz++)
            {
                int cz0 = lz / 3;
                Fraction fz = (Fraction.Of(lz % 3) + F0_5) * Inv3;
                Fraction oneMinusFz = F1 - fz;
                int row = (bz + lz) * w2 + bx;
                for (int lx = 0; lx < cellsPerL3; lx++)
                {
                    int cx0 = lx / 3;
                    Fraction fx = (Fraction.Of(lx % 3) + F0_5) * Inv3;
                    Fraction r00 = regCoarse[cz0 * 10 + cx0];
                    Fraction r10 = regCoarse[cz0 * 10 + cx0 + 1];
                    Fraction r01 = regCoarse[(cz0 + 1) * 10 + cx0];
                    Fraction r11 = regCoarse[(cz0 + 1) * 10 + cx0 + 1];
                    Fraction rTop = r00 + (r10 - r00) * fx;
                    Fraction rBot = r01 + (r11 - r01) * fx;
                    regDepth[row + lx] = rTop * oneMinusFz + rBot * fz;
                    int g = cz0 * 10 + cx0;
                    Meter top = grainCoarse[g] + (grainCoarse[g + 1] - grainCoarse[g]) * fx;
                    Meter bottom = grainCoarse[g + 10] + (grainCoarse[g + 11] - grainCoarse[g + 10]) * fx;
                    d50[row + lx] = top * oneMinusFz + bottom * fz;
                }
            }
        });
    }

    /// <summary>Game water always starts on the carved interior. An uninitialized ecological
    /// page and a previously visited neighbor cannot select different hydrological histories.</summary>
    public static UnifiedBasinStaticGrid BuildRoutingGrid(TerrainField terrain, UnifiedSubBasinDescriptor basin)
    {
        var surface = terrain.LocalFluvialErosion.StageBCoverage.GetWatershedSurface(basin);
        // Use the original survey descriptor for the terrain solve. Restrict
        // only sampling and edits, after all contributing pages are selected.
        var live=basin.ForPublicationIn(WorldGrid.ParentCoord(basin.PourPointL3Ix,LevelsL7ToL3),
            WorldGrid.ParentCoord(basin.PourPointL3Iz,LevelsL7ToL3));
        return AssembleRoutingGrid(live,terrain.ValleyDatumAslMeters,surface.ReadPage!);
    }

    public static UnifiedBasinStaticGrid AssembleRoutingGrid(UnifiedSubBasinDescriptor basin,
        Meter datumAslMeters, Func<long,long,UnifiedSubBasinId,StageBL3Container> readPage)
    {
        const int side = StageBL3Container.SideL0, pageSize = side*side;
        var interior = basin.InteriorL3Cells;
        int count = checked(interior.Length*pageSize);
        var elevation = new Fraction[count];
        var cover = new Fraction[count];
        var grain = new Meter[count];
        var detail = new RefinedBed[interior.Length];
        var blocks = new IReadOnlyList<RockDeposit>[interior.Length];
        Parallel.For(0,interior.Length,i =>
        {
            var (x,z) = interior[i];
            var page = readPage(x,z,basin.Id);
            if (page.L3X != x || page.L3Z != z)
                throw new InvalidOperationException("Routing surface does not match its survey page.");
            int start = i*pageSize;
            for (int j=0; j<pageSize; ++j)
            {
                elevation[start+j] = (datumAslMeters + page.SurfaceElevLocalMeters[j]).Meters();
                cover[start+j] = page.RegolithDepthMeters[j].Meters();
                grain[start+j] = page.GrainD50Meters[j];
            }
            detail[i] = page.Columns;
            blocks[i] = page.Rocks;
        });

        var patches = new Dictionary<int,RefinedBedPatch>();
        for (int i=0; i<interior.Length; ++i)
        {
            foreach (var pair in detail[i].Patches)
                patches.Add(i*pageSize+pair.Key,pair.Value);
        }

        UnifiedCell2mStatic Sample(UnifiedBasinStaticGrid grid,int index)
        {
            int logical = grid.Logical(index), w = grid.GridWidth;
            int left = logical%w == 0 ? -1 : grid.Pack(logical-1);
            int right = logical%w == w-1 ? -1 : grid.Pack(logical+1);
            Fraction Slope(int a,int b) => a>=0 && b>=0 ? (elevation[b]-elevation[a])*F0_25 :
                b>=0 ? (elevation[b]-elevation[index])*F0_5 :
                a>=0 ? (elevation[index]-elevation[a])*F0_5 : F0;
            return StaticCell(elevation[index],cover[index],grain[index],
                Slope(left,right),Slope(grid.Pack(logical-w),grid.Pack(logical+w)),true,null);
        }
        return new UnifiedBasinStaticGrid(basin,new RefinedBed(patches),Sample)
        {
            SurfaceBlocks = new BlockPages(blocks)
        };
    }

    // The upload walks deposits in survey order. Hold only references to
    // the geological pages, even when the watershed spans millions of tags.
    private sealed class BlockPages : IReadOnlyList<GeologyBuriedBoulder>
    {
        private readonly IReadOnlyList<RockDeposit>[] _pages;
        private readonly int[] _ends;
        public int Count => _ends[_ends.Length-1];

        public BlockPages(IReadOnlyList<RockDeposit>[] pages)
        {
            _pages = pages;
            _ends = new int[pages.Length];
            int total = 0;
            for (int i = 0; i < pages.Length; ++i)
                _ends[i] = total = checked(total + pages[i].Count);
        }

        public GeologyBuriedBoulder this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                int low = 0, high = _pages.Length-1;
                while (low < high)
                {
                    int mid = (low+high)/2;
                    if (_ends[mid] <= index) low = mid+1;
                    else high = mid;
                }
                return _pages[low][index - (low == 0 ? 0 : _ends[low-1])].Block;
            }
        }

        public IEnumerator<GeologyBuriedBoulder> GetEnumerator()
        {
            foreach (var page in _pages)
            foreach (var rock in page)
                yield return rock.Block;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static UnifiedBasinStaticGrid FinalizeStaticCellsFromElevationAndRegolith(
        UnifiedSubBasinDescriptor descriptor,
        Fraction[] elevAsl,
        Fraction[] regDepth,
        Meter[] d50,
        bool[] inBasinMask,
        bool[] hasElev,
        EcohydrologyField? ecohydrology = null, RefinedBed? columns = null)
    {
        int w2 = descriptor.GridWidth;
        int h2 = descriptor.GridHeight;
        int total2 = w2 * h2;
        const int cellsPerL3 = UnifiedWatershedConstants.Cells2mPerL3;

        // Pre-query O(1) non-solving Ecohydrology summaries per L3 tile before parallel cell assembly.
        int l3CountX = (w2 + cellsPerL3 - 1) / cellsPerL3;
        int l3CountZ = (h2 + cellsPerL3 - 1) / cellsPerL3;
        bool[]? ecoTileValid = null;
        EcoCompactedCellSummary[]? ecoTileSummaries = null;
        if (ecohydrology is not null)
        {
            ecoTileValid = new bool[l3CountX * l3CountZ];
            ecoTileSummaries = new EcoCompactedCellSummary[l3CountX * l3CountZ];
            long originL3Ix = descriptor.OriginL3Ix;
            long originL3Iz = descriptor.OriginL3Iz;
            for (int tz = 0; tz < l3CountZ; tz++)
            {
                int l3z = checked((int)(originL3Iz + tz));
                int tRow = tz * l3CountX;
                for (int tx = 0; tx < l3CountX; tx++)
                {
                    int l3x = checked((int)(originL3Ix + tx));
                    if (ecohydrology.TryGetCellSummary(l3x, l3z, out EcoCompactedCellSummary sum))
                    {
                        ecoTileValid[tRow + tx] = true;
                        ecoTileSummaries[tRow + tx] = sum;
                    }
                }
            }
        }

        // Parallel 2 m surface normals, and live Ecohydrology / Front Range canopy
        var cells = new UnifiedCell2mStatic[total2];
        Fraction invTwoStep = F0_25; // 1 / (2 * 2 m)
        Fraction invOneStep = F0_5;  // 1 / (2 m)
        Parallel.For(0, h2, gz =>
        {
            int row = gz * w2;
            int tzRow = (gz / cellsPerL3) * l3CountX;
            bool hasUp = gz > 0;
            bool hasDown = gz < h2 - 1;
            for (int gx = 0; gx < w2; gx++)
            {
                int idx = row + gx;
                bool inB = inBasinMask[idx];
                if (!inB && !hasElev[idx])
                {
                    cells[idx] = new UnifiedCell2mStatic(
                        Meter.Zero, Meter.Zero,
                        F0, F1, F0,
                        F0, F1,
                        LeafAreaIndex.Zero, Meter.Zero, inBasin: false, d50Meters: Meter.Zero);
                    continue;
                }

                Fraction hC = elevAsl[idx];

                // Exact 2 m central-difference surface normal (with one-sided fallback against unpopulated outside cells)
                bool okL = gx > 0 && hasElev[idx - 1];
                bool okR = gx < w2 - 1 && hasElev[idx + 1];
                Fraction gxSlp = okL && okR
                    ? (elevAsl[idx + 1] - elevAsl[idx - 1]) * invTwoStep
                    : (okR ? (elevAsl[idx + 1] - hC) * invOneStep
                           : (okL ? (hC - elevAsl[idx - 1]) * invOneStep : F0));

                bool okU = hasUp && hasElev[idx - w2];
                bool okD = hasDown && hasElev[idx + w2];
                Fraction gzSlp = okU && okD
                    ? (elevAsl[idx + w2] - elevAsl[idx - w2]) * invTwoStep
                    : (okD ? (elevAsl[idx + w2] - hC) * invOneStep
                           : (okU ? (hC - elevAsl[idx - w2]) * invOneStep : F0));

                int tileIdx = tzRow + gx / cellsPerL3;
                cells[idx] = StaticCell(hC, regDepth[idx], d50[idx], gxSlp, gzSlp, inB,
                    ecoTileValid != null && ecoTileValid[tileIdx] ? ecoTileSummaries![tileIdx] : null);
            }
        });

        return new UnifiedBasinStaticGrid(descriptor, cells, columns);
    }


    private static UnifiedCell2mStatic StaticCell(Fraction hC, Fraction regDepth, Meter d50,
        Fraction gxSlp, Fraction gzSlp, bool inB, EcoCompactedCellSummary? summary)
    {
        Fraction treelineLo = Fraction.Of(3320.0);
        Fraction treelineHi = Fraction.Of(3550.0);
        Fraction minMontane = Fraction.Of(2550.0);
        Fraction maxMontane = Fraction.Of(2850.0);
        Fraction minRootM = Fraction.Of(0.10);

        Fraction slopeMag = (gxSlp * gxSlp + gzSlp * gzSlp).Sqrt();
        Fraction invLen = F1 / (gxSlp * gxSlp + F1 + gzSlp * gzSlp).Sqrt();
        Fraction nx = -gxSlp * invLen;
        Fraction ny = invLen;
        Fraction nz = -gzSlp * invLen;


        // Live EcohydrologyField canopy/LAI/rooting depth when populated; baseline Front Range equilibrium otherwise
        Fraction canopyCover;
        Fraction laiVal;
        Fraction snowPass;
        Fraction rootM;
        if (summary is EcoCompactedCellSummary ecoSum)
        {
            Fraction totalLai = ecoSum.TotalLiveLai.Index();
            Fraction coniferLai = ecoSum.ConiferLai.Index();
            canopyCover = (F1 - (-F0_5 * totalLai).Exp()).Limit01();
            laiVal = totalLai;
            Fraction coniferCover = (F1 - (-F0_5 * coniferLai).Exp()).Limit01();
            snowPass = (F1 - coniferCover * Fraction.Of(0.38)).LimitTo(Fraction.Of(0.55), F1);
            rootM = Fraction.Min(regDepth, Fraction.Max(minRootM, ecoSum.EffectiveRootDepthMeters.Meters()));
        }
        else
        {
            Fraction treeElevGate = (F1 - SmoothStep(treelineLo, treelineHi, hC))
                                  * (Fraction.Of(0.55) + F0_45 * SmoothStep(minMontane, maxMontane, hC));
            Fraction slopeGate = F1 - SmoothStep(Fraction.Of(0.55), Fraction.Of(0.90), slopeMag);
            Fraction soilGate = SmoothStep(Fraction.Of(0.08), Fraction.Of(0.35), regDepth);
            canopyCover = (treeElevGate * slopeGate * soilGate * Fraction.Of(0.78)).Limit01();
            laiVal = canopyCover * Fraction.Of(4.2);
            snowPass = (F1 - canopyCover * Fraction.Of(0.38)).LimitTo(Fraction.Of(0.55), F1);
            rootM = Fraction.Min(regDepth, Fraction.Of(0.25) + canopyCover * Fraction.Of(0.95));
        }

        return new UnifiedCell2mStatic(
            Meter.Meters(hC),
            Meter.Meters(regDepth),
            nx, ny, nz,
            canopyCover,
            snowPass,
            LeafAreaIndex.Of(laiVal),
            Meter.Meters(rootM),
            inB, d50);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction SmoothStep(Fraction e0, Fraction e1, Fraction x)
    {
        Fraction u = ((x - e0) / (e1 - e0)).Limit01();
        return u * u * (F3 - F2 * u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long PackGlobalTie(long worldIx, long worldIz)
        => unchecked((worldIz << 32) | (uint)worldIx);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Push(
        int i, long worldIx, long worldIz,
        Fraction[] raw, Fraction[] filled, bool[] visited, FastMinHeap heap)
    {
        if (visited[i]) return;
        visited[i] = true;
        filled[i] = raw[i];
        heap.Push(i, raw[i], PackGlobalTie(worldIx, worldIz));
    }

    private sealed class FastMinHeap
    {
        private readonly int[] _idx;
        private readonly Fraction[] _key;
        private readonly long[] _tie;
        public int Count { get; private set; }

        public FastMinHeap(int cap)
        {
            _idx = new int[cap + 1];
            _key = new Fraction[cap + 1];
            _tie = new long[cap + 1];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Push(int idx, Fraction key, long tie)
        {
            int i = ++Count;
            while (i > 1)
            {
                int p = i >> 1;
                if (_key[p] < key || (_key[p] == key && _tie[p] <= tie)) break;
                _idx[i] = _idx[p];
                _key[i] = _key[p];
                _tie[i] = _tie[p];
                i = p;
            }
            _idx[i] = idx;
            _key[i] = key;
            _tie[i] = tie;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Pop(out Fraction key)
        {
            int topIdx = _idx[1];
            key = _key[1];
            int lastIdx = _idx[Count];
            Fraction lastKey = _key[Count];
            long lastTie = _tie[Count--];
            int i = 1;
            int half = Count >> 1;
            while (i <= half)
            {
                int c = i << 1;
                if (c < Count && (_key[c + 1] < _key[c] || (_key[c + 1] == _key[c] && _tie[c + 1] < _tie[c]))) c++;
                if (lastKey < _key[c] || (lastKey == _key[c] && lastTie <= _tie[c])) break;
                _idx[i] = _idx[c];
                _key[i] = _key[c];
                _tie[i] = _tie[c];
                i = c;
            }
            if (Count > 0)
            {
                _idx[i] = lastIdx;
                _key[i] = lastKey;
                _tie[i] = lastTie;
            }
            return topIdx;
        }
    }
}
