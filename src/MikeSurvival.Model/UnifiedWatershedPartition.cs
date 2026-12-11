using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>
/// Full deterministic watershed partition result around a queried world point, including
/// all natural sub-basins, topological DAG traversal helpers, and structural invariant telemetry.
/// </summary>
public sealed class UnifiedWatershedPartitionResult
{
    private readonly Dictionary<UnifiedSubBasinId, UnifiedSubBasinDescriptor> _byId;

    public IReadOnlyList<UnifiedSubBasinDescriptor> SubBasins { get; }
    public UnifiedSubBasinDescriptor TargetSubBasin { get; }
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
        long maxDenseBBox2mCells)
    {
        SubBasins = subBasins;
        TargetSubBasin = targetSubBasin;
        FullWatershedAreaM2 = fullWatershedAreaM2;
        AreaConservationErrorM2 = areaConservationErrorM2;
        UpslopeEdgeCount = upslopeEdgeCount;
        SideLeakCount = sideLeakCount;
        MaxDenseBBox2mCells = maxDenseBBox2mCells;

        _byId = new Dictionary<UnifiedSubBasinId, UnifiedSubBasinDescriptor>(subBasins.Count);
        for (int i = 0; i < subBasins.Count; i++)
            _byId[subBasins[i].Id] = subBasins[i];
    }

    public bool TryGetSubBasin(UnifiedSubBasinId id, out UnifiedSubBasinDescriptor? descriptor)
        => _byId.TryGetValue(id, out descriptor);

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
/// Deterministic, observer-independent natural watershed delineator and fast parallel 2 m static grid builder.
/// Splits arbitrary mountain river networks strictly along topographic ridgelines and natural creek/river
/// junctions (plus single-cell main-stem throats when a canyon reach reaches VRAM bounds) into self-contained
/// sub-basins with strictly downhill-only DAG edges and bounded VRAM (&lt; 750 MB dense 64 B/cell everywhere).
/// </summary>
public static class UnifiedWatershedPartition
{
    public const int DefaultAnalysisGridSide64 = 448; // 448 * 64 m = 28.672 km (+/-14.336 km around query center)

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
    private static readonly Fraction F0_45 = Fraction.Of(0.45);
    private static readonly Fraction F0_92 = Fraction.Of(0.92);
    private static readonly Fraction PriorityFloodEps = Fraction.Of(1.0e-4);
    private static readonly Meter SectorWarmupProbeStepMeters = Meter.Create(8192.0);
    private static readonly Meter SectorWarmupPadMeters = Meter.Create(2048.0);

    // Prevailing Colorado Rockies winter storm wind direction (blowing from WNW -> upwind unit vector (-0.927, -0.375))
    private static readonly Fraction UpwindDirX = Fraction.Of(-0.927);
    private static readonly Fraction UpwindDirZ = Fraction.Of(-0.375);

    /// <summary>
    /// Partitions the natural watershed draining past spawn (0, 0) into observer-independent sub-basins
    /// directly from <see cref="TerrainField"/> without triggering legacy fluvial erosion locks.
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionAroundSpawn(
        TerrainField terrainField,
        int analysisGridSide64 = DefaultAnalysisGridSide64)
    {
        if (terrainField is null) throw new ArgumentNullException(nameof(terrainField));
        VoronoiRockiesTerrain voronoi = terrainField.VoronoiTerrain ?? new VoronoiRockiesTerrain(terrainField.Seed);
        return PartitionAroundPoint(voronoi, Meter.Zero, Meter.Zero, analysisGridSide64);
    }

    /// <summary>
    /// Partitions the natural watershed draining past (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>)
    /// directly from <see cref="TerrainField"/>.
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionAroundPoint(
        TerrainField terrainField,
        Meter centerXMeters,
        Meter centerZMeters,
        int analysisGridSide64 = DefaultAnalysisGridSide64)
    {
        if (terrainField is null) throw new ArgumentNullException(nameof(terrainField));
        VoronoiRockiesTerrain voronoi = terrainField.VoronoiTerrain ?? new VoronoiRockiesTerrain(terrainField.Seed);
        return PartitionAroundPoint(voronoi, centerXMeters, centerZMeters, analysisGridSide64);
    }

