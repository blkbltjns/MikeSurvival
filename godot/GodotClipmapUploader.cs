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
