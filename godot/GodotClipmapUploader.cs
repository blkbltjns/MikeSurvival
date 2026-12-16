using Godot;
using MikeSurvival.GpuCompute;

namespace MikeSurvival.Godot;

/// <summary>
/// Main-thread-only Godot <see cref="Image"/> / <see cref="ImageTexture"/> uploader for
/// <see cref="GpuWatershedCompute.LiveClipmapSnapshot"/> RGBA16F clipmap snapshots.
/// </summary>
internal sealed class GodotClipmapUploader
{
    private Image _clipImage;
    private ImageTexture _clipTexture;
    private byte[] _clipBytes;
    internal uint UploadRevision { get; private set; }

    // The released snapshot is immutable. Sample the same RGBA16F snow field as
    // the opaque terrain on its fully covered interior, without reading the GPU.
    internal bool TryLocalSnow(double wx, double wz, out float snowM)
    {
        snowM = 0;
        if (_clipBytes == null) return false;
        const int side = GpuWatershedCompute.ClipmapSizePx;
        float x = (float)(wx - OriginWorldXZ.X) * side / SpanMeters - 0.5f;
        float z = (float)(wz - OriginWorldXZ.Y) * side / SpanMeters - 0.5f;
        int i = (int)System.MathF.Floor(x), j = (int)System.MathF.Floor(z);
        if (i < side * 0.045f || j < side * 0.045f || i + 1 >= side * 0.955f || j + 1 >= side * 0.955f) return false;
        int index = j * side + i;
        float Read(int p) => (float)System.BitConverter.ToHalf(_clipBytes, p * 8);
        float a = Read(index), b = Read(index + 1), c = Read(index + side), d = Read(index + side + 1);
        if (a < -0.25f || b < -0.25f || c < -0.25f || d < -0.25f) return false;
        float u = x - i, v = z - j;
        snowM = Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v);
        return true;
    }

    public ImageTexture Texture => _clipTexture;
    public Vector2 OriginWorldXZ { get; private set; }
    public float SpanMeters { get; private set; } = GpuWatershedCompute.ClipmapSizePx * 2.0f;
    public int LastCompositedBasinCount { get; private set; }

    public ImageTexture Upload(GpuWatershedCompute.LiveClipmapSnapshot snapshot)
    {
        int size = GpuWatershedCompute.ClipmapSizePx;
        if (_clipImage == null)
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
        LastCompositedBasinCount = snapshot.CompositedBasinCount;
        return _clipTexture;
    }

    public bool TryUploadLatest(
        GpuWatershedCompute gpu,
        out ImageTexture texture,
        out Vector2 originWorldXZ,
        out float spanMeters,
        out int compositedBasins)
    {
        if (!gpu.TryConsumeLatestLiveClipmap(out GpuWatershedCompute.LiveClipmapSnapshot snap) || snap == null)
        {
            texture = _clipTexture;
            originWorldXZ = OriginWorldXZ;
            spanMeters = SpanMeters;
            compositedBasins = LastCompositedBasinCount;
            return false;
        }

        texture = Upload(snap);
        originWorldXZ = OriginWorldXZ;
        spanMeters = SpanMeters;
        compositedBasins = LastCompositedBasinCount;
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
        GpuWatershedCompute.LiveClipmapSnapshot snap = gpu.PackClipmap256Snapshot(
            centerWorldXMeters, centerWorldZMeters, interpAlpha);
        ImageTexture tex = Upload(snap);
        originWorldXZ = OriginWorldXZ;
        spanMeters = SpanMeters;
        return tex;
    }
}
