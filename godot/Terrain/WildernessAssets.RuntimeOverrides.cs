using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class WildernessAssets
{
    public static readonly string[] ShaderTargetNames =
    {
        "sky",
        "cloud_shadow",
        "terrain",
        "snow_deform",
        "snow_clods",
        "dynamic_water",
        "hydrology_water",
        "wet_river_rock",
        "rock_seam",
        "tree_bark_seam",
        "deadwood_seam",
        "deadwood_seam_double",
        "exposed_root",
        "far_rock_proxy",
        "foliage_fade",
        "conifer_near",
        "conifer_far",
        "deciduous_near",
        "deciduous_far",
        "pine_needle_spray",
        "aspen_leaf",
        "deciduous_shrub",
        "grass_seasonal",
        "wildflower_seasonal",
        "precipitation_3d",
        "spindrift_3d",
    };

    public static readonly string[] AssetSlotNames =
    {
        "boulder",
        "outcrop",
        "scree",
        "grass",
        "wildflower",
        "shrub",
        "riparian_shrub",
        "fast_shrub",
        "understory",
        "conifer",
        "aspen",
        "snag",
        "deadwood",
        "root",
        "exposed_root",
        "stump",
        "bark",
    };

    private Shader _skyCloudShader = null!;
    private ShaderMaterial _skyCloudMaterial = null!;
    private Shader _cloudShadowShader = null!;
    private ShaderMaterial _cloudShadowMaterial = null!;
    private ShaderMaterial _pineNeedleSprayMaterial = null!;
    private Shader _precipShader = null!;
    private Shader _spindriftShader = null!;
    private ShaderMaterial[] _precipMaterials = Array.Empty<ShaderMaterial>();
    private ShaderMaterial _spindriftMaterial = null!;
    private Func<string, Variant, int>? _dynamicWaterSetParam;

    public void RegisterSkyCloudShaders(
        Shader skyShader,
        ShaderMaterial skyMaterial,
        Shader shadowShader,
        ShaderMaterial shadowMaterial)
    {
        _skyCloudShader = skyShader;
        _skyCloudMaterial = skyMaterial;
        _cloudShadowShader = shadowShader;
        _cloudShadowMaterial = shadowMaterial;
    }

    public void RegisterPineNeedleSprayMaterial(ShaderMaterial mat)
    {
        _pineNeedleSprayMaterial = mat;
        if (mat != null && GodotObject.IsInstanceValid(mat))
            InitSnowUniformDefaults(mat, includeSnowDensity: false);
    }

    public void ClearPineNeedleSprayMaterialIfMatch(ShaderMaterial? mat)
    {
        if (mat != null && ReferenceEquals(_pineNeedleSprayMaterial, mat))
            _pineNeedleSprayMaterial = null!;
    }

    internal void RegisterDynamicWaterTarget(Shader shader, Func<string, Variant, int> setParam)
    {
        DynamicWaterShader = shader;
        _dynamicWaterSetParam = setParam;
    }

    internal void ClearDynamicWaterTargetIfMatch(Func<string, Variant, int> setParam)
    {
        if (Equals(_dynamicWaterSetParam, setParam))
            _dynamicWaterSetParam = null;
    }

    public void RegisterPrecipitationShaders(
        Shader precipShader,
        ShaderMaterial[] precipMaterials,
        Shader spindriftShader,
        ShaderMaterial spindriftMaterial)
    {
        _precipShader = precipShader;
        _precipMaterials = precipMaterials ?? Array.Empty<ShaderMaterial>();
        _spindriftShader = spindriftShader;
        _spindriftMaterial = spindriftMaterial;
    }

    internal Shader DynamicWaterShader { get; set; } = null!;

    internal bool IsAlphaFoliageSurfaceMaterial(Material? mat)
    {
        if (mat == null)
            return false;
        if (mat is StandardMaterial3D std)
            return std.Transparency != BaseMaterial3D.TransparencyEnum.Disabled;
        if (mat is ShaderMaterial sm && sm.Shader != null)
        {
            // Opaque stems routed through foliage_fade.gdshader set u_alpha_scissor < 0 and remain LOD-eligible.
            if (ReferenceEquals(sm.Shader, _foliageFadeShader)
                || string.Equals(sm.Shader.ResourcePath, "res://Shaders/foliage_fade.gdshader", StringComparison.Ordinal))
            {
                Variant scissorVar = sm.GetShaderParameter("u_alpha_scissor");
                if ((scissorVar.VariantType == Variant.Type.Float || scissorVar.VariantType == Variant.Type.Int)
                    && scissorVar.AsSingle() < 0.0f)
                {
                    return false;
                }
                return true;
            }
            return IsAlphaFoliageShader(sm.Shader);
        }
        return false;
    }

    internal bool IsAlphaFoliageShader(Shader? shader)
    {
        if (shader == null)
            return false;
        if (ReferenceEquals(shader, _foliageFadeShader)
            || ReferenceEquals(shader, _aspenLeafShader)
            || ReferenceEquals(shader, _deciduousShrubShader)
            || ReferenceEquals(shader, _grassSeasonalShader)
            || ReferenceEquals(shader, _wildflowerSeasonalShader))
        {
            return true;
        }
        if ((NearConiferImpostorMesh?.SurfaceGetMaterial(0) as ShaderMaterial)?.Shader is Shader cNear && ReferenceEquals(shader, cNear))
            return true;
        if ((ConiferImpostorMesh?.SurfaceGetMaterial(0) as ShaderMaterial)?.Shader is Shader cFar && ReferenceEquals(shader, cFar))
            return true;
        if ((NearDeciduousImpostorMesh?.SurfaceGetMaterial(0) as ShaderMaterial)?.Shader is Shader dNear && ReferenceEquals(shader, dNear))
            return true;
        if ((DeciduousImpostorMesh?.SurfaceGetMaterial(0) as ShaderMaterial)?.Shader is Shader dFar && ReferenceEquals(shader, dFar))
            return true;

        string path = shader.ResourcePath ?? "";
        return path is "res://Shaders/foliage_fade.gdshader"
            or "res://Shaders/aspen_leaf.gdshader"
            or "res://Shaders/deciduous_shrub.gdshader"
            or "res://Shaders/grass_seasonal.gdshader"
            or "res://Shaders/wildflower_seasonal.gdshader"
            or "res://Shaders/conifer_impostor_far.gdshader"
            or "res://Shaders/conifer_impostor_near.gdshader"
            or "res://Shaders/deciduous_impostor_far.gdshader"
            or "res://Shaders/deciduous_impostor_near.gdshader"
            or "res://Shaders/pine_needle_spray.gdshader";
    }

    public Shader? GetShaderByName(string name)
    {
        return (name ?? "").Trim().ToLowerInvariant() switch
        {
            "sky" or "clouds" => _skyCloudShader,
            "cloud_shadow" => _cloudShadowShader,
            "terrain" => TerrainMaterial?.Shader,
            "snow_deform" => GodotObject.IsInstanceValid(SnowDeformMaterial) ? SnowDeformMaterial.Shader : null,
            "snow_clods" => SnowClodsMaterial?.Shader,
            "dynamic_water" => DynamicWaterShader,
            "water" or "hydrology_water" or "lake" or "hydrology_stream" or "stream" => HydrologyWaterMaterial?.Shader,
            "wet_river_rock" => WetRiverRockMaterial?.Shader,
            "rock_seam" => _rockSeamShader,
            "tree_bark_seam" or "exposed_root" => _treeBarkSeamShader,
            "deadwood_seam" => _deadwoodSeamShader,
            "deadwood_seam_double" => _deadwoodSeamDoubleShader,
            "far_rock_proxy" => (FarBoulderProxyMesh?.SurfaceGetMaterial(0) as ShaderMaterial)?.Shader,
            "foliage_fade" => _foliageFadeShader,
            "conifer_near" => (NearConiferImpostorMesh?.SurfaceGetMaterial(0) as ShaderMaterial)?.Shader,
            "conifer_far" => (ConiferImpostorMesh?.SurfaceGetMaterial(0) as ShaderMaterial)?.Shader,
            "deciduous_near" => (NearDeciduousImpostorMesh?.SurfaceGetMaterial(0) as ShaderMaterial)?.Shader,
            "deciduous_far" => (DeciduousImpostorMesh?.SurfaceGetMaterial(0) as ShaderMaterial)?.Shader,
            "pine_needle_spray" => (_pineNeedleSprayMaterial != null && GodotObject.IsInstanceValid(_pineNeedleSprayMaterial))
                ? _pineNeedleSprayMaterial.Shader
                : GD.Load<Shader>("res://Shaders/pine_needle_spray.gdshader"),
            "aspen_leaf" => _aspenLeafShader,
            "deciduous_shrub" => _deciduousShrubShader,
            "grass_seasonal" => _grassSeasonalShader,
            "wildflower_seasonal" => _wildflowerSeasonalShader,
            "precipitation_3d" or "precipitation" or "precip" => _precipShader,
            "spindrift_3d" or "spindrift" => _spindriftShader,
            _ => null,
        };
    }

    public MeshAsset[] GetSlotAssets(string slot)
    {
        return (slot ?? "").Trim().ToLowerInvariant() switch
        {
            "boulder" => BoulderVariants,
            "outcrop" => GraniteOutcropVariants,
            "scree" => ScreeVariants,
            "grass" => GrassTuftVariants,
            "wildflower" => WildflowerVariants,
            "shrub" => ShrubVariants,
            "riparian_shrub" => RiparianShrubVariants,
            "fast_shrub" => FastShrubVariants,
            "understory" => UnderstoryVariants,
            "conifer" => ConiferTreeVariants,
            "aspen" or "deciduous" => DeciduousTreeVariants,
            "snag" => DeadSnag != null ? new[] { DeadSnag } : Array.Empty<MeshAsset>(),
            "deadwood" => DryBranchVariants,
            "root" => RootVariants,
            "stump" => StumpVariants,
            "bark" => BarkDebrisVariants,
            _ => Array.Empty<MeshAsset>(),
        };
    }

    public MeshAsset? LoadRuntimeAsset(string path, string slot)
    {
        string key = (slot ?? "").Trim().ToLowerInvariant();
        bool isFoliage = key is "grass" or "wildflower" or "shrub" or "riparian_shrub" or "fast_shrub" or "understory";
        bool isRock = key is "boulder" or "outcrop" or "scree";
        bool isScree = key == "scree";
        bool isDeadwood = key == "deadwood";
        bool isBark = key == "bark";
        bool isStump = key == "stump";
        bool isRoot = key == "root";
        bool isConifer = key == "conifer";
        bool isAspen = key is "aspen" or "deciduous";
        bool isSnag = key == "snag";
        bool isTree = isConifer || isAspen || isSnag;

        List<(Mesh Mesh, Transform3D ToRoot)> raw = ExtractGltfParts(
            path,
            new GltfImportOptions(
                AlphaScissor: isFoliage ? 0.42f : 0.35f,
                ForceAlphaScissor: isFoliage,
                GenerateLods: !isFoliage,
                PreserveCollars: isTree,
                NormalizeConiferStem: isConifer));
        if (raw.Count == 0)
            return null;
        if (isAspen)
            StampAspenLeafClusters(raw);

        MeshAsset asset = BakeRebasedAsset(raw);
        if (isRock)
        {
            ApplyGroundSeamBlend(asset, isScree ? 0.50f : 0.38f, isRock: true, isScree: isScree);
        }
        else if (isConifer)
        {
            ImageTexture pineColor = LoadPineMap("diff");
            ImageTexture pineNormal = LoadPineMap("nor_gl");
            ImageTexture pineOrm = LoadPineMap("arm");
            ImageTexture pineDisp = LoadPineDispMap();
            ConfigureConiferBarkAsset(asset, pineColor, pineNormal, pineOrm, pineDisp);
            ApplyFoliageDistanceFade(asset, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters);
            EnableConiferFit(asset);
        }
        else if (isAspen)
        {
            ApplyGroundSeamBlend(asset, 0.38f, rootPlungeMeters: asset.RootPlungeM);
            BindAspenBark(asset);
            BuildRootBarkMaterialFromTree(asset, isAspen: true, darkRootFallback: PineRoots ?? SingleRoot ?? ConiferTree);
            ApplySeasonalAspenLeafShader(asset);
        }
        else if (isSnag)
        {
            ClampMatteAsset(asset, minRoughness: 0.92f, maxSpecular: 0.06f, clearRoughnessMap: false);
            ApplyGroundSeamBlend(asset, 0.48f, rootPlungeMeters: asset.RootPlungeM, domainOverride: SeamShaderDomain.Deadwood);
            foreach ((Mesh snagMesh, Transform3D _) in asset.Parts)
            {
                if (snagMesh == null)
                    continue;
                for (int s = 0; s < snagMesh.GetSurfaceCount(); s++)
                {
                    if (snagMesh.SurfaceGetMaterial(s) is ShaderMaterial snagMat)
                        snagMat.SetShaderParameter("u_collar_sink_m", 0.32f);
                }
            }
            if (ConiferTree?.RootBarkMaterial is Material snagRootBark)
                asset.RootBarkMaterial = snagRootBark;
            else
                BuildRootBarkMaterialFromTree(asset, darkRootFallback: PineRoots ?? SingleRoot ?? ConiferTree);
        }
        else if (isStump)
        {
            ApplyGroundSeamBlend(asset, 0.38f);
        }
        else if (isBark)
        {
            ClampMatteAsset(asset, minRoughness: 0.96f, maxSpecular: 0.04f, clearRoughnessMap: true);
            ApplyGroundSeamBlend(asset, 0.12f, domainOverride: SeamShaderDomain.Deadwood);
        }
        else if (isDeadwood)
        {
            ApplyGroundSeamBlend(asset, 0.22f, isDeadwood: true, domainOverride: SeamShaderDomain.Deadwood);
        }
        else if (isRoot)
        {
            ApplyGroundSeamBlend(asset, 0.22f, isRoot: true);
        }
        else if (isFoliage)
        {
            if (key == "grass")
                ApplyGrassSeasonalShader(new[] { asset }, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters);
            else if (key == "wildflower")
                ApplyWildflowerSeasonalShader(new[] { asset }, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters);
            else if (key is "shrub" or "riparian_shrub")
                ApplyDeciduousShrubShader(new[] { asset }, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters);
            else
                ApplyFoliageDistanceFade(asset, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters, isSeasonalHerb: key == "understory", isShrub: key == "fast_shrub");
        }

        float snowDensity = SnowDensityKgPerM3Float;
        foreach ((Mesh mesh, Transform3D _) in asset.Parts)
        {
            if (mesh == null)
                continue;
            int sc = mesh.GetSurfaceCount();
            for (int s = 0; s < sc; s++)
            {
                if (mesh.SurfaceGetMaterial(s) is ShaderMaterial sm)
                    sm.SetShaderParameter("u_snow_density", snowDensity);
            }
        }
        if (asset.RootBarkMaterial is ShaderMaterial rbm)
            rbm.SetShaderParameter("u_snow_density", snowDensity);

        return asset;
    }

    public string SwapSlotAssets(string slot, string[] paths, int index)
    {
        string key = (slot ?? "").Trim().ToLowerInvariant();
        if (key == "exposed_root")
        {
            var loadedMeshes = new List<Mesh>(paths.Length);
            foreach (string p in paths)
            {
                Mesh? m = LoadGltfMesh(p);
                if (m != null)
                {
                    float plunge = MathF.Max(0.0f, -m.GetAabb().Position.Y);
                    ApplyGroundSeamBlend(m, 0.24f, isRock: false, rootPlungeMeters: plunge, isRoot: true);
                    loadedMeshes.Add(m);
                }
            }
            if (loadedMeshes.Count == 0)
                throw new InvalidOperationException("No valid meshes loaded for exposed_root.");
            if (index >= 0 && index < ExposedRootVariants.Length)
            {
                Mesh replaced = ExposedRootVariants[index];
                ExposedRootVariants[index] = loadedMeshes[0];
                if (!ReferenceEquals(replaced, loadedMeshes[0]) && GodotObject.IsInstanceValid(replaced))
                    replaced.Dispose();
                for (int i = 1; i < loadedMeshes.Count; i++)
                    loadedMeshes[i].Dispose();
                return $"Replaced exposed_root[{index}] with {paths[0]}";
            }
            foreach (Mesh oldMesh in ExposedRootVariants)
            {
                if (oldMesh != null && GodotObject.IsInstanceValid(oldMesh))
                    oldMesh.Dispose();
            }
            ExposedRootVariants = loadedMeshes.ToArray();
            return $"Replaced exposed_root ({loadedMeshes.Count} variant(s))";
        }

        var loaded = new List<MeshAsset>(paths.Length);
        foreach (string p in paths)
        {
            MeshAsset? a = LoadRuntimeAsset(p, key);
            if (a != null)
                loaded.Add(a);
        }
        if (loaded.Count == 0)
            throw new InvalidOperationException($"No valid meshes loaded for slot '{slot}'.");

        bool replacedSingleIndex = false;
        var removedAssets = new List<MeshAsset>();
        MeshAsset[] ReplaceArray(MeshAsset[] current)
        {
            if (index >= 0 && index < current.Length)
            {
                replacedSingleIndex = true;
                var copy = (MeshAsset[])current.Clone();
                removedAssets.Add(copy[index]);
                copy[index] = loaded[0];
                for (int i = 1; i < loaded.Count; i++)
                    DisposeMeshAssetImmediate(loaded[i]);
                return copy;
            }
            removedAssets.AddRange(current);
            return loaded.ToArray();
        }

        switch (key)
        {
            case "boulder":
                BoulderVariants = ReplaceArray(BoulderVariants);
                if (BoulderVariants.Length > 0)
                    Boulder01 = BoulderVariants[0];
                break;
            case "outcrop":
                GraniteOutcropVariants = ReplaceArray(GraniteOutcropVariants);
                break;
            case "scree":
                ScreeVariants = ReplaceArray(ScreeVariants);
                break;
            case "grass":
                GrassTuftVariants = ReplaceArray(GrassTuftVariants);
                break;
            case "wildflower":
                WildflowerVariants = ReplaceArray(WildflowerVariants);
                break;
            case "shrub":
                ShrubVariants = ReplaceArray(ShrubVariants);
                break;
            case "riparian_shrub":
                RiparianShrubVariants = ReplaceArray(RiparianShrubVariants);
                {
                    var combined = new List<MeshAsset>(FastShrubVariants.Length + RiparianShrubVariants.Length);
                    combined.AddRange(FastShrubVariants);
                    combined.AddRange(RiparianShrubVariants);
                    ShrubVariants = combined.ToArray();
                }
                break;
            case "fast_shrub":
                FastShrubVariants = ReplaceArray(FastShrubVariants);
                {
                    var combined = new List<MeshAsset>(FastShrubVariants.Length + RiparianShrubVariants.Length);
                    combined.AddRange(FastShrubVariants);
                    combined.AddRange(RiparianShrubVariants);
                    ShrubVariants = combined.ToArray();
                }
                break;
            case "understory":
                UnderstoryVariants = ReplaceArray(UnderstoryVariants);
                NettleVariants = UnderstoryVariants;
                break;
            case "conifer":
                ConiferTreeVariants = ReplaceArray(ConiferTreeVariants);
                removedAssets.AddRange(ConiferTreeLod2Variants);
                ConiferTreeLod2Variants = BuildDecimatedFoliageAssetArray(ConiferTreeVariants, keepFraction: 0.50f, expandScale: 1.28f);
                foreach (MeshAsset lod2 in ConiferTreeLod2Variants)
                    EnableConiferFit(lod2);
                ConiferTree = ConiferTreeVariants.Length > 1 ? ConiferTreeVariants[1] : ConiferTreeVariants[0];
                break;
            case "aspen":
            case "deciduous":
                DeciduousTreeVariants = ReplaceArray(DeciduousTreeVariants);
                removedAssets.AddRange(DeciduousTreeLod2Variants);
                DeciduousTreeLod2Variants = BuildDecimatedFoliageAssetArray(DeciduousTreeVariants, keepFraction: 0.52f, expandScale: 1.24f);
                foreach (MeshAsset lod2 in DeciduousTreeLod2Variants)
                    ApplySeasonalAspenLeafShader(lod2);
                DeciduousTree = DeciduousTreeVariants[0];
                break;
            case "snag":
                if (DeadSnag != null)
                    removedAssets.Add(DeadSnag);
                DeadSnag = loaded[0];
                for (int i = 1; i < loaded.Count; i++)
                    DisposeMeshAssetImmediate(loaded[i]);
                break;
            case "deadwood":
                DryBranchVariants = ReplaceArray(DryBranchVariants);
                DryBranches = DryBranchVariants.Length > 0 ? DryBranchVariants[0] : null;
                break;
            case "root":
                RootVariants = ReplaceArray(RootVariants);
                break;
            case "stump":
                StumpVariants = ReplaceArray(StumpVariants);
                if (StumpVariants.Length > 0)
                    TreeStump = StumpVariants[0];
                break;
            case "bark":
                BarkDebrisVariants = ReplaceArray(BarkDebrisVariants);
                break;
            default:
                foreach (MeshAsset asset in loaded)
                    DisposeMeshAssetImmediate(asset);
                throw new InvalidOperationException($"Unknown asset slot '{slot}'.");
        }

        // Dispose replaced meshes only when no longer referenced by any active slot.
        DisposeUnreferencedReplacedAssets(removedAssets);

        return replacedSingleIndex
            ? $"Replaced {key}[{index}] with {paths[0]}"
            : $"Replaced {key} with {loaded.Count} variant(s)";
    }

    private void DisposeUnreferencedReplacedAssets(List<MeshAsset> candidates)
    {
        if (candidates.Count == 0)
            return;

        var liveMeshes = new HashSet<Mesh>();
        void CollectAsset(MeshAsset? asset)
        {
            if (asset?.Parts == null)
                return;
            foreach ((Mesh mesh, Transform3D _) in asset.Parts)
            {
                if (mesh != null)
                    liveMeshes.Add(mesh);
            }
        }
        void CollectArray(MeshAsset[]? arr)
        {
            if (arr == null)
                return;
            foreach (MeshAsset a in arr)
                CollectAsset(a);
        }

        CollectAsset(ConiferTree);
        CollectArray(ConiferTreeVariants);
        CollectArray(ConiferTreeLod2Variants);
        CollectAsset(ConiferSapling);
        CollectAsset(DeciduousTree);
        CollectArray(DeciduousTreeVariants);
        CollectArray(DeciduousTreeLod2Variants);
        CollectAsset(DeadSnag);
        CollectAsset(FallenDeadSnag);
        CollectAsset(Boulder01);
        CollectAsset(DeadTreeTrunk);
        CollectAsset(TreeStump);
        CollectArray(StumpVariants);
        CollectAsset(DryBranches);
        CollectArray(DryBranchVariants);
        CollectAsset(PineRoots);
        CollectAsset(SingleRoot);
        CollectArray(RootVariants);
        CollectArray(Stone01Variants);
        CollectArray(BoulderVariants);
        CollectArray(GraniteOutcropVariants);
        CollectArray(ScreeVariants);
        CollectArray(FastShrubVariants);
        CollectArray(ShrubVariants);
        CollectArray(RiparianShrubVariants);
        CollectArray(NettleVariants);
        CollectArray(UnderstoryVariants);
        CollectArray(GrassTuftVariants);
        CollectArray(WildflowerVariants);
        CollectArray(BarkDebrisVariants);

        var disposed = new HashSet<Mesh>();
        foreach (MeshAsset oldAsset in candidates)
        {
            if (oldAsset?.Parts == null)
                continue;
            foreach ((Mesh mesh, Transform3D _) in oldAsset.Parts)
            {
                if (mesh != null && !liveMeshes.Contains(mesh) && GodotObject.IsInstanceValid(mesh) && disposed.Add(mesh))
                    mesh.Dispose();
            }
        }
    }

    public int SetShaderParam(string target, string param, Variant value)
    {
        string key = (target ?? "").Trim().ToLowerInvariant();
        if (key is "sky" or "clouds")
        {
            if (_skyCloudMaterial == null || !GodotObject.IsInstanceValid(_skyCloudMaterial))
                return 0;
            _skyCloudMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key == "cloud_shadow")
        {
            if (_cloudShadowMaterial == null || !GodotObject.IsInstanceValid(_cloudShadowMaterial))
                return 0;
            _cloudShadowMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key == "dynamic_water")
            return _dynamicWaterSetParam?.Invoke(param, value) ?? 0;
        if (key == "pine_needle_spray")
        {
            if (_pineNeedleSprayMaterial == null || !GodotObject.IsInstanceValid(_pineNeedleSprayMaterial))
                return 0;
            _pineNeedleSprayMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key == "terrain")
        {
            if (TerrainMaterial == null || !GodotObject.IsInstanceValid(TerrainMaterial))
                return 0;
            TerrainMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key == "snow_deform")
        {
            if (SnowDeformMaterial == null || !GodotObject.IsInstanceValid(SnowDeformMaterial))
                return 0;
            SnowDeformMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key == "snow_clods")
        {
            if (SnowClodsMaterial == null || !GodotObject.IsInstanceValid(SnowClodsMaterial))
                return 0;
            SnowClodsMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key is "water" or "hydrology_water" or "lake" or "hydrology_stream" or "stream")
        {
            if (HydrologyWaterMaterial == null || !GodotObject.IsInstanceValid(HydrologyWaterMaterial))
                return 0;
            HydrologyWaterMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key == "wet_river_rock")
        {
            if (WetRiverRockMaterial == null || !GodotObject.IsInstanceValid(WetRiverRockMaterial))
                return 0;
            WetRiverRockMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key is "precipitation_3d" or "precipitation" or "precip")
        {
            int precipUpdated = 0;
            foreach (ShaderMaterial pm in _precipMaterials)
            {
                if (pm != null && GodotObject.IsInstanceValid(pm))
                {
                    pm.SetShaderParameter(param, value);
                    precipUpdated++;
                }
            }
            return precipUpdated;
        }
        if (key is "spindrift_3d" or "spindrift")
        {
            if (_spindriftMaterial == null || !GodotObject.IsInstanceValid(_spindriftMaterial))
                return 0;
            _spindriftMaterial.SetShaderParameter(param, value);
            return 1;
        }

        int count = 0;
        var visited = new HashSet<Material>();
        void ApplyMaterial(Material? mat)
        {
            if (mat is ShaderMaterial sm && GodotObject.IsInstanceValid(sm) && visited.Add(sm))
            {
                sm.SetShaderParameter(param, value);
                count++;
            }
        }
        void ApplyMesh(Mesh? mesh)
        {
            if (mesh == null)
                return;
            int sc = mesh.GetSurfaceCount();
            for (int s = 0; s < sc; s++)
                ApplyMaterial(mesh.SurfaceGetMaterial(s));
        }
        void ApplyAsset(MeshAsset? asset)
        {
            if (asset == null)
                return;
            foreach ((Mesh mesh, Transform3D _) in asset.Parts)
                ApplyMesh(mesh);
            ApplyMaterial(asset.RootBarkMaterial);
            if (asset.BarkVariants != null)
            {
                foreach (MeshAsset variant in asset.BarkVariants.Values)
                    ApplyAsset(variant);
            }
        }
        void ApplyAssetByShader(MeshAsset? asset, Shader? shader)
        {
            if (asset == null || shader == null)
                return;
            foreach ((Mesh mesh, Transform3D _) in asset.Parts)
            {
                if (mesh == null)
                    continue;
                int sc = mesh.GetSurfaceCount();
                for (int s = 0; s < sc; s++)
                {
                    if (mesh.SurfaceGetMaterial(s) is ShaderMaterial sm && ReferenceEquals(sm.Shader, shader))
                        ApplyMaterial(sm);
                }
            }
        }
        void ApplyShaderMatch(List<ShaderMaterial> list, Shader? shader)
        {
            if (shader == null)
                return;
            for (int i = 0; i < list.Count; i++)
            {
                ShaderMaterial sm = list[i];
                if (sm != null && GodotObject.IsInstanceValid(sm) && ReferenceEquals(sm.Shader, shader))
                    ApplyMaterial(sm);
            }
        }

        switch (key)
        {
            case "exposed_root":
                foreach (Mesh m in ExposedRootVariants) ApplyMesh(m);
                return count;
            case "conifer_near":
                ApplyMesh(NearConiferImpostorMesh);
                return count;
            case "conifer_far":
                ApplyMesh(ConiferImpostorMesh);
                return count;
            case "deciduous_near":
                ApplyMesh(NearDeciduousImpostorMesh);
                return count;
            case "deciduous_far":
                ApplyMesh(DeciduousImpostorMesh);
                return count;
            case "far_rock_proxy":
                foreach (ShaderMaterial sm in _farRockProxyMaterials) ApplyMaterial(sm);
                return count;
            case "rock_seam":
                ApplyShaderMatch(_groundSeamMaterials, _rockSeamShader);
                return count;
            case "tree_bark_seam":
                ApplyShaderMatch(_groundSeamMaterials, _treeBarkSeamShader);
                return count;
            case "deadwood_seam":
                ApplyShaderMatch(_groundSeamMaterials, _deadwoodSeamShader);
                return count;
            case "deadwood_seam_double":
                ApplyShaderMatch(_groundSeamMaterials, _deadwoodSeamDoubleShader);
                return count;
            case "aspen_leaf":
                foreach (ShaderMaterial sm in _aspenLeafMaterials) ApplyMaterial(sm);
                return count;
            case "deciduous_shrub":
                foreach (ShaderMaterial sm in _deciduousShrubMaterials) ApplyMaterial(sm);
                return count;
            case "grass_seasonal":
                foreach (ShaderMaterial sm in _grassSeasonalMaterials) ApplyMaterial(sm);
                return count;
            case "wildflower_seasonal":
                foreach (ShaderMaterial sm in _wildflowerSeasonalMaterials) ApplyMaterial(sm);
                return count;
            case "foliage_fade":
                ApplyShaderMatch(_foliageFadeHerbMaterials, _foliageFadeShader);
                ApplyShaderMatch(_foliageFadeSnowMaterials, _foliageFadeShader);
                foreach (MeshAsset a in UnderstoryVariants) ApplyAssetByShader(a, _foliageFadeShader);
                foreach (MeshAsset a in FastShrubVariants) ApplyAssetByShader(a, _foliageFadeShader);
                foreach (MeshAsset a in ConiferTreeVariants) ApplyAssetByShader(a, _foliageFadeShader);
                foreach (MeshAsset a in ConiferTreeLod2Variants) ApplyAssetByShader(a, _foliageFadeShader);
                ApplyAssetByShader(ConiferSapling, _foliageFadeShader);
                return count;
            case "rock":
                foreach (MeshAsset a in BoulderVariants) ApplyAsset(a);
                foreach (MeshAsset a in GraniteOutcropVariants) ApplyAsset(a);
                foreach (MeshAsset a in ScreeVariants) ApplyAsset(a);
                return count;
            default:
                foreach (MeshAsset a in GetSlotAssets(key))
                    ApplyAsset(a);
                return count;
        }
    }

    public int ApplyMaterialOverrides(
        string slot,
        bool hasAlbedo, Color albedo,
        bool hasRough, float roughness,
        bool hasSpec, float specular,
        bool hasBacklight, Color backlight,
        bool hasAlphaScissor, float alphaScissor,
        Dictionary<string, Variant>? shaderParams)
    {
        int count = 0;
        var visited = new HashSet<Material>();

        void TouchMaterial(Material? mat)
        {
            if (mat == null || !visited.Add(mat))
                return;
            if (mat is StandardMaterial3D sm)
            {
                if (hasAlbedo) sm.AlbedoColor = albedo;
                if (hasRough) sm.Roughness = roughness;
                if (hasSpec) sm.MetallicSpecular = specular;
                if (hasBacklight)
                {
                    sm.BacklightEnabled = true;
                    sm.Backlight = backlight;
                }
                if (hasAlphaScissor) sm.AlphaScissorThreshold = alphaScissor;
                count++;
            }
            else if (mat is ShaderMaterial sh && GodotObject.IsInstanceValid(sh))
            {
                if (hasAlbedo) sh.SetShaderParameter("u_albedo_color", albedo);
                if (hasRough) sh.SetShaderParameter("u_roughness", roughness);
                if (hasSpec) sh.SetShaderParameter("u_specular", specular);
                if (sh.Shader == _foliageFadeShader || sh.Shader == _aspenLeafShader || sh.Shader == _deciduousShrubShader)
                {
                    if (hasBacklight)
                    {
                        sh.SetShaderParameter("u_has_backlight", 1.0f);
                        sh.SetShaderParameter("u_backlight", new Vector3(backlight.R, backlight.G, backlight.B));
                    }
                    if (hasAlphaScissor)
                        sh.SetShaderParameter("u_alpha_scissor", alphaScissor);
                }
                else if (sh.Shader == _grassSeasonalShader || sh.Shader == _wildflowerSeasonalShader)
                {
                    if (hasBacklight)
                    {
                        sh.SetShaderParameter("u_has_backlight", 1.0f);
                        sh.SetShaderParameter("u_backlight", new Vector3(backlight.R, backlight.G, backlight.B));
                    }
                }
                if (shaderParams != null)
                {
                    foreach (KeyValuePair<string, Variant> kv in shaderParams)
                        sh.SetShaderParameter(kv.Key, kv.Value);
                }
                count++;
            }
        }

        void TouchMesh(Mesh? mesh)
        {
            if (mesh == null)
                return;
            int sc = mesh.GetSurfaceCount();
            for (int s = 0; s < sc; s++)
                TouchMaterial(mesh.SurfaceGetMaterial(s));
        }

        void TouchAsset(MeshAsset? asset)
        {
            if (asset == null)
                return;
            foreach ((Mesh m, Transform3D _) in asset.Parts)
                TouchMesh(m);
            TouchMaterial(asset.RootBarkMaterial);
            if (asset.BarkVariants != null)
            {
                foreach (MeshAsset variant in asset.BarkVariants.Values)
                    TouchAsset(variant);
            }
        }

        string key = (slot ?? "").Trim().ToLowerInvariant();
        if (key == "exposed_root")
        {
            foreach (Mesh m in ExposedRootVariants)
                TouchMesh(m);
            return count;
        }
        if (key == "rock")
        {
            foreach (MeshAsset a in BoulderVariants) TouchAsset(a);
            foreach (MeshAsset a in GraniteOutcropVariants) TouchAsset(a);
            foreach (MeshAsset a in ScreeVariants) TouchAsset(a);
            return count;
        }
        foreach (MeshAsset asset in GetSlotAssets(key))
            TouchAsset(asset);
        return count;
    }
}
