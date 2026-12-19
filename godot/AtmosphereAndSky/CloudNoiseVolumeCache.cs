using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading.Tasks;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>Shared atomic binary cache writer for deterministic sky volume and star-catalog caches.</summary>
internal static class SkyBinaryCache
{
    public static void WriteAtomic(string path, Action<BinaryWriter> writePayload)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tmpPath = $"{path}.tmp.{System.Environment.ProcessId}";
        try
        {
            using (var fs = new FileStream(tmpPath, FileMode.Create, System.IO.FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs))
            {
                writePayload(bw);
            }

            if (File.Exists(path))
                File.Replace(tmpPath, path, null);
            else
                File.Move(tmpPath, path);
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath))
                    File.Delete(tmpPath);
            }
            catch
            {
                // Ignore temp cleanup failure so the original write exception propagates intact.
            }
            throw;
        }
    }

    public static void TryWriteAtomicBestEffort(string path, Action<BinaryWriter> writePayload, string ownerTag)
    {
        try
        {
            WriteAtomic(path, writePayload);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[{ownerTag}] Could not persist runtime cache '{path}': {ex.Message}");
        }
    }
}

/// <summary>
/// Generates, caches, and uploads the deterministic 3D cloud shape, detail, and value-noise lattice
/// textures shared by the volumetric Rockies sky and ground cloud-shadow shaders.
/// </summary>
public static class CloudNoiseVolumeCache
{
    public const int ShapeVolumeSize = 128;
    public const int DetailVolumeSize = 64;
    public const int CacheFormatVersion = 6;
    public const string NoiseCacheFileName = "cloud_noise_v6.bin";

    private const uint CacheMagic = 0x52434C44u; // "RCLD"

    private static ImageTexture3D? s_cloudLattice;
    private static ImageTexture3D? s_shapeTex;
    private static ImageTexture3D? s_detailTex;

    public static (ImageTexture3D Lattice, ImageTexture3D Shape, ImageTexture3D Detail) GetOrCreate(string? bakedAssetsDir)
    {
        if (s_shapeTex != null && GodotObject.IsInstanceValid(s_shapeTex)
            && s_detailTex != null && GodotObject.IsInstanceValid(s_detailTex)
            && s_cloudLattice != null && GodotObject.IsInstanceValid(s_cloudLattice))
            return (s_cloudLattice, s_shapeTex, s_detailTex);

        byte[]? shapeBytes = null;
        byte[]? detailBytes = null;
        bool loaded = false;

        if (!string.IsNullOrWhiteSpace(bakedAssetsDir))
        {
            string bakedFile = Path.Combine(bakedAssetsDir, NoiseCacheFileName);
            loaded = TryReadNoiseCache(bakedFile, out shapeBytes, out detailBytes);
        }

        string userCachePath = ProjectSettings.GlobalizePath($"user://cache/{NoiseCacheFileName}");
        if (!loaded)
            loaded = TryReadNoiseCache(userCachePath, out shapeBytes, out detailBytes);

        if (!loaded || shapeBytes == null || detailBytes == null)
        {
            GenerateNoiseArrays(out shapeBytes, out detailBytes);
            byte[] shapeOut = shapeBytes;
            byte[] detailOut = detailBytes;
            SkyBinaryCache.TryWriteAtomicBestEffort(
                userCachePath,
                bw => WriteNoisePayload(bw, shapeOut, detailOut),
                nameof(CloudNoiseVolumeCache));
        }

        // Cache the low-frequency value-noise lattice so the GPU interpolates eight corners in one lookup per octave.
        const int latticeSize = 64;
        var lattice = new byte[latticeSize * latticeSize * latticeSize];
        for (int z = 0; z < latticeSize; z++)
        for (int y = 0; y < latticeSize; y++)
        for (int x = 0; x < latticeSize; x++)
        {
            int sx = x < latticeSize / 2 ? x : x - latticeSize;
            int sy = y < latticeSize / 2 ? y : y - latticeSize;
            int sz = z < latticeSize / 2 ? z : z - latticeSize;
            static float Fract(float value) => value - MathF.Floor(value);
            var p = new Vector3(Fract(sx * 443.8975f), Fract(sy * 397.2973f), Fract(sz * 491.1871f));
            float dot = p.Dot(new Vector3(p.Y, p.X, p.Z) + Vector3.One * 19.19f);
            lattice[(z * latticeSize + y) * latticeSize + x] =
                GodotMath.UnitFloatToByte(Fract(((p.X + dot) + (p.Y + dot)) * (p.Z + dot)));
        }

        s_cloudLattice = CreateVolumeTexture3D(lattice, latticeSize, Image.Format.R8, 1);
        s_shapeTex = CreateVolumeTexture3D(shapeBytes, ShapeVolumeSize, Image.Format.Rgba8, 4);
        s_detailTex = CreateVolumeTexture3D(detailBytes, DetailVolumeSize, Image.Format.Rgb8, 3);
        return (s_cloudLattice, s_shapeTex, s_detailTex);
    }