    /// <summary>
    /// Partitions the natural watershed draining past spawn (0, 0) into observer-independent sub-basins.
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionAroundSpawn(
        VoronoiRockiesTerrain terrain,
        int analysisGridSide64 = DefaultAnalysisGridSide64)
        => PartitionAroundPoint(terrain, Meter.Zero, Meter.Zero, analysisGridSide64);

    /// <summary>
    /// Partitions the natural watershed draining past (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>)
    /// strictly at topographic ridgelines and river junctions using a canonical bottom-up 64 m D8 pass.
    /// </summary>
    public static UnifiedWatershedPartitionResult PartitionAroundPoint(
        VoronoiRockiesTerrain terrain,
        Meter centerXMeters,
        Meter centerZMeters,
        int analysisGridSide64 = DefaultAnalysisGridSide64)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));
        if (analysisGridSide64 < 32 || (analysisGridSide64 & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(analysisGridSide64), "Analysis grid side must be an even integer >= 32.");

        int gridW = analysisGridSide64;
        int gridH = analysisGridSide64;
        int halfW = gridW / 2;
        int n = gridW * gridH;

        long centerIx = (centerXMeters / UnifiedWatershedConstants.MacroCellSizeMeters).FloorToLong();
        long centerIz = (centerZMeters / UnifiedWatershedConstants.MacroCellSizeMeters).FloorToLong();
        long startIx = centerIx - halfW;
        long startIz = centerIz - halfW;

        Meter minX = UnifiedWatershedConstants.MacroCellSizeMeters * Fraction.Of((double)startIx);
        Meter maxX = UnifiedWatershedConstants.MacroCellSizeMeters * Fraction.Of((double)(startIx + gridW));
        Meter minZ = UnifiedWatershedConstants.MacroCellSizeMeters * Fraction.Of((double)startIz);
        Meter maxZ = UnifiedWatershedConstants.MacroCellSizeMeters * Fraction.Of((double)(startIz + gridH));
        WarmupVoronoiRegionParallel(terrain, minX, maxX, minZ, maxZ);

        var elev = new Fraction[n];
        Parallel.For(0, gridH, gz =>
        {
            long wiz = startIz + gz;
            Meter wz = UnifiedWatershedConstants.MacroCellSizeMeters * (Fraction.Of((double)wiz) + F0_5);
            int row = gz * gridW;
            for (int gx = 0; gx < gridW; gx++)
            {
                long wix = startIx + gx;
                Meter wx = UnifiedWatershedConstants.MacroCellSizeMeters * (Fraction.Of((double)wix) + F0_5);
                elev[row + gx] = terrain.SampleElevationAslMeters(wx, wz).Meters();
            }
        });

        // 1. Exact Priority-Flood + steepest-descent D8 receiver tree
        var filled = new Fraction[n];
        var visited = new bool[n];
        var breachParent = new int[n];
        var popOrder = new int[n];
        Array.Fill(breachParent, -1);
        var heap = new FastMinHeap(n);

        for (int x = 0; x < gridW; x++)
        {
            Push(x, elev, filled, visited, heap);
            Push((gridH - 1) * gridW + x, elev, filled, visited, heap);
        }
        for (int z = 1; z < gridH - 1; z++)
        {
            Push(z * gridW, elev, filled, visited, heap);
            Push(z * gridW + (gridW - 1), elev, filled, visited, heap);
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
                heap.Push(nb, fn);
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
        var childCount = new int[n];
        for (int p = popCount - 1; p >= 0; p--)
        {
            int i = popOrder[p];
            int r = recv[i];
            if (r >= 0)
            {
                totalAreaM2[r] += totalAreaM2[i];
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

        // 2. Trace downhill from target point to domain outlet and collect full natural watershed mask
        int targetIdx = halfW * gridW + halfW;
        int rootOutletIdx = targetIdx;
        int guard = 0;
        while (recv[rootOutletIdx] >= 0 && guard++ < n)
            rootOutletIdx = recv[rootOutletIdx];

        var fullBasinMask = new bool[n];
        var qMask = new Queue<int>();
        fullBasinMask[rootOutletIdx] = true;
        qMask.Enqueue(rootOutletIdx);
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

        // 3. Bottom-up topological natural confluence & bbox-bounded reach splitter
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

            // Rule 2: Main-stem canyon throat split when area >= A_max OR diagonal bbox approaches VRAM ceiling
            if (u != rootOutletIdx && (localAccF[u] >= aMaxF || curBBox >= reachSplitBBoxCells))
            {
                isSealedPourPoint[u] = true;
                pourPoints.Add(u);
                localAccF[u] = F0;
                bbMinX[u] = ux; bbMaxX[u] = ux; bbMinZ[u] = uz; bbMaxZ[u] = uz;
            }
        }

        if (!isSealedPourPoint[rootOutletIdx])
        {
            isSealedPourPoint[rootOutletIdx] = true;
            pourPoints.Add(rootOutletIdx);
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
        var basinCells64 = new List<(long Ix, long Iz)>[basinCount];
        var bMinIx = new long[basinCount];
        var bMaxIx = new long[basinCount];
        var bMinIz = new long[basinCount];
        var bMaxIz = new long[basinCount];
        var bMinElev = new Fraction[basinCount];
        var bMaxElev = new Fraction[basinCount];
        var bPourIx = new long[basinCount];
        var bPourIz = new long[basinCount];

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

            basinCells64[bi] = cells;
            bMinIx[bi] = minIx; bMaxIx[bi] = maxIx;
            bMinIz[bi] = minIz; bMaxIz[bi] = maxIz;
            bMinElev[bi] = minE; bMaxElev[bi] = maxE;
        }

        // Link DAG edges & collect exact upstream 2 m entry cells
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
                int entryCellX = (int)((downIx - downOriginIx) * UnifiedWatershedConstants.Cells2mPerMacro64 + (UnifiedWatershedConstants.Cells2mPerMacro64 / 2));
                int entryCellZ = (int)((downIz - downOriginIz) * UnifiedWatershedConstants.Cells2mPerMacro64 + (UnifiedWatershedConstants.Cells2mPerMacro64 / 2));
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
        Fraction sumAreaF = F0;
        long maxDenseCells = 0L;
        for (int bi = 0; bi < basinCount; bi++)
        {
            long originMacroIx = bMinIx[bi] - 1L;
            long originMacroIz = bMinIz[bi] - 1L;
            int rawW2 = (int)((bMaxIx[bi] - bMinIx[bi] + 3L) * UnifiedWatershedConstants.Cells2mPerMacro64);
            int rawH2 = (int)((bMaxIz[bi] - bMinIz[bi] + 3L) * UnifiedWatershedConstants.Cells2mPerMacro64);
            int gridW2 = AlignUpToTile(rawW2);
            int gridH2 = AlignUpToTile(rawH2);
            long denseCells = (long)gridW2 * gridH2;
            if (denseCells > maxDenseCells) maxDenseCells = denseCells;

            int pourCellX = (int)((bPourIx[bi] - originMacroIx) * UnifiedWatershedConstants.Cells2mPerMacro64 + (UnifiedWatershedConstants.Cells2mPerMacro64 / 2));
            int pourCellZ = (int)((bPourIz[bi] - originMacroIz) * UnifiedWatershedConstants.Cells2mPerMacro64 + (UnifiedWatershedConstants.Cells2mPerMacro64 / 2));

            Fraction localAreaF = Fraction.Of(basinCells64[bi].Count) * MacroCellAreaF;
            sumAreaF += localAreaF;

            int pp = pourPoints[bi];
            descriptors.Add(new UnifiedSubBasinDescriptor(
                id: basinIds[bi],
                downstreamSubBasinId: downBasinIdx[bi] >= 0 ? basinIds[downBasinIdx[bi]] : UnifiedSubBasinId.None,
                originXMeters: UnifiedWatershedConstants.MacroCellSizeMeters * Fraction.Of((double)originMacroIx),
                originZMeters: UnifiedWatershedConstants.MacroCellSizeMeters * Fraction.Of((double)originMacroIz),
                gridWidth: gridW2,
                gridHeight: gridH2,
                cellSizeMeters: UnifiedWatershedConstants.CellSizeMeters,
                drainageAreaM2: AreaM2.SquareMeters(localAreaF),
                totalUpstreamDrainageAreaM2: AreaM2.SquareMeters(totalAreaM2[pp]),
                inBasinCellCount: (long)basinCells64[bi].Count * (UnifiedWatershedConstants.Cells2mPerMacro64 * UnifiedWatershedConstants.Cells2mPerMacro64),
                pourPointCellX: pourCellX,
                pourPointCellZ: pourCellZ,
                minElevAslMeters: Meter.Meters(bMinElev[bi]),
                maxElevAslMeters: Meter.Meters(bMaxElev[bi]),
                pourPointElevAslMeters: Meter.Meters(elev[pp]),
                upstreamSubBasinIds: upBasinLists[bi].ToArray(),
                upstreamEntryCells: upEntryLists[bi].ToArray(),
                minMacroIx: bMinIx[bi],
                maxMacroIx: bMaxIx[bi],
                minMacroIz: bMinIz[bi],
                maxMacroIz: bMaxIz[bi],
                originMacroIx: originMacroIx,
                originMacroIz: originMacroIz,
                interiorMacroCells64: basinCells64[bi].ToArray()));
        }

        Fraction fullAreaF = Fraction.Of(fullBasinCellCount) * MacroCellAreaF;
        int targetBasinIdx = cellToBasinIdx[targetIdx];
        UnifiedSubBasinDescriptor targetDesc = descriptors[targetBasinIdx >= 0 ? targetBasinIdx : 0];

        return new UnifiedWatershedPartitionResult(
            descriptors,
            targetDesc,
            AreaM2.SquareMeters(fullAreaF),
            AreaM2.SquareMeters((sumAreaF - fullAreaF).Abs()),
            upslopeEdges,
            sideLeaks,
            maxDenseCells);
    }

    /// <summary>
    /// Fast parallel 2 m static grid builder (&lt; 0.5 s warm on 24 cores) populating exact elevation,
    /// regolith depth, central-difference surface normals, Winstral (2002) WNW winter wind-drift shelter,
    /// baseline Front Range canopy/LAI/rooting depth, and in-basin mask for one natural sub-basin.
    /// </summary>
    public static UnifiedBasinStaticGrid BuildStatic2mBasinGrid(
        TerrainField terrainField,
        UnifiedSubBasinDescriptor descriptor)
    {
        if (terrainField is null) throw new ArgumentNullException(nameof(terrainField));
        if (descriptor is null) throw new ArgumentNullException(nameof(descriptor));

        VoronoiRockiesTerrain voronoi = terrainField.VoronoiTerrain ?? new VoronoiRockiesTerrain(terrainField.Seed);
        return BuildStatic2mBasinGrid(voronoi, terrainField.Geology, descriptor);
    }

    /// <summary>
    /// Fast parallel 2 m static grid builder directly over <see cref="VoronoiRockiesTerrain"/> and
    /// <see cref="RockiesGeologyField"/> (zero CPU LocalFluvialErosion bottleneck).
    /// </summary>
    public static UnifiedBasinStaticGrid BuildStatic2mBasinGrid(
        VoronoiRockiesTerrain voronoi,
        RockiesGeologyField geology,
        UnifiedSubBasinDescriptor descriptor)
    {
        if (voronoi is null) throw new ArgumentNullException(nameof(voronoi));
        if (geology is null) throw new ArgumentNullException(nameof(geology));
        if (descriptor is null) throw new ArgumentNullException(nameof(descriptor));

        int w2 = descriptor.GridWidth;
        int h2 = descriptor.GridHeight;
        int total2 = w2 * h2;
        long originMacroIx = descriptor.OriginMacroIx;
        long originMacroIz = descriptor.OriginMacroIz;

        // Warm covering Voronoi sectors in parallel up front
        Meter maxX = descriptor.OriginXMeters + descriptor.CellSizeMeters * Fraction.Of(w2);
        Meter maxZ = descriptor.OriginZMeters + descriptor.CellSizeMeters * Fraction.Of(h2);
        WarmupVoronoiRegionParallel(voronoi, descriptor.OriginXMeters, maxX, descriptor.OriginZMeters, maxZ);

        // Collect interior + 1-ring halo 64 m macrocells (ensures exact central-diff normals & upwind Winstral taps!)
        var interior = descriptor.InteriorMacroCells64;
        var activeSet = new HashSet<(long Ix, long Iz)>(interior.Length * 2);
        for (int i = 0; i < interior.Length; i++)
        {
            (long ix, long iz) = interior[i];
            activeSet.Add((ix, iz));
            for (int d = 0; d < 8; d++)
            {
                long nx = ix + Dx8[d];
                long nz = iz + Dz8[d];
                if (nx >= originMacroIx && nx < originMacroIx + (w2 / UnifiedWatershedConstants.Cells2mPerMacro64) &&
                    nz >= originMacroIz && nz < originMacroIz + (h2 / UnifiedWatershedConstants.Cells2mPerMacro64))
                {
                    activeSet.Add((nx, nz));
                }
            }
        }

        var inBasinMask = new bool[total2];
        Parallel.For(0, interior.Length, i =>
        {
            (long ix, long iz) = interior[i];
            int bx = (int)((ix - originMacroIx) * UnifiedWatershedConstants.Cells2mPerMacro64);
            int bz = (int)((iz - originMacroIz) * UnifiedWatershedConstants.Cells2mPerMacro64);
            for (int lz = 0; lz < UnifiedWatershedConstants.Cells2mPerMacro64; lz++)
            {
                int row = (bz + lz) * w2 + bx;
                for (int lx = 0; lx < UnifiedWatershedConstants.Cells2mPerMacro64; lx++)
                    inBasinMask[row + lx] = true;
            }
        });

        var elevAsl = new Fraction[total2];
        var regDepth = new Fraction[total2];
        var activeTiles = new (long Ix, long Iz)[activeSet.Count];
        activeSet.CopyTo(activeTiles);

        // 1. Parallel 2 m Voronoi elevation extraction across active tiles (interior + 1-ring halo)
        Meter step2 = UnifiedWatershedConstants.CellSizeMeters;
        Meter step8 = Meter.Create(8.0);
        Parallel.For(0, activeTiles.Length, ti =>
        {
            (long ix, long iz) = activeTiles[ti];
            int bx = (int)((ix - originMacroIx) * UnifiedWatershedConstants.Cells2mPerMacro64);
            int bz = (int)((iz - originMacroIz) * UnifiedWatershedConstants.Cells2mPerMacro64);
            Meter x0 = UnifiedWatershedConstants.MacroCellSizeMeters * Fraction.Of((double)ix);
            Meter z0 = UnifiedWatershedConstants.MacroCellSizeMeters * Fraction.Of((double)iz);

            for (int lz = 0; lz < UnifiedWatershedConstants.Cells2mPerMacro64; lz++)
            {
                Meter wz = z0 + step2 * (Fraction.Of(lz) + F0_5);
                int row = (bz + lz) * w2 + bx;
                for (int lx = 0; lx < UnifiedWatershedConstants.Cells2mPerMacro64; lx++)
                {
                    Meter wx = x0 + step2 * (Fraction.Of(lx) + F0_5);
                    elevAsl[row + lx] = voronoi.SampleElevationAslMeters(wx, wz).Meters();
                }
            }
        });

        // 2. Parallel 8 m -> 2 m regolith extraction using precomputed 2 m Voronoi surface + culled tile lithology
        //    (NEVER calls TerrainField.SampleStaticElevationMeters / LocalFluvialErosion / MacroWatershed!)
        Fraction valleyDatumF = voronoi.ValleyDatumAslMeters.Meters();
        Meter macroSpanM = UnifiedWatershedConstants.MacroCellSizeMeters;
        Parallel.For(0, activeTiles.Length, ti =>
        {
            (long ix, long iz) = activeTiles[ti];
            int bx = (int)((ix - originMacroIx) * UnifiedWatershedConstants.Cells2mPerMacro64);
            int bz = (int)((iz - originMacroIz) * UnifiedWatershedConstants.Cells2mPerMacro64);
            Meter x0 = macroSpanM * Fraction.Of((double)ix);
            Meter z0 = macroSpanM * Fraction.Of((double)iz);
            RockiesGeologyField.TileLithologyContext tileCtx = geology.CreateTileLithologyContext(
                x0, z0, x0 + macroSpanM, z0 + macroSpanM);

            var regCoarse = new Fraction[9 * 9];
            for (int cz = 0; cz <= 8; cz++)
            {
                int gz = bz + (cz < 8 ? cz * 4 : 31);
                Meter wz = z0 + step8 * Fraction.Of(cz);
                int gzU = gz > 0 ? gz - 1 : gz;
                int gzD = gz + 1 < h2 ? gz + 1 : gz;
                for (int cx = 0; cx <= 8; cx++)
                {
                    int gx = bx + (cx < 8 ? cx * 4 : 31);
                    Meter wx = x0 + step8 * Fraction.Of(cx);
                    int gxL = gx > 0 ? gx - 1 : gx;
                    int gxR = gx + 1 < w2 ? gx + 1 : gx;

                    int idx = gz * w2 + gx;
                    Fraction hC = elevAsl[idx];
                    Fraction hL = elevAsl[gz * w2 + gxL];
                    Fraction hR = elevAsl[gz * w2 + gxR];
                    Fraction hU = elevAsl[gzU * w2 + gx];
                    Fraction hD = elevAsl[gzD * w2 + gx];
                    if (hL <= F0) hL = hC;
                    if (hR <= F0) hR = hC;
                    if (hU <= F0) hU = hC;
                    if (hD <= F0) hD = hC;

                    Fraction dx = (hR - hL) * F0_25;
                    Fraction dz = (hD - hU) * F0_25;
                    Fraction slopeSq = dx * dx + dz * dz;
                    Fraction slopeMag = slopeSq.Sqrt();
                    Fraction lap = (hR + hL + hU + hD - (F2 + F2) * hC) * F0_25;
                    Fraction northness = dz / (slopeSq + F0_04).Sqrt();
                    Meter localElevM = Meter.Meters(Fraction.Max(F0, hC - valleyDatumF));

                    geology.SampleTileGeologyFast(
                        tileCtx, wx, wz, localElevM, slopeMag, lap, northness,
                        out _, out Meter regM, out _, out _, out _, out _, out _, out _);
                    regCoarse[cz * 9 + cx] = regM.Meters();
                }
            }

            for (int lz = 0; lz < UnifiedWatershedConstants.Cells2mPerMacro64; lz++)
            {
                int cz0 = lz >> 2;
                Fraction fz = (Fraction.Of(lz & 3) + F0_5) * F0_25;
                Fraction oneMinusFz = F1 - fz;
                int row = (bz + lz) * w2 + bx;
                for (int lx = 0; lx < UnifiedWatershedConstants.Cells2mPerMacro64; lx++)
                {
                    int cx0 = lx >> 2;
                    Fraction fx = (Fraction.Of(lx & 3) + F0_5) * F0_25;
                    Fraction r00 = regCoarse[cz0 * 9 + cx0];
                    Fraction r10 = regCoarse[cz0 * 9 + cx0 + 1];
                    Fraction r01 = regCoarse[(cz0 + 1) * 9 + cx0];
                    Fraction r11 = regCoarse[(cz0 + 1) * 9 + cx0 + 1];
                    Fraction rTop = r00 + (r10 - r00) * fx;
                    Fraction rBot = r01 + (r11 - r01) * fx;
                    regDepth[row + lx] = rTop * oneMinusFz + rBot * fz;
                }
            }
        });

        // 2. Parallel 2 m surface normals, Winstral (2002) WNW wind-drift shelter, and Front Range canopy baseline
        var cells = new UnifiedCell2mStatic[total2];
        Fraction invTwoStep = F0_25; // 1 / (2 * 2 m)
        Fraction treelineLo = Fraction.Of(3320.0);
        Fraction treelineHi = Fraction.Of(3550.0);
        Fraction minMontane = Fraction.Of(2550.0);
        Fraction maxMontane = Fraction.Of(2850.0);

        Parallel.For(0, h2, gz =>
        {
            int row = gz * w2;
            bool interiorZ = gz > 0 && gz < h2 - 1;
            for (int gx = 0; gx < w2; gx++)
            {
                int idx = row + gx;
                Fraction hC = elevAsl[idx];
                bool inB = inBasinMask[idx];
                if (!inB && hC <= F0)
                {
                    cells[idx] = new UnifiedCell2mStatic(
                        Meter.Zero, Meter.Zero,
                        F0, F1, F0,
                        F0, F1, F1,
                        LeafAreaIndex.Zero, Meter.Zero, inBasin: false);
                    continue;
                }

                // Exact 2 m central-difference surface normal
                Fraction gxSlp = (gx > 0 && gx < w2 - 1) ? (elevAsl[idx + 1] - elevAsl[idx - 1]) * invTwoStep : F0;
                Fraction gzSlp = interiorZ ? (elevAsl[idx + w2] - elevAsl[idx - w2]) * invTwoStep : F0;
                Fraction slopeMag = (gxSlp * gxSlp + gzSlp * gzSlp).Sqrt();
                Fraction invLen = F1 / (gxSlp * gxSlp + F1 + gzSlp * gzSlp).Sqrt();
                Fraction nx = -gxSlp * invLen;
                Fraction ny = invLen;
                Fraction nz = -gzSlp * invLen;

                // Winstral (2002) upwind WNW terrain shelter Sx across 16 m, 48 m, 112 m (8, 24, 56 cells)
                Fraction sxMax = Fraction.Of(-1.0);
                sxMax = Fraction.Max(sxMax, SampleUpwindSlope(elevAsl, w2, h2, gx, gz, hC, stepCells: 8, distM: Fraction.Of(16.0)));
                sxMax = Fraction.Max(sxMax, SampleUpwindSlope(elevAsl, w2, h2, gx, gz, hC, stepCells: 24, distM: Fraction.Of(48.0)));
                sxMax = Fraction.Max(sxMax, SampleUpwindSlope(elevAsl, w2, h2, gx, gz, hC, stepCells: 56, distM: Fraction.Of(112.0)));
                // Sx > 0 (leeward shelter) -> snowdrift up to 1.45x; Sx < 0 (windward crest scour) -> down to 0.55x
                Fraction windDrift = (F1 + sxMax * Fraction.Of(0.85)).LimitTo(Fraction.Of(0.55), Fraction.Of(1.45));

                // Baseline Front Range forest canopy (elev + slope + soil depth -> later refined by Ecohydrology!)
                Fraction treeElevGate = (F1 - SmoothStep(treelineLo, treelineHi, hC))
                                      * (Fraction.Of(0.55) + F0_45 * SmoothStep(minMontane, maxMontane, hC));
                Fraction slopeGate = F1 - SmoothStep(Fraction.Of(0.55), Fraction.Of(0.90), slopeMag);
                Fraction soilGate = SmoothStep(Fraction.Of(0.08), Fraction.Of(0.35), regDepth[idx]);
                Fraction canopyCover = (treeElevGate * slopeGate * soilGate * Fraction.Of(0.78)).Limit01();
                Fraction laiVal = canopyCover * Fraction.Of(4.2);
                Fraction snowPass = (F1 - canopyCover * Fraction.Of(0.38)).LimitTo(Fraction.Of(0.55), F1);
                Fraction rootM = Fraction.Min(regDepth[idx], Fraction.Of(0.25) + canopyCover * Fraction.Of(0.95));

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

    private static void WarmupVoronoiRegionParallel(
        VoronoiRockiesTerrain voronoi,
        Meter minXMeters,
        Meter maxXMeters,
        Meter minZMeters,
        Meter maxZMeters)
    {
        // Prime spawn bench offset once so all parallel probes share the cached offset without contention
        _ = voronoi.SampleElevationAslMeters(Meter.Zero, Meter.Zero);

        Meter loX = Meter.Min(minXMeters, maxXMeters) - SectorWarmupPadMeters;
        Meter hiX = Meter.Max(minXMeters, maxXMeters) + SectorWarmupPadMeters;
        Meter loZ = Meter.Min(minZMeters, maxZMeters) - SectorWarmupPadMeters;
        Meter hiZ = Meter.Max(minZMeters, maxZMeters) + SectorWarmupPadMeters;

        int nx = ((hiX - loX) / SectorWarmupProbeStepMeters).FloorToInt() + 2;
        int nz = ((hiZ - loZ) / SectorWarmupProbeStepMeters).FloorToInt() + 2;
        var probes = new List<(Meter X, Meter Z)>(nx * nz);
        for (int iz = 0; iz < nz; iz++)
        {
            Meter pz = Meter.Min(hiZ, loZ + SectorWarmupProbeStepMeters * Fraction.Of(iz));
            for (int ix = 0; ix < nx; ix++)
            {
                Meter px = Meter.Min(hiX, loX + SectorWarmupProbeStepMeters * Fraction.Of(ix));
                probes.Add((px, pz));
            }
        }

        Parallel.For(0, probes.Count, i =>
        {
            (Meter px, Meter pz) = probes[i];
            _ = voronoi.SampleElevationAslMeters(px, pz);
        });
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction SampleUpwindSlope(
        Fraction[] elevAsl, int w2, int h2, int gx, int gz, Fraction hC, int stepCells, Fraction distM)
    {
        int ux = gx + (UpwindDirX * Fraction.Of(stepCells)).FloorToInt();
        int uz = gz + (UpwindDirZ * Fraction.Of(stepCells)).FloorToInt();
        if ((uint)ux >= (uint)w2 || (uint)uz >= (uint)h2) return F0;
        Fraction hUp = elevAsl[uz * w2 + ux];
        if (hUp <= F0) return F0;
        return (hUp - hC) / distM;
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
        int w2 = AlignUpToTile((maxX - minX + 3) * UnifiedWatershedConstants.Cells2mPerMacro64);
        int h2 = AlignUpToTile((maxZ - minZ + 3) * UnifiedWatershedConstants.Cells2mPerMacro64);
        return (long)w2 * h2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction SmoothStep(Fraction e0, Fraction e1, Fraction x)
    {
        Fraction u = ((x - e0) / (e1 - e0)).Limit01();
        return u * u * (F3 - F2 * u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Push(int i, Fraction[] raw, Fraction[] filled, bool[] visited, FastMinHeap heap)
    {
        if (visited[i]) return;
        visited[i] = true;
        filled[i] = raw[i];
        heap.Push(i, raw[i]);
    }

    private sealed class FastMinHeap
    {
        private readonly int[] _idx;
        private readonly Fraction[] _key;
        public int Count { get; private set; }

        public FastMinHeap(int cap)
        {
            _idx = new int[cap + 1];
            _key = new Fraction[cap + 1];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Push(int idx, Fraction key)
        {
            int i = ++Count;
            while (i > 1)
            {
                int p = i >> 1;
                if (_key[p] <= key) break;
                _idx[i] = _idx[p];
                _key[i] = _key[p];
                i = p;
            }
            _idx[i] = idx;
            _key[i] = key;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Pop(out Fraction key)
        {
            int topIdx = _idx[1];
            key = _key[1];
            int lastIdx = _idx[Count];
            Fraction lastKey = _key[Count--];
            int i = 1;
            int half = Count >> 1;
            while (i <= half)
            {
                int c = i << 1;
                if (c < Count && _key[c + 1] < _key[c]) c++;
                if (lastKey <= _key[c]) break;
                _idx[i] = _idx[c];
                _key[i] = _key[c];
                i = c;
            }
            if (Count > 0)
            {
                _idx[i] = lastIdx;
                _key[i] = lastKey;
            }
            return topIdx;
        }
    }
}
