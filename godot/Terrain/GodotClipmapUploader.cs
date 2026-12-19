using System;
using Godot;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Main-thread-only Godot <see cref="Image"/> / <see cref="ImageTexture"/> uploader for
/// <see cref="GpuWatershedCompute.LiveClipmapSnapshot"/> RGBA16F clipmap snapshots.
/// </summary>
internal sealed class GodotClipmapUploader : IDisposable
{
    // Mirrors the clipmap interior safety margin and invalid-texel sentinel in terrain.gdshader.
    private const float InteriorValidMarginFrac = 0.045f;
    private const float InvalidSnowSentinelMeters = -0.25f;
    private const int BytesPerRgba16fTexel = 8;

    private static readonly float DefaultClipmapSpanMeters =
        GpuWatershedCompute.ClipmapSizePx * (float)UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();

    private Image? _clipImage;
    private ImageTexture? _clipTexture;
    private byte[]? _clipBytes;
    private bool _disposed;

    internal uint UploadRevision { get; private set; }

    /// <summary>
    /// Samples the immutable RGBA16F watershed snow field on its fully covered interior
    /// without stalling the GPU, matching the opaque terrain shader snow sampling.
    /// </summary>
    internal bool TryLocalSnow(double worldXMeters, double worldZMeters, out float snowDepthMeters)
    {
        snowDepthMeters = 0f;
        if (_clipBytes == null || !float.IsFinite(SpanMeters) || SpanMeters <= 0f)
            return false;

        const int side = GpuWatershedCompute.ClipmapSizePx;
        float texelX = (float)(worldXMeters - OriginWorldXZ.X) * side / SpanMeters - 0.5f;
        float texelZ = (float)(worldZMeters - OriginWorldXZ.Y) * side / SpanMeters - 0.5f;
        if (!float.IsFinite(texelX) || !float.IsFinite(texelZ))
            return false;

        int ix = (int)MathF.Floor(texelX);
        int iz = (int)MathF.Floor(texelZ);
        float minValid = side * InteriorValidMarginFrac;
        float maxValid = side * (1.0f - InteriorValidMarginFrac);
        if (ix < minValid || iz < minValid || ix + 1 >= maxValid || iz + 1 >= maxValid)
            return false;

        int index = iz * side + ix;
        float ReadHalf(int texelIndex) => (float)BitConverter.ToHalf(_clipBytes, texelIndex * BytesPerRgba16fTexel);
        float s00 = ReadHalf(index);
        float s10 = ReadHalf(index + 1);
        float s01 = ReadHalf(index + side);
        float s11 = ReadHalf(index + side + 1);
        if (!IsValidSnowTexel(s00) || !IsValidSnowTexel(s10)
            || !IsValidSnowTexel(s01) || !IsValidSnowTexel(s11))
        {
            return false;
        }

        float fx = texelX - ix;
        float fz = texelZ - iz;
        float sampled = Mathf.Lerp(Mathf.Lerp(s00, s10, fx), Mathf.Lerp(s01, s11, fx), fz);
        if (!float.IsFinite(sampled))
            return false;

        snowDepthMeters = sampled;
        return true;
    }

    private static bool IsValidSnowTexel(float value)
        => float.IsFinite(value) && value >= InvalidSnowSentinelMeters;

    public ImageTexture? Texture => _clipTexture;
    public Vector2 OriginWorldXZ { get; private set; }
    public float SpanMeters { get; private set; } = DefaultClipmapSpanMeters;

    public ImageTexture Upload(GpuWatershedCompute.LiveClipmapSnapshot snapshot)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int size = GpuWatershedCompute.ClipmapSizePx;
        if (_clipImage == null || _clipTexture == null)
        {
            _clipImage = Image.CreateFromData(size, size, false, Image.Format.Rgbah, snapshot.Rgba16fBytes);
            _clipTexture = ImageTexture.CreateFromImage(_clipImage);
        }
        else
        {
            _clipImage.SetData(size, size, false, Image.Format.Rgbah, snapshot.Rgba16fBytes);
            _clipTexture.Update(_clipImage);
        }

        _clipBytes = snapshot.Rgba16fBytes;
        UploadRevision++;
        OriginWorldXZ = new Vector2(snapshot.OriginWorldXZ.X, snapshot.OriginWorldXZ.Y);
        SpanMeters = snapshot.SpanMeters;
        return _clipTexture;
    }

    public bool TryUploadLatest(GpuWatershedCompute gpu)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!gpu.TryConsumeLatestLiveClipmap(out GpuWatershedCompute.LiveClipmapSnapshot? snap) || snap == null)
            return false;

        Upload(snap);
        return true;
    }

    public ImageTexture PackAndUpload(
        GpuWatershedCompute gpu,
        double centerWorldXMeters,
        double centerWorldZMeters,
        float interpAlpha,
        out Vector2 originWorldXZ,
        out float spanMeters)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        GpuWatershedCompute.LiveClipmapSnapshot snap = gpu.PackClipmap256Snapshot(
            centerWorldXMeters, centerWorldZMeters, interpAlpha);
        ImageTexture tex = Upload(snap);
        originWorldXZ = OriginWorldXZ;
        spanMeters = SpanMeters;
        return tex;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (GodotObject.IsInstanceValid(_clipTexture)) _clipTexture.Dispose();
        if (GodotObject.IsInstanceValid(_clipImage)) _clipImage.Dispose();
        _clipTexture = null;
        _clipImage = null;
        _clipBytes = null;
    }
}
