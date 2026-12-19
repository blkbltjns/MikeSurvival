using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Four-face drainage on a fixed L7 sector and its surveyed L6 collar. The
/// physical boundary is the last in-sector page on each drainage path.
/// </summary>
public static partial class UnifiedWatershedPartition
{
    private const int CollarL6InL3Cells = WorldGrid.L3PerL6Axis; // L6 (1,458 m) / L3 (54 m) = 27 L3 cells per side
    private const int LevelsL7ToL3 = WorldGrid.LevelsL7ToL3;     // 3^4 = 81 L3 cells per L7 sector axis

    private static readonly int[] Dx8 = { -1, 0, 1, -1, 1, -1, 0, 1 };
    private static readonly int[] Dz8 = { -1, -1, -1, 0, 0, 1, 1, 1 };
    private static readonly int[] Cardinal = { 1, 3, 4, 6 };

    private static readonly Fraction F0 = Fraction.Zero;
    private static readonly Fraction F1 = Fraction.One;
    private static readonly Fraction F0_25 = Fraction.Of(0.25);
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction PriorityFloodEps = Fraction.Of(1.0e-4);

    /// <summary>
    /// Selects the catchment containing the default spawn (0, 0)
    /// directly from <see cref="TerrainField"/> without triggering eroded-surface locks.
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionAroundSpawn(TerrainField terrainField)
    {
        if (terrainField is null) throw new ArgumentNullException(nameof(terrainField));
        return PartitionAroundPoint(terrainField.VoronoiTerrain, Meter.Zero, Meter.Zero);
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
    /// collar. Each sector selects its own contributing domains overlapping the box.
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
        if (minSx > maxSx) throw new ArgumentOutOfRangeException(nameof(maxSx), "maxSx must be >= minSx.");
        if (minSz > maxSz) throw new ArgumentOutOfRangeException(nameof(maxSz), "maxSz must be >= minSz.");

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
            var sectors = new Dictionary<(long X, long Z), UnifiedWatershedPartitionResult>();
            for (long z = minSz; z <= maxSz; z++)
            for (long x = minSx; x <= maxSx; x++)
            {
                long loX = Math.Max(queryMinL3Ix, WorldGrid.FirstDescendantCoord(x, LevelsL7ToL3));
                long hiX = Math.Min(queryMaxL3Ix, WorldGrid.FirstDescendantCoord(x + 1, LevelsL7ToL3) - 1);
                long loZ = Math.Max(queryMinL3Iz, WorldGrid.FirstDescendantCoord(z, LevelsL7ToL3));
                long hiZ = Math.Min(queryMaxL3Iz, WorldGrid.FirstDescendantCoord(z + 1, LevelsL7ToL3) - 1);
                sectors.Add((x, z), PartitionCanonicalCore(terrain, x, x, z, z, loX, hiX, loZ, hiZ,
                    Math.Clamp(targetL3Ix, loX, hiX), Math.Clamp(targetL3Iz, loZ, hiZ)));
            }
            return UnifiedWatershedPartitionResult.Combine(sectors, targetL3Ix, targetL3Iz);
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
        terrain.EnsureRegionSolved(minX, maxX, minZ, maxZ);

        var elevMeters = new Meter[n];
        Parallel.For(0, gridH, gz =>
        {
            long wiz = startIz + gz;
            Meter wz = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, wiz);
            int row = gz * gridW;
            for (int gx = 0; gx < gridW; gx++)
            {
                long wix = startIx + gx;
                Meter wx = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, wix);
                elevMeters[row + gx] = terrain.SampleElevationAslMeters(wx, wz);
            }
        });

        // 1. Exact Priority-Flood + four-face steepest-descent receiver tree with canonical global tie-break.
        // Keep exact IEEE-754 Fraction meter keys in the Priority-Flood heap so small epsilons never collapse.
        var filled = new Fraction[n];
        var visited = new bool[n];
        var breachParent = new int[n];
        var popOrder = new int[n];
        Array.Fill(breachParent, -1);
        var heap = new FastMinHeap(n);

        for (int x = 0; x < gridW; x++)
        {
            Push(x, startIx + x, startIz, elevMeters, filled, visited, heap);
            int botIdx = (gridH - 1) * gridW + x;
            Push(botIdx, startIx + x, startIz + (gridH - 1), elevMeters, filled, visited, heap);
        }
        for (int z = 1; z < gridH - 1; z++)
        {
            int leftIdx = z * gridW;
            Push(leftIdx, startIx, startIz + z, elevMeters, filled, visited, heap);
            int rightIdx = leftIdx + (gridW - 1);
            Push(rightIdx, startIx + (gridW - 1), startIz + z, elevMeters, filled, visited, heap);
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
                Fraction rawNb = elevMeters[nb].Meters();
                Fraction fn = rawNb < minFill ? minFill : rawNb;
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
                Fraction bestDrop = F0;
                int bestR = -1;
                foreach (int d in Cardinal)
                {
                    int nb = (cz + Dz8[d]) * gridW + (cx + Dx8[d]);
                    Fraction drop = e0 - filled[nb];
                    if (drop <= bestDrop) continue;
                    bestDrop = drop;
                    bestR = nb;
                }
                recv[i] = bestR >= 0 ? bestR : breachParent[i];
            }
        });

        // A receiver is strictly lower on the filled surface. Its last
        // in-core page is therefore already known when visiting its donors.
        var outlet = new int[n];
        Array.Fill(outlet, -1);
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

        var survey = new GeologicalWatershed(terrain, startIx, startIz, gridW, recv, childOffset, children, outlet, elevMeters);
        var descriptors = new List<UnifiedSubBasinDescriptor>(requested.Count);
        var included = new bool[n];
        long maxDense = 0;
        AreaM2 area = AreaM2.Zero;
        foreach (int i in requested)
        {
            var descriptor = survey.AtOutlet(startIx + i % gridW, startIz + i / gridW);
            included[i] = true;
            descriptors.Add(descriptor);
            area += descriptor.DrainageAreaM2;
            maxDense = Math.Max(maxDense, (long)descriptor.GridWidth * descriptor.GridHeight);
        }

        int counted = 0;
        List<(long Ix, long Iz)>? upslopeList = null;
        List<(long Ix, long Iz)>? leakList = null;
        for (int i = 0; i < n; i++)
        {
            if (outlet[i] < 0 || !included[outlet[i]]) continue;
            counted++;
            int r = recv[i];
            if (r >= 0 && filled[r] >= filled[i])
            {
                upslopeList ??= new List<(long Ix, long Iz)>();
                upslopeList.Add((startIx + i % gridW, startIz + i / gridW));
            }
            if (i != outlet[i] && (r < 0 || outlet[i] != outlet[r]))
            {
                leakList ??= new List<(long Ix, long Iz)>();
                leakList.Add((startIx + i % gridW, startIz + i / gridW));
            }
        }
        int target = outlet[checked((int)((targetL3Iz - startIz) * gridW + targetL3Ix - startIx))];
        var active = survey.AtOutlet(startIx + target % gridW, startIz + target / gridW);
        AreaM2 full = UnifiedWatershedConstants.MacroCellAreaM2 * Fraction.Of(counted);
        AreaM2 areaError = AreaM2.SquareMeters((area.SquareMeters() - full.SquareMeters()).Abs());
        return new UnifiedWatershedPartitionResult(
            descriptors,
            active,
            full,
            areaError,
            upslopeList?.Count ?? 0,
            leakList?.Count ?? 0,
            maxDense,
            survey,
            upslopeCells: upslopeList?.ToArray(),
            sideLeakCells: leakList?.ToArray());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long PackGlobalTie(long worldIx, long worldIz)
        => unchecked((worldIz << 32) | ((uint)(int)worldIx ^ 0x80000000U));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Push(
        int i, long worldIx, long worldIz,
        Meter[] raw, Fraction[] filled, bool[] visited, FastMinHeap heap)
    {
        if (visited[i]) return;
        visited[i] = true;
        Fraction rawF = raw[i].Meters();
        filled[i] = rawF;
        heap.Push(i, rawF, PackGlobalTie(worldIx, worldIz));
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
