using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>J2000 catalog for the sky shader. Each angular bin points to a list of
/// exact directions, V magnitudes and linear colors. See assets/astronomy/README.md.</summary>
public static class BrightStarCatalog
{
    public const int Width = 256;
    private const int BinRows = Width / 2;
    private const int BytesPerRow = Width * 4 * sizeof(float);
    private const uint CacheMagic = 0x52535452u; // "RSTR"
    private const int CacheFormatVersion = 2;
    private const string CacheFileName = "star_catalog_v2.bin";

    private static ImageTexture s_catalogTex;

    public static ImageTexture GetOrCreateTexture(string bakedAssetsDir = null)
    {
        if (s_catalogTex != null)
            return s_catalogTex;

        byte[] rgba = null;
        if (!string.IsNullOrEmpty(bakedAssetsDir))
        {
            string bakedPath = Path.Combine(bakedAssetsDir, CacheFileName);
            TryReadCache(bakedPath, out rgba);
        }

        string userCachePath = ProjectSettings.GlobalizePath("user://cache/" + CacheFileName);
        if (rgba == null && !TryReadCache(userCachePath, out rgba))
        {
            rgba = GenerateCatalogRgbaBytes();
            TryWriteCacheAtomic(userCachePath, rgba);
        }

        using Image img = Image.CreateFromData(Width, rgba.Length / BytesPerRow, false, Image.Format.Rgbaf, rgba);
        s_catalogTex = ImageTexture.CreateFromImage(img);
        return s_catalogTex;
    }

    /// <summary>Bakes the deterministic J2000 star catalog binary cache into <paramref name="outDir"/>.</summary>
    public static string BakeStarCatalogCache(string outDir)
    {
        Directory.CreateDirectory(outDir);
        string outPath = Path.Combine(outDir, CacheFileName);
        byte[] rgba = GenerateCatalogRgbaBytes();
        TryWriteCacheAtomic(outPath, rgba);
        return outPath;
    }

    private readonly record struct Star(Vector3 Direction, float Magnitude, Vector3 Color);

    private static byte[] GenerateCatalogRgbaBytes()
    {
        const double radians = Math.PI / 180.0;
        const double binsPerDegree = Width / 360.0;
        const double supportDeg = 0.5; // [D] Covers >5 Gaussian sigmas even at 62 degrees / 480 lines.
        var bins = new List<Star>[Width * BinRows];
        int entries = 0;
        string path = ProjectSettings.GlobalizePath("res://assets/astronomy/hipparcos.tsv");
        using var reader = File.OpenText(path);
        reader.ReadLine(); // HIP, signed J2000 RA in degrees, declination in degrees, V, B-V.
        while (reader.ReadLine() is string row)
        {
            string[] fields = row.Split('\t');
            double ra = double.Parse(fields[1], CultureInfo.InvariantCulture);
            double dec = double.Parse(fields[2], CultureInfo.InvariantCulture);
            float magnitude = float.Parse(fields[3], CultureInfo.InvariantCulture);
            Vector3 color = fields[4] == "-" ? Vector3.One
                : BlackbodyRgb(double.Parse(fields[4], CultureInfo.InvariantCulture));
            double cosDec = Math.Cos(dec * radians);
            var direction = new Vector3((float)(cosDec * Math.Cos(ra * radians)),
                (float)Math.Sin(dec * radians), (float)(cosDec * Math.Sin(ra * radians)));
            var star = new Star(direction, magnitude, color);

            // Longitude extent of a spherical cap. Near the pole it can span an entire row.
            double span = Math.Abs(dec) + supportDeg >= 90.0 ? 180.0
                : Math.Asin(Math.Sin(supportDeg * radians) / cosDec) / radians;
            int left = (int)Math.Floor((ra - span) * binsPerDegree);
            int right = Math.Min(left + Width - 1, (int)Math.Floor((ra + span) * binsPerDegree));
            int top = Math.Max(0, (int)Math.Floor((90.0 - dec - supportDeg) * binsPerDegree));
            int bottom = Math.Min(BinRows - 1, (int)Math.Floor((90.0 - dec + supportDeg) * binsPerDegree));
            for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
            {
                (bins[y * Width + (x + Width) % Width] ??= new List<Star>()).Add(star);
                entries++;
            }
        }

        // A header texel stores (first texel, count). Two consecutive texels per record
        // preserve nearby stars, even when their point spread functions overlap.
        int rows = BinRows + (2 * entries + Width - 1) / Width;
        byte[] data = new byte[rows * BytesPerRow];
        var rgba = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(data.AsSpan());
        int cursor = bins.Length;
        for (int i = 0; i < bins.Length; i++)
        {
            if (bins[i] == null)
                continue;
            rgba[4 * i] = cursor;
            rgba[4 * i + 1] = bins[i].Count;
            foreach (Star star in bins[i])
            {
                int offset = 4 * cursor;
                rgba[offset] = star.Direction.X;
                rgba[offset + 1] = star.Direction.Y;
                rgba[offset + 2] = star.Direction.Z;
                rgba[offset + 3] = star.Magnitude;
                rgba[offset + 4] = star.Color.X;
                rgba[offset + 5] = star.Color.Y;
                rgba[offset + 6] = star.Color.Z;
                cursor += 2;
            }
        }
        return data;
    }

