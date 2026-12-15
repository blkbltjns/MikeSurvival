using System;
using System.IO;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

// CPU and cache layout. All elevations
// are relative to the parent bed, so a uniform terrain edit translates them.
internal static class ChannelHypsometry
{
    public static uint[] Pack(UnifiedBasinStaticGrid grid)
    {
        var patches = grid.Columns.Patches;
        if (patches.Count == 0) return new uint[1];
        int count = grid.Count;
        foreach (var pair in patches)
        {
            int n = pair.Value.Side;
            count = checked(count + 17 + 2*n*n + 4*n);
        }
        uint[] data = new uint[count];
        int cursor = grid.Count;
        var heights = new float[64];
        foreach (var pair in patches)
        {
            var patch = pair.Value;
            int n = patch.Side;
            data[pair.Key] = (uint)cursor;
            data[cursor++] = (uint)n;
            for (int j = 0; j < n*n; ++j)
                heights[j] = (float)patch[j].SurfaceMeters.Meters().ToDisplayDouble();
            for (int side = 0; side < 4; ++side)
            for (int j = 0; j < n; ++j)
            {
                int index = side switch { 0 => j*n, 1 => j*n+n-1, 2 => j, _ => (n-1)*n+j };
                data[cursor++] = BitConverter.SingleToUInt32Bits(heights[index]);
            }
            int start = cursor;
            cursor += 2*n*n;
            int span = n / 4;
            for (int z = 0; z < 4; z++)
            for (int x = 0; x < 4; x++)
            {
                double total = 0;
                for (int j=0; j<span; j++)
                for (int k=0; k<span; k++)
                    total += heights[(z*span+j)*n+x*span+k];
                data[cursor++] = BitConverter.SingleToUInt32Bits((float)(total/(span*span)));
            }
            Array.Sort(heights, 0, n*n);
            double sum = 0;
            for (int j = 0; j < n*n; ++j)
            {
                float storage = (float)(((double)heights[j]*j - sum)/(n*n));
                data[start++] = BitConverter.SingleToUInt32Bits(storage);
                data[start++] = BitConverter.SingleToUInt32Bits(heights[j]);
                sum += heights[j];
            }
        }
        return data;
    }

    public static void Validate(uint[] data,int cells)
    {
        int count=data.Length;
        if (count==1 && data[0]==0u) return;
        if (count<cells) throw new InvalidDataException("Missing channel profiles.");
        for (int i = 0; i < cells; ++i)
        {
            uint p = data[i];
            if (p == 0) continue;
            if (p < cells || p >= count || (data[p] != 4 && data[p] != 8) || p + 17 + 4*data[p] + 2*data[p]*data[p] > count)
                throw new InvalidDataException("Invalid channel profile offset.");
        }
    }

    // The hydraulic shader uses the last 16 samples of each profile. Keep
    // the sorted stage pairs and the surveyed edges on the CPU for queries.
    internal static uint[] HydraulicRelief(uint[] profiles, int cells)
    {
        if (profiles.Length == 1) return profiles;
        int count = 0;
        for (int i = 0; i < cells; i++)
            if (profiles[i] != 0) count++;
        if (count == 0) return new uint[1];
        int start = 1 + 2 * ((cells + 31) / 32);
        var table = new uint[checked(start + 16 * count)];
        table[0] = (uint)start;
        int ordinal = 0;
        for (int i = 0; i < cells; i++)
        {
            int group = 1 + 2 * (i >> 5);
            if ((i & 31) == 0) table[group + 1] = (uint)ordinal;
            int p = (int)profiles[i];
            if (p == 0) continue;
            table[group] |= 1u << (i & 31);
            int n = (int)profiles[p];
            Array.Copy(profiles, p + 1 + 4*n + 2*n*n, table, start + 16*ordinal++, 16);
        }
        return table;
    }

    public static float StageOffset(uint[] data, int cell, float depth)
    {
        if (data.Length == 1 || data[cell] == 0) return depth;
        int p = (int)data[cell], n = (int)data[p];
        int start = p + 1 + 4*n;
        int lo = 0, hi = n*n;
        while (hi-lo > 1)
        {
            int mid = (lo + hi)/2;
            if (BitConverter.UInt32BitsToSingle(data[start + 2*mid]) <= depth) lo = mid;
            else hi = mid;
        }
        int k = start + 2*lo;
        return BitConverter.UInt32BitsToSingle(data[k+1]) +
            (depth - BitConverter.UInt32BitsToSingle(data[k])) * (n*n) / (lo+1);
    }
}
