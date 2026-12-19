using System;
using System.IO;
using System.Runtime.InteropServices;
using MikeSurvival.Model;
using StaticCell = MikeSurvival.GpuCompute.GpuWatershedCompute.GpuStaticCell;

namespace MikeSurvival.GpuCompute;

// CPU and cache layout. Each survey starts with side length n, followed by 2*n*n sorted
// (storage, height) stage-curve pairs and ends with 32 hydraulic words: 16 subcell bed
// offsets relative to the parent and 16 absolute cover thicknesses in spatial order.
internal static class ChannelHypsometry
{
    private const int HydraulicWords = 32;
    private static int ReliefOffset(int n) => 1 + 2 * n * n;
    private static int RecordWords(int n) => ReliefOffset(n) + HydraulicWords;
    internal static int HeaderWords(int cells) => 1 + 2 * ((cells + 31) / 32);
    internal static int DeviceCoverOffset(int cells, int ordinal) => HeaderWords(cells) + HydraulicWords * ordinal + 16;

    internal static Span<float> Cover(uint[] data, int recordOffset)
        => MemoryMarshal.Cast<uint, float>(data.AsSpan(recordOffset + ReliefOffset((int)data[recordOffset]) + 16, 16));

    internal static float BedOffset(uint[] profiles, int cellIndex, int subcellIndex)
    {
        int recordOffset = (int)profiles[cellIndex];
        int side = (int)profiles[recordOffset];
        return BitConverter.UInt32BitsToSingle(profiles[recordOffset + ReliefOffset(side) + subcellIndex]);
    }

    // Match the exact binary-tree reduction used for signed displacement in watershed_2m_bedload.
    internal static float MeanCover(ReadOnlySpan<float> cover)
    {
        Span<float> tree = stackalloc float[16];
        cover.CopyTo(tree);
        for (int span = 8; span != 0; span >>= 1)
        {
            for (int k = 0; k < span; k++)
                tree[k] = 0.5f * (tree[k] + tree[k + span]);
        }
        return tree[0];
    }

    /// <summary>
    /// Packs surveyed sub-2m channel patches into the compact cache/CPU profile table.
    /// Aligns <c>statics[i].RegolithDepthMeters</c> to <see cref="MeanCover"/> for each surveyed cell
    /// so parent cover, <see cref="Validate"/>, and GPU bedload share the exact same cover baseline.
    /// </summary>
    public static uint[] Pack(UnifiedBasinStaticGrid grid, StaticCell[] statics)
    {
        var patches = grid.Columns.Patches;
        if (patches.Count == 0)
            return new uint[1];

        int count = grid.Count;
        foreach (var pair in patches)
        {
            int n = pair.Value.Side;
            count = checked(count + RecordWords(n));
        }
        uint[] data = new uint[count];
        int cursor = grid.Count;
        var heights = new float[64];

        // Canonical address order lets the cache reader detect gaps, overlaps,
        // and aliased profiles without a second per-parent allocation.
        foreach (int i in patches.Keys)
            data[i] = 1u;

        for (int i = 0; i < grid.Count; i++)
        {
            if (data[i] == 0u)
                continue;
            var patch = patches[i];
            int n = patch.Side;
            data[i] = (uint)cursor;
            data[cursor++] = (uint)n;
            for (int j = 0; j < n * n; ++j)
                heights[j] = (float)patch.CompletedColumn(j).SurfaceMeters.Meters().ToDisplayDouble();

            int curveStart = cursor;
            cursor += 2 * n * n;
            int span = n / 4;
            double parentRegolith = grid.GetCell(i).RegolithDepthMeters.Meters().ToDisplayDouble();
            Span<float> cover = Cover(data, (int)data[i]);
            for (int z = 0; z < 4; z++)
            {
                for (int x = 0; x < 4; x++)
                {
                    double total = 0.0, stock = 0.0;
                    for (int j = 0; j < span; j++)
                    {
                        for (int k = 0; k < span; k++)
                        {
                            int index = (z * span + j) * n + x * span + k;
                            total += heights[index];
                            double departure = patch[index].SoilMeters.Meters().ToDisplayDouble();
                            // Proportional thinning at a bare native column can round
                            // the negative departure one binary64 step past -parentRegolith.
                            if (!double.IsFinite(parentRegolith + departure) || departure < -Math.BitIncrement(parentRegolith))
                                throw new InvalidDataException("Invalid geological cover thickness.");
                            stock += Math.Max(0.0, parentRegolith + departure);
                        }
                    }
                    data[cursor++] = BitConverter.SingleToUInt32Bits((float)(total / (span * span)));
                    cover[z * 4 + x] = (float)(stock / (span * span));
                }
            }
            statics[i].RegolithDepthMeters = MeanCover(cover);
            cursor += 16;

            Array.Sort(heights, 0, n * n);
            double sum = 0.0;
            for (int j = 0; j < n * n; ++j)
            {
                float storage = (float)(((double)heights[j] * j - sum) / (n * n));
                data[curveStart++] = BitConverter.SingleToUInt32Bits(storage);
                data[curveStart++] = BitConverter.SingleToUInt32Bits(heights[j]);
                sum += heights[j];
            }
        }
        return data;
    }

