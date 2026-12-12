using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Full deterministic watershed partition result around a queried world point or coverage box, including
/// all natural sub-basins, topological DAG traversal helpers, O(1) L3 cell ownership lookup, and
/// structural invariant telemetry.
/// </summary>
public sealed class UnifiedWatershedPartitionResult
{
    private readonly Dictionary<UnifiedSubBasinId, UnifiedSubBasinDescriptor> _byId;
    private readonly Dictionary<(long L3x, long L3z), UnifiedSubBasinDescriptor> _byL3Cell;

    public IReadOnlyList<UnifiedSubBasinDescriptor> SubBasins { get; }
    public UnifiedSubBasinDescriptor TargetSubBasin { get; }
    public UnifiedSubBasinId[] CoveringSubBasinIds { get; }
    public AreaM2 FullWatershedAreaM2 { get; }
    public AreaM2 AreaConservationErrorM2 { get; }
    public int UpslopeEdgeCount { get; }
    public int SideLeakCount { get; }
    public long MaxDenseBBox2mCells { get; }

    public UnifiedWatershedPartitionResult(
        IReadOnlyList<UnifiedSubBasinDescriptor> subBasins,
        UnifiedSubBasinDescriptor targetSubBasin,
        AreaM2 fullWatershedAreaM2,
        AreaM2 areaConservationErrorM2,
        int upslopeEdgeCount,
        int sideLeakCount,
        long maxDenseBBox2mCells,
        UnifiedSubBasinId[]? coveringSubBasinIds = null)
    {
        SubBasins = subBasins;
        TargetSubBasin = targetSubBasin;
        CoveringSubBasinIds = coveringSubBasinIds ?? new[] { targetSubBasin.Id };
        FullWatershedAreaM2 = fullWatershedAreaM2;
        AreaConservationErrorM2 = areaConservationErrorM2;
        UpslopeEdgeCount = upslopeEdgeCount;
        SideLeakCount = sideLeakCount;
        MaxDenseBBox2mCells = maxDenseBBox2mCells;

        _byId = new Dictionary<UnifiedSubBasinId, UnifiedSubBasinDescriptor>(subBasins.Count);
        int totalL3 = 0;
        for (int i = 0; i < subBasins.Count; i++)
        {
            UnifiedSubBasinDescriptor d = subBasins[i];
            _byId[d.Id] = d;
            totalL3 += d.InteriorL3Cells.Length;
        }

        _byL3Cell = new Dictionary<(long L3x, long L3z), UnifiedSubBasinDescriptor>(totalL3);
        for (int i = 0; i < subBasins.Count; i++)
        {
            UnifiedSubBasinDescriptor d = subBasins[i];
            (long Ix, long Iz)[] cells = d.InteriorL3Cells;
            for (int c = 0; c < cells.Length; c++)
                _byL3Cell[cells[c]] = d;
        }
    }

    public bool TryGetSubBasin(UnifiedSubBasinId id, out UnifiedSubBasinDescriptor? descriptor)
        => _byId.TryGetValue(id, out descriptor);

    public bool TryGetSubBasinAtL3(long l3x, long l3z, out UnifiedSubBasinDescriptor? descriptor)
        => _byL3Cell.TryGetValue((l3x, l3z), out descriptor);

    /// <summary>
    /// Returns all upstream sub-basins required to advance <paramref name="targetId"/> in strict
    /// topological upstream-to-downstream order (ending with <paramref name="targetId"/>).
    /// </summary>
    public List<UnifiedSubBasinDescriptor> GetUpstreamExecutionOrder(UnifiedSubBasinId targetId)
    {
        var order = new List<UnifiedSubBasinDescriptor>();
        var visited = new HashSet<UnifiedSubBasinId>();

        void Visit(UnifiedSubBasinId id)
        {
            if (!visited.Add(id)) return;
            if (!_byId.TryGetValue(id, out UnifiedSubBasinDescriptor? desc)) return;
            for (int i = 0; i < desc.UpstreamSubBasinIds.Length; i++)
                Visit(desc.UpstreamSubBasinIds[i]);
            order.Add(desc);
        }

        Visit(targetId);
        return order;
    }
}

/// <summary>
/// Deterministic, strictly observer-independent natural watershed delineator and fast parallel 2 m static
/// grid builder rooted in centered <see cref="WorldGrid"/> L3 (54 m) cells and canonical L8 (13,122 m) sectors.
/// Splits arbitrary mountain river networks strictly along topographic ridgelines and natural creek/river
/// junctions (plus single-cell main-stem throats when a canyon reach reaches VRAM bounds) into self-contained
/// sub-basins with strictly downhill-only DAG edges and bounded VRAM (&lt; 4.5M cells everywhere).
/// </summary>
public static class UnifiedWatershedPartition
{
    private const int CollarL7InL3Cells = 81; // L7 (4,374 m) / L3 (54 m) = 81 L3 cells per side
    private const int LevelsL8ToL3 = 5;       // 3^5 = 243 L3 cells per L8 sector axis

    private static readonly int[] Dx8 = { -1, 0, 1, -1, 1, -1, 0, 1 };
    private static readonly int[] Dz8 = { -1, -1, -1, 0, 0, 1, 1, 1 };
    private static readonly Fraction Sqrt2 = Fraction.Of(1.4142135623730951);
    private static readonly Fraction MacroCellSizeF = UnifiedWatershedConstants.MacroCellSizeMeters.Meters();
    private static readonly Fraction MacroCellAreaF = MacroCellSizeF * MacroCellSizeF;
    private static readonly Fraction[] Dist8F =
    {
        MacroCellSizeF * Sqrt2, MacroCellSizeF, MacroCellSizeF * Sqrt2,
        MacroCellSizeF, MacroCellSizeF,
        MacroCellSizeF * Sqrt2, MacroCellSizeF, MacroCellSizeF * Sqrt2,
    };

