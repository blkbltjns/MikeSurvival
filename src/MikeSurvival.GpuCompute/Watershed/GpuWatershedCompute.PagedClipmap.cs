using System;
using System.Runtime.InteropServices;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    // One reused window per worker. Copy the contributing ring for the snow
    // filter, but let only the owning sector write pixels in the inner map.
    private PagedClipmap? _pagedClip;

    private sealed class PagedClipmap
    {
        public const int Side = ClipmapSizePx + 2;
        private const int Count = Side * Side;
        public readonly GpuStaticCell[] Statics = new GpuStaticCell[Count];
        public readonly GpuDynCell[] Current = new GpuDynCell[Count];
        public readonly float[] Bed = new float[Count];
        private VulkanComputeDevice.GpuBuffer? _statics, _current, _bed, _params, _directory;
        private VulkanComputeDevice.GpuDescriptorSet? _set;

        public void Upload(GpuWatershedCompute owner, GpuClipParams clip)
        {
            var vk = owner._vk!;
            var statics = MemoryMarshal.AsBytes(Statics.AsSpan());
            var current = MemoryMarshal.AsBytes(Current.AsSpan());
            var bed = MemoryMarshal.AsBytes(Bed.AsSpan());
            var parameters = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref clip, 1));
            if (_set == null)
            {
                _statics ??= vk.CreateStorageBuffer(TerrainUpload.HeaderBytes + (ulong)statics.Length);
                vk.BufferUpdate(_statics, 0UL, MemoryMarshal.AsBytes(TerrainUpload.FullHeader));
                _current ??= vk.CreateStorageBuffer((ulong)current.Length);
                _bed ??= vk.CreateStorageBuffer((ulong)bed.Length);
                _params ??= vk.CreateStorageBuffer((ulong)parameters.Length);
                ReadOnlySpan<int> dense = stackalloc int[] { Count, 0, 0, 0 };
                _directory ??= vk.CreateStorageBuffer(16UL, MemoryMarshal.AsBytes(dense));

                // The completed snapshot has a single time level; bind the same dynamic buffer twice.
                // UseLiveRoutingCells == 0 means the shader does not read the three adaptive workspace bindings.
                var dummyUnusedBuffer = _directory;
                _set = vk.CreateDescriptorSet(
                    owner._pipelinePackClipmap!,
                    _statics, _current, _current,
                    owner._bufClipmapHalf!, _params, _bed, _directory,
                    dummyUnusedBuffer, dummyUnusedBuffer, dummyUnusedBuffer);
                owner._sharedStagingVramBytes += (long)(_statics.LocalBytes + _current.LocalBytes
                    + _bed.LocalBytes + _params.LocalBytes + _directory.LocalBytes);
                owner.RecalcVramStatsOnWorker();
            }
            vk.BufferUpdate(_statics!, TerrainUpload.HeaderBytes, statics);
            vk.BufferUpdate(_current!, 0UL, current);
            vk.BufferUpdate(_bed!, 0UL, bed);
            vk.BufferUpdate(_params!, 0UL, parameters);
            vk.ComputeListBegin();
            vk.BindPipeline(owner._pipelinePackClipmap!);
            vk.BindDescriptorSet(_set);
            vk.Dispatch(ClipmapSizePx / 16, ClipmapSizePx / 16, 1u);
            vk.ComputeListEnd();
        }

        public void Release(VulkanComputeDevice vk)
        {
            vk.FreeDescriptorSet(_set);
            vk.FreeBuffer(_directory);
            vk.FreeBuffer(_params);
            vk.FreeBuffer(_bed);
            vk.FreeBuffer(_current);
            vk.FreeBuffer(_statics);
        }
    }

    private bool PackPagedClipmap(
        BasinSnapshot snapshot,
        int originCellX,
        int originCellZ,
        float invSnowDensity,
        float thetaEFrac)
    {
        var b = snapshot.Basin;
        const int side = PagedClipmap.Side;
        int x0 = originCellX - 1;
        int z0 = originCellZ - 1;
        var clip = new GpuClipParams
        {
            GridWidth = side,
            GridHeight = side,
            OriginCellX = 1,
            OriginCellZ = 1,
            ClipSize = ClipmapSizePx,
            InterpAlpha = 1f,
            InvSnowDensity = invSnowDensity,
            ThetaE = thetaEFrac,
            West = Math.Max(1, b.West - x0),
            East = Math.Min(side - 1, b.East - x0),
            North = Math.Max(1, b.North - z0),
            South = Math.Min(side - 1, b.South - z0),
            UseLiveRoutingCells = 0u,
        };
        if (clip.West >= clip.East || clip.North >= clip.South)
            return false;

        var window = _pagedClip ??= new PagedClipmap();
        Array.Clear(window.Statics);
        bool found = false;
        for (int z = Math.Max(0, -z0); z < Math.Min(side, b.Height - z0); z++)
        {
            for (int x = Math.Max(0, -x0); x < Math.Min(side, b.Width - x0); x++)
            {
                int i = b.ToStorageIndex((z0 + z) * b.Width + x0 + x);
                if (i < 0 || (b.CpuStatics[i].PackedBioFlags & InBasinFlagBit) == 0u)
                    continue;
                int pixel = z * side + x;
                window.Statics[pixel] = b.CpuStatics[i];
                window.Current[pixel] = snapshot.Dynamic(i);
                window.Bed[pixel] = snapshot.BedMeanMeters(i);
                found |= x >= clip.West && x < clip.East && z >= clip.North && z < clip.South;
            }
        }
        if (found)
            window.Upload(this, clip);
        return found;
    }
}