    // Ballesteros (2012) B−V temperature, Kang et al. (2002) Planckian locus
    // and CIE xyY (Y = 1) to linear sRGB. Visual magnitude supplies the luminance.
    private static Vector3 BlackbodyRgb(double bv)
    {
        double kelvin = 4600.0 * (1.0 / (0.92 * bv + 1.7) + 1.0 / (0.92 * bv + 0.62));
        double t = 1000.0 / kelvin;
        double x = kelvin <= 4000.0
            ? ((-0.2661239 * t - 0.2343589) * t + 0.8776956) * t + 0.179910
            : ((-3.0258469 * t + 2.1070379) * t + 0.2226347) * t + 0.240390;
        double y = kelvin switch
        {
            <= 2222.0 => ((-1.1063814 * x - 1.3481102) * x + 2.18555832) * x - 0.20219683,
            <= 4000.0 => ((-0.9549476 * x - 1.37418593) * x + 2.09137015) * x - 0.16748867,
            _ => ((3.0817580 * x - 5.8733867) * x + 3.75112997) * x - 0.37001483
        };
        double xx = x / y;
        double zz = (1.0 - x - y) / y;
        return new Vector3((float)(3.2406 * xx - 1.5372 - 0.4986 * zz),
            (float)(-0.9689 * xx + 1.8758 + 0.0415 * zz),
            (float)(0.0557 * xx - 0.2040 + 1.0570 * zz));
    }

    private static bool TryReadCache(string path, out byte[] rgba)
    {
        rgba = null;
        try
        {
            if (!File.Exists(path))
                return false;

            using var fs = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs);
            uint magic = br.ReadUInt32();
            int version = br.ReadInt32();
            int w = br.ReadInt32();
            int h = br.ReadInt32();
            if (magic != CacheMagic || version != CacheFormatVersion || w != Width || h <= BinRows
                || fs.Length - fs.Position != (long)h * BytesPerRow)
                return false;

            int expectedLen = checked(h * BytesPerRow);
            byte[] data = br.ReadBytes(expectedLen);
            if (data.Length != expectedLen)
                return false;

            rgba = data;
            return true;
        }
        catch
        {
            rgba = null;
            return false;
        }
    }

    private static void TryWriteCacheAtomic(string path, byte[] rgba)
    {
        try
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tmp = path + ".tmp." + System.Environment.ProcessId;
            using (var fs = new FileStream(tmp, FileMode.Create, System.IO.FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(CacheMagic);
                bw.Write(CacheFormatVersion);
                bw.Write(Width);
                bw.Write(rgba.Length / BytesPerRow);
                bw.Write(rgba);
            }

            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }
        catch
        {
            // Non-fatal: runtime already holds the generated in-memory star catalog texture.
        }
    }
}