    private static readonly Fraction F0 = Fraction.Zero;
    private static readonly Fraction F1 = Fraction.One;
    private static readonly Fraction F0_04 = Fraction.Of(0.04);
    private static readonly Fraction F0_25 = Fraction.Of(0.25);
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F2 = Fraction.Of(2.0);
    private static readonly Fraction F3 = Fraction.Of(3.0);
    private static readonly Fraction Inv3 = Fraction.Of(1.0 / 3.0);
    private static readonly Fraction F0_45 = Fraction.Of(0.45);
    private static readonly Fraction F0_92 = Fraction.Of(0.92);
    private static readonly Fraction PriorityFloodEps = Fraction.Of(1.0e-4);

    // Prevailing Colorado Rockies winter storm wind direction (blowing from WNW -> upwind unit vector (-0.927, -0.375))
    private static readonly Fraction UpwindDirX = Fraction.Of(-0.927);
    private static readonly Fraction UpwindDirZ = Fraction.Of(-0.375);

    /// <summary>
    /// Partitions the natural watershed draining past spawn (0, 0) into observer-independent sub-basins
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
    /// Partitions the natural watershed draining past spawn (0, 0) into observer-independent sub-basins.
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionAroundSpawn(VoronoiRockiesTerrain terrain)
        => PartitionAroundPoint(terrain, Meter.Zero, Meter.Zero);