    public static string BakeCloudNoiseCache(string outDir)
    {
        Directory.CreateDirectory(outDir);
        string cachePath = Path.Combine(outDir, NoiseCacheFileName);
        GenerateNoiseArrays(out byte[] shapeBytes, out byte[] detailBytes);
        SkyBinaryCache.WriteAtomic(cachePath, bw => WriteNoisePayload(bw, shapeBytes, detailBytes));
        return cachePath;
    }

    public static void ReleaseStaticResources()
    {
        if (s_cloudLattice != null)
        {
            if (GodotObject.IsInstanceValid(s_cloudLattice))
                s_cloudLattice.Dispose();
            s_cloudLattice = null;
        }
        if (s_shapeTex != null)
        {
            if (GodotObject.IsInstanceValid(s_shapeTex))
                s_shapeTex.Dispose();
            s_shapeTex = null;
        }
        if (s_detailTex != null)
        {
            if (GodotObject.IsInstanceValid(s_detailTex))
                s_detailTex.Dispose();
            s_detailTex = null;
        }
    }

    private static ImageTexture3D CreateVolumeTexture3D(byte[] raw, int size, Image.Format format, int channels)
    {
        var slices = new global::Godot.Collections.Array<Image>();
        try
        {
            byte[] cur = raw;
            int curSize = size;
            while (curSize >= 1)
            {
                int sliceByteLen = curSize * curSize * channels;
                var sliceBuf = new byte[sliceByteLen];
                for (int z = 0; z < curSize; z++)
                {
                    Buffer.BlockCopy(cur, z * sliceByteLen, sliceBuf, 0, sliceByteLen);
                    slices.Add(Image.CreateFromData(curSize, curSize, false, format, sliceBuf));
                }
                if (curSize == 1)
                    break;

                int nextSize = curSize >> 1;
                var next = new byte[nextSize * nextSize * nextSize * channels];
                int curRowStride = curSize * channels;
                int curSliceStride = curSize * curRowStride;
                for (int nz = 0; nz < nextSize; nz++)
                {
                    int z0 = nz * 2;
                    int z1 = z0 + 1;
                    for (int ny = 0; ny < nextSize; ny++)
                    {
                        int y0 = ny * 2;
                        int y1 = y0 + 1;
                        for (int nx = 0; nx < nextSize; nx++)
                        {
                            int x0 = nx * 2;
                            int x1 = x0 + 1;
                            int dstOff = ((nz * nextSize + ny) * nextSize + nx) * channels;
                            int i000 = z0 * curSliceStride + y0 * curRowStride + x0 * channels;
                            int i100 = z0 * curSliceStride + y0 * curRowStride + x1 * channels;
                            int i010 = z0 * curSliceStride + y1 * curRowStride + x0 * channels;
                            int i110 = z0 * curSliceStride + y1 * curRowStride + x1 * channels;
                            int i001 = z1 * curSliceStride + y0 * curRowStride + x0 * channels;
                            int i101 = z1 * curSliceStride + y0 * curRowStride + x1 * channels;
                            int i011 = z1 * curSliceStride + y1 * curRowStride + x0 * channels;
                            int i111 = z1 * curSliceStride + y1 * curRowStride + x1 * channels;
                            for (int c = 0; c < channels; c++)
                            {
                                int sum = cur[i000 + c] + cur[i100 + c] + cur[i010 + c] + cur[i110 + c]
                                        + cur[i001 + c] + cur[i101 + c] + cur[i011 + c] + cur[i111 + c];
                                next[dstOff + c] = (byte)((sum + 4) >> 3);
                            }
                        }
                    }
                }
                cur = next;
                curSize = nextSize;
            }

            var tex = new ImageTexture3D();
            Error err = tex.Create(format, size, size, size, useMipmaps: true, data: slices);
            if (err != Error.Ok)
                GD.PushError($"[CloudNoiseVolumeCache] ImageTexture3D.Create({size}^3, useMipmaps: true) failed: {err}");
            return tex;
        }
        finally
        {
            for (int i = 0; i < slices.Count; i++)
            {
                Image? img = slices[i];
                if (img != null && GodotObject.IsInstanceValid(img))
                    img.Dispose();
            }
            slices.Clear();
        }
    }

