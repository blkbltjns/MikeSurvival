using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuL3Churn
    {
        public uint ActiveParents;
        public uint ChangedParents;
    }

    /// <summary>
    /// 54 m (27x27 2 m parent) L3 steepest-descent drainage tree driving upstream-churn
    /// tiered check frequencies across 7 power-of-2 intervals (0.25, 0.5, 1, 2, 4, 8, 16 s [D]).
    /// Works identically for paged real watersheds and dense synthetic test basins (including L3Count == 1).
    /// </summary>
    internal sealed class L3UpstreamTree
    {
        public const int SlotCount = 7; // 0=0.25s, 1=0.5s, 2=1s, 3=2s, 4=4s, 5=8s, 6=16s
        private const int RingSlots = 64; // 64 quarter-second ticks = 16 s max window

        private readonly int[] _receiver;
        private readonly int[] _topoOrder;
        private readonly ushort[] _ringChanged; // [ringSlot * L3Count + node]
        private readonly uint[][] _windowSum;   // [tier 0..6][node] exact rolling sum over (1 << tier) ticks
        private readonly uint[] _localActive;
        private readonly uint[] _upActive;
        private readonly uint[][] _upChanged;   // [tier 0..6][node] downstream-propagated rolling sum
        private readonly byte[] _checkSlot;
        private readonly uint[] _l3Due;
        private readonly GpuL3Churn[] _readbackScratch;
        private uint _qTick;

        public int L3Count { get; }
        public int L3Cols { get; }
        public int L3Rows { get; }
        public uint QuarterTick => _qTick;
        public ReadOnlySpan<int> Receiver => _receiver;
        public ReadOnlySpan<int> TopoOrder => _topoOrder;
        public ReadOnlySpan<byte> CheckSlots => _checkSlot;
        public ReadOnlySpan<uint> DueFlags => _l3Due;
        internal GpuL3Churn[] ReadbackScratch => _readbackScratch;

        private L3UpstreamTree(int l3Cols, int l3Rows, int[] receiver, int[] topoOrder)
        {
            L3Cols = l3Cols;
            L3Rows = l3Rows;
            L3Count = receiver.Length;
            _receiver = receiver;
            _topoOrder = topoOrder;
            _ringChanged = new ushort[RingSlots * L3Count];
            _windowSum = new uint[SlotCount][];
            _upChanged = new uint[SlotCount][];
            for (int t = 0; t < SlotCount; t++)
            {
                _windowSum[t] = new uint[L3Count];
                _upChanged[t] = new uint[L3Count];
            }
            _localActive = new uint[L3Count];
            _upActive = new uint[L3Count];
            _checkSlot = new byte[L3Count];
            _l3Due = new uint[L3Count];
            _readbackScratch = new GpuL3Churn[L3Count];
            Reset();
        }

        public static L3UpstreamTree Build(
            int width,
            int height,
            int cellCount,
            int[] directory,
            GpuStaticCell[] cpuStatics)
        {
            int l3Cols = (width + 26) / 27;
            int l3Rows = (height + 26) / 27;
            bool paged = directory.Length > 0;
            int l3Count = paged ? (cellCount / 729) : (l3Cols * l3Rows);
            if (l3Count < 1)
                throw new InvalidOperationException($"Invalid L3 upstream tree node count {l3Count}.");

            int[] gridToNode = new int[l3Cols * l3Rows];
            Array.Fill(gridToNode, -1);
            int[] nodeGx = new int[l3Count];
            int[] nodeGz = new int[l3Count];

            if (paged)
            {
                for (int tile = 0; tile < directory.Length; tile++)
                {
                    int entry = directory[tile];
                    if (entry <= 0) continue;
                    int u = (entry - 1) / 729;
                    gridToNode[tile] = u;
                    nodeGx[u] = tile % l3Cols;
                    nodeGz[u] = tile / l3Cols;
                }
            }
            else
            {
                for (int gz = 0; gz < l3Rows; gz++)
                {
                    int row = gz * l3Cols;
                    for (int gx = 0; gx < l3Cols; gx++)
                    {
                        int u = row + gx;
                        gridToNode[u] = u;
                        nodeGx[u] = gx;
                        nodeGz[u] = gz;
                    }
                }
            }

            // Compute mean elevation of in-basin parents per 54 m L3 page.
            double[] meanElev = new double[l3Count];
            bool[] hasLand = new bool[l3Count];
            for (int u = 0; u < l3Count; u++)
            {
                double sum = 0.0;
                int count = 0;
                if (paged)
                {
                    int start = u * 729;
                    int end = start + 729;
                    for (int p = start; p < end; p++)
                    {
                        if ((cpuStatics[p].PackedBioFlags & 0x01000000u) == 0u) continue;
                        sum += cpuStatics[p].Elev;
                        count++;
                    }
                }
                else
                {
                    int x0 = nodeGx[u] * 27;
                    int z0 = nodeGz[u] * 27;
                    int x1 = Math.Min(width, x0 + 27);
                    int z1 = Math.Min(height, z0 + 27);
                    for (int pz = z0; pz < z1; pz++)
                    {
                        int row = pz * width;
                        for (int px = x0; px < x1; px++)
                        {
                            int p = row + px;
                            if ((cpuStatics[p].PackedBioFlags & 0x01000000u) == 0u) continue;
                            sum += cpuStatics[p].Elev;
                            count++;
                        }
                    }
                }

                if (count > 0)
                {
                    meanElev[u] = sum / count;
                    hasLand[u] = true;
                }
                else
                {
                    meanElev[u] = double.PositiveInfinity;
                }
            }

            // Assign strictly downhill D8 steepest-descent receiver (guaranteed acyclic DAG).
            const double InvSqrt2 = 0.7071067811865475;
            ReadOnlySpan<int> dxOff = [-1, 1, 0, 0, -1, 1, -1, 1];
            ReadOnlySpan<int> dzOff = [0, 0, -1, 1, -1, -1, 1, 1];

            int[] receiver = new int[l3Count];
            int[] inDegree = new int[l3Count];
            Array.Fill(receiver, -1);

            for (int u = 0; u < l3Count; u++)
            {
                if (!hasLand[u]) continue;
                double eu = meanElev[u];
                int gx = nodeGx[u];
                int gz = nodeGz[u];
                int bestV = -1;
                double bestSlope = 0.0;
                double bestElev = double.PositiveInfinity;

                for (int d = 0; d < 8; d++)
                {
                    int nx = gx + dxOff[d];
                    int nz = gz + dzOff[d];
                    if ((uint)nx >= (uint)l3Cols || (uint)nz >= (uint)l3Rows) continue;
                    int v = gridToNode[nz * l3Cols + nx];
                    if (v < 0 || !hasLand[v]) continue;
                    double drop = eu - meanElev[v];
                    if (drop <= 0.0) continue;
                    double slope = d < 4 ? drop : drop * InvSqrt2;
                    if (slope > bestSlope
                        || (slope == bestSlope && (meanElev[v] < bestElev || (meanElev[v] == bestElev && v < bestV))))
                    {
                        bestSlope = slope;
                        bestElev = meanElev[v];
                        bestV = v;
                    }
                }

                receiver[u] = bestV;
                if (bestV >= 0) inDegree[bestV]++;
            }

            // Topological upstream-to-downstream order via deterministic Kahn queue.
            int[] topoOrder = new int[l3Count];
            var queue = new Queue<int>(l3Count);
            for (int u = 0; u < l3Count; u++)
                if (inDegree[u] == 0) queue.Enqueue(u);

            int written = 0;
            while (queue.Count > 0)
            {
                int u = queue.Dequeue();
                topoOrder[written++] = u;
                int r = receiver[u];
                if (r >= 0 && --inDegree[r] == 0)
                    queue.Enqueue(r);
            }

            if (written != l3Count)
                throw new InvalidOperationException($"L3 upstream drainage tree is not acyclic ({written}/{l3Count}).");

            return new L3UpstreamTree(l3Cols, l3Rows, receiver, topoOrder);
        }

        public void Reset()
        {
            _qTick = 0u;
            Array.Clear(_ringChanged);
            for (int t = 0; t < SlotCount; t++)
            {
                Array.Clear(_windowSum[t]);
                Array.Clear(_upChanged[t]);
            }
            Array.Clear(_localActive);
            Array.Clear(_upActive);
            Array.Clear(_checkSlot);
            Array.Fill(_l3Due, 1u);
        }

        public void MarkAllDue()
        {
            Array.Fill(_l3Due, 1u);
        }

        /// <summary>
        /// Ingests per-L3-page (activeParents, changedParents) from the completed quarter-second check,
        /// propagates rolling window sums downstream along topoOrder[], updates checkSlot in {0..6},
        /// and sets aligned power-of-2 due flags for the next 0.25 s tick. Returns count of due L3 pages.
        /// </summary>
        public int StepQuarterSecond(ReadOnlySpan<GpuL3Churn> churn, bool forceAllDue = false, uint elapsedQuarterTicks = 1u)
        {
            if (churn.Length < L3Count)
                throw new ArgumentException($"Expected at least {L3Count} L3 churn records, got {churn.Length}.", nameof(churn));

            uint stepTicks = Math.Max(1u, elapsedQuarterTicks);
            uint prevTick = _qTick;
            Span<int> oldBases = stackalloc int[SlotCount];

            for (uint s = 0u; s < stepTicks; s++)
            {
                _qTick++;
                int curSlot = (int)(_qTick & (RingSlots - 1));
                int curBase = curSlot * L3Count;
                for (int t = 1; t < SlotCount; t++)
                {
                    int oldSlot = (int)((_qTick - (1u << t)) & (RingSlots - 1u));
                    oldBases[t] = oldSlot * L3Count;
                }

                bool ingest = (s == stepTicks - 1u);
                for (int u = 0; u < L3Count; u++)
                {
                    uint chg = 0u;
                    if (ingest)
                    {
                        uint act = churn[u].ActiveParents;
                        chg = Math.Min(729u, churn[u].ChangedParents);
                        if (_l3Due[u] != 0u || act != 0u)
                            _localActive[u] = act;
                    }

                    _windowSum[0][u] = chg;
                    for (int t = 1; t < SlotCount; t++)
                    {
                        uint leaving = _ringChanged[oldBases[t] + u];
                        _windowSum[t][u] = _windowSum[t][u] - leaving + chg;
                    }
                    _ringChanged[curBase + u] = (ushort)chg;
                }
            }

            for (int u = 0; u < L3Count; u++)
            {
                _upActive[u] = _localActive[u];
                for (int t = 0; t < SlotCount; t++)
                    _upChanged[t][u] = _windowSum[t][u];
            }

            // Single linear O(L3Count) upstream-to-downstream accumulation.
            for (int i = 0; i < L3Count; i++)
            {
                int u = _topoOrder[i];
                int r = _receiver[u];
                if (r < 0) continue;
                _upActive[r] += _upActive[u];
                for (int t = 0; t < SlotCount; t++)
                    _upChanged[t][r] += _upChanged[t][u];
            }

            int dueCount = 0;
            for (int u = 0; u < L3Count; u++)
            {
                int slot = _checkSlot[u];
                uint upAct = _upActive[u];
                uint upChg = _upChanged[slot][u];
                double churnPct = upAct > 0u ? Math.Clamp((double)upChg / upAct, 0.0, 1.0) : 0.0;
                int nextSlot = Math.Clamp((int)Math.Round(6.0 * (1.0 - churnPct)), 0, SlotCount - 1);
                _checkSlot[u] = (byte)nextSlot;

                bool due = forceAllDue || ((prevTick >> nextSlot) != (_qTick >> nextSlot));
                _l3Due[u] = due ? 1u : 0u;
                if (due) dueCount++;
            }

            return dueCount;
        }
    }

    private void UploadL3DueOnWorker(ResidentSubBasin b)
    {
        _vk!.BufferUpdate(b.BufL3Due!, 0UL, MemoryMarshal.AsBytes(b.UpstreamTree.DueFlags));
    }

    private int StepUpstreamTreeOnWorker(ResidentSubBasin b, bool forceAllDue = false, uint elapsedQuarterTicks = 1u)
    {
        var vk = _vk!;
        var tree = b.UpstreamTree;
        Span<GpuL3Churn> scratch = tree.ReadbackScratch;
        vk.BufferGetData(b.BufL3Churn!, 0UL, MemoryMarshal.AsBytes(scratch));
        vk.BufferClear(b.BufL3Churn!, 0UL, 8UL * (ulong)tree.L3Count);
        int dueCount = tree.StepQuarterSecond(scratch, forceAllDue, elapsedQuarterTicks);
        if (dueCount > 0)
            UploadL3DueOnWorker(b);
        return dueCount;
    }
}