    public static void Validate(uint[] data, StaticCell[] statics)
    {
        int cells = statics.Length, count = data.Length;
        if (count == 1 && data[0] == 0u)
            return;
        if (count < cells)
            throw new InvalidDataException("Missing channel profiles.");
        int cursor = cells;
        for (int i = 0; i < cells; ++i)
        {
            int p = (int)data[i];
            if (p == 0)
                continue;
            if (p != cursor || p >= count || (data[p] != 4u && data[p] != 8u) || RecordWords((int)data[p]) > count - p)
                throw new InvalidDataException("Invalid channel profile offset.");
            cursor += RecordWords((int)data[p]);
            for (int j = p + 1; j < cursor; j++)
            {
                if (!float.IsFinite(BitConverter.UInt32BitsToSingle(data[j])))
                    throw new InvalidDataException("Nonfinite channel profile sample.");
            }
            // Excavation can remove a deposit while retaining the natural dz.
            if (MeanCover(Cover(data, p)) != statics[i].RegolithDepthMeters)
                throw new InvalidDataException("Channel cover disagrees with parent thickness.");
        }
        if (cursor != count)
            throw new InvalidDataException("Unreferenced channel profile data.");
    }

    // The hydraulic shader uses the last 32 samples of each profile. Keep
    // the sorted stage pairs on the CPU for queries.
    internal static uint[] HydraulicRelief(uint[] profiles, int cells)
    {
        if (profiles.Length == 1)
            return profiles;
        int count = 0;
        for (int i = 0; i < cells; i++)
        {
            if (profiles[i] != 0u)
                count++;
        }
        if (count == 0)
            return new uint[1];
        int start = HeaderWords(cells);
        var table = new uint[checked(start + HydraulicWords * count)];
        table[0] = (uint)start;
        int ordinal = 0;
        for (int i = 0; i < cells; i++)
        {
            int group = 1 + 2 * (i >> 5);
            if ((i & 31) == 0)
                table[group + 1] = (uint)ordinal;
            int p = (int)profiles[i];
            if (p == 0)
                continue;
            table[group] |= 1u << (i & 31);
            int n = (int)profiles[p];
            Array.Copy(profiles, p + ReliefOffset(n), table, start + HydraulicWords * ordinal++, HydraulicWords);
        }
        return table;
    }

    public static float StageOffset(uint[] data, int cell, float depth)
    {
        if (data.Length == 1 || data[cell] == 0u)
            return depth;
        int p = (int)data[cell], n = (int)data[p];
        int start = p + 1;
        int lo = 0, hi = n * n;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (BitConverter.UInt32BitsToSingle(data[start + 2 * mid]) <= depth)
                lo = mid;
            else
                hi = mid;
        }
        int k = start + 2 * lo;
        return BitConverter.UInt32BitsToSingle(data[k + 1])
            + (depth - BitConverter.UInt32BitsToSingle(data[k])) * (n * n) / (lo + 1);
    }
}