    /// <summary>
    /// Partitions the natural watershed draining past (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>)
    /// strictly at topographic ridgelines and river junctions on a canonical L8-sector + L7-collar L3 (54 m) D8 lattice.
    /// Strictly observer-independent: any two points inside the same L8 sector share the exact same canonical L3 analysis grid.
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionAroundPoint(
        VoronoiRockiesTerrain terrain,
        Meter centerXMeters,
        Meter centerZMeters)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));

        long sx = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, centerXMeters);
        long sz = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, centerZMeters);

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
    /// canonical L8 world sectors covering [<paramref name="minXMeters"/>, <paramref name="maxXMeters"/>] x
    /// [<paramref name="minZMeters"/>, <paramref name="maxZMeters"/>] plus a fixed L7 (4,374 m = 81 L3 cells)
    /// collar, collects ALL natural watersheds intersecting the requested box, partitions every touched watershed
    /// bottom-up at ridgelines and river junctions, and returns all sub-basins with <c>CoveringSubBasinIds</c>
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

        long minSx = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, loX);
        long maxSx = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, hiX);
        long minSz = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, loZ);
        long maxSz = WorldGrid.WorldToCoordLong(WorldGridLevel.L8, hiZ);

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
    /// Partitions ALL natural watersheds intersecting the canonical L8 sector rectangle
    /// [<paramref name="minSx"/>..<paramref name="maxSx"/>] x [<paramref name="minSz"/>..<paramref name="maxSz"/>],
    /// guaranteeing 100% L3 cell coverage across every included L8 sector with zero observer dependence.
    /// </summary>
    internal static UnifiedWatershedPartitionResult PartitionCanonicalL8Sectors(
        VoronoiRockiesTerrain terrain,
        long minSx,
        long maxSx,
        long minSz,
        long maxSz)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));

        long qMinIx = WorldGrid.FirstDescendantCoord(minSx, LevelsL8ToL3);
        long qMaxIx = WorldGrid.FirstDescendantCoord(maxSx + 1L, LevelsL8ToL3) - 1L;
        long qMinIz = WorldGrid.FirstDescendantCoord(minSz, LevelsL8ToL3);
        long qMaxIz = WorldGrid.FirstDescendantCoord(maxSz + 1L, LevelsL8ToL3) - 1L;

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
        long coreMinIx = WorldGrid.FirstDescendantCoord(minSx, LevelsL8ToL3);
        long coreMaxIx = WorldGrid.FirstDescendantCoord(maxSx + 1L, LevelsL8ToL3) - 1L;
        long coreMinIz = WorldGrid.FirstDescendantCoord(minSz, LevelsL8ToL3);
        long coreMaxIz = WorldGrid.FirstDescendantCoord(maxSz + 1L, LevelsL8ToL3) - 1L;

        long startIx = coreMinIx - CollarL7InL3Cells;
        long endIx = coreMaxIx + CollarL7InL3Cells;
        long startIz = coreMinIz - CollarL7InL3Cells;
        long endIz = coreMaxIz + CollarL7InL3Cells;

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

        // 1. Exact Priority-Flood + steepest-descent D8 receiver tree with canonical global tie-break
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
        Fraction invCellSize = F1 / MacroCellSizeF;
        while (heap.Count > 0)
        {
            int cur = heap.Pop(out Fraction curE);
            popOrder[popCount++] = cur;
            int cx = cur % gridW, cz = cur / gridW;
            for (int d = 0; d < 8; d++)
            {
                int nx = cx + Dx8[d], nz = cz + Dz8[d];
                if ((uint)nx >= (uint)gridW || (uint)nz >= (uint)gridH) continue;
                int nb = nz * gridW + nx;
                if (visited[nb]) continue;
                visited[nb] = true;
                breachParent[nb] = cur;
                Fraction minFill = curE + PriorityFloodEps * (Dist8F[d] * invCellSize);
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
                for (int d = 0; d < 8; d++)
                {
                    int nb = (cz + Dz8[d]) * gridW + (cx + Dx8[d]);
                    Fraction drop = e0 - filled[nb];
                    if (drop <= F0) continue;
                    Fraction slp = drop / Dist8F[d];
                    if (slp > bestS) { bestS = slp; bestR = nb; }
                }
                recv[i] = bestR >= 0 ? bestR : breachParent[i];
            }
        });

        var totalAreaM2 = new Fraction[n];
        Array.Fill(totalAreaM2, MacroCellAreaF);
        var bankfullQ = new DischargeM3PerSec[n];
        SpeedMps baseRunoffMps = StageBPhysicsConstants.BaseRunoffRateMps;
        SpeedMps runoffGainMps = StageBPhysicsConstants.AlpineRunoffRateMps - baseRunoffMps;
        Meter alpineLowAsl = StageBPhysicsConstants.AlpineElevLowAslMeters;
        Meter alpineHighAsl = StageBPhysicsConstants.AlpineElevHighAslMeters;
        Fraction bankfullScale = StageBPhysicsConstants.BankfullFlowScaleFrac;
        AreaM2 l3AreaM2 = WorldGrid.L3AreaM2;
        Parallel.For(0, gridH, gz =>
        {
            int row = gz * gridW;
            for (int gx = 0; gx < gridW; gx++)
            {
                int idx = row + gx;
                Fraction alpineT = ModelMath.SmoothStep(alpineLowAsl, alpineHighAsl, Meter.Meters(elev[idx]));
                SpeedMps rRate = baseRunoffMps + runoffGainMps * alpineT;
                bankfullQ[idx] = DischargeM3PerSec.FromRunoff(rRate, l3AreaM2) * bankfullScale;
            }
        });

        var childCount = new int[n];
        for (int p = popCount - 1; p >= 0; p--)
        {
            int i = popOrder[p];
            int r = recv[i];
            if (r >= 0)
            {
                totalAreaM2[r] += totalAreaM2[i];
                bankfullQ[r] += bankfullQ[i];
                childCount[r]++;
            }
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

        // 2. Trace downhill from EVERY queried L3 cell to its root outlet and collect all touched watersheds
        int qGx0 = Math.Clamp((int)(queryMinL3Ix - startIx), 0, gridW - 1);
        int qGx1 = Math.Clamp((int)(queryMaxL3Ix - startIx), 0, gridW - 1);
        int qGz0 = Math.Clamp((int)(queryMinL3Iz - startIz), 0, gridH - 1);
        int qGz1 = Math.Clamp((int)(queryMaxL3Iz - startIz), 0, gridH - 1);

        var rootOfCell = new int[n];
        Array.Fill(rootOfCell, -1);
        var isRootOutlet = new bool[n];
        var rootOutlets = new List<int>(64);
        var traceStack = new List<int>(256);

        for (int gz = qGz0; gz <= qGz1; gz++)
        {
            int row = gz * gridW;
            for (int gx = qGx0; gx <= qGx1; gx++)
            {
                int idx = row + gx;
                int root = rootOfCell[idx];
                if (root < 0)
                {
                    traceStack.Clear();
                    int cur = idx;
                    int guard = 0;
                    while (rootOfCell[cur] < 0 && recv[cur] >= 0 && guard++ < n)
                    {
                        traceStack.Add(cur);
                        cur = recv[cur];
                    }
                    root = rootOfCell[cur] >= 0 ? rootOfCell[cur] : cur;
                    rootOfCell[cur] = root;
                    for (int s = 0; s < traceStack.Count; s++)
                        rootOfCell[traceStack[s]] = root;
                }
                if (!isRootOutlet[root])
                {
                    isRootOutlet[root] = true;
                    rootOutlets.Add(root);
                }
            }
        }

        rootOutlets.Sort((a, b) =>
        {
            long az = startIz + (a / gridW), bz = startIz + (b / gridW);
            if (az != bz) return az.CompareTo(bz);
            long ax = startIx + (a % gridW), bx = startIx + (b % gridW);
            return ax.CompareTo(bx);
        });

        var fullBasinMask = new bool[n];
        var qMask = new Queue<int>();
        for (int r = 0; r < rootOutlets.Count; r++)
        {
            int root = rootOutlets[r];
            if (!fullBasinMask[root])
            {
                fullBasinMask[root] = true;
                qMask.Enqueue(root);
            }
        }
        int fullBasinCellCount = 0;
        while (qMask.Count > 0)
        {
            int u = qMask.Dequeue();
            fullBasinCellCount++;
            for (int e = childOffset[u]; e < childOffset[u + 1]; e++)
            {
                int ch = children[e];
                if (!fullBasinMask[ch]) { fullBasinMask[ch] = true; qMask.Enqueue(ch); }
            }
        }

        // 3. Bottom-up topological natural confluence & bbox-bounded reach splitter across all touched watersheds
        Fraction aMinF = UnifiedWatershedConstants.PartitionMinAreaM2.SquareMeters();
        Fraction aTargetF = UnifiedWatershedConstants.PartitionTargetAreaM2.SquareMeters();
        Fraction aMaxF = UnifiedWatershedConstants.PartitionMaxAreaM2.SquareMeters();
        long maxBBoxCells = UnifiedWatershedConstants.PartitionMaxBBox2mCells;
        long reachSplitBBoxCells = (Fraction.Of((double)maxBBoxCells) * F0_92).FloorToLong();

        var inDeg = new int[n];
        var topo = new List<int>(fullBasinCellCount);
        var qTopo = new Queue<int>();
        for (int i = 0; i < n; i++)
        {
            if (!fullBasinMask[i]) continue;
            int cnt = 0;
            for (int e = childOffset[i]; e < childOffset[i + 1]; e++)
                if (fullBasinMask[children[e]]) cnt++;
            inDeg[i] = cnt;
            if (cnt == 0) qTopo.Enqueue(i);
        }
        while (qTopo.Count > 0)
        {
            int u = qTopo.Dequeue();
            topo.Add(u);
            int r = recv[u];
            if (r >= 0 && fullBasinMask[r] && --inDeg[r] == 0) qTopo.Enqueue(r);
        }

        var localAccF = new Fraction[n];
        var bbMinX = new int[n];
        var bbMaxX = new int[n];
        var bbMinZ = new int[n];
        var bbMaxZ = new int[n];
        var isSealedPourPoint = new bool[n];
        var pourPoints = new List<int>();

        for (int t = 0; t < topo.Count; t++)
        {
            int u = topo[t];
            int ux = u % gridW, uz = u / gridW;
            var unsealedTribs = new List<(int Child, Fraction Area)>();
            Fraction sumTribs = F0;
            int minXCell = ux, maxXCell = ux, minZCell = uz, maxZCell = uz;

            for (int e = childOffset[u]; e < childOffset[u + 1]; e++)
            {
                int c = children[e];
                if (!fullBasinMask[c] || isSealedPourPoint[c]) continue;
                unsealedTribs.Add((c, localAccF[c]));
                sumTribs += localAccF[c];
                if (bbMinX[c] < minXCell) minXCell = bbMinX[c];
                if (bbMaxX[c] > maxXCell) maxXCell = bbMaxX[c];
                if (bbMinZ[c] < minZCell) minZCell = bbMinZ[c];
                if (bbMaxZ[c] > maxZCell) maxZCell = bbMaxZ[c];
            }

            long combinedBBox = ComputeAlignedPadded2mCells(minXCell, maxXCell, minZCell, maxZCell);

            // Rule 1: Confluence junction split (area target OR diagonal bbox VRAM cap)
            if (unsealedTribs.Count >= 2 && ((sumTribs + MacroCellAreaF) > aTargetF || combinedBBox > maxBBoxCells))
            {
                var bigTribs = new List<(int Child, Fraction Area)>();
                for (int k = 0; k < unsealedTribs.Count; k++)
                {
                    if (unsealedTribs[k].Area >= aMinF || combinedBBox > maxBBoxCells)
                        bigTribs.Add(unsealedTribs[k]);
                }

                if (bigTribs.Count >= 2 || (bigTribs.Count == 1 && ((sumTribs + MacroCellAreaF) > aMaxF || combinedBBox > maxBBoxCells)))
                {
                    bigTribs.Sort((a, b) =>
                    {
                        if (a.Area != b.Area) return a.Area > b.Area ? -1 : 1;
                        long az = startIz + (a.Child / gridW), bz = startIz + (b.Child / gridW);
                        if (az != bz) return az.CompareTo(bz);
                        long ax = startIx + (a.Child % gridW), bx = startIx + (b.Child % gridW);
                        return ax.CompareTo(bx);
                    });

                    Fraction remaining = sumTribs + MacroCellAreaF;
                    var kept = new List<(int Child, Fraction Area)>(unsealedTribs);
                    for (int k = 0; k < bigTribs.Count; k++)
                    {
                        var trib = bigTribs[k];
                        int kMinX = ux, kMaxX = ux, kMinZ = uz, kMaxZ = uz;
                        for (int j = 0; j < kept.Count; j++)
                        {
                            int kc = kept[j].Child;
                            if (bbMinX[kc] < kMinX) kMinX = bbMinX[kc];
                            if (bbMaxX[kc] > kMaxX) kMaxX = bbMaxX[kc];
                            if (bbMinZ[kc] < kMinZ) kMinZ = bbMinZ[kc];
                            if (bbMaxZ[kc] > kMaxZ) kMaxZ = bbMaxZ[kc];
                        }
                        long kBBox = ComputeAlignedPadded2mCells(kMinX, kMaxX, kMinZ, kMaxZ);
                        if (remaining <= aTargetF && kBBox <= maxBBoxCells && bigTribs.Count >= 2) break;
                        if (trib.Area < aMinF * F0_45 && kBBox <= maxBBoxCells) continue;

                        isSealedPourPoint[trib.Child] = true;
                        pourPoints.Add(trib.Child);
                        remaining -= trib.Area;
                        for (int j = kept.Count - 1; j >= 0; j--)
                        {
                            if (kept[j].Child == trib.Child) { kept.RemoveAt(j); break; }
                        }
                    }

                    minXCell = ux; maxXCell = ux; minZCell = uz; maxZCell = uz;
                    for (int j = 0; j < kept.Count; j++)
                    {
                        int kc = kept[j].Child;
                        if (bbMinX[kc] < minXCell) minXCell = bbMinX[kc];
                        if (bbMaxX[kc] > maxXCell) maxXCell = bbMaxX[kc];
                        if (bbMinZ[kc] < minZCell) minZCell = bbMinZ[kc];
                        if (bbMaxZ[kc] > maxZCell) maxZCell = bbMaxZ[kc];
                    }
                    localAccF[u] = remaining;
                }
                else
                {
                    localAccF[u] = sumTribs + MacroCellAreaF;
                }
            }
            else
            {
                localAccF[u] = sumTribs + MacroCellAreaF;
            }

            bbMinX[u] = minXCell; bbMaxX[u] = maxXCell;
            bbMinZ[u] = minZCell; bbMaxZ[u] = maxZCell;
            long curBBox = ComputeAlignedPadded2mCells(minXCell, maxXCell, minZCell, maxZCell);

            // Hard VRAM ceiling guard if a root outlet's final step pushed bbox past PartitionMaxBBox2mCells
            if (isRootOutlet[u] && curBBox > maxBBoxCells && unsealedTribs.Count >= 1)
            {
                for (int k = 0; k < unsealedTribs.Count; k++)
                {
                    int ch = unsealedTribs[k].Child;
                    if (!isSealedPourPoint[ch])
                    {
                        isSealedPourPoint[ch] = true;
                        pourPoints.Add(ch);
                    }
                }
                localAccF[u] = MacroCellAreaF;
                bbMinX[u] = ux; bbMaxX[u] = ux; bbMinZ[u] = uz; bbMaxZ[u] = uz;
            }
            // Rule 2: Main-stem canyon throat split when area >= A_max OR diagonal bbox approaches VRAM ceiling
            else if (!isRootOutlet[u] && (localAccF[u] >= aMaxF || curBBox >= reachSplitBBoxCells))
            {
                isSealedPourPoint[u] = true;
                pourPoints.Add(u);
                localAccF[u] = F0;
                bbMinX[u] = ux; bbMaxX[u] = ux; bbMinZ[u] = uz; bbMaxZ[u] = uz;
            }
        }

        for (int r = 0; r < rootOutlets.Count; r++)
        {
            int root = rootOutlets[r];
            if (!isSealedPourPoint[root])
            {
                isSealedPourPoint[root] = true;
                pourPoints.Add(root);
            }
        }

        // Canonical sort by global pour-point (worldIz, worldIx)
        pourPoints.Sort((a, b) =>
        {
            long az = startIz + (a / gridW), bz = startIz + (b / gridW);
            if (az != bz) return az.CompareTo(bz);
            long ax = startIx + (a % gridW), bx = startIx + (b % gridW);
            return ax.CompareTo(bx);
        });

        var cellToBasinIdx = new int[n];
        Array.Fill(cellToBasinIdx, -1);
        int basinCount = pourPoints.Count;
        var basinIds = new UnifiedSubBasinId[basinCount];
        var basinCellsL3 = new List<(long Ix, long Iz)>[basinCount];
        var bMinIx = new long[basinCount];
        var bMaxIx = new long[basinCount];
        var bMinIz = new long[basinCount];
        var bMaxIz = new long[basinCount];
        var bMinElev = new Fraction[basinCount];
        var bMaxElev = new Fraction[basinCount];
        var bPourIx = new long[basinCount];
        var bPourIz = new long[basinCount];
        var basinOverlapsQuery = new bool[basinCount];

        for (int bi = 0; bi < basinCount; bi++)
        {
            int pp = pourPoints[bi];
            long pix = startIx + (pp % gridW);
            long piz = startIz + (pp / gridW);
            basinIds[bi] = UnifiedSubBasinId.FromPourPoint(pix, piz);
            bPourIx[bi] = pix;
            bPourIz[bi] = piz;

            var cells = new List<(long Ix, long Iz)>();
            long minIx = long.MaxValue, maxIx = long.MinValue, minIz = long.MaxValue, maxIz = long.MinValue;
            Fraction minE = Fraction.Of(1e9), maxE = Fraction.Of(-1e9);

            var bfs = new Queue<int>();
            cellToBasinIdx[pp] = bi;
            bfs.Enqueue(pp);
            while (bfs.Count > 0)
            {
                int cur = bfs.Dequeue();
                long cix = startIx + (cur % gridW);
                long ciz = startIz + (cur / gridW);
                cells.Add((cix, ciz));
                if (cix >= queryMinL3Ix && cix <= queryMaxL3Ix && ciz >= queryMinL3Iz && ciz <= queryMaxL3Iz)
                    basinOverlapsQuery[bi] = true;

                if (cix < minIx) minIx = cix; if (cix > maxIx) maxIx = cix;
                if (ciz < minIz) minIz = ciz; if (ciz > maxIz) maxIz = ciz;
                if (elev[cur] < minE) minE = elev[cur];
                if (elev[cur] > maxE) maxE = elev[cur];

                for (int e = childOffset[cur]; e < childOffset[cur + 1]; e++)
                {
                    int ch = children[e];
                    if (!fullBasinMask[ch] || isSealedPourPoint[ch]) continue;
                    if (cellToBasinIdx[ch] < 0)
                    {
                        cellToBasinIdx[ch] = bi;
                        bfs.Enqueue(ch);
                    }
                }
            }

            basinCellsL3[bi] = cells;
            bMinIx[bi] = minIx; bMaxIx[bi] = maxIx;
            bMinIz[bi] = minIz; bMaxIz[bi] = maxIz;
            bMinElev[bi] = minE; bMaxElev[bi] = maxE;
        }

        // Link DAG edges & collect exact upstream 2 m entry cells (centered L3 alignment: local center = +13)
        const int cellsPerL3 = UnifiedWatershedConstants.Cells2mPerL3;
        const int halfL3Cells = cellsPerL3 / 2; // 13 (exact center of 27 2m cells!)

        var downBasinIdx = new int[basinCount];
        Array.Fill(downBasinIdx, -1);
        var upBasinLists = new List<UnifiedSubBasinId>[basinCount];
        var upEntryLists = new List<UnifiedUpstreamEntryCell>[basinCount];
        for (int bi = 0; bi < basinCount; bi++)
        {
            upBasinLists[bi] = new List<UnifiedSubBasinId>();
            upEntryLists[bi] = new List<UnifiedUpstreamEntryCell>();
        }

        int upslopeEdges = 0;
        for (int bi = 0; bi < basinCount; bi++)
        {
            int pp = pourPoints[bi];
            int downIdx = recv[pp];
            if (downIdx >= 0 && fullBasinMask[downIdx])
            {
                int dbi = cellToBasinIdx[downIdx];
                downBasinIdx[bi] = dbi;
                if (filled[pp] <= filled[downIdx]) upslopeEdges++;

                long downIx = startIx + (downIdx % gridW);
                long downIz = startIz + (downIdx / gridW);
                long downOriginIx = bMinIx[dbi] - 1L;
                long downOriginIz = bMinIz[dbi] - 1L;
                int entryCellX = (int)((downIx - downOriginIx) * cellsPerL3 + halfL3Cells);
                int entryCellZ = (int)((downIz - downOriginIz) * cellsPerL3 + halfL3Cells);
                upBasinLists[dbi].Add(basinIds[bi]);
                upEntryLists[dbi].Add(new UnifiedUpstreamEntryCell(entryCellX, entryCellZ, basinIds[bi]));
            }
        }

        // Verify zero non-junction side leaks and exact area conservation
        int sideLeaks = 0;
        for (int i = 0; i < n; i++)
        {
            if (!fullBasinMask[i]) continue;
            int r = recv[i];
            if (r >= 0 && fullBasinMask[r])
            {
                if (cellToBasinIdx[i] != cellToBasinIdx[r] && !isSealedPourPoint[i])
                    sideLeaks++;
            }
        }

        var descriptors = new List<UnifiedSubBasinDescriptor>(basinCount);
        var coveringIds = new List<UnifiedSubBasinId>(Math.Min(basinCount, 32));
        Fraction sumAreaF = F0;
        long maxDenseCells = 0L;
        for (int bi = 0; bi < basinCount; bi++)
        {
            long originL3Ix = bMinIx[bi] - 1L;
            long originL3Iz = bMinIz[bi] - 1L;
            int rawW2 = (int)((bMaxIx[bi] - bMinIx[bi] + 3L) * cellsPerL3);
            int rawH2 = (int)((bMaxIz[bi] - bMinIz[bi] + 3L) * cellsPerL3);
            int gridW2 = AlignUpToTile(rawW2);
            int gridH2 = AlignUpToTile(rawH2);
            long denseCells = (long)gridW2 * gridH2;
            if (denseCells > maxDenseCells) maxDenseCells = denseCells;

            int pourCellX = (int)((bPourIx[bi] - originL3Ix) * cellsPerL3 + halfL3Cells);
            int pourCellZ = (int)((bPourIz[bi] - originL3Iz) * cellsPerL3 + halfL3Cells);

            Fraction localAreaF = Fraction.Of(basinCellsL3[bi].Count) * MacroCellAreaF;
            sumAreaF += localAreaF;

            int pp = pourPoints[bi];
            descriptors.Add(new UnifiedSubBasinDescriptor(
                id: basinIds[bi],
                downstreamSubBasinId: downBasinIdx[bi] >= 0 ? basinIds[downBasinIdx[bi]] : UnifiedSubBasinId.None,
                originXMeters: WorldGrid.CoordMinMeters(WorldGridLevel.L3, originL3Ix),
                originZMeters: WorldGrid.CoordMinMeters(WorldGridLevel.L3, originL3Iz),
                gridWidth: gridW2,
                gridHeight: gridH2,
                cellSizeMeters: UnifiedWatershedConstants.CellSizeMeters,
                drainageAreaM2: AreaM2.SquareMeters(localAreaF),
                totalUpstreamDrainageAreaM2: AreaM2.SquareMeters(totalAreaM2[pp]),
                inBasinCellCount: (long)basinCellsL3[bi].Count * (cellsPerL3 * cellsPerL3),
                pourPointCellX: pourCellX,
                pourPointCellZ: pourCellZ,
                minElevAslMeters: Meter.Meters(bMinElev[bi]),
                maxElevAslMeters: Meter.Meters(bMaxElev[bi]),
                pourPointElevAslMeters: Meter.Meters(elev[pp]),
                upstreamSubBasinIds: upBasinLists[bi].ToArray(),
                upstreamEntryCells: upEntryLists[bi].ToArray(),
                minL3Ix: bMinIx[bi],
                maxL3Ix: bMaxIx[bi],
                minL3Iz: bMinIz[bi],
                maxL3Iz: bMaxIz[bi],
                originL3Ix: originL3Ix,
                originL3Iz: originL3Iz,
                interiorL3Cells: basinCellsL3[bi].ToArray(),
                pourPointL3Ix: bPourIx[bi],
                pourPointL3Iz: bPourIz[bi],
                totalBankfullRunoffM3PerSec: bankfullQ[pp]));

            if (basinOverlapsQuery[bi])
                coveringIds.Add(basinIds[bi]);
        }

        Fraction fullAreaF = Fraction.Of(fullBasinCellCount) * MacroCellAreaF;
        int targetGx = Math.Clamp((int)(targetL3Ix - startIx), 0, gridW - 1);
        int targetGz = Math.Clamp((int)(targetL3Iz - startIz), 0, gridH - 1);
        int targetBasinIdx = cellToBasinIdx[targetGz * gridW + targetGx];
        UnifiedSubBasinDescriptor targetDesc = descriptors[targetBasinIdx >= 0 ? targetBasinIdx : 0];
        if (coveringIds.Count == 0)
            coveringIds.Add(targetDesc.Id);

        return new UnifiedWatershedPartitionResult(
            descriptors,
            targetDesc,
            AreaM2.SquareMeters(fullAreaF),
            AreaM2.SquareMeters((sumAreaF - fullAreaF).Abs()),
            upslopeEdges,
            sideLeaks,
            maxDenseCells,
            coveringIds.ToArray());
    }

    /// <summary>
    /// Fast parallel 2 m static grid builder populating exact elevation, regolith depth, central-difference
    /// surface normals, Winstral (2002) WNW winter wind-drift shelter, live Ecohydrology (or baseline Front Range)
    /// canopy/LAI/rooting depth, and in-basin mask for one natural sub-basin.
    /// Reads exact carved Stage B L3 containers directly whenever all interior L3 cells exist in
    /// <see cref="StageBCoverageManager"/> (independent of the transient resident-basin descriptor cache);
    /// otherwise builds from <see cref="VoronoiRockiesTerrain"/> + <see cref="RockiesGeologyField"/> without
    /// triggering recursive Stage B solves.
    /// </summary>
    public static UnifiedBasinStaticGrid BuildStatic2mBasinGrid(
        TerrainField terrainField,
        UnifiedSubBasinDescriptor descriptor)
    {
        if (terrainField is null) throw new ArgumentNullException(nameof(terrainField));
        if (descriptor is null) throw new ArgumentNullException(nameof(descriptor));

        StageBCoverageManager stageB = terrainField.LocalFluvialErosion.StageBCoverage;
        EcohydrologyField? eco = terrainField.TryGetEcohydrologyIfCreated();
        if (TryBuildStatic2mBasinGridFromStageB(
                descriptor,
                terrainField.ValleyDatumAslMeters,
                stageB,
                terrainField.VoronoiTerrain,
                terrainField.Geology,
                eco,
                out UnifiedBasinStaticGrid? stageBGrid)
            && stageBGrid is not null)
        {
            return stageBGrid;
        }

        return BuildStatic2mBasinGrid(terrainField.VoronoiTerrain, terrainField.Geology, descriptor, eco);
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

        // Collect interior + 1-ring halo L3 cells (ensures exact central-diff normals & upwind Winstral taps!)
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
            regDepth);

        return FinalizeStaticCellsFromElevationAndRegolith(descriptor, elevAsl, regDepth, inBasinMask, hasElev, ecohydrology);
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
        Fraction[] regDepth)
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
                        out _, out Meter regM, out _, out _, out _, out _, out _, out _);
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
                }
            }
        });
    }

    private static bool TryBuildStatic2mBasinGridFromStageB(
        UnifiedSubBasinDescriptor descriptor,
        Meter valleyDatumAslMeters,
        StageBCoverageManager stageB,
        VoronoiRockiesTerrain? voronoi,
        RockiesGeologyField? geology,
        EcohydrologyField? ecohydrology,
        out UnifiedBasinStaticGrid? grid)
    {
        int w2 = descriptor.GridWidth;
        int h2 = descriptor.GridHeight;
        int total2 = w2 * h2;
        long originL3Ix = descriptor.OriginL3Ix;
        long originL3Iz = descriptor.OriginL3Iz;
        const int cellsPerL3 = UnifiedWatershedConstants.Cells2mPerL3;

        (long Ix, long Iz)[] interior = descriptor.InteriorL3Cells;
        if (interior.Length == 0)
        {
            grid = null;
            return false;
        }

        var interiorContainers = new StageBL3Container[interior.Length];
        var interiorSet = new HashSet<(long Ix, long Iz)>(interior.Length);
        for (int i = 0; i < interior.Length; i++)
        {
            (long ix, long iz) = interior[i];
            if (!stageB.TryGetL3Container(ix, iz, out StageBL3Container? cont) || cont is null)
            {
                grid = null;
                return false;
            }
            interiorContainers[i] = cont;
            interiorSet.Add((ix, iz));
        }

        // Collect 1-ring halo L3 cells inside the descriptor bounding box for smooth rim normals & Winstral shelter.
        int maxL3CountX = w2 / cellsPerL3;
        int maxL3CountZ = h2 / cellsPerL3;
        var haloSeen = new HashSet<(long Ix, long Iz)>(interior.Length);
        var solvedHalo = new List<StageBL3Container>(64);
        var unsolvedHalo = new List<(long Ix, long Iz)>(64);

        for (int i = 0; i < interior.Length; i++)
        {
            (long ix, long iz) = interior[i];
            for (int d = 0; d < 8; d++)
            {
                long nx = ix + Dx8[d];
                long nz = iz + Dz8[d];
                if (nx < originL3Ix || nx >= originL3Ix + maxL3CountX ||
                    nz < originL3Iz || nz >= originL3Iz + maxL3CountZ)
                    continue;
                var key = (nx, nz);
                if (interiorSet.Contains(key) || !haloSeen.Add(key))
                    continue;

                if (stageB.TryGetL3Container(nx, nz, out StageBL3Container? haloCont) && haloCont is not null)
                    solvedHalo.Add(haloCont);
                else
                    unsolvedHalo.Add(key);
            }
        }

        var elevAsl = new Fraction[total2];
        var regDepth = new Fraction[total2];
        var inBasinMask = new bool[total2];
        var hasElev = new bool[total2];
        Fraction datumF = valleyDatumAslMeters.Meters();

        Parallel.For(0, interior.Length, i =>
        {
            (long ix, long iz) = interior[i];
            StageBL3Container cont = interiorContainers[i];
            int bx = (int)((ix - originL3Ix) * cellsPerL3);
            int bz = (int)((iz - originL3Iz) * cellsPerL3);
            Meter[] surfLocal = cont.SurfaceElevLocalMeters;
            Meter[] regLocal = cont.RegolithDepthMeters;

            for (int lz = 0; lz < cellsPerL3; lz++)
            {
                int dstRow = (bz + lz) * w2 + bx;
                int srcRow = lz * cellsPerL3;
                for (int lx = 0; lx < cellsPerL3; lx++)
                {
                    int dstIdx = dstRow + lx;
                    int srcIdx = srcRow + lx;
                    inBasinMask[dstIdx] = true;
                    elevAsl[dstIdx] = surfLocal[srcIdx].Meters() + datumF;
                    regDepth[dstIdx] = regLocal[srcIdx].Meters();
                    hasElev[dstIdx] = true;
                }
            }
        });

        if (solvedHalo.Count > 0)
        {
            Parallel.For(0, solvedHalo.Count, i =>
            {
                StageBL3Container cont = solvedHalo[i];
                int bx = (int)((cont.L3X - originL3Ix) * cellsPerL3);
                int bz = (int)((cont.L3Z - originL3Iz) * cellsPerL3);
                Meter[] surfLocal = cont.SurfaceElevLocalMeters;
                Meter[] regLocal = cont.RegolithDepthMeters;

                for (int lz = 0; lz < cellsPerL3; lz++)
                {
                    int dstRow = (bz + lz) * w2 + bx;
                    int srcRow = lz * cellsPerL3;
                    for (int lx = 0; lx < cellsPerL3; lx++)
                    {
                        int dstIdx = dstRow + lx;
                        int srcIdx = srcRow + lx;
                        elevAsl[dstIdx] = surfLocal[srcIdx].Meters() + datumF;
                        regDepth[dstIdx] = regLocal[srcIdx].Meters();
                        hasElev[dstIdx] = true;
                    }
                }
            });
        }

        if (unsolvedHalo.Count > 0 && voronoi is not null)
        {
            Meter step2 = UnifiedWatershedConstants.CellSizeMeters;
            Parallel.For(0, unsolvedHalo.Count, i =>
            {
                (long ix, long iz) = unsolvedHalo[i];
                int bx = (int)((ix - originL3Ix) * cellsPerL3);
                int bz = (int)((iz - originL3Iz) * cellsPerL3);
                Meter x0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, ix);
                Meter z0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, iz);

                for (int lz = 0; lz < cellsPerL3; lz++)
                {
                    Meter wz = z0 + step2 * (Fraction.Of(lz) + F0_5);
                    int dstRow = (bz + lz) * w2 + bx;
                    for (int lx = 0; lx < cellsPerL3; lx++)
                    {
                        Meter wx = x0 + step2 * (Fraction.Of(lx) + F0_5);
                        int dstIdx = dstRow + lx;
                        elevAsl[dstIdx] = voronoi.SampleElevationAslMeters(wx, wz).Meters();
                        hasElev[dstIdx] = true;
                    }
                }
            });

            if (geology is not null)
            {
                PopulateRegolithForL3Tiles(
                    unsolvedHalo,
                    geology,
                    datumF,
                    originL3Ix,
                    originL3Iz,
                    w2,
                    h2,
                    elevAsl,
                    hasElev,
                    regDepth);
            }
        }

        grid = FinalizeStaticCellsFromElevationAndRegolith(descriptor, elevAsl, regDepth, inBasinMask, hasElev, ecohydrology);
        return true;
    }

    private static UnifiedBasinStaticGrid FinalizeStaticCellsFromElevationAndRegolith(
        UnifiedSubBasinDescriptor descriptor,
        Fraction[] elevAsl,
        Fraction[] regDepth,
        bool[] inBasinMask,
        bool[] hasElev,
        EcohydrologyField? ecohydrology = null)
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

        // Parallel 2 m surface normals, Winstral (2002) WNW wind-drift shelter, and live Ecohydrology / Front Range canopy
        var cells = new UnifiedCell2mStatic[total2];
        Fraction invTwoStep = F0_25; // 1 / (2 * 2 m)
        Fraction invOneStep = F0_5;  // 1 / (2 m)
        Fraction treelineLo = Fraction.Of(3320.0);
        Fraction treelineHi = Fraction.Of(3550.0);
        Fraction minMontane = Fraction.Of(2550.0);
        Fraction maxMontane = Fraction.Of(2850.0);
        Fraction minRootM = Fraction.Of(0.10);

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
                        F0, F1, F1,
                        LeafAreaIndex.Zero, Meter.Zero, inBasin: false);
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

                Fraction slopeMag = (gxSlp * gxSlp + gzSlp * gzSlp).Sqrt();
                Fraction invLen = F1 / (gxSlp * gxSlp + F1 + gzSlp * gzSlp).Sqrt();
                Fraction nx = -gxSlp * invLen;
                Fraction ny = invLen;
                Fraction nz = -gzSlp * invLen;

                // Winstral (2002) upwind WNW terrain shelter Sx across 16 m, 48 m, 112 m (8, 24, 56 cells)
                Fraction sxMax = Fraction.Of(-1.0);
                sxMax = Fraction.Max(sxMax, SampleUpwindSlope(elevAsl, hasElev, w2, h2, gx, gz, hC, stepCells: 8, distM: Fraction.Of(16.0)));
                sxMax = Fraction.Max(sxMax, SampleUpwindSlope(elevAsl, hasElev, w2, h2, gx, gz, hC, stepCells: 24, distM: Fraction.Of(48.0)));
                sxMax = Fraction.Max(sxMax, SampleUpwindSlope(elevAsl, hasElev, w2, h2, gx, gz, hC, stepCells: 56, distM: Fraction.Of(112.0)));
                Fraction windDrift = (F1 + sxMax * Fraction.Of(0.85)).LimitTo(Fraction.Of(0.55), Fraction.Of(1.45));

                // Live EcohydrologyField canopy/LAI/rooting depth when populated; baseline Front Range equilibrium otherwise
                Fraction canopyCover;
                Fraction laiVal;
                Fraction snowPass;
                Fraction rootM;
                int tileIdx = tzRow + (gx / cellsPerL3);
                if (ecoTileValid is not null && ecoTileValid[tileIdx])
                {
                    EcoCompactedCellSummary ecoSum = ecoTileSummaries![tileIdx];
                    Fraction totalLai = ecoSum.TotalLiveLai.Index();
                    Fraction coniferLai = ecoSum.ConiferLai.Index();
                    canopyCover = (F1 - (-F0_5 * totalLai).Exp()).Limit01();
                    laiVal = totalLai;
                    Fraction coniferCover = (F1 - (-F0_5 * coniferLai).Exp()).Limit01();
                    snowPass = (F1 - coniferCover * Fraction.Of(0.38)).LimitTo(Fraction.Of(0.55), F1);
                    rootM = Fraction.Min(regDepth[idx], Fraction.Max(minRootM, ecoSum.EffectiveRootDepthMeters.Meters()));
                }
                else
                {
                    Fraction treeElevGate = (F1 - SmoothStep(treelineLo, treelineHi, hC))
                                          * (Fraction.Of(0.55) + F0_45 * SmoothStep(minMontane, maxMontane, hC));
                    Fraction slopeGate = F1 - SmoothStep(Fraction.Of(0.55), Fraction.Of(0.90), slopeMag);
                    Fraction soilGate = SmoothStep(Fraction.Of(0.08), Fraction.Of(0.35), regDepth[idx]);
                    canopyCover = (treeElevGate * slopeGate * soilGate * Fraction.Of(0.78)).Limit01();
                    laiVal = canopyCover * Fraction.Of(4.2);
                    snowPass = (F1 - canopyCover * Fraction.Of(0.38)).LimitTo(Fraction.Of(0.55), F1);
                    rootM = Fraction.Min(regDepth[idx], Fraction.Of(0.25) + canopyCover * Fraction.Of(0.95));
                }

                cells[idx] = new UnifiedCell2mStatic(
                    Meter.Meters(hC),
                    Meter.Meters(regDepth[idx]),
                    nx, ny, nz,
                    canopyCover,
                    snowPass,
                    windDrift,
                    LeafAreaIndex.Of(laiVal),
                    Meter.Meters(rootM),
                    inB);
            }
        });

        return new UnifiedBasinStaticGrid(descriptor, cells);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction SampleUpwindSlope(
        Fraction[] elevAsl, bool[] hasElev, int w2, int h2, int gx, int gz, Fraction hC, int stepCells, Fraction distM)
    {
        int ux = gx + (UpwindDirX * Fraction.Of(stepCells)).FloorToInt();
        int uz = gz + (UpwindDirZ * Fraction.Of(stepCells)).FloorToInt();
        if ((uint)ux >= (uint)w2 || (uint)uz >= (uint)h2) return F0;
        int uIdx = uz * w2 + ux;
        if (!hasElev[uIdx]) return F0;
        return (elevAsl[uIdx] - hC) / distM;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int AlignUpToTile(int size)
    {
        const int t = UnifiedWatershedConstants.TileSize;
        return ((size + t - 1) / t) * t;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long ComputeAlignedPadded2mCells(int minX, int maxX, int minZ, int maxZ)
    {
        int w2 = AlignUpToTile((maxX - minX + 3) * UnifiedWatershedConstants.Cells2mPerL3);
        int h2 = AlignUpToTile((maxZ - minZ + 3) * UnifiedWatershedConstants.Cells2mPerL3);
        return (long)w2 * h2;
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
