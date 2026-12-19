using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    // Device layout only. Cache images, snapshots and gameplay edits always
    // retain the original five words. See watershed_terrain.glsl.
    internal sealed class TerrainUpload
    {
        public const int HeaderBytes = 16;
        public static ReadOnlySpan<uint> FullHeader => [5, 0, 0, 0];
        private readonly Dictionary<uint, ushort>? _codes;
        private readonly uint _minimumGrainDiameterBitPattern;
        public readonly uint[] Palette;
        public readonly int Stride;
        public readonly ulong Bytes;

        private TerrainUpload(int count, Dictionary<uint, ushort>? codes = null, uint minimumGrainDiameterBitPattern = 0u)
        {
            _codes = codes;
            _minimumGrainDiameterBitPattern = minimumGrainDiameterBitPattern;
            Stride = codes == null ? 5 : 4;
            Palette = new uint[codes?.Count ?? 0];
            if (codes != null)
            {
                foreach (var pair in codes)
                    Palette[pair.Value] = pair.Key;
            }
            Bytes = HeaderBytes + 4UL * ((ulong)count * (uint)Stride + (uint)Palette.Length);
        }

        private static uint Ecology(in GpuStaticCell cell) =>
            (cell.PackedBioFlags & 0x00ffffffu) | ((cell.PackedNormShade & 0x00ff0000u) << 8);

        public static TerrainUpload Plan(ReadOnlySpan<GpuStaticCell> cells)
        {
            var codes = new Dictionary<uint, ushort>();
            uint minBits = uint.MaxValue, maxBits = 0u;
            foreach (ref readonly var cell in cells)
            {
                uint grainBits = BitConverter.SingleToUInt32Bits(cell.D50Meters);
                minBits = Math.Min(minBits, grainBits);
                maxBits = Math.Max(maxBits, grainBits);
                if (maxBits - minBits > 0x00ffffffu || (cell.PackedNormShade >> 24) != 0u)
                    return new TerrainUpload(cells.Length);
                uint key = Ecology(cell);
                if (!codes.ContainsKey(key))
                {
                    if (codes.Count > ushort.MaxValue)
                        return new TerrainUpload(cells.Length);
                    codes.Add(key, (ushort)codes.Count);
                }
            }
            return codes.Count < cells.Length
                ? new TerrainUpload(cells.Length, codes, minBits)
                : new TerrainUpload(cells.Length);
        }

        public void Pack(ReadOnlySpan<GpuStaticCell> cells, Span<uint> words)
        {
            int at = 0;
            foreach (ref readonly var cell in cells)
            {
                words[at++] = BitConverter.SingleToUInt32Bits(cell.ElevAslMeters);
                words[at++] = BitConverter.SingleToUInt32Bits(cell.RegolithDepthMeters);
                words[at++] = (cell.PackedNormShade & 0xffffu) | ((uint)_codes![Ecology(cell)] << 16);
                words[at++] = (cell.PackedBioFlags & 0xff000000u)
                            | (BitConverter.SingleToUInt32Bits(cell.D50Meters) - _minimumGrainDiameterBitPattern);
            }
        }

        public VulkanComputeDevice.GpuBuffer Upload(VulkanComputeDevice vk, GpuStaticCell[] cells)
        {
            var buffer = vk.CreateStorageBuffer(Bytes);
            try
            {
                uint paletteOffset = checked((uint)cells.Length * (uint)Stride);
                ReadOnlySpan<uint> header = stackalloc uint[]
                {
                    (uint)Stride,
                    _minimumGrainDiameterBitPattern,
                    paletteOffset,
                    (uint)Palette.Length
                };
                vk.BufferUpdate(buffer, 0UL, MemoryMarshal.AsBytes(header));
                uint[]? chunk = _codes == null ? null : new uint[Math.Min(ChunkElements, cells.Length) * Stride];
                for (int i = 0; i < cells.Length; i += ChunkElements)
                {
                    var source = cells.AsSpan(i, Math.Min(cells.Length - i, ChunkElements));
                    ulong offset = HeaderBytes + 4UL * (ulong)i * (uint)Stride;
                    if (chunk == null)
                    {
                        vk.BufferUpdate(buffer, offset, MemoryMarshal.AsBytes(source));
                    }
                    else
                    {
                        var data = chunk.AsSpan(0, Stride * source.Length);
                        Pack(source, data);
                        vk.BufferUpdate(buffer, offset, MemoryMarshal.AsBytes(data));
                    }
                }
                if (Palette.Length != 0)
                    vk.BufferUpdate(buffer, HeaderBytes + 4UL * paletteOffset, MemoryMarshal.AsBytes(Palette.AsSpan()));
                return buffer;
            }
            catch
            {
                vk.FreeBuffer(buffer);
                throw;
            }
        }
    }
}
