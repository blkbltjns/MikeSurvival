using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class WildernessAssets
{
    private void BuildWaterProceduralMaps()
    {
        const int Size = 512;
        const int Mask = Size - 1;

        var sinTab = new float[Size];
        for (int i = 0; i < Size; i++)
            sinTab[i] = MathF.Sin(i * (MathF.Tau / Size));

        static float[] MakeValueGrid(int period, uint seed)
        {
            var g = new float[period * period];
            for (int y = 0; y < period; y++)
            {
                for (int x = 0; x < period; x++)
                {
                    uint h = (uint)(x * 374761393 + y * 668265263) ^ seed;
                    h = (h ^ (h >> 13)) * 1274126177u;
                    h ^= h >> 16;
                    g[y * period + x] = (h & 0xFFFFu) * (1.0f / 65535.0f);
                }
            }
            return g;
        }

        static float SamplePeriodicValue(float[] grid, int period, float fx, float fy)
        {
            int pMask = period - 1;
            int ix = (int)MathF.Floor(fx);
            int iy = (int)MathF.Floor(fy);
            float tx = fx - ix;
            float ty = fy - iy;
            float ux = tx * tx * (3.0f - 2.0f * tx);
            float uy = ty * ty * (3.0f - 2.0f * ty);
            int x0 = ix & pMask;
            int x1 = (ix + 1) & pMask;
            int y0 = (iy & pMask) * period;
            int y1 = ((iy + 1) & pMask) * period;
            float a = grid[y0 + x0];
            float b = grid[y0 + x1];
            float c = grid[y1 + x0];
            float d = grid[y1 + x1];
            float ab = a + (b - a) * ux;
            float cd = c + (d - c) * ux;
            return ab + (cd - ab) * uy;
        }

        static ImageTexture BakeNormalMapFromHeight(float[] heights, float normalGain)
        {
            var rgb = new byte[Size * Size * 3];
            Parallel.For(0, Size, y =>
            {
                int ym = ((y - 1) & Mask) * Size;
                int y0 = y * Size;
                int yp = ((y + 1) & Mask) * Size;
                int p = y * Size * 3;
                for (int x = 0; x < Size; x++)
                {
                    int xm = (x - 1) & Mask;
                    int xp = (x + 1) & Mask;
                    float dhdx = (heights[y0 + xp] - heights[y0 + xm]) * normalGain;
                    float dhdy = (heights[yp + x] - heights[ym + x]) * normalGain;
                    float nx = -dhdx;
                    float ny = -dhdy;
                    float nz = 1.0f;
                    float invLen = 1.0f / MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                    nx *= invLen;
                    ny *= invLen;
                    nz *= invLen;
                    rgb[p++] = GodotMath.UnitFloatToByte(nx * 0.5f + 0.5f);
                    rgb[p++] = GodotMath.UnitFloatToByte(ny * 0.5f + 0.5f);
                    rgb[p++] = GodotMath.UnitFloatToByte(nz * 0.5f + 0.5f);
                }
            });
            using Image img = Image.CreateFromData(Size, Size, useMipmaps: false, Image.Format.Rgb8, rgb);
            img.GenerateMipmaps(renormalize: true);
            return ImageTexture.CreateFromImage(img);
        }

        // 1. WaterNormalMapA: broad multi-scale periodic wave spectrum + tileable value chop
        float[] nA8 = MakeValueGrid(8, 0x9E3779B9u);
        float[] nA16 = MakeValueGrid(16, 0x85EBCA6Bu);
        float[] nA32 = MakeValueGrid(32, 0xC2B2AE35u);
        var hA = new float[Size * Size];
        Parallel.For(0, Size, y =>
        {
            float fy8 = y * (8.0f / Size);
            float fy16 = y * (16.0f / Size);
            float fy32 = y * (32.0f / Size);
            int row = y * Size;
            for (int x = 0; x < Size; x++)
            {
                float fx8 = x * (8.0f / Size);
                float fx16 = x * (16.0f / Size);
                float fx32 = x * (32.0f / Size);
                float w = 0.34f * sinTab[(2 * x + 1 * y + 37) & Mask]
                    + 0.28f * sinTab[(-1 * x + 3 * y + 141) & Mask]
                    + 0.22f * sinTab[(4 * x - 2 * y + 293) & Mask]
                    + 0.17f * sinTab[(-3 * x - 4 * y + 411) & Mask]
                    + 0.13f * sinTab[(7 * x + 3 * y + 83) & Mask]
                    + 0.10f * sinTab[(-5 * x + 8 * y + 219) & Mask];
                float v = (SamplePeriodicValue(nA8, 8, fx8, fy8) - 0.5f) * 0.95f
                    + (SamplePeriodicValue(nA16, 16, fx16, fy16) - 0.5f) * 0.52f
                    + (SamplePeriodicValue(nA32, 32, fx32, fy32) - 0.5f) * 0.28f;
                hA[row + x] = w * 0.42f + v;
            }
        });
        WaterNormalMapA = BakeNormalMapFromHeight(hA, normalGain: 14.5f);

        // 2. WaterNormalMapB: complementary irrational-angle fine capillary ripples
        float[] nB16 = MakeValueGrid(16, 0x27D4EB2Fu);
        float[] nB32 = MakeValueGrid(32, 0x165667B1u);
        float[] nB64 = MakeValueGrid(64, 0xD3A2646Cu);
        var hB = new float[Size * Size];
        Parallel.For(0, Size, y =>
        {
            float fy16 = y * (16.0f / Size);
            float fy32 = y * (32.0f / Size);
            float fy64 = y * (64.0f / Size);
            int row = y * Size;
            for (int x = 0; x < Size; x++)
            {
                float fx16 = x * (16.0f / Size);
                float fx32 = x * (32.0f / Size);
                float fx64 = x * (64.0f / Size);
                float w = 0.24f * sinTab[(-3 * x + 2 * y + 61) & Mask]
                    + 0.20f * sinTab[(5 * x + 4 * y + 179) & Mask]
                    + 0.16f * sinTab[(-7 * x + 5 * y + 317) & Mask]
                    + 0.12f * sinTab[(11 * x - 6 * y + 401) & Mask]
                    + 0.10f * sinTab[(-9 * x - 11 * y + 127) & Mask]
                    + 0.08f * sinTab[(15 * x + 8 * y + 263) & Mask]
                    + 0.06f * sinTab[(-13 * x + 17 * y + 457) & Mask];
                float v = (SamplePeriodicValue(nB16, 16, fx16, fy16) - 0.5f) * 0.58f
                    + (SamplePeriodicValue(nB32, 32, fx32, fy32) - 0.5f) * 0.36f
                    + (SamplePeriodicValue(nB64, 64, fx64, fy64) - 0.5f) * 0.22f;
                hB[row + x] = w * 0.36f + v;
            }
        });
        WaterNormalMapB = BakeNormalMapFromHeight(hB, normalGain: 16.5f);

        // 3. WaterFoamTexture (RGBA8):
        //    R = crisp high-contrast turbulent whitewater foam web
        //    G = fine micro-bubble foam breakup / spray sparkle
        //    B = unused (0)
        //    A = organic medium-scale cloud breakup mask
        float[] c4 = MakeValueGrid(4, 0x6C8E9CF5u);
        float[] c8 = MakeValueGrid(8, 0x1B873593u);
        float[] c16 = MakeValueGrid(16, 0xCC9E2D51u);
        float[] c32 = MakeValueGrid(32, 0x94D049BBu);
        float[] c64 = MakeValueGrid(64, 0xB5297A4Du);
        float[] c128 = MakeValueGrid(128, 0x68E31DA4u);
        float[] w16 = MakeValueGrid(16, 0x3C6EF372u);
        float[] w32 = MakeValueGrid(32, 0xBB67AE85u);

        var rgba = new byte[Size * Size * 4];
        Parallel.For(0, Size, y =>
        {
            int o = y * Size * 4;
            float fy4 = y * (4.0f / Size);
            float fy8 = y * (8.0f / Size);
            float fy16 = y * (16.0f / Size);
            float fy32 = y * (32.0f / Size);
            float fy64 = y * (64.0f / Size);
            float fy128 = y * (128.0f / Size);
            for (int x = 0; x < Size; x++)
            {
                float fx4 = x * (4.0f / Size);
                float fx8 = x * (8.0f / Size);
                float fx16 = x * (16.0f / Size);
                float fx32 = x * (32.0f / Size);
                float fx64 = x * (64.0f / Size);
                float fx128 = x * (128.0f / Size);

                float cloud = SamplePeriodicValue(c4, 4, fx4, fy4) * 0.50f
                    + SamplePeriodicValue(c8, 8, fx8, fy8) * 0.32f
                    + SamplePeriodicValue(c16, 16, fx16, fy16) * 0.18f;

                float warpX = (SamplePeriodicValue(w16, 16, fx16, fy16) - 0.5f) * 1.45f
                    + (SamplePeriodicValue(w32, 32, fx32 + 5.3f, fy32 + 1.9f) - 0.5f) * 0.65f;
                float warpY = (SamplePeriodicValue(w16, 16, fx16 + 7.1f, fy16 + 3.7f) - 0.5f) * 1.45f
                    + (SamplePeriodicValue(w32, 32, fx32 + 2.1f, fy32 + 8.4f) - 0.5f) * 0.65f;

                float f1 = SamplePeriodicValue(c16, 16, fx16 + warpX, fy16 + warpY);
                float f2 = SamplePeriodicValue(c32, 32, fx32 + warpX * 1.8f, fy32 + warpY * 1.8f);
                float f3 = SamplePeriodicValue(c64, 64, fx64 + warpX * 2.6f, fy64 + warpY * 2.6f);
                float f4 = SamplePeriodicValue(c128, 128, fx128 + warpX * 3.5f, fy128 + warpY * 3.5f);

                float billow = (1.0f - MathF.Abs(f1 * 2.0f - 1.0f)) * 0.42f
                    + (1.0f - MathF.Abs(f2 * 2.0f - 1.0f)) * 0.34f
                    + f3 * 0.24f;
                float frothCloud = GodotMath.SmoothStep01(0.26f, 0.84f, billow * (0.65f + 0.55f * cloud) + f4 * 0.18f - 0.08f);
                float microBubbles = Math.Clamp(f3 * 0.48f + f4 * 0.52f + (f2 - 0.45f) * 0.25f, 0.0f, 1.0f);

                rgba[o++] = GodotMath.UnitFloatToByte(frothCloud);
                rgba[o++] = GodotMath.UnitFloatToByte(microBubbles);
                rgba[o++] = 0;
                rgba[o++] = GodotMath.UnitFloatToByte(Math.Clamp(cloud, 0.0f, 1.0f));
            }
        });
        using Image foamImg = Image.CreateFromData(Size, Size, useMipmaps: false, Image.Format.Rgba8, rgba);
        foamImg.GenerateMipmaps();
        WaterFoamTexture = ImageTexture.CreateFromImage(foamImg);
    }

    private ShaderMaterial BuildHydrologyWaterMaterial()
    {
        Shader shader = LoadRequiredShader("res://Shaders/hydrology_water.gdshader");
        var mat = new ShaderMaterial { Shader = shader, RenderPriority = 0 };
        ImageTexture blackTex = GetSolidTex1x1(ref _blackTex1x1, Colors.Black);

        mat.SetShaderParameter("u_water_normal_a", WaterNormalMapA);
        mat.SetShaderParameter("u_water_normal_b", WaterNormalMapB);
        mat.SetShaderParameter("u_water_foam_tex", WaterFoamTexture);
        mat.SetShaderParameter("u_normal_scale", 0.24f);
        mat.SetShaderParameter("u_refraction_blend", 1.0f);
        mat.SetShaderParameter("u_screen_reflection_strength", 0.64f);
        mat.SetShaderParameter("u_sun_dir", new Vector3(0.45f, 0.72f, 0.52f).Normalized());
        mat.SetShaderParameter("u_sun_color", new Vector3(1.15f, 1.08f, 0.96f));
        mat.SetShaderParameter("u_sky_zenith", new Vector3(0.16f, 0.36f, 0.68f));
        mat.SetShaderParameter("u_sky_horizon", new Vector3(0.55f, 0.70f, 0.84f));
        mat.SetShaderParameter("u_fog_color", new Vector3(0.52f, 0.66f, 0.82f));
        mat.SetShaderParameter("u_fog_density", 0.00028f);

        mat.SetShaderParameter("u_world_origin_mod_xz", Vector2.Zero);
        mat.SetShaderParameter("u_dyn_mask_tex", blackTex);
        mat.SetShaderParameter("u_dyn_mask_origin_xz", Vector2.Zero);
        mat.SetShaderParameter("u_dyn_mask_span_m", 512.0f);

        // Physical surface-ice clipmap starts disabled until Main.Environment publishes resident samples.
        mat.SetShaderParameter("u_surface_ice_tex", blackTex);
        mat.SetShaderParameter("u_surface_ice_origin_xz", Vector2.Zero);
        mat.SetShaderParameter("u_surface_ice_span_m", 512.0f);
        mat.SetShaderParameter("u_surface_ice_enabled", 0.0f);

        mat.SetShaderParameter("u_water_snow_cover", float.IsNaN(_lastPropSnowCover) ? 0.0f : _lastPropSnowCover);
        mat.SetShaderParameter("u_water_snow_melt", float.IsNaN(_lastPropSnowMelt) ? 0.5f : _lastPropSnowMelt);
        mat.SetShaderParameter("u_asl_datum_m", _propAslDatumM);
        mat.SetShaderParameter("u_snow_lut_tex", _lastSnowLutTex ?? (Texture2D)blackTex);
        mat.SetShaderParameter("u_snow_lut_min_elev_m", _lastSnowLutMinElevM);
        mat.SetShaderParameter("u_snow_lut_max_elev_m", _lastSnowLutMaxElevM);
        mat.SetShaderParameter("u_snow_lut_enabled", _lastSnowLutEnabled ? 1.0f : 0.0f);
        return mat;
    }

    public void SetWaterSurfaceIceMap(ImageTexture? tex, Vector2 originXzMeters, float spanMeters, bool enabled)
    {
        if (HydrologyWaterMaterial == null || !GodotObject.IsInstanceValid(HydrologyWaterMaterial))
            return;
        if (tex != null)
            HydrologyWaterMaterial.SetShaderParameter("u_surface_ice_tex", tex);
        HydrologyWaterMaterial.SetShaderParameter("u_surface_ice_origin_xz", originXzMeters);
        HydrologyWaterMaterial.SetShaderParameter("u_surface_ice_span_m", spanMeters > 1.0f ? spanMeters : 512.0f);
        HydrologyWaterMaterial.SetShaderParameter("u_surface_ice_enabled", enabled && tex != null ? 1.0f : 0.0f);
    }

    private ShaderMaterial BuildTerrainMaterial(bool snowBenchOnly = false)
    {
        Texture2DArray albedoArr = BuildGroundTextureArray("_diff.jpg", new Color(0.35f, 0.42f, 0.28f), snowBenchOnly);
        Texture2DArray normalArr = BuildGroundTextureArray("_nor.jpg", new Color(0.5f, 0.5f, 1.0f), snowBenchOnly);
        TerrainAlbedoArray = albedoArr;
        TerrainNormalArray = normalArr;

        Shader shader = LoadRequiredShader("res://Shaders/terrain.gdshader");
        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("albedo_arr", albedoArr);
        mat.SetShaderParameter("normal_arr", normalArr);

        ImageTexture CreateTrackedPlaceholder(int width, int height, Image.Format format, Color fill)
        {
            using Image img = Image.CreateEmpty(width, height, useMipmaps: false, format);
            img.Fill(fill);
            ImageTexture tex = ImageTexture.CreateFromImage(img);
            _ownedPlaceholderTextures.Add(tex);
            return tex;
        }

        ImageTexture blankSurfTex = CreateTrackedPlaceholder(4, 4, Image.Format.Rgb8, new Color(0f, 0f, 0f, 0f));
        mat.SetShaderParameter("u_dyn_surface_tex", blankSurfTex);
        mat.SetShaderParameter("u_dyn_surface_origin_xz", Vector2.Zero);
        mat.SetShaderParameter("u_dyn_surface_span_m", 128.0f);

        ImageTexture blankHydroTex = GetBlankSurfHydroTex();
        mat.SetShaderParameter("u_surf_hydro_tex", blankHydroTex);
        mat.SetShaderParameter("u_surf_hydro_origin_span", new Vector4(0f, 0f, 1.0f / 512.0f, 0f));

        ImageTexture blankTrackTex = CreateTrackedPlaceholder(4, 4, Image.Format.Rgbaf, new Color(0f, 0f, 0f, 0f));
        // Intentionally kept for Main.VisualReplay.cs texture hashing seam.
        mat.SetShaderParameter("u_snow_track_tex", blankTrackTex);
        mat.SetShaderParameter("u_sun_dir", new Vector3(0.45f, 0.72f, 0.53f).Normalized());
        mat.SetShaderParameter("u_sun_direct_frac", 0.85f);
        mat.SetShaderParameter("u_snow_track_origin_xz", Vector2.Zero);
        mat.SetShaderParameter("u_snow_track_span_m", SnowTracks3D.NearSpanMeters);
        mat.SetShaderParameter("u_snow_track_enabled", 0.0f);
        mat.SetShaderParameter("u_snow_track_far_tex", blankTrackTex);
        mat.SetShaderParameter("u_snow_track_far_origin_xz", Vector2.Zero);
        mat.SetShaderParameter("u_snow_track_far_span_m", 128.0f);

        ImageTexture blankSnowLutTex = CreateTrackedPlaceholder(6, 8, Image.Format.Rf, new Color(0f, 0f, 0f, 1f));
        mat.SetShaderParameter("u_asl_datum_m", 2400.0f);
        mat.SetShaderParameter("u_snow_lut_tex", blankSnowLutTex);
        mat.SetShaderParameter("u_snow_lut_min_elev_m", 2400.0f);
        mat.SetShaderParameter("u_snow_lut_max_elev_m", 4500.0f);
        mat.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        mat.SetShaderParameter("u_snow_cover", 0.0f);
        mat.SetShaderParameter("u_snow_melt", 0.5f);
        mat.SetShaderParameter("u_snow_freshness", 0.75f);
        mat.SetShaderParameter("u_snow_density", SnowDensityKgPerM3Float);
        mat.SetShaderParameter("u_grass_curing_frac", 0.25f);
        return mat;
    }

    private static Image PackNormalAndDisplacementRgba8(Image normImg, Image? dispImg, int targetW, int targetH)
    {
        if (normImg.IsCompressed() && normImg.Decompress() != Error.Ok)
            throw new InvalidOperationException("WildernessAssets: failed to decompress normal map image.");
        if (normImg.GetFormat() != Image.Format.Rgb8)
            normImg.Convert(Image.Format.Rgb8);
        if (normImg.GetWidth() != targetW || normImg.GetHeight() != targetH)
            normImg.Resize(targetW, targetH, Image.Interpolation.Bilinear);
        normImg.GenerateMipmaps(renormalize: true);

        byte[] normBytes = normImg.GetData();
        byte[]? dispBytes = null;
        if (dispImg != null && !dispImg.IsEmpty())
        {
            if (dispImg.IsCompressed() && dispImg.Decompress() != Error.Ok)
                throw new InvalidOperationException("WildernessAssets: failed to decompress displacement map image.");
            if (dispImg.GetFormat() != Image.Format.Rgb8)
                dispImg.Convert(Image.Format.Rgb8);
            if (dispImg.GetWidth() != targetW || dispImg.GetHeight() != targetH)
                dispImg.Resize(targetW, targetH, Image.Interpolation.Bilinear);
            dispImg.GenerateMipmaps(renormalize: false);
            byte[] candidate = dispImg.GetData();
            if (candidate.Length == normBytes.Length)
                dispBytes = candidate;
        }

        int pixelCount = normBytes.Length / 3;
        var rgba = new byte[pixelCount * 4];
        if (dispBytes != null)
        {
            for (int p = 0; p < pixelCount; p++)
            {
                int src = p * 3;
                int dst = p * 4;
                rgba[dst + 0] = normBytes[src + 0];
                rgba[dst + 1] = normBytes[src + 1];
                rgba[dst + 2] = normBytes[src + 2];
                rgba[dst + 3] = dispBytes[src + 0];
            }
        }
        else
        {
            for (int p = 0; p < pixelCount; p++)
            {
                int src = p * 3;
                int dst = p * 4;
                rgba[dst + 0] = normBytes[src + 0];
                rgba[dst + 1] = normBytes[src + 1];
                rgba[dst + 2] = normBytes[src + 2];
                rgba[dst + 3] = 128;
            }
        }

        return Image.CreateFromData(targetW, targetH, useMipmaps: true, Image.Format.Rgba8, rgba);
    }

    private static string? TryResolveCompanionDisplacementPath(string normalFullPath)
    {
        string dir = System.IO.Path.GetDirectoryName(normalFullPath) ?? "";
        string fileName = System.IO.Path.GetFileNameWithoutExtension(normalFullPath);
        string ext = System.IO.Path.GetExtension(normalFullPath);
        int norIdx = fileName.LastIndexOf("_nor", StringComparison.OrdinalIgnoreCase);
        if (norIdx < 0)
            return null;
        string stem = fileName.Substring(0, norIdx);
        foreach (string candidateExt in new[] { ext, ".jpg", ".png" })
        {
            if (string.IsNullOrEmpty(candidateExt))
                continue;
            string candidate = System.IO.Path.Combine(dir, $"{stem}_disp{candidateExt}");
            if (System.IO.File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private static Texture2DArray BuildGroundTextureArray(string suffix, Color fallbackColor, bool snowBenchOnly = false)
    {
        int layerSizePx = snowBenchOnly ? 1024 : 2048;
        int count = GroundSurfaceNames.Length;
        bool isNormalMap = suffix.Contains("_nor", StringComparison.OrdinalIgnoreCase);

        var resPaths = new string[count];
        var absPaths = new string[count];
        var dispAbsPaths = isNormalMap ? new string[count] : null;
        for (int i = 0; i < count; i++)
        {
            resPaths[i] = $"res://assets/textures/ground/{GroundSurfaceNames[i]}{suffix}";
            absPaths[i] = ProjectSettings.GlobalizePath(resPaths[i]);
            if (dispAbsPaths != null)
                dispAbsPaths[i] = ProjectSettings.GlobalizePath($"res://assets/textures/ground/{GroundSurfaceNames[i]}_disp.jpg");
        }

        // Decode JPGs, pack normal RGB + separately mipmapped scanned height into Rgba8 (or RGB8 for albedo),
        // and generate CPU mipmaps in parallel across cores; GPU upload happens once on the main thread.
        var decoded = new Image?[count];
        var errors = new string?[count];
        try
        {
            Parallel.For(0, count, i =>
            {
                bool isSnowLayer = string.Equals(GroundSurfaceNames[i], "snow", StringComparison.OrdinalIgnoreCase);
                if (snowBenchOnly && !isSnowLayer)
                {
                    if (isNormalMap)
                    {
                        using Image flatNorm = Image.CreateEmpty(layerSizePx, layerSizePx, useMipmaps: false, Image.Format.Rgb8);
                        flatNorm.Fill(fallbackColor);
                        decoded[i] = PackNormalAndDisplacementRgba8(flatNorm, dispImg: null, layerSizePx, layerSizePx);
                    }
                    else
                    {
                        Image img = Image.CreateEmpty(layerSizePx, layerSizePx, useMipmaps: false, Image.Format.Rgb8);
                        img.Fill(fallbackColor);
                        img.GenerateMipmaps(renormalize: false);
                        decoded[i] = img;
                    }
                    return;
                }

                if (!System.IO.File.Exists(absPaths[i]))
                {
                    errors[i] = $"WildernessAssets: missing required ground texture '{resPaths[i]}' ({absPaths[i]}).";
                    return;
                }

                Image? loaded = Image.LoadFromFile(absPaths[i]);
                if (loaded == null || loaded.IsEmpty())
                {
                    loaded?.Dispose();
                    errors[i] = $"WildernessAssets: failed to decode ground texture '{resPaths[i]}'.";
                    return;
                }

                if (isNormalMap)
                {
                    Image? dispImg = null;
                    try
                    {
                        string? dispPath = dispAbsPaths?[i];
                        if (!string.IsNullOrEmpty(dispPath) && System.IO.File.Exists(dispPath))
                        {
                            Image? loadedDisp = Image.LoadFromFile(dispPath);
                            if (loadedDisp != null && !loadedDisp.IsEmpty())
                                dispImg = loadedDisp;
                            else
                                loadedDisp?.Dispose();
                        }
                        decoded[i] = PackNormalAndDisplacementRgba8(loaded, dispImg, layerSizePx, layerSizePx);
                    }
                    finally
                    {
                        dispImg?.Dispose();
                        loaded.Dispose();
                    }
                }
                else
                {
                    if (loaded.GetFormat() != Image.Format.Rgb8)
                        loaded.Convert(Image.Format.Rgb8);
                    if (loaded.GetWidth() != layerSizePx || loaded.GetHeight() != layerSizePx)
                        loaded.Resize(layerSizePx, layerSizePx, Image.Interpolation.Bilinear);
                    loaded.GenerateMipmaps(renormalize: false);
                    decoded[i] = loaded;
                }
            });

            var images = new global::Godot.Collections.Array<Image>();
            for (int i = 0; i < count; i++)
            {
                if (errors[i] != null)
                    throw new System.IO.FileNotFoundException(errors[i]);
                images.Add(decoded[i]!);
            }

            var texArray = new Texture2DArray();
            Error err = texArray.CreateFromImages(images);
            if (err != Error.Ok)
            {
                texArray.Dispose();
                throw new InvalidOperationException($"WildernessAssets: Texture2DArray.CreateFromImages failed for '{suffix}' ({err}).");
            }
            return texArray;
        }
        finally
        {
            for (int i = 0; i < count; i++)
                decoded[i]?.Dispose();
        }
    }

    public void SetTerrainAslMapping(float valleyDatumAslMeters)
    {
        if (TerrainMaterial != null && GodotObject.IsInstanceValid(TerrainMaterial))
            TerrainMaterial.SetShaderParameter("u_asl_datum_m", valleyDatumAslMeters);
        if (SnowDeformMaterial != null && GodotObject.IsInstanceValid(SnowDeformMaterial))
            SnowDeformMaterial.SetShaderParameter("u_asl_datum_m", valleyDatumAslMeters);
        if (SnowClodsMaterial != null && GodotObject.IsInstanceValid(SnowClodsMaterial))
            SnowClodsMaterial.SetShaderParameter("u_asl_datum_m", valleyDatumAslMeters);
    }

    private ImageTexture GetBlankSurfHydroTex()
    {
        if (_blankSurfHydroTex != null && GodotObject.IsInstanceValid(_blankSurfHydroTex))
            return _blankSurfHydroTex;
        using Image img = Image.CreateEmpty(4, 4, useMipmaps: false, Image.Format.Rgbah);
        img.Fill(new Color(-1f, 0f, 0f, 0f));
        _blankSurfHydroTex = ImageTexture.CreateFromImage(img);
        _ownedPlaceholderTextures.Add(_blankSurfHydroTex);
        return _blankSurfHydroTex;
    }

    private bool IsRockSeamMaterial(ShaderMaterial sm)
        => (_rockSeamShader != null && ReferenceEquals(sm.Shader, _rockSeamShader))
            || string.Equals(sm.Shader?.ResourcePath, "res://Shaders/rock_seam.gdshader", StringComparison.OrdinalIgnoreCase);

    public void SetTerrainSurfaceHydroClipmap(Texture2D? tex, float originRelXMeters, float originRelZMeters, float spanMeters, bool enabled)
    {
        float invSpan = spanMeters > 1.0f ? (1.0f / spanMeters) : (1.0f / 512.0f);
        var originSpan = new Vector4(originRelXMeters, originRelZMeters, invSpan, enabled ? 1.0f : 0.0f);
        if (TerrainMaterial != null && GodotObject.IsInstanceValid(TerrainMaterial))
        {
            if (tex != null)
                TerrainMaterial.SetShaderParameter("u_surf_hydro_tex", tex);
            TerrainMaterial.SetShaderParameter("u_surf_hydro_origin_span", originSpan);
        }

        void PushToRockMat(ShaderMaterial sm)
        {
            if (tex != null)
                sm.SetShaderParameter("u_surf_hydro_tex", tex);
            sm.SetShaderParameter("u_surf_hydro_origin_span", originSpan);
        }

        ForEachValid(_groundSeamMaterials, sm =>
        {
            if (IsRockSeamMaterial(sm))
                PushToRockMat(sm);
        });
        if (WetRiverRockMaterial != null && GodotObject.IsInstanceValid(WetRiverRockMaterial))
            PushToRockMat(WetRiverRockMaterial);
    }

    private static void UpdateTerrainArrayLayer(Texture2DArray arr, int layer, string filePath, TextureBakeUsage usage)
    {
        if (layer < 0 || layer >= arr.GetLayers())
            throw new ArgumentOutOfRangeException(nameof(layer), $"Terrain layer {layer} is out of range [0..{arr.GetLayers() - 1}].");

        string full = ProjectSettings.GlobalizePath(filePath);
        int targetW = arr.GetWidth();
        int targetH = arr.GetHeight();
        Image.Format targetFmt = arr.GetFormat();

        using var rawImg = new Image();
        Error err = rawImg.Load(full);
        if (err != Error.Ok)
            throw new InvalidOperationException($"Failed to load image '{full}': {err}");

        Image workImg = rawImg;
        Image? ownedPacked = null;
        try
        {
            if (usage == TextureBakeUsage.NormalRgbaHeight)
            {
                Image? dispImg = null;
                try
                {
                    string? dispPath = TryResolveCompanionDisplacementPath(full);
                    if (dispPath != null)
                    {
                        var loadedDisp = new Image();
                        if (loadedDisp.Load(dispPath) == Error.Ok && !loadedDisp.IsEmpty())
                            dispImg = loadedDisp;
                        else
                            loadedDisp.Dispose();
                    }
                    ownedPacked = PackNormalAndDisplacementRgba8(rawImg, dispImg, targetW, targetH);
                    workImg = ownedPacked;
                }
                finally
                {
                    dispImg?.Dispose();
                }
            }
            else
            {
                if (workImg.IsCompressed() && workImg.Decompress() != Error.Ok)
                    throw new InvalidOperationException($"Failed to decompress image '{full}'.");
                if (workImg.GetWidth() != targetW || workImg.GetHeight() != targetH)
                    workImg.Resize(targetW, targetH, Image.Interpolation.Bilinear);
            }

            if (targetFmt == Image.Format.BptcRgba)
            {
                if (!TryCompressImageBptc(workImg, usage, full))
                    throw new InvalidOperationException($"Failed to BC7-compress terrain layer {layer} from '{full}'.");
            }
            else if (usage == TextureBakeUsage.NormalRgbaHeight && targetFmt == Image.Format.Rgba8)
            {
                // Already Rgba8 with separately generated normal and displacement mipmaps.
            }
            else
            {
                if (workImg.GetFormat() != targetFmt)
                    workImg.Convert(targetFmt);
                workImg.GenerateMipmaps(usage == TextureBakeUsage.NormalRgb);
            }

            arr.UpdateLayer(workImg, layer);
        }
        finally
        {
            ownedPacked?.Dispose();
        }
    }

    public string ReloadTerrainLayer(int layer, string albedoPath, string normalPath)
    {
        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(albedoPath))
        {
            UpdateTerrainArrayLayer(TerrainAlbedoArray, layer, albedoPath, TextureBakeUsage.AlbedoSrgb);
            parts.Add($"albedo[{layer}]");
        }
        if (!string.IsNullOrWhiteSpace(normalPath))
        {
            UpdateTerrainArrayLayer(TerrainNormalArray, layer, normalPath, TextureBakeUsage.NormalRgbaHeight);
            parts.Add($"normal[{layer}]");
        }
        return $"Updated terrain {string.Join(" + ", parts)}";
    }
}
