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
        private readonly uint[] _lastEvalTick;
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
            _lastEvalTick = new uint[L3Count];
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
            Array.Clear(_lastEvalTick);
            Array.Fill(_l3Due, 1u);
        }

        public void MarkAllDue()
        {
            Array.Fill(_l3Due, 1u);
        }

        /// <summary>
        /// Records that every L3 node was evaluated at the current tick (e.g., window-start initMode)
        /// and resets any multi-tick due encodings back to 1u. Returns true if DueFlags changed.
        /// </summary>
        public bool MarkAllEvaluated()
        {
            Array.Fill(_lastEvalTick, _qTick);
            bool changed = false;
            for (int u = 0; u < L3Count; u++)
            {
                if (_l3Due[u] > 1u)
                {
                    _l3Due[u] = 1u;
                    changed = true;
                }
            }
            return changed;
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

            int n = L3Count;
            uint stepTicks = Math.Max(1u, elapsedQuarterTicks);
            uint prevTick = _qTick;
            ushort[] ring = _ringChanged;
            uint[] w0 = _windowSum[0];
            uint[] w1 = _windowSum[1];
            uint[] w2 = _windowSum[2];
            uint[] w3 = _windowSum[3];
            uint[] w4 = _windowSum[4];
            uint[] w5 = _windowSum[5];
            uint[] w6 = _windowSum[6];
            uint[] localActive = _localActive;
            uint[] l3Due = _l3Due;

            for (uint s = 0u; s < stepTicks; s++)
            {
                _qTick++;
                int curBase = (int)(_qTick & (RingSlots - 1)) * n;
                int b1 = (int)((_qTick - 2u) & (RingSlots - 1u)) * n;
                int b2 = (int)((_qTick - 4u) & (RingSlots - 1u)) * n;
                int b3 = (int)((_qTick - 8u) & (RingSlots - 1u)) * n;
                int b4 = (int)((_qTick - 16u) & (RingSlots - 1u)) * n;
                int b5 = (int)((_qTick - 32u) & (RingSlots - 1u)) * n;
                int b6 = (int)((_qTick - 64u) & (RingSlots - 1u)) * n;

                if (s < stepTicks - 1u)
                {
                    for (int u = 0; u < n; u++)
                    {
                        w0[u] = 0u;
                        w1[u] -= ring[b1 + u];
                        w2[u] -= ring[b2 + u];
                        w3[u] -= ring[b3 + u];
                        w4[u] -= ring[b4 + u];
                        w5[u] -= ring[b5 + u];
                        w6[u] -= ring[b6 + u];
                        ring[curBase + u] = 0;
                    }
                }
                else
                {
                    for (int u = 0; u < n; u++)
                    {
                        ref readonly GpuL3Churn c = ref churn[u];
                        uint act = c.ActiveParents;
                        uint chg = c.ChangedParents;
                        if (chg > 729u) chg = 729u;
                        if (l3Due[u] != 0u || act != 0u)
                            localActive[u] = act;

                        w0[u] = chg;
                        w1[u] = w1[u] - ring[b1 + u] + chg;
                        w2[u] = w2[u] - ring[b2 + u] + chg;
                        w3[u] = w3[u] - ring[b3 + u] + chg;
                        w4[u] = w4[u] - ring[b4 + u] + chg;
                        w5[u] = w5[u] - ring[b5 + u] + chg;
                        w6[u] = w6[u] - ring[b6 + u] + chg;
                        ring[curBase + u] = (ushort)chg;
                    }
                }
            }

            uint[] upActive = _upActive;
            uint[] u0 = _upChanged[0];
            uint[] u1 = _upChanged[1];
            uint[] u2 = _upChanged[2];
            uint[] u3 = _upChanged[3];
            uint[] u4 = _upChanged[4];
            uint[] u5 = _upChanged[5];
            uint[] u6 = _upChanged[6];

            Array.Copy(localActive, upActive, n);
            Array.Copy(w0, u0, n);
            Array.Copy(w1, u1, n);
            Array.Copy(w2, u2, n);
            Array.Copy(w3, u3, n);
            Array.Copy(w4, u4, n);
            Array.Copy(w5, u5, n);
            Array.Copy(w6, u6, n);

            // Single linear O(L3Count) upstream-to-downstream accumulation.
            int[] topo = _topoOrder;
            int[] recv = _receiver;
            for (int i = 0; i < n; i++)
            {
                int u = topo[i];
                int r = recv[u];
                if (r < 0) continue;
                upActive[r] += upActive[u];
                u0[r] += u0[u];
                u1[r] += u1[u];
                u2[r] += u2[u];
                u3[r] += u3[u];
                u4[r] += u4[u];
                u5[r] += u5[u];
                u6[r] += u6[u];
            }

            byte[] checkSlot = _checkSlot;
            uint[][] upChanged = _upChanged;
            uint[] lastEvalTick = _lastEvalTick;
            uint qTick = _qTick;
            int dueCount = 0;
            for (int u = 0; u < n; u++)
            {
                if (l3Due[u] != 0u)
                    lastEvalTick[u] = qTick;

                int slot = checkSlot[u];
                uint upAct = upActive[u];
                uint upChg = upChanged[slot][u];
                int nextSlot;
                if (upAct == 0u || upChg == 0u)
                {
                    nextSlot = SlotCount - 1;
                }
                else if (upChg >= upAct)
                {
                    nextSlot = 0;
                }
                else
                {
                    double churnPct = (double)upChg / upAct;
                    nextSlot = Math.Clamp((int)Math.Round(6.0 * (1.0 - churnPct)), 0, SlotCount - 1);
                }
                checkSlot[u] = (byte)nextSlot;

                bool due = forceAllDue || ((prevTick >> nextSlot) != (qTick >> nextSlot));
                if (due)
                {
                    // Encode (1 + skippedQuarterTicks) so Stage 5 Rule 4 divides by true elapsed time since last eval.
                    uint skipped = qTick >= lastEvalTick[u] ? (qTick - lastEvalTick[u]) : 0u;
                    l3Due[u] = 1u + skipped;
                    dueCount++;
                }
                else
                {
                    l3Due[u] = 0u;
                }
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
        return StepUpstreamTreeFromScratchOnWorker(b, forceAllDue, elapsedQuarterTicks);
    }

    private int StepUpstreamTreeFromScratchOnWorker(ResidentSubBasin b, bool forceAllDue = false, uint elapsedQuarterTicks = 1u)
    {
        var vk = _vk!;
        var tree = b.UpstreamTree;
        vk.BufferClear(b.BufL3Churn!, 0UL, 8UL * (ulong)tree.L3Count);
        int dueCount = tree.StepQuarterSecond(tree.ReadbackScratch, forceAllDue, elapsedQuarterTicks);
        if (dueCount > 0)
            UploadL3DueOnWorker(b);
        return dueCount;
    }
}
