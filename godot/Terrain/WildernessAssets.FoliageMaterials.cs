using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class WildernessAssets
{
    private const float GroundCoverShaderFadeStartMeters = 1.0e6f;
    private const float GroundCoverShaderFadeEndMeters = 1.1e6f;

    public enum SeamShaderDomain
    {
        Rock,
        TreeBark,
        Deadwood,
    }

    private static Shader LoadRequiredShader(string resPath)
        => GD.Load<Shader>(resPath)
            ?? throw new InvalidOperationException($"Missing required shader '{resPath}'.");

    private Shader GetSeamShader(SeamShaderDomain domain, bool doubleSided)
    {
        return domain switch
        {
            SeamShaderDomain.Rock => _rockSeamShader ??= LoadRequiredShader("res://Shaders/rock_seam.gdshader"),
            SeamShaderDomain.TreeBark => _treeBarkSeamShader ??= LoadRequiredShader("res://Shaders/tree_bark_seam.gdshader"),
            SeamShaderDomain.Deadwood => doubleSided
                ? (_deadwoodSeamDoubleShader ??= LoadRequiredShader("res://Shaders/deadwood_seam_double.gdshader"))
                : (_deadwoodSeamShader ??= LoadRequiredShader("res://Shaders/deadwood_seam.gdshader")),
            _ => throw new ArgumentOutOfRangeException(nameof(domain)),
        };
    }

    private Shader GetAspenLeafShader()
        => _aspenLeafShader ??= LoadRequiredShader("res://Shaders/aspen_leaf.gdshader");

    private Shader GetDeciduousShrubShader()
        => _deciduousShrubShader ??= LoadRequiredShader("res://Shaders/deciduous_shrub.gdshader");

    private Shader GetGrassSeasonalShader()
        => _grassSeasonalShader ??= LoadRequiredShader("res://Shaders/grass_seasonal.gdshader");

    private Shader GetWildflowerSeasonalShader()
        => _wildflowerSeasonalShader ??= LoadRequiredShader("res://Shaders/wildflower_seasonal.gdshader");

    private Shader GetFoliageFadeShader()
        => _foliageFadeShader ??= LoadRequiredShader("res://Shaders/foliage_fade.gdshader");

    private static ShaderMaterial? FindFirstShaderMaterial(MeshAsset? asset, Shader? requiredShader = null)
    {
        if (asset?.Parts == null)
            return null;
        string? requiredPath = requiredShader?.ResourcePath;
        foreach ((Mesh mesh, Transform3D _) in asset.Parts)
        {
            if (mesh == null)
                continue;
            int surfaceCount = mesh.GetSurfaceCount();
            for (int s = 0; s < surfaceCount; s++)
            {
                if (mesh.SurfaceGetMaterial(s) is ShaderMaterial sm)
                {
                    if (requiredShader == null
                        || ReferenceEquals(sm.Shader, requiredShader)
                        || (!string.IsNullOrEmpty(requiredPath)
                            && string.Equals(sm.Shader?.ResourcePath, requiredPath, StringComparison.Ordinal)))
                    {
                        return sm;
                    }
                }
            }
        }
        return null;
    }

    private static ShaderMaterial? FindFirstShaderMaterial(MeshAsset?[]? assets)
    {
        if (assets == null)
            return null;
        foreach (MeshAsset? asset in assets)
        {
            ShaderMaterial? found = FindFirstShaderMaterial(asset);
            if (found != null)
                return found;
        }
        return null;
    }

    private ShaderMaterial BuildWetRiverRockMaterial()
    {
        ShaderMaterial srcMat = FindFirstShaderMaterial(GraniteOutcropVariants)
            ?? FindFirstShaderMaterial(BoulderVariants)
            ?? throw new InvalidOperationException("Cannot build WetRiverRockMaterial before rock assets have seam materials.");

        ImageTexture whiteTex = GetSolidTex1x1(ref _whiteTex1x1, Colors.White);
        var wetMat = (ShaderMaterial)srcMat.Duplicate();
        wetMat.SetShaderParameter("u_height_above_base_plane", new Vector4(0f, 1f, 0f, 0f));
        wetMat.SetShaderParameter("u_mesh_up", new Vector3(0f, 1f, 0f));
        wetMat.SetShaderParameter("u_root_plunge", 0.0f);
        wetMat.SetShaderParameter("u_albedo_tex", whiteTex);
        wetMat.SetShaderParameter("u_albedo_color", new Color(0.34f, 0.33f, 0.31f));
        wetMat.SetShaderParameter("u_uv_scale", Vector2.One);
        wetMat.SetShaderParameter("u_uv_offset", Vector2.Zero);
        wetMat.SetShaderParameter("u_is_scree", 0.0f);
        wetMat.SetShaderParameter("u_rock_bedrock_blend", 1.0f);
        wetMat.SetShaderParameter("u_has_normal", 0.0f);
        wetMat.SetShaderParameter("u_has_roughness", 0.0f);
        wetMat.SetShaderParameter("u_has_ao", 0.0f);
        wetMat.SetShaderParameter("u_blend_height", 0.24f);
        wetMat.SetShaderParameter("u_roughness", 0.86f);
        wetMat.SetShaderParameter("u_specular", 0.22f);
        wetMat.SetShaderParameter("u_wet_rock", 0.0f);
        wetMat.SetShaderParameter("u_surf_hydro_tex", GetBlankSurfHydroTex());
        wetMat.SetShaderParameter("u_surf_hydro_origin_span", new Vector4(0f, 0f, 1.0f / 512.0f, 0f));
        RegisterGroundSeamMaterial(wetMat);
        return wetMat;
    }

    private static ImageTexture LoadPineMap(string channel)
    {
        string path = $"res://assets/textures/bark/pine_bark_{channel}_1k.jpg";
        using Image image = LoadImageFile(path)
            ?? throw new System.IO.FileNotFoundException($"Missing conifer bark texture: {path}");
        image.GenerateMipmaps(renormalize: channel == "nor_gl");
        return ImageTexture.CreateFromImage(image);
    }

    private static ImageTexture LoadPineDispMap()
    {
        const string path = "res://assets/textures/bark/pine_bark_disp.jpg";
        using Image image = LoadImageFile(path)
            ?? throw new System.IO.FileNotFoundException($"Missing conifer bark displacement texture: {path}");
        image.GenerateMipmaps(renormalize: false);
        return ImageTexture.CreateFromImage(image);
    }

    private static ImageTexture GetGroundDetailTexture(ref ImageTexture? slot, string resPath, bool isNormalMap = false)
    {
        if (slot != null)
            return slot;
        using Image img = LoadImageFile(resPath)
            ?? throw new System.IO.FileNotFoundException($"Missing required rock/ground detail texture: {resPath}");
        img.Convert(Image.Format.Rgb8);
        img.GenerateMipmaps(renormalize: isNormalMap);
        slot = ImageTexture.CreateFromImage(img);
        return slot;
    }

    private static ImageTexture GetSolidTex1x1(ref ImageTexture? slot, Color color)
    {
        if (slot != null)
            return slot;
        using Image img = Image.CreateEmpty(1, 1, useMipmaps: false, Image.Format.Rgba8);
        img.SetPixel(0, 0, color);
        slot = ImageTexture.CreateFromImage(img);
        return slot;
    }

    private static Vector4 TextureChannelMask(BaseMaterial3D.TextureChannel channel) => channel switch
    {
        BaseMaterial3D.TextureChannel.Red => new Vector4(1f, 0f, 0f, 0f),
        BaseMaterial3D.TextureChannel.Green => new Vector4(0f, 1f, 0f, 0f),
        BaseMaterial3D.TextureChannel.Blue => new Vector4(0f, 0f, 1f, 0f),
        BaseMaterial3D.TextureChannel.Alpha => new Vector4(0f, 0f, 0f, 1f),
        _ => new Vector4(1f, 0f, 0f, 0f),
    };

    public void ApplyGroundSeamBlend(
        MeshAsset? asset,
        float blendHeightMeters = 0.45f,
        bool isRock = false,
        float rootPlungeMeters = 0.0f,
        bool isScree = false,
        bool isDeadwood = false,
        bool isRoot = false,
        bool isStick = false,
        SeamShaderDomain? domainOverride = null)
    {
        if (asset == null)
            return;
        foreach ((Mesh mesh, Transform3D local) in asset.Parts)
            ApplyGroundSeamBlend(mesh, local, blendHeightMeters, isRock, rootPlungeMeters, isScree, isDeadwood, isRoot, isStick, domainOverride);
    }

    public void ApplyGroundSeamBlend(
        Mesh? mesh,
        float blendHeightMeters = 0.45f,
        bool isRock = false,
        float rootPlungeMeters = 0.0f,
        bool isScree = false,
        bool isDeadwood = false,
        bool isRoot = false,
        bool isStick = false,
        SeamShaderDomain? domainOverride = null)
        => ApplyGroundSeamBlend(mesh, Transform3D.Identity, blendHeightMeters, isRock, rootPlungeMeters, isScree, isDeadwood, isRoot, isStick, domainOverride);

    private void ApplyGroundSeamBlend(
        Mesh? mesh,
        Transform3D local,
        float blendHeightMeters,
        bool isRock,
        float rootPlungeMeters,
        bool isScree,
        bool isDeadwood,
        bool isRoot,
        bool isStick,
        SeamShaderDomain? domainOverride)
    {
        if (mesh == null)
            return;

        SeamShaderDomain domain = domainOverride ?? (isRock
            ? SeamShaderDomain.Rock
            : ((isDeadwood || isStick) ? SeamShaderDomain.Deadwood : SeamShaderDomain.TreeBark));

        Vector4 heightAboveBasePlane;
        Vector3 meshUp;
        if (local == Transform3D.Identity)
        {
            float minY = mesh.GetAabb().Position.Y;
            heightAboveBasePlane = new Vector4(0f, 1f, 0f, -minY);
            meshUp = Vector3.Up;
        }
        else
        {
            heightAboveBasePlane = new Vector4(local.Basis.Row1.X, local.Basis.Row1.Y, local.Basis.Row1.Z, local.Origin.Y);
            meshUp = local.Basis.Inverse() * Vector3.Up;
        }

        ImageTexture whiteTex = GetSolidTex1x1(ref _whiteTex1x1, Colors.White);
        ImageTexture flatNormTex = GetSolidTex1x1(ref _flatNormalTex1x1, new Color(0.5f, 0.5f, 1.0f));
        Texture2D groundDirt = GetGroundDetailTexture(ref _groundDirtTex, "res://assets/textures/ground/dirt_diff.jpg");
        Texture2D groundMoss = GetGroundDetailTexture(ref _groundMossTex, "res://assets/textures/ground/moss_diff.jpg");
        Texture2D groundSnow = GetGroundDetailTexture(ref _groundSnowTex, "res://assets/textures/ground/snow_diff.jpg");

        Texture2D? lichenAlbedo = null;
        Texture2D? lichenNormal = null;
        Texture2D? groundGravel = null;
        Texture2D? rockTex = null;
        Texture2D detailAlbedo;
        Texture2D detailNormal;
        if (domain == SeamShaderDomain.Rock)
        {
            lichenAlbedo = GetGroundDetailTexture(ref _lichenAlbedoTex, "res://assets/textures/ground/lichen_rock_diff.jpg");
            lichenNormal = GetGroundDetailTexture(ref _lichenNormalTex, "res://assets/textures/ground/lichen_rock_nor.jpg", isNormalMap: true);
            groundGravel = GetGroundDetailTexture(ref _groundGravelTex, "res://assets/textures/ground/gravel_diff.jpg");
            rockTex = GetGroundDetailTexture(ref _detailRockAlbedoTex, "res://assets/textures/ground/rock_diff.jpg");
            detailAlbedo = rockTex;
            detailNormal = GetGroundDetailTexture(ref _detailRockNormalTex, "res://assets/textures/ground/rock_nor.jpg", isNormalMap: true);
        }
        else
        {
            detailAlbedo = groundDirt;
            detailNormal = GetGroundDetailTexture(ref _detailDirtNormalTex, "res://assets/textures/ground/dirt_nor.jpg", isNormalMap: true);
        }

        int surfaceCount = mesh.GetSurfaceCount();
        for (int s = 0; s < surfaceCount; s++)
        {
            if (mesh.SurfaceGetMaterial(s) is not StandardMaterial3D sm)
                continue;
            if (sm.Transparency != BaseMaterial3D.TransparencyEnum.Disabled)
                continue;

            bool doubleSided = sm.CullMode == BaseMaterial3D.CullModeEnum.Disabled;
            var mat = new ShaderMaterial
            {
                Shader = GetSeamShader(domain, doubleSided),
                ResourceName = sm.ResourceName,
            };

            PopulatePbrMaterialUniforms(
                mat,
                sm,
                whiteTex,
                flatNormTex,
                roughnessOverride: isRoot ? MathF.Max(sm.Roughness, 0.92f) : null,
                specularOverride: domain == SeamShaderDomain.Rock ? 0.22f : (isRoot ? 0.06f : null),
                includeBacklight: false,
                alphaScissorOverride: null);

            mat.SetShaderParameter("u_ground_dirt", groundDirt);
            mat.SetShaderParameter("u_ground_moss", groundMoss);
            mat.SetShaderParameter("u_snow_tex", groundSnow);
            mat.SetShaderParameter("u_detail_normal", detailNormal);
            mat.SetShaderParameter("u_blend_height", blendHeightMeters);
            mat.SetShaderParameter("u_root_plunge", rootPlungeMeters);
            mat.SetShaderParameter("u_height_above_base_plane", heightAboveBasePlane);
            mat.SetShaderParameter("u_mesh_up", meshUp);
            mat.SetShaderParameter("u_world_origin_xz", _lastWorldOriginXZ);

            if (domain == SeamShaderDomain.Rock)
            {
                mat.SetShaderParameter("u_lichen_albedo", lichenAlbedo!);
                mat.SetShaderParameter("u_lichen_normal", lichenNormal!);
                mat.SetShaderParameter("u_gravel_tex", groundGravel!);
                mat.SetShaderParameter("u_rock_tex", rockTex!);
                mat.SetShaderParameter("u_rock_bedrock_blend", isScree ? 0.92f : 0.86f);
                mat.SetShaderParameter("u_is_scree", isScree ? 1.0f : 0.0f);
                mat.SetShaderParameter("u_surf_hydro_tex", GetBlankSurfHydroTex());
                mat.SetShaderParameter("u_surf_hydro_origin_span", new Vector4(0f, 0f, 1.0f / 512.0f, 0f));
            }
            else if (domain == SeamShaderDomain.TreeBark)
            {
                mat.SetShaderParameter("u_detail_albedo", detailAlbedo);
                mat.SetShaderParameter("u_is_root", isRoot ? 1.0f : 0.0f);
                mat.SetShaderParameter("u_disp_tex", whiteTex);
                mat.SetShaderParameter("u_has_disp", 0.0f);
            }
            else
            {
                mat.SetShaderParameter("u_detail_albedo", detailAlbedo);
                mat.SetShaderParameter("u_is_deadwood", isDeadwood ? 1.0f : 0.0f);
                mat.SetShaderParameter("u_is_stick", isStick ? 1.0f : 0.0f);
                mat.SetShaderParameter("u_log_pine_disp", whiteTex);
                mat.SetShaderParameter("u_has_log_pine_disp", 0.0f);
            }

            InitSnowUniformDefaults(mat, includeSnowDensity: domain == SeamShaderDomain.Deadwood);
            RegisterGroundSeamMaterial(mat);
            mesh.SurfaceSetMaterial(s, mat);
        }
    }

    private void RegisterGroundSeamMaterial(ShaderMaterial? mat)
    {
        if (mat != null && !_groundSeamMaterials.Contains(mat))
            _groundSeamMaterials.Add(mat);
    }

    private static void ForEachValid(List<ShaderMaterial> list, Action<ShaderMaterial> action)
    {
        for (int i = 0; i < list.Count; i++)
        {
            ShaderMaterial sm = list[i];
            if (sm != null && GodotObject.IsInstanceValid(sm))
                action(sm);
        }
    }

    private void ForEachValidPropMaterial(Action<ShaderMaterial> action)
    {
        ForEachValid(_groundSeamMaterials, action);
        ForEachValid(_farRockProxyMaterials, action);
        ForEachValid(_grassSeasonalMaterials, action);
        ForEachValid(_wildflowerSeasonalMaterials, action);
        ForEachValid(_foliageFadeHerbMaterials, action);
        ForEachValid(_foliageFadeSnowMaterials, action);
        ForEachValid(_deciduousShrubMaterials, action);
        ForEachValid(_treeImpostorMaterials, action);
        if (_pineNeedleSprayMaterial != null && GodotObject.IsInstanceValid(_pineNeedleSprayMaterial))
            action(_pineNeedleSprayMaterial);
    }

    public void SetPropSnowCover(float snowCover, float snowMelt)
    {
        if (!float.IsNaN(_lastPropSnowCover)
            && MathF.Abs(snowCover - _lastPropSnowCover) < 0.002f
            && MathF.Abs(snowMelt - _lastPropSnowMelt) < 0.002f)
        {
            return;
        }
        _lastPropSnowCover = snowCover;
        _lastPropSnowMelt = snowMelt;
        ForEachValidPropMaterial(sm =>
        {
            sm.SetShaderParameter("u_prop_snow_cover", snowCover);
            sm.SetShaderParameter("u_prop_snow_melt", snowMelt);
        });
        if (HydrologyWaterMaterial != null && GodotObject.IsInstanceValid(HydrologyWaterMaterial))
        {
            HydrologyWaterMaterial.SetShaderParameter("u_water_snow_cover", snowCover);
            HydrologyWaterMaterial.SetShaderParameter("u_water_snow_melt", snowMelt);
        }
    }

    public void SetPropAslMapping(float valleyDatumAslMeters)
    {
        _propAslDatumM = valleyDatumAslMeters;
        ForEachValidPropMaterial(sm => sm.SetShaderParameter("u_asl_datum_m", valleyDatumAslMeters));
        if (HydrologyWaterMaterial != null && GodotObject.IsInstanceValid(HydrologyWaterMaterial))
            HydrologyWaterMaterial.SetShaderParameter("u_asl_datum_m", valleyDatumAslMeters);
    }

    public void SetPropSnowLut(Texture2D? lutTex, float minElevMeters, float maxElevMeters, bool enabled)
    {
        if (lutTex != null)
            _lastSnowLutTex = lutTex;
        _lastSnowLutMinElevM = minElevMeters;
        _lastSnowLutMaxElevM = maxElevMeters;
        _lastSnowLutEnabled = enabled;

        void ApplyLut(ShaderMaterial sm)
        {
            if (lutTex != null)
                sm.SetShaderParameter("u_snow_lut_tex", lutTex);
            sm.SetShaderParameter("u_snow_lut_min_elev_m", minElevMeters);
            sm.SetShaderParameter("u_snow_lut_max_elev_m", maxElevMeters);
            sm.SetShaderParameter("u_snow_lut_enabled", enabled ? 1.0f : 0.0f);
        }

        ForEachValidPropMaterial(ApplyLut);
        if (HydrologyWaterMaterial != null && GodotObject.IsInstanceValid(HydrologyWaterMaterial))
            ApplyLut(HydrologyWaterMaterial);
    }

    public void ClearPropSnowLut()
    {
        _lastSnowLutTex = null;
        _lastSnowLutEnabled = false;

        static void ClearLut(ShaderMaterial sm)
        {
            sm.SetShaderParameter("u_snow_lut_tex", default(Variant));
            sm.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        }

        ForEachValidPropMaterial(ClearLut);
        if (HydrologyWaterMaterial != null && GodotObject.IsInstanceValid(HydrologyWaterMaterial))
            ClearLut(HydrologyWaterMaterial);
    }

    public void SetFoliageWorldOrigin(float originXMeters, float originZMeters)
    {
        var origin = new Vector2(originXMeters, originZMeters);
        _lastWorldOriginXZ = origin;
        void PushOrigin(ShaderMaterial sm) => sm.SetShaderParameter("u_world_origin_xz", origin);
        ForEachValid(_groundSeamMaterials, PushOrigin);
        ForEachValid(_farRockProxyMaterials, PushOrigin);
        ForEachValid(_aspenLeafMaterials, PushOrigin);
        ForEachValid(_deciduousShrubMaterials, PushOrigin);
        ForEachValid(_deciduousImpostorMaterials, PushOrigin);
        if (SnowClodsMaterial != null && GodotObject.IsInstanceValid(SnowClodsMaterial))
            SnowClodsMaterial.SetShaderParameter("u_world_origin_xz", origin);
    }

    public void SetPlantsAndGrassFadeMeters(float maxDistanceMeters)
    {
        if (float.IsNaN(maxDistanceMeters) || float.IsNegativeInfinity(maxDistanceMeters))
            return;

        float fadeStart;
        float fadeEnd;
        float grassStart;
        if (float.IsPositiveInfinity(maxDistanceMeters))
        {
            fadeStart = 100000.0f;
            fadeEnd = 100001.0f;
            grassStart = fadeStart;
        }
        else if (maxDistanceMeters <= 0f)
        {
            fadeStart = -1.0f;
            fadeEnd = -0.5f;
            grassStart = fadeStart;
        }
        else
        {
            // Guarantee fadeStart < fadeEnd and grassStart < fadeEnd so GLSL smoothstep is never undefined.
            fadeEnd = MathF.Max(0.5f, maxDistanceMeters);
            fadeStart = MathF.Min(fadeEnd * 0.72f, MathF.Max(0.0f, fadeEnd - 0.5f));
            grassStart = MathF.Min(fadeEnd * 0.50f, MathF.Max(0.0f, fadeEnd - 0.5f));
        }

        if (TerrainMaterial != null && GodotObject.IsInstanceValid(TerrainMaterial))
            TerrainMaterial.SetShaderParameter("u_grass_fade_m", new Vector2(grassStart, fadeEnd));

        var pushed = new HashSet<ShaderMaterial>();
        void PushFade(ShaderMaterial sm, float startMeters, float endMeters)
        {
            if (pushed.Add(sm))
            {
                sm.SetShaderParameter("u_fade_start", startMeters);
                sm.SetShaderParameter("u_fade_end", endMeters);
            }
        }

        ForEachValid(_grassSeasonalMaterials, sm => PushFade(sm, grassStart, fadeEnd));
        ForEachValid(_wildflowerSeasonalMaterials, sm => PushFade(sm, fadeStart, fadeEnd));
        ForEachValid(_foliageFadeHerbMaterials, sm => PushFade(sm, fadeStart, fadeEnd));
        ForEachValid(_deciduousShrubMaterials, sm => PushFade(sm, fadeStart, fadeEnd));

        void PushAssetArrayFade(MeshAsset?[]? assets, float startMeters, float endMeters)
        {
            if (assets == null)
                return;
            for (int a = 0; a < assets.Length; a++)
            {
                MeshAsset? asset = assets[a];
                if (asset?.Parts == null)
                    continue;
                for (int p = 0; p < asset.Parts.Count; p++)
                {
                    Mesh m = asset.Parts[p].Mesh;
                    if (m == null)
                        continue;
                    int sc = m.GetSurfaceCount();
                    for (int s = 0; s < sc; s++)
                    {
                        if (m.SurfaceGetMaterial(s) is ShaderMaterial sm && GodotObject.IsInstanceValid(sm))
                            PushFade(sm, startMeters, endMeters);
                    }
                }
            }
        }

        PushAssetArrayFade(FastShrubVariants, fadeStart, fadeEnd);
        PushAssetArrayFade(ShrubVariants, fadeStart, fadeEnd);
        PushAssetArrayFade(UnderstoryVariants, fadeStart, fadeEnd);
        PushAssetArrayFade(GrassTuftVariants, grassStart, fadeEnd);
        PushAssetArrayFade(WildflowerVariants, fadeStart, fadeEnd);
    }

    public void SetSeasonalFoliageState(
        float aspenLeafFrac,
        float aspenAutumnFrac,
        float aspenSpringFrac,
        float shrubLeafFrac,
        float shrubAutumnFrac,
        float shrubSpringFrac,
        float grassCuringFrac,
        float wildflowerBloomFrac)
    {
        if (!float.IsNaN(_lastSeasonAspenLeaf)
            && MathF.Abs(aspenLeafFrac - _lastSeasonAspenLeaf) < 0.002f
            && MathF.Abs(aspenAutumnFrac - _lastSeasonAspenAutumn) < 0.002f
            && MathF.Abs(aspenSpringFrac - _lastSeasonAspenSpring) < 0.002f
            && MathF.Abs(shrubLeafFrac - _lastSeasonShrubLeaf) < 0.002f
            && MathF.Abs(shrubAutumnFrac - _lastSeasonShrubAutumn) < 0.002f
            && MathF.Abs(shrubSpringFrac - _lastSeasonShrubSpring) < 0.002f
            && MathF.Abs(grassCuringFrac - _lastSeasonGrassCure) < 0.002f
            && MathF.Abs(wildflowerBloomFrac - _lastSeasonWildflowerBloom) < 0.002f)
        {
            return;
        }

        _lastSeasonAspenLeaf = aspenLeafFrac;
        _lastSeasonAspenAutumn = aspenAutumnFrac;
        _lastSeasonAspenSpring = aspenSpringFrac;
        _lastSeasonShrubLeaf = shrubLeafFrac;
        _lastSeasonShrubAutumn = shrubAutumnFrac;
        _lastSeasonShrubSpring = shrubSpringFrac;
        _lastSeasonGrassCure = grassCuringFrac;
        _lastSeasonWildflowerBloom = wildflowerBloomFrac;

        void PushAspen(ShaderMaterial sm)
        {
            sm.SetShaderParameter("u_aspen_leaf_frac", aspenLeafFrac);
            sm.SetShaderParameter("u_aspen_autumn_frac", aspenAutumnFrac);
            sm.SetShaderParameter("u_aspen_spring_frac", aspenSpringFrac);
        }
        ForEachValid(_aspenLeafMaterials, PushAspen);
        ForEachValid(_deciduousImpostorMaterials, PushAspen);

        ForEachValid(_deciduousShrubMaterials, sm =>
        {
            sm.SetShaderParameter("u_shrub_leaf_frac", shrubLeafFrac);
            sm.SetShaderParameter("u_shrub_autumn_frac", shrubAutumnFrac);
            sm.SetShaderParameter("u_shrub_spring_frac", shrubSpringFrac);
        });

        ForEachValid(_grassSeasonalMaterials, sm =>
            sm.SetShaderParameter("u_grass_curing_frac", grassCuringFrac));

        ForEachValid(_wildflowerSeasonalMaterials, sm =>
        {
            sm.SetShaderParameter("u_wildflower_bloom_frac", wildflowerBloomFrac);
            sm.SetShaderParameter("u_grass_curing_frac", grassCuringFrac);
        });

        ForEachValid(_foliageFadeHerbMaterials, sm =>
            sm.SetShaderParameter("u_grass_curing_frac", grassCuringFrac));
    }

    private void BuildRootBarkMaterialFromTree(MeshAsset? treeAsset, bool isAspen = false, MeshAsset? darkRootFallback = null)
    {
        if (treeAsset == null)
            return;

        Shader barkShader = GetSeamShader(SeamShaderDomain.TreeBark, doubleSided: false);
        // Duplicate only a tree_bark_seam.gdshader material; avoid binding chalk-white aspen_bark or deadwood_seam onto roots.
        ShaderMaterial? fallbackMat = (isAspen || darkRootFallback != null)
            ? FindFirstShaderMaterial(darkRootFallback, barkShader)
            : null;
        bool usingFallback = fallbackMat != null;
        ShaderMaterial? srcMat = fallbackMat ?? FindFirstShaderMaterial(treeAsset, barkShader);
        if (srcMat == null)
            return;

        var rootMat = (ShaderMaterial)srcMat.Duplicate();
        if (isAspen)
        {
            // pine_roots_a_diff averages ~0.020 linear; lift cleanly to ~0.06-0.07 linear dark earthy corky brown.
            rootMat.SetShaderParameter("u_albedo_color", usingFallback ? new Color(2.85f, 3.05f, 3.40f) : new Color(0.085f, 0.072f, 0.058f));
        }

        // Reset stem-only toggles so cloned bark never leaks aspen collar/bark or pine POM displacement onto roots.
        rootMat.SetShaderParameter("u_aspen_bark", 0.0f);
        rootMat.SetShaderParameter("u_branch_collar", 0.0f);
        rootMat.SetShaderParameter("u_has_disp", 0.0f);
        rootMat.SetShaderParameter("u_disp_tex", GetSolidTex1x1(ref _whiteTex1x1, Colors.White));
        rootMat.SetShaderParameter("u_specular", 0.06f);
        rootMat.SetShaderParameter("u_roughness", 0.92f);
        rootMat.SetShaderParameter("u_uv_scale", Vector2.One);
        rootMat.SetShaderParameter("u_uv_offset", Vector2.Zero);
        rootMat.SetShaderParameter("u_blend_height", 0.09f);
        rootMat.SetShaderParameter("u_root_plunge", 0.0f);
        rootMat.SetShaderParameter("u_height_above_base_plane", new Vector4(0f, 1f, 0f, 0.0f));
        rootMat.SetShaderParameter("u_mesh_up", Vector3.Up);
        rootMat.SetShaderParameter("u_is_root", 1.0f);
        rootMat.SetShaderParameter("u_collar_sink_m", 0.0f);
        RegisterGroundSeamMaterial(rootMat);
        treeAsset.RootBarkMaterial = rootMat;
    }

    private static void PopulatePbrMaterialUniforms(
        ShaderMaterial mat,
        StandardMaterial3D sm,
        ImageTexture whiteTex,
        ImageTexture flatNormTex,
        float? roughnessOverride = null,
        float? specularOverride = null,
        bool includeBacklight = true,
        float? alphaScissorOverride = null)
    {
        mat.SetShaderParameter("u_albedo_tex", sm.AlbedoTexture ?? (Texture2D)whiteTex);
        mat.SetShaderParameter("u_albedo_color", sm.AlbedoColor);
        mat.SetShaderParameter("u_uv_scale", new Vector2(sm.Uv1Scale.X, sm.Uv1Scale.Y));
        mat.SetShaderParameter("u_uv_offset", new Vector2(sm.Uv1Offset.X, sm.Uv1Offset.Y));

        Texture2D? normTex = sm.NormalEnabled ? sm.NormalTexture : null;
        bool hasNorm = normTex != null;
        mat.SetShaderParameter("u_normal_tex", normTex ?? (Texture2D)flatNormTex);
        mat.SetShaderParameter("u_has_normal", hasNorm ? 1.0f : 0.0f);
        mat.SetShaderParameter("u_normal_scale", sm.NormalScale);

        Texture2D? rghTex = sm.RoughnessTexture ?? sm.OrmTexture;
        bool hasRgh = rghTex != null;
        Vector4 rghMask = sm.RoughnessTexture != null
            ? TextureChannelMask(sm.RoughnessTextureChannel)
            : new Vector4(0f, 1f, 0f, 0f);
        mat.SetShaderParameter("u_roughness_tex", rghTex ?? (Texture2D)whiteTex);
        mat.SetShaderParameter("u_has_roughness", hasRgh ? 1.0f : 0.0f);
        mat.SetShaderParameter("u_roughness_mask", rghMask);
        mat.SetShaderParameter("u_roughness", roughnessOverride ?? sm.Roughness);
        mat.SetShaderParameter("u_metallic", sm.Metallic);
        mat.SetShaderParameter("u_specular", specularOverride ?? sm.MetallicSpecular);

        // Require AOEnabled && AOTexture != null before preferring AOTexture over OrmTexture.
        bool useExplicitAo = sm.AOEnabled && sm.AOTexture != null;
        Texture2D? aoTex = useExplicitAo ? sm.AOTexture : sm.OrmTexture;
        bool hasAo = aoTex != null;
        Vector4 aoMask = useExplicitAo
            ? TextureChannelMask(sm.AOTextureChannel)
            : new Vector4(1f, 0f, 0f, 0f);
        mat.SetShaderParameter("u_ao_tex", aoTex ?? (Texture2D)whiteTex);
        mat.SetShaderParameter("u_has_ao", hasAo ? 1.0f : 0.0f);
        mat.SetShaderParameter("u_ao_mask", aoMask);
        mat.SetShaderParameter("u_ao_light_affect", sm.AOLightAffect);

        if (alphaScissorOverride is float alphaScissor)
            mat.SetShaderParameter("u_alpha_scissor", alphaScissor);
        if (includeBacklight)
        {
            mat.SetShaderParameter("u_has_backlight", sm.BacklightEnabled ? 1.0f : 0.0f);
            mat.SetShaderParameter("u_backlight", new Vector3(sm.Backlight.R, sm.Backlight.G, sm.Backlight.B));
        }
    }

    private void InitSnowUniformDefaults(ShaderMaterial mat, bool includeSnowDensity = true, bool includeMelt = true)
    {
        Texture2D lutTex = _lastSnowLutTex ?? (Texture2D)GetSolidTex1x1(ref _blackTex1x1, Colors.Black);
        mat.SetShaderParameter("u_asl_datum_m", _propAslDatumM);
        mat.SetShaderParameter("u_snow_lut_tex", lutTex);
        mat.SetShaderParameter("u_snow_lut_min_elev_m", _lastSnowLutMinElevM);
        mat.SetShaderParameter("u_snow_lut_max_elev_m", _lastSnowLutMaxElevM);
        mat.SetShaderParameter("u_snow_lut_enabled", _lastSnowLutEnabled ? 1.0f : 0.0f);
        mat.SetShaderParameter("u_prop_snow_cover", float.IsNaN(_lastPropSnowCover) ? 0.0f : _lastPropSnowCover);
        if (includeMelt)
            mat.SetShaderParameter("u_prop_snow_melt", float.IsNaN(_lastPropSnowMelt) ? 0.5f : _lastPropSnowMelt);
        if (includeSnowDensity)
            mat.SetShaderParameter("u_snow_density", SnowDensityKgPerM3Float);
    }

    private void ApplySeasonalAspenLeafShader(MeshAsset? asset)
    {
        if (asset == null)
            return;
        ImageTexture whiteTex = GetSolidTex1x1(ref _whiteTex1x1, Colors.White);
        ImageTexture flatNormTex = GetSolidTex1x1(ref _flatNormalTex1x1, new Color(0.5f, 0.5f, 1.0f));
        Shader shader = GetAspenLeafShader();
        var remapped = new Dictionary<Material, ShaderMaterial>();

        foreach ((Mesh mesh, Transform3D _) in asset.Parts)
        {
            if (mesh == null)
                continue;
            int surfaceCount = mesh.GetSurfaceCount();
            for (int s = 0; s < surfaceCount; s++)
            {
                Material? rawMat = mesh.SurfaceGetMaterial(s);
                if (rawMat is ShaderMaterial existing && existing.Shader == shader)
                {
                    if (!_aspenLeafMaterials.Contains(existing))
                        _aspenLeafMaterials.Add(existing);
                    continue;
                }
                if (rawMat is not StandardMaterial3D sm)
                    continue;
                if (sm.Transparency == BaseMaterial3D.TransparencyEnum.Disabled)
                    continue;

                if (!remapped.TryGetValue(sm, out ShaderMaterial? mat))
                {
                    mat = new ShaderMaterial { Shader = shader };
                    PopulatePbrMaterialUniforms(mat, sm, whiteTex, flatNormTex, alphaScissorOverride: sm.AlphaScissorThreshold);
                    mat.SetShaderParameter("u_world_origin_xz", _lastWorldOriginXZ);
                    if (!float.IsNaN(_lastSeasonAspenLeaf))
                    {
                        mat.SetShaderParameter("u_aspen_leaf_frac", _lastSeasonAspenLeaf);
                        mat.SetShaderParameter("u_aspen_autumn_frac", _lastSeasonAspenAutumn);
                        mat.SetShaderParameter("u_aspen_spring_frac", _lastSeasonAspenSpring);
                    }
                    remapped[sm] = mat;
                    _aspenLeafMaterials.Add(mat);
                }
                mesh.SurfaceSetMaterial(s, mat);
            }
        }
    }

    private void ApplyDeciduousShrubShader(
        MeshAsset?[]? assets, float fadeStartMeters, float fadeEndMeters, HashSet<Material>? visited = null)
        => ApplySeasonalFoliageShader(
            assets,
            GetDeciduousShrubShader(),
            _deciduousShrubMaterials,
            fadeStartMeters,
            fadeEndMeters,
            includeAlphaScissor: true,
            includeWorldOrigin: true,
            seedSeasonalParams: mat =>
            {
                if (!float.IsNaN(_lastSeasonShrubLeaf))
                {
                    mat.SetShaderParameter("u_shrub_leaf_frac", _lastSeasonShrubLeaf);
                    mat.SetShaderParameter("u_shrub_autumn_frac", _lastSeasonShrubAutumn);
                    mat.SetShaderParameter("u_shrub_spring_frac", _lastSeasonShrubSpring);
                }
            },
            visited);

    private void ApplyGrassSeasonalShader(
        MeshAsset?[]? assets, float fadeStartMeters, float fadeEndMeters, HashSet<Material>? visited = null)
        => ApplySeasonalFoliageShader(
            assets,
            GetGrassSeasonalShader(),
            _grassSeasonalMaterials,
            fadeStartMeters,
            fadeEndMeters,
            includeAlphaScissor: false,
            includeWorldOrigin: false,
            seedSeasonalParams: mat =>
            {
                if (!float.IsNaN(_lastSeasonGrassCure))
                    mat.SetShaderParameter("u_grass_curing_frac", _lastSeasonGrassCure);
            },
            visited);

    private void ApplyWildflowerSeasonalShader(
        MeshAsset?[]? assets, float fadeStartMeters, float fadeEndMeters, HashSet<Material>? visited = null)
        => ApplySeasonalFoliageShader(
            assets,
            GetWildflowerSeasonalShader(),
            _wildflowerSeasonalMaterials,
            fadeStartMeters,
            fadeEndMeters,
            includeAlphaScissor: false,
            includeWorldOrigin: false,
            seedSeasonalParams: mat =>
            {
                if (!float.IsNaN(_lastSeasonWildflowerBloom))
                    mat.SetShaderParameter("u_wildflower_bloom_frac", _lastSeasonWildflowerBloom);
                if (!float.IsNaN(_lastSeasonGrassCure))
                    mat.SetShaderParameter("u_grass_curing_frac", _lastSeasonGrassCure);
            },
            visited);

    private void ApplySeasonalFoliageShader(
        MeshAsset?[]? assets,
        Shader shader,
        List<ShaderMaterial> registry,
        float fadeStartMeters,
        float fadeEndMeters,
        bool includeAlphaScissor,
        bool includeWorldOrigin,
        Action<ShaderMaterial> seedSeasonalParams,
        HashSet<Material>? visited)
    {
        if (assets == null)
            return;
        ImageTexture whiteTex = GetSolidTex1x1(ref _whiteTex1x1, Colors.White);
        ImageTexture flatNormTex = GetSolidTex1x1(ref _flatNormalTex1x1, new Color(0.5f, 0.5f, 1.0f));
        var remapped = new Dictionary<Material, ShaderMaterial>();

        foreach (MeshAsset? asset in assets)
        {
            if (asset == null)
                continue;
            foreach ((Mesh mesh, Transform3D _) in asset.Parts)
            {
                if (mesh == null)
                    continue;
                int surfaceCount = mesh.GetSurfaceCount();
                for (int s = 0; s < surfaceCount; s++)
                {
                    Material? rawMat = mesh.SurfaceGetMaterial(s);
                    if (rawMat is ShaderMaterial existing && existing.Shader == shader)
                    {
                        if (visited == null || visited.Add(existing))
                        {
                            existing.SetShaderParameter("u_fade_start", fadeStartMeters);
                            existing.SetShaderParameter("u_fade_end", fadeEndMeters);
                        }
                        if (!registry.Contains(existing))
                            registry.Add(existing);
                        continue;
                    }
                    if (rawMat is not StandardMaterial3D sm)
                        continue;

                    if (!remapped.TryGetValue(sm, out ShaderMaterial? mat))
                    {
                        mat = new ShaderMaterial { Shader = shader };
                        PopulatePbrMaterialUniforms(
                            mat,
                            sm,
                            whiteTex,
                            flatNormTex,
                            alphaScissorOverride: includeAlphaScissor ? sm.AlphaScissorThreshold : null);
                        mat.SetShaderParameter("u_fade_start", fadeStartMeters);
                        mat.SetShaderParameter("u_fade_end", fadeEndMeters);
                        if (includeWorldOrigin)
                            mat.SetShaderParameter("u_world_origin_xz", _lastWorldOriginXZ);
                        InitSnowUniformDefaults(mat);
                        seedSeasonalParams(mat);
                        remapped[sm] = mat;
                        visited?.Add(mat);
                        registry.Add(mat);
                    }
                    mesh.SurfaceSetMaterial(s, mat);
                }
            }
        }
    }

    private void ApplyFoliageDistanceFade(
        MeshAsset?[]? assets,
        float fadeStartMeters,
        float fadeEndMeters,
        HashSet<Material>? visited = null,
        bool isSeasonalHerb = false,
        bool isShrub = false)
    {
        if (assets == null)
            return;
        var remapped = new Dictionary<Material, ShaderMaterial>();
        foreach (MeshAsset? asset in assets)
            ApplyFoliageDistanceFade(asset, fadeStartMeters, fadeEndMeters, visited, isSeasonalHerb, isShrub, remapped);
    }

    private void ApplyFoliageDistanceFade(
        MeshAsset? asset,
        float fadeStartMeters,
        float fadeEndMeters,
        HashSet<Material>? visited = null,
        bool isSeasonalHerb = false,
        bool isShrub = false,
        Dictionary<Material, ShaderMaterial>? remapped = null)
    {
        if (asset == null)
            return;
        float crownHeightM = MathF.Max(0.25f, asset.NativeHeightM);
        ImageTexture whiteTex = GetSolidTex1x1(ref _whiteTex1x1, Colors.White);
        ImageTexture flatNormTex = GetSolidTex1x1(ref _flatNormalTex1x1, new Color(0.5f, 0.5f, 1.0f));
        Shader shader = GetFoliageFadeShader();
        remapped ??= new Dictionary<Material, ShaderMaterial>();

        foreach ((Mesh mesh, Transform3D _) in asset.Parts)
        {
            if (mesh == null)
                continue;
            int surfaceCount = mesh.GetSurfaceCount();
            for (int s = 0; s < surfaceCount; s++)
            {
                Material? rawMat = mesh.SurfaceGetMaterial(s);
                if (rawMat is ShaderMaterial existingSh && existingSh.Shader == shader)
                {
                    if (visited == null || visited.Add(existingSh))
                    {
                        existingSh.SetShaderParameter("u_fade_start", fadeStartMeters);
                        existingSh.SetShaderParameter("u_fade_end", fadeEndMeters);
                    }
                    existingSh.SetShaderParameter("u_crown_height_m", crownHeightM);
                    existingSh.SetShaderParameter("u_is_shrub", isShrub ? 1.0f : 0.0f);
                    // Wire seasonal-herb or conifer/shrub snow updates on pre-converted alpha surfaces only (never opaque u_alpha_scissor < 0 stems).
                    if (IsAlphaFoliageSurfaceMaterial(existingSh))
                    {
                        InitSnowUniformDefaults(existingSh);
                        if (isSeasonalHerb)
                        {
                            existingSh.SetShaderParameter("u_is_seasonal_herb", 1.0f);
                            if (!float.IsNaN(_lastSeasonGrassCure))
                                existingSh.SetShaderParameter("u_grass_curing_frac", _lastSeasonGrassCure);
                            _foliageFadeSnowMaterials.Remove(existingSh);
                            if (!_foliageFadeHerbMaterials.Contains(existingSh))
                                _foliageFadeHerbMaterials.Add(existingSh);
                        }
                        else if (!_foliageFadeHerbMaterials.Contains(existingSh)
                            && !_foliageFadeSnowMaterials.Contains(existingSh))
                        {
                            _foliageFadeSnowMaterials.Add(existingSh);
                        }
                    }
                    continue;
                }
                if (rawMat is not StandardMaterial3D sm)
                    continue;

                if (!remapped.TryGetValue(sm, out ShaderMaterial? mat))
                {
                    bool usesAlpha = sm.Transparency != BaseMaterial3D.TransparencyEnum.Disabled;
                    // Route both alpha cards and opaque stems through foliage_fade.gdshader;
                    // opaque stems pass u_alpha_scissor = -1.0f and stay excluded from alpha snow/herb registries.
                    mat = new ShaderMaterial { Shader = shader };
                    PopulatePbrMaterialUniforms(
                        mat,
                        sm,
                        whiteTex,
                        flatNormTex,
                        alphaScissorOverride: usesAlpha ? sm.AlphaScissorThreshold : -1.0f);
                    mat.SetShaderParameter("u_fade_start", fadeStartMeters);
                    mat.SetShaderParameter("u_fade_end", fadeEndMeters);
                    mat.SetShaderParameter("u_crown_height_m", crownHeightM);
                    mat.SetShaderParameter("u_is_shrub", isShrub ? 1.0f : 0.0f);
                    if (usesAlpha)
                    {
                        InitSnowUniformDefaults(mat);
                        if (isSeasonalHerb)
                        {
                            mat.SetShaderParameter("u_is_seasonal_herb", 1.0f);
                            if (!float.IsNaN(_lastSeasonGrassCure))
                                mat.SetShaderParameter("u_grass_curing_frac", _lastSeasonGrassCure);
                            _foliageFadeHerbMaterials.Add(mat);
                        }
                        else
                        {
                            _foliageFadeSnowMaterials.Add(mat);
                        }
                    }

                    remapped[sm] = mat;
                    visited?.Add(mat);
                }
                mesh.SurfaceSetMaterial(s, mat);
            }
        }
    }
}