    private static bool TryReadNoiseCache(
        string path,
        [NotNullWhen(true)] out byte[]? shapeBytes,
        [NotNullWhen(true)] out byte[]? detailBytes)
    {
        shapeBytes = null;
        detailBytes = null;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return false;

        int expectedShape = ShapeVolumeSize * ShapeVolumeSize * ShapeVolumeSize * 4;
        int expectedDetail = DetailVolumeSize * DetailVolumeSize * DetailVolumeSize * 3;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs);
            uint magic = br.ReadUInt32();
            int version = br.ReadInt32();
            int sLen = br.ReadInt32();
            int dLen = br.ReadInt32();
            if (magic != CacheMagic || version != CacheFormatVersion
                || sLen != expectedShape || dLen != expectedDetail
                || fs.Length - fs.Position != (long)expectedShape + expectedDetail)
                return false;

            byte[] readShape = br.ReadBytes(sLen);
            byte[] readDetail = br.ReadBytes(dLen);
            if (readShape.Length != expectedShape || readDetail.Length != expectedDetail)
                return false;

            shapeBytes = readShape;
            detailBytes = readDetail;
            return true;
        }
        catch
        {
            shapeBytes = null;
            detailBytes = null;
            return false;
        }
    }

    private static void WriteNoisePayload(BinaryWriter bw, byte[] shapeBytes, byte[] detailBytes)
    {
        bw.Write(CacheMagic);
        bw.Write(CacheFormatVersion);
        bw.Write(shapeBytes.Length);
        bw.Write(detailBytes.Length);
        bw.Write(shapeBytes);
        bw.Write(detailBytes);
    }

    /// <summary>
    /// Generates deterministic tileable 128^3 RGBA8 value-Worley + 3-octave Worley FBM shape volume
    /// and 64^3 RGB8 3-octave Worley billow-erosion detail volume.
    /// </summary>
    private static void GenerateNoiseArrays(out byte[] shapeBytes, out byte[] detailBytes)
    {
        shapeBytes = new byte[ShapeVolumeSize * ShapeVolumeSize * ShapeVolumeSize * 4];
        detailBytes = new byte[DetailVolumeSize * DetailVolumeSize * DetailVolumeSize * 3];

        byte[] localShape = shapeBytes;
        int shapeVoxels = ShapeVolumeSize * ShapeVolumeSize * ShapeVolumeSize;
        float[] baseField = new float[shapeVoxels];
        Parallel.For(0, ShapeVolumeSize, z =>
        {
            float fz = (z + 0.5f) / ShapeVolumeSize;
            int zOff = z * ShapeVolumeSize * ShapeVolumeSize * 4;
            for (int y = 0; y < ShapeVolumeSize; y++)
            {
                float fy = (y + 0.5f) / ShapeVolumeSize;
                int rowOff = zOff + y * ShapeVolumeSize * 4;
                for (int x = 0; x < ShapeVolumeSize; x++)
                {
                    float fx = (x + 0.5f) / ShapeVolumeSize;
                    float valueFbm = TileableValueFbm3D(fx, fy, fz, baseFreq: 4, octaves: 5, seed: 101u);
                    float w0 = 1.0f - TileableWorley3D(fx, fy, fz, period: 4, seed: 211u);
                    float w1 = 1.0f - TileableWorley3D(fx, fy, fz, period: 8, seed: 307u);
                    float w2 = 1.0f - TileableWorley3D(fx, fy, fz, period: 16, seed: 401u);
                    float w3 = 1.0f - TileableWorley3D(fx, fy, fz, period: 32, seed: 503u);

                    // High-contrast Schneider channel packing:
                    // R = billowing cauliflower base (rank-normalized below), G/B/A = increasing-frequency Worley billow octaves.
                    float wFbm = 0.625f * w1 + 0.25f * w2 + 0.125f * w3;
                    float worleyBase = 0.52f * w0 + 0.48f * wFbm;
                    float combined = Remap01(valueFbm, (1.0f - worleyBase) * 0.70f, 1.0f);
                    baseField[(z * ShapeVolumeSize + y) * ShapeVolumeSize + x] = combined * 0.55f + wFbm * 0.45f;
                    float gVal = w1 * 0.65f + w2 * 0.35f;
                    float bVal = w2 * 0.65f + w3 * 0.35f;
                    float aVal = w3;

                    int idx = rowOff + x * 4;
                    localShape[idx + 1] = GodotMath.UnitFloatToByte(gVal);
                    localShape[idx + 2] = GodotMath.UnitFloatToByte(bVal);
                    localShape[idx + 3] = GodotMath.UnitFloatToByte(aVal);
                }
            }
        });

        RankNormalize(baseField, out float[] percentile);
        for (int i = 0; i < shapeVoxels; i++)
            localShape[i * 4] = GodotMath.UnitFloatToByte(percentile[i]);

        byte[] localDetail = detailBytes;
        Parallel.For(0, DetailVolumeSize, z =>
        {
            float fz = (z + 0.5f) / DetailVolumeSize;
            int zOff = z * DetailVolumeSize * DetailVolumeSize * 3;
            for (int y = 0; y < DetailVolumeSize; y++)
            {
                float fy = (y + 0.5f) / DetailVolumeSize;
                int rowOff = zOff + y * DetailVolumeSize * 3;
                for (int x = 0; x < DetailVolumeSize; x++)
                {
                    float fx = (x + 0.5f) / DetailVolumeSize;
                    float w0 = 1.0f - TileableWorley3D(fx, fy, fz, period: 8, seed: 613u);
                    float w1 = 1.0f - TileableWorley3D(fx, fy, fz, period: 16, seed: 719u);
                    float w2 = 1.0f - TileableWorley3D(fx, fy, fz, period: 32, seed: 821u);

                    int idx = rowOff + x * 3;
                    localDetail[idx + 0] = GodotMath.UnitFloatToByte(w0);
                    localDetail[idx + 1] = GodotMath.UnitFloatToByte(w1);
                    localDetail[idx + 2] = GodotMath.UnitFloatToByte(w2);
                }
            }
        });
    }

    /// <summary>
    /// Maps every value to its empirical percentile in <paramref name="values"/> (equal values share the mean rank of their
    /// group), so the output is uniformly distributed on [0, 1]. Deterministic and independent of thread scheduling.
    /// </summary>
    private static void RankNormalize(float[] values, out float[] percentile)
    {
        int n = values.Length;
        var order = new int[n];
        for (int i = 0; i < n; i++)
            order[i] = i;
        float[] keys = (float[])values.Clone();
        Array.Sort(keys, order);

        percentile = new float[n];
        int start = 0;
        while (start < n)
        {
            int end = start;
            while (end + 1 < n && keys[end + 1] == keys[start])
                end++;
            float rank = 0.5f * (start + end) / MathF.Max(n - 1, 1);
            for (int k = start; k <= end; k++)
                percentile[order[k]] = rank;
            start = end + 1;
        }
    }

    private static float TileableWorley3D(float u, float v, float w, int period, uint seed)
    {
        float px = u * period;
        float py = v * period;
        float pz = w * period;
        int ix = (int)MathF.Floor(px);
        int iy = (int)MathF.Floor(py);
        int iz = (int)MathF.Floor(pz);
        float fx = px - ix;
        float fy = py - iy;
        float fz = pz - iz;

        float minDistSq = 9.0f;
        for (int dz = -1; dz <= 1; dz++)
        {
            int cz = GodotMath.WrapModulo(iz + dz, period);
            for (int dy = -1; dy <= 1; dy++)
            {
                int cy = GodotMath.WrapModulo(iy + dy, period);
                for (int dx = -1; dx <= 1; dx++)
                {
                    int cx = GodotMath.WrapModulo(ix + dx, period);
                    uint h = Hash3(cx, cy, cz, seed);
                    float ox = (h & 0x3FFu) / 1024.0f;
                    float oy = ((h >> 10) & 0x3FFu) / 1024.0f;
                    float oz = ((h >> 20) & 0x3FFu) / 1024.0f;
                    float rx = dx + ox - fx;
                    float ry = dy + oy - fy;
                    float rz = dz + oz - fz;
                    float dSq = rx * rx + ry * ry + rz * rz;
                    if (dSq < minDistSq)
                        minDistSq = dSq;
                }
            }
        }
        return Math.Clamp(MathF.Sqrt(minDistSq), 0.0f, 1.0f);
    }

    private static float TileableValueFbm3D(float u, float v, float w, int baseFreq, int octaves, uint seed)
    {
        float sum = 0.0f;
        float amp = 0.5f;
        float norm = 0.0f;
        int freq = baseFreq;
        for (int o = 0; o < octaves; o++)
        {
            sum += amp * TileableValueNoise3D(u, v, w, freq, seed + (uint)o * 97u);
            norm += amp;
            amp *= 0.5f;
            freq *= 2;
        }
        return sum / MathF.Max(norm, 1e-5f);
    }

    private static float TileableValueNoise3D(float u, float v, float w, int period, uint seed)
    {
        float px = u * period;
        float py = v * period;
        float pz = w * period;
        int x0 = (int)MathF.Floor(px);
        int y0 = (int)MathF.Floor(py);
        int z0 = (int)MathF.Floor(pz);
        float fx = px - x0;
        float fy = py - y0;
        float fz = pz - z0;
        float sx = fx * fx * (3.0f - 2.0f * fx);
        float sy = fy * fy * (3.0f - 2.0f * fy);
        float sz = fz * fz * (3.0f - 2.0f * fz);

        int ix0 = GodotMath.WrapModulo(x0, period);
        int iy0 = GodotMath.WrapModulo(y0, period);
        int iz0 = GodotMath.WrapModulo(z0, period);
        int ix1 = GodotMath.WrapModulo(x0 + 1, period);
        int iy1 = GodotMath.WrapModulo(y0 + 1, period);
        int iz1 = GodotMath.WrapModulo(z0 + 1, period);

        float c000 = GodotMath.HashUnit(Hash3(ix0, iy0, iz0, seed));
        float c100 = GodotMath.HashUnit(Hash3(ix1, iy0, iz0, seed));
        float c010 = GodotMath.HashUnit(Hash3(ix0, iy1, iz0, seed));
        float c110 = GodotMath.HashUnit(Hash3(ix1, iy1, iz0, seed));
        float c001 = GodotMath.HashUnit(Hash3(ix0, iy0, iz1, seed));
        float c101 = GodotMath.HashUnit(Hash3(ix1, iy0, iz1, seed));
        float c011 = GodotMath.HashUnit(Hash3(ix0, iy1, iz1, seed));
        float c111 = GodotMath.HashUnit(Hash3(ix1, iy1, iz1, seed));

        float c00 = c000 + (c100 - c000) * sx;
        float c10 = c010 + (c110 - c010) * sx;
        float c01 = c001 + (c101 - c001) * sx;
        float c11 = c011 + (c111 - c011) * sx;
        float c0 = c00 + (c10 - c00) * sy;
        float c1 = c01 + (c11 - c01) * sy;
        return c0 + (c1 - c0) * sz;
    }

    private static uint Hash3(int x, int y, int z, uint seed)
    {
        uint h = seed ^ ((uint)x * 0x27D4EB2Du) ^ ((uint)y * 0x165667B1u) ^ ((uint)z * 0x9E3779B9u);
        return GodotMath.MixHash(h);
    }

    private static float Remap01(float v, float lo, float hi)
        => Math.Clamp((v - lo) / MathF.Max(hi - lo, 1e-4f), 0.0f, 1.0f);
}
