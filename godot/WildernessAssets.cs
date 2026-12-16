using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>
/// Loads and prepares 3D wilderness assets at runtime: Poly Haven and CC-BY-4.0
/// glTF/GLB 3D models, HDRI skies, and the 10-layer PBR terrain ShaderMaterial.
/// </summary>
public sealed partial class WildernessAssets
{
    public sealed class MeshAsset
    {
        public List<(Mesh Mesh, Transform3D LocalTransform)> Parts = new();
        public float NativeHeightM = 1.0f;
        public float NativeSpanM = 1.0f;
        public float NativeMaxHorizRadiusM = 0.5f;
        public float NativeTrunkBaseRadiusM = 0.5f;
        public Vector2 NativeTrunkBaseOffsetXZ = Vector2.Zero;
        public Vector3 NativeSizeM = Vector3.One;
        public float RootPlungeM;
        public Material RootBarkMaterial = null!;
    }

    private static readonly string[] GroundSurfaceNames =
    {
        "grass", "dirt", "rock", "snow", "gravel", "road", "sand", "mud", "moss", "lichen_rock", "duff",
    };

    public ShaderMaterial TerrainMaterial { get; private set; } = null!;
    public ShaderMaterial SnowDeformMaterial { get; private set; } = null!;
    public ShaderMaterial SnowClodsMaterial { get; private set; } = null!;
    public void RegisterSnowDeformMaterial(ShaderMaterial mat)
    {
        SnowDeformMaterial = mat;
        mat.SetShaderParameter("albedo_arr", TerrainMaterial.GetShaderParameter("albedo_arr"));
        mat.SetShaderParameter("normal_arr", TerrainMaterial.GetShaderParameter("normal_arr"));
    }
    public void RegisterSnowClodsMaterial(ShaderMaterial mat) => SnowClodsMaterial = mat;
    public static Texture2DArray TerrainAlbedoArray { get; private set; } = null!;
    public static Texture2DArray TerrainNormalArray { get; private set; } = null!;
    public static Shader GroundSeamShaderBack => s_groundSeamShaderCullBack;
    public static Shader GroundSeamShaderDouble => s_groundSeamShaderCullDisabled;
    public static ArrayMesh ConiferImpostorMesh { get; private set; } = null!;
    public static ArrayMesh DeciduousImpostorMesh { get; private set; } = null!;
    public static ArrayMesh NearConiferImpostorMesh { get; private set; } = null!;
    public static ArrayMesh NearDeciduousImpostorMesh { get; private set; } = null!;
    public static ArrayMesh FarBoulderProxyMesh { get; private set; } = null!;
    public static ArrayMesh FarOutcropProxyMesh { get; private set; } = null!;
    public static ImageTexture WaterNormalMapA { get; private set; } = null!;
    public static ImageTexture WaterNormalMapB { get; private set; } = null!;
    public static ImageTexture WaterFoamCausticsMap { get; private set; } = null!;
    public static ShaderMaterial HydrologyWaterMaterial { get; private set; } = null!;
    public static ShaderMaterial WetRiverRockMaterial { get; private set; } = null!;
    public static Mesh[] ExposedRootVariants { get; private set; } = Array.Empty<Mesh>();
    public static readonly float[] ExposedRootLengthsM = new float[] { 2.613f, 2.013f, 2.392f, 2.812f };

    public MeshAsset ConiferTree { get; private set; } = null!;
    public MeshAsset[] ConiferTreeVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] ConiferTreeLod2Variants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset ConiferSapling { get; private set; } = null!;
    public MeshAsset DeciduousTree { get; private set; } = null!;
    public MeshAsset[] DeciduousTreeVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] DeciduousTreeLod2Variants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset DeadSnag { get; private set; } = null!;
    public MeshAsset FallenDeadSnag { get; private set; } = null!;

    public MeshAsset Boulder01 { get; private set; } = null!;
    public MeshAsset RockMoss01 { get; private set; } = null!;
    public MeshAsset DeadTreeTrunk { get; private set; } = null!;
    public MeshAsset DeadTreeTrunk02 { get; private set; } = null!;
    public MeshAsset TreeStump { get; private set; } = null!;
    public MeshAsset[] StumpVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset DryBranches { get; private set; } = null!;
    public MeshAsset[] DryBranchVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset PineRoots { get; private set; } = null!;
    public MeshAsset SingleRoot { get; private set; } = null!;
    public MeshAsset[] RootVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset ScreeRock { get; private set; } = null!;
    public MeshAsset Rock09 { get; private set; } = null!;
    public MeshAsset Stone01 { get; private set; } = null!;
    public MeshAsset[] Stone01Variants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] BoulderVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] GraniteOutcropVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] ScreeVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] FastShrubVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] ShrubVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] RiparianShrubVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] WeedVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] NettleVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] UnderstoryVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] GrassTuftVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] WildflowerVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] BarkDebrisVariants { get; private set; } = Array.Empty<MeshAsset>();
    public ImageTexture ClearSkyHdri { get; private set; } = null!;

    public static bool DisablePlayAssets { get; set; }
    public double LastLoadMs { get; private set; }
    public bool LoadedFromPlayAssets { get; private set; }

    public void LoadAll()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (!DisablePlayAssets && TryLoadFromPlayAssets(DefaultPlayAssetsDir))
        {
            EnsureFarImpostorUniforms();
            EnsureFarRockProxies();
            sw.Stop();
            LastLoadMs = sw.Elapsed.TotalMilliseconds;
            LoadedFromPlayAssets = true;
            GD.Print($"[WildernessAssets] LoadAll (play_assets) in {LastLoadMs:F0} ms");
            return;
        }

        LoadAllRaw();
        EnsureFarImpostorUniforms();
        EnsureFarRockProxies();
        sw.Stop();
        LastLoadMs = sw.Elapsed.TotalMilliseconds;
        LoadedFromPlayAssets = false;
        GD.Print($"[WildernessAssets] LoadAll (raw) in {LastLoadMs:F0} ms");
    }

    private void LoadAllRaw()
    {
        s_groundSeamMaterials.Clear();
        s_aspenLeafMaterials.Clear();
        s_deciduousShrubMaterials.Clear();
        s_grassSeasonalMaterials.Clear();
        s_wildflowerSeasonalMaterials.Clear();
        s_foliageFadeHerbMaterials.Clear();
        s_decidImpostorMaterials.Clear();
        s_treeImpostorMaterials.Clear();
        s_lastPropSnowCover = float.NaN;
        s_lastPropSnowMelt = float.NaN;
        s_lastSeasonAspenLeaf = float.NaN;
        TerrainMaterial = BuildTerrainMaterial();
        s_activeTerrainMaterial = TerrainMaterial;
        ClearSkyHdri = LoadHdriTexture("res://assets/hdri/clear_sky.hdr");
        var projected = LoadTreeImpostorTexture("res://assets/models/impostors/conifer_projection.png");
        var geometry = LoadTreeImpostorTexture("res://assets/models/impostors/conifer_geometry.png");
        var shadow = LoadTreeImpostorTexture("res://assets/models/impostors/conifer_shadow.png");
        var deciduous = LoadTreeImpostorTexture("res://assets/models/impostors/decid_impostor.png");
        ConiferImpostorMesh = BuildTreeImpostorMesh(projected, isFarRing: true, geometry);
        NearConiferImpostorMesh = BuildTreeImpostorMesh(projected, isFarRing: false, geometry, shadow);
        DeciduousImpostorMesh = BuildTreeImpostorMesh(deciduous, isFarRing: true);
        NearDeciduousImpostorMesh = BuildTreeImpostorMesh(deciduous, isFarRing: false);
        BuildWaterProceduralMaps();
        HydrologyWaterMaterial = BuildHydrologyWaterMaterial();

        ConiferTree = LoadPolyHavenTree("res://assets/models/colorado_conifer/conifer_1.glb", rootPlungeM: 0.0f)
            ?? throw new System.IO.FileNotFoundException("Missing required conifer asset: res://assets/models/colorado_conifer/conifer_1.glb");
        ConiferSapling = LoadPolyHavenTree("res://assets/models/ph_fir_sapling/fir_sapling.glb", rootPlungeM: 0.0f);
        if (ConiferSapling != null)
            ConiferSapling = BuildDecimatedFoliageAsset(ConiferSapling, NearFoliageKeepFraction, NearFoliageExpandScale);
        MeshAsset conifer0 = LoadPolyHavenTree("res://assets/models/colorado_conifer/conifer_0.glb", rootPlungeM: 0.0f)
            ?? throw new System.IO.FileNotFoundException("Missing required conifer asset: res://assets/models/colorado_conifer/conifer_0.glb");
        MeshAsset conifer2 = LoadPolyHavenTree("res://assets/models/colorado_conifer/conifer_2.glb", rootPlungeM: 0.0f)
            ?? throw new System.IO.FileNotFoundException("Missing required conifer asset: res://assets/models/colorado_conifer/conifer_2.glb");
        ConiferTreeVariants = new[] { conifer0, ConiferTree, conifer2 };

        DeciduousTree = LoadPolyHavenTree("res://assets/models/colorado_aspen/aspen_0.glb", rootPlungeM: 0.0f);
        DeciduousTreeVariants = BuildTreeVariants(
            DeciduousTree,
            ("res://assets/models/colorado_aspen/aspen_1.glb", 0.0f));

        MeshAsset snagShaft = LoadDeadSnag();
        FallenDeadSnag = BuildFallenDeadSnag(snagShaft);
        DeadSnag = LoadStandingSnag(snagShaft);

        Boulder01 = LoadGltfAsset("res://assets/models/boulder_01/boulder_01.gltf");
        RockMoss01 = LoadGltfAsset("res://assets/models/rock_moss_set_01/rock_moss_set_01.gltf", largestOnly: true);
        DeadTreeTrunk = LoadGltfAsset("res://assets/models/dead_tree_trunk/dead_tree_trunk.gltf");
        DeadTreeTrunk02 = LoadGltfAsset("res://assets/models/dead_tree_trunk_02/dead_tree_trunk_02.gltf");
        TreeStump = LoadGltfAsset("res://assets/models/tree_stump_01/tree_stump_01.gltf");
        MeshAsset stump02 = TryLoadFirstExistingGltfAsset(
            "res://assets/models/tree_stump_02/tree_stump_02_1k.gltf",
            "res://assets/models/tree_stump_02/tree_stump_02.gltf");
        StumpVariants = stump02 != null
            ? new[] { TreeStump, stump02 }
            : new[] { TreeStump };
        DryBranchVariants = LoadGltfVariants("res://assets/models/dry_branches_medium_01/dry_branches_medium_01.gltf");
        DryBranches = DryBranchVariants.Length > 0 ? DryBranchVariants[0] : null!;
        PineRoots = LoadGltfAsset("res://assets/models/pine_roots/pine_roots.gltf");
        SingleRoot = LoadGltfAsset("res://assets/models/single_root/single_root_1k.gltf");
        RootVariants = new[] { PineRoots, SingleRoot };
        ScreeRock = LoadGltfAsset("res://assets/models/rock_07/rock_07.gltf");
        Rock09 = TryLoadOptionalGltfAsset("res://assets/models/rock_09/rock_09_1k.gltf");
        Stone01Variants = System.IO.File.Exists(ProjectSettings.GlobalizePath("res://assets/models/stone_01/stone_01_1k.gltf"))
            ? LoadGltfVariants("res://assets/models/stone_01/stone_01_1k.gltf")
            : Array.Empty<MeshAsset>();
        Stone01 = Stone01Variants.Length > 0 ? Stone01Variants[0] : null!;

        // Exclude open-skirt RockMoss02 from BoulderVariants so hollow flat-bottom shells never poke out of slopes.
        var boulderList = new List<MeshAsset> { Boulder01, RockMoss01 };
        if (Rock09 != null)
            boulderList.Add(Rock09);
        BoulderVariants = boulderList.ToArray();

        var screeList = new List<MeshAsset> { ScreeRock };
        screeList.AddRange(Stone01Variants);
        if (Rock09 != null)
            screeList.Add(Rock09);
        ScreeVariants = screeList.ToArray();

        GraniteOutcropVariants = new[]
        {
            FitOutcropScan(RockMoss01, LoadGltfAsset("res://assets/models/granite_outcrops/outcrop_0.glb")),
            FitOutcropScan(Boulder01, LoadGltfAsset("res://assets/models/granite_outcrops/outcrop_1.glb")),
        };

        FastShrubVariants = LoadFoliageVariants(
            "res://assets/models/wild_rooibos_bush/wild_rooibos_bush_1k.gltf",
            alphaScissor: 0.42f,
            forceAlphaScissor: true,
            excludeNameSubstr: "wild_rooibos_bush_a");
        MeshAsset[] shrub02 = LoadFoliageVariants(
            "res://assets/models/shrub_02/shrub_02.gltf",
            alphaScissor: 0.42f,
            forceAlphaScissor: true);
        RiparianShrubVariants = shrub02;
        var shrubList = new List<MeshAsset>(FastShrubVariants.Length + shrub02.Length);
        shrubList.AddRange(FastShrubVariants);
        shrubList.AddRange(shrub02);
        ShrubVariants = shrubList.ToArray();

        UnderstoryVariants = LoadFoliageVariants(
            "res://assets/models/shrub_sorrel_01/shrub_sorrel_01_1k.gltf",
            alphaScissor: 0.42f,
            forceAlphaScissor: true);
        NettleVariants = UnderstoryVariants;
        WeedVariants = UnderstoryVariants;
        BarkDebrisVariants = LoadFlatGltfVariants(
            "res://assets/models/bark_debris_01/bark_debris_01.gltf");
        GrassTuftVariants = LoadGrassTuftVariants();
        WildflowerVariants = LoadWildflowerVariants();

        var harmonizedMats = new HashSet<Material>();
        // Desaturated weathered Rockies grey-brown deadwood tint (removes overly bright/green cast on dry branches).
        var deadwoodTint = new Color(0.86f, 0.82f, 0.76f);
        foreach (MeshAsset branch in DryBranchVariants)
            TintMeshAsset(branch, deadwoodTint, harmonizedMats);
        foreach (MeshAsset branch in DryBranchVariants)
            ClampMatteAsset(branch, minRoughness: 0.94f, maxSpecular: 0.06f, clearRoughnessMap: false);

        var foliageHarmonyTint = new Color(0.75f, 0.78f, 0.64f);
        var grassHarmonyTint = new Color(0.92f, 0.94f, 0.86f);
        HarmonizeFoliageMaterials(GrassTuftVariants, grassHarmonyTint, 0.90f, 0.05f, harmonizedMats, enableBacklight: true);
        HarmonizeFoliageMaterials(WildflowerVariants, new Color(0.96f, 0.96f, 0.94f), 0.86f, 0.06f, harmonizedMats, enableBacklight: true);
        HarmonizeFoliageMaterials(UnderstoryVariants, new Color(0.58f, 0.66f, 0.46f), 0.88f, 0.10f, harmonizedMats);
        HarmonizeFoliageMaterials(FastShrubVariants, foliageHarmonyTint, 0.88f, 0.10f, harmonizedMats);
        HarmonizeFoliageMaterials(shrub02, new Color(0.68f, 0.74f, 0.56f), 0.88f, 0.10f, harmonizedMats);

        // Ground cover visibility is owned by the Plants & Grass LOD slider (MultiMesh VisibilityRangeEnd with
        // its own end margin fade), so the per-material shader distance fade is pushed beyond any renderable range.
        const float groundCoverShaderFadeStartM = 1.0e6f;
        const float groundCoverShaderFadeEndM = 1.1e6f;
        var foliageFadeMats = new HashSet<Material>();
        ApplyGrassSeasonalShader(GrassTuftVariants, groundCoverShaderFadeStartM, groundCoverShaderFadeEndM, foliageFadeMats);
        ApplyWildflowerSeasonalShader(WildflowerVariants, groundCoverShaderFadeStartM, groundCoverShaderFadeEndM, foliageFadeMats);
        ApplyFoliageDistanceFade(UnderstoryVariants, groundCoverShaderFadeStartM, groundCoverShaderFadeEndM, foliageFadeMats, isSeasonalHerb: true);
        ApplyFoliageDistanceFade(FastShrubVariants, groundCoverShaderFadeStartM, groundCoverShaderFadeEndM, foliageFadeMats);
        ApplyDeciduousShrubShader(shrub02, groundCoverShaderFadeStartM, groundCoverShaderFadeEndM, foliageFadeMats);

        var duffSoil = new Color(0.14f, 0.13f, 0.09f);
        var rockSoil = new Color(0.16f, 0.15f, 0.13f);
        foreach (MeshAsset bark in BarkDebrisVariants)
        {
            ClampMatteAsset(bark, minRoughness: 0.96f, maxSpecular: 0.04f, clearRoughnessMap: true);
            ApplyGroundSeamBlend(bark, duffSoil, 0.12f);
        }
        foreach (MeshAsset root in RootVariants)
            ApplyGroundSeamBlend(root, duffSoil, 0.22f, isRoot: true);
        ImageTexture pineColor = LoadPineMap("diff");
        ImageTexture pineNormal = LoadPineMap("nor_gl");
        ImageTexture pineArm = LoadPineMap("arm");
        foreach (MeshAsset tree in ConiferTreeVariants)
        {
            ApplyGroundSeamBlend(tree, duffSoil, 0.38f, rootPlungeM: tree.RootPlungeM);
            // Surface 0 is the wrapped bole. Branches use a separate atlas projection.
            if (tree.Parts[0].Mesh.SurfaceGetMaterial(0) is ShaderMaterial bark)
            {
                bark.SetShaderParameter("u_conifer_bark", 1.0f);
                bark.SetShaderParameter("u_collar_sink_m", ConiferCollarSinkM);
                bark.SetShaderParameter("u_albedo_tex", pineColor);
                bark.SetShaderParameter("u_normal_tex", pineNormal);
                bark.SetShaderParameter("u_normal_scale", 1.0f);
                bark.SetShaderParameter("u_ao_tex", pineArm);
                bark.SetShaderParameter("u_has_ao", 1.0f);
                bark.SetShaderParameter("u_ao_mask", new Vector4(1, 0, 0, 0));
                bark.SetShaderParameter("u_roughness_tex", pineArm);
                bark.SetShaderParameter("u_has_roughness", 1.0f);
                bark.SetShaderParameter("u_roughness_mask", new Vector4(0, 1, 0, 0));
                bark.SetShaderParameter("u_roughness", 1.0f);
            }
            BuildRootBarkMaterialFromTree(tree, duffSoil);
        }
        ConiferTreeLod2Variants = BuildDecimatedFoliageAssetArray(ConiferTreeVariants, keepFraction: 0.50f, expandScale: 1.28f);
        ConiferTreeVariants = BuildDecimatedFoliageAssetArray(ConiferTreeVariants, NearFoliageKeepFraction, NearFoliageExpandScale);
        if (ConiferTree != null && ConiferTree.RootBarkMaterial == null)
        {
            ApplyGroundSeamBlend(ConiferTree, duffSoil, 0.38f, rootPlungeM: ConiferTree.RootPlungeM);
            BuildRootBarkMaterialFromTree(ConiferTree, duffSoil);
        }
        if (ConiferTree != null)
            ConiferTree = BuildDecimatedFoliageAsset(ConiferTree, NearFoliageKeepFraction, NearFoliageExpandScale);
        foreach (MeshAsset tree in DeciduousTreeVariants)
        {
            ApplyGroundSeamBlend(tree, duffSoil, 0.38f, rootPlungeM: tree.RootPlungeM);
            BuildRootBarkMaterialFromTree(tree, duffSoil, isAspen: true, darkRootFallback: PineRoots ?? SingleRoot ?? ConiferTree);
        }
        DeciduousTreeLod2Variants = BuildDecimatedFoliageAssetArray(DeciduousTreeVariants, keepFraction: 0.52f, expandScale: 1.24f);
        DeciduousTreeVariants = BuildDecimatedFoliageAssetArray(DeciduousTreeVariants, NearFoliageKeepFraction, NearFoliageExpandScale);
        if (DeciduousTree != null && DeciduousTree.RootBarkMaterial == null)
        {
            ApplyGroundSeamBlend(DeciduousTree, duffSoil, 0.38f, rootPlungeM: DeciduousTree.RootPlungeM);
            BuildRootBarkMaterialFromTree(DeciduousTree, duffSoil, isAspen: true, darkRootFallback: PineRoots ?? SingleRoot ?? ConiferTree);
        }
        ApplySeasonalAspenLeafShader(DeciduousTree);
        foreach (MeshAsset tree in DeciduousTreeVariants)
            ApplySeasonalAspenLeafShader(tree);
        foreach (MeshAsset tree in DeciduousTreeLod2Variants)
            ApplySeasonalAspenLeafShader(tree);
        ClampMatteAsset(DeadSnag, minRoughness: 0.92f, maxSpecular: 0.06f, clearRoughnessMap: false);
        ApplyGroundSeamBlend(DeadSnag, duffSoil, 0.48f, rootPlungeM: DeadSnag.RootPlungeM);
        // Bark persists on the sheltered root flare after the exposed stem loses it.
        // The stem's longitudinal wood UVs do not describe the curved root mesh.
        if (ConiferTree?.RootBarkMaterial is Material rootBark)
            DeadSnag.RootBarkMaterial = rootBark;
        else
            BuildRootBarkMaterialFromTree(DeadSnag, duffSoil);
        if (FallenDeadSnag != null)
        {
            ClampMatteAsset(FallenDeadSnag, minRoughness: 0.93f, maxSpecular: 0.05f, clearRoughnessMap: false);
            ApplyGroundSeamBlend(FallenDeadSnag, duffSoil, 0.28f, isDeadwood: true);
        }
        // The scan is already resident. Reuse its exposed wood on the snag's side
        // surface, leaving the separate broken end grain and stump materials alone.
        if (DeadTreeTrunk.Parts[0].Mesh.SurfaceGetMaterial(0) is StandardMaterial3D scan)
        {
            void WrapSnagGrain(MeshAsset asset)
            {
                if (asset != null && asset.Parts[0].Mesh.SurfaceGetMaterial(0) is ShaderMaterial wood)
                {
                    wood.SetShaderParameter("u_snag_grain", 1.0f);
                    wood.SetShaderParameter("u_albedo_tex", scan.AlbedoTexture);
                    wood.SetShaderParameter("u_normal_tex", scan.NormalTexture);
                    wood.SetShaderParameter("u_has_normal", 1.0f);
                    wood.SetShaderParameter("u_has_roughness", 0.0f);
                    wood.SetShaderParameter("u_has_ao", 0.0f);
                }
            }
            WrapSnagGrain(DeadSnag);
            WrapSnagGrain(FallenDeadSnag);
        }
        if (ConiferSapling != null)
        {
            ApplyGroundSeamBlend(ConiferSapling, duffSoil, 0.38f, rootPlungeM: ConiferSapling.RootPlungeM);
            BuildRootBarkMaterialFromTree(ConiferSapling, duffSoil);
        }

        // Convert the remaining needle cards only after card-preserving LOD generation.
        // Tree visibility stays with the tree batches, independent of the herb slider.
        ApplyFoliageDistanceFade(ConiferTreeVariants, groundCoverShaderFadeStartM, groundCoverShaderFadeEndM, foliageFadeMats);
        ApplyFoliageDistanceFade(ConiferTreeLod2Variants, groundCoverShaderFadeStartM, groundCoverShaderFadeEndM, foliageFadeMats);
        ApplyFoliageDistanceFade(ConiferTree, groundCoverShaderFadeStartM, groundCoverShaderFadeEndM, foliageFadeMats);
        ApplyFoliageDistanceFade(ConiferSapling, groundCoverShaderFadeStartM, groundCoverShaderFadeEndM, foliageFadeMats);
        foreach (MeshAsset[] tier in new[] { ConiferTreeVariants, ConiferTreeLod2Variants })
            foreach (MeshAsset tree in tier)
                foreach (var part in tree.Parts)
                    for (int surface = 0; surface < part.Mesh.GetSurfaceCount(); surface++)
                        if (part.Mesh.SurfaceGetMaterial(surface) is ShaderMaterial mat)
                            mat.SetShaderParameter("u_conifer_fit", true);

        foreach (MeshAsset stump in StumpVariants)
            ApplyGroundSeamBlend(stump, duffSoil, 0.38f);
        ApplyGroundSeamBlend(DeadTreeTrunk, duffSoil, 0.22f, isDeadwood: true);
        ApplyGroundSeamBlend(DeadTreeTrunk02, duffSoil, 0.22f, isDeadwood: true);
        foreach (MeshAsset branch in DryBranchVariants)
            ApplyGroundSeamBlend(branch, duffSoil, 0.22f, isDeadwood: true, isStick: true);

        ApplyGroundSeamBlend(Boulder01, rockSoil, 0.35f, isRock: true);
        ApplyGroundSeamBlend(RockMoss01, rockSoil, 0.35f, isRock: true);
        ApplyGroundSeamBlend(ScreeRock, rockSoil, 0.50f, isRock: true, isScree: true);
        if (Rock09 != null)
            ApplyGroundSeamBlend(Rock09, rockSoil, 0.50f, isRock: true, isScree: true);
        foreach (MeshAsset stone in Stone01Variants)
            ApplyGroundSeamBlend(stone, rockSoil, 0.50f, isRock: true, isScree: true);
        WetRiverRockMaterial = BuildWetRiverRockMaterial();

        var exposedRoots = new List<Mesh>(4);
        for (int i = 0; i < 4; i++)
        {
            Mesh rootMesh = LoadGltfMesh($"res://assets/models/exposed_roots/root_runner_{i}.glb");
            if (rootMesh != null)
            {
                float rootPlungeM = MathF.Max(0.0f, -rootMesh.GetAabb().Position.Y);
                ApplyGroundSeamBlend(rootMesh, duffSoil, 0.24f, isRock: false, rootPlungeM: rootPlungeM, isRoot: true);
                exposedRoots.Add(rootMesh);
            }
        }
        ExposedRootVariants = exposedRoots.ToArray();
    }

    // -------------------------------------------------------------------------
    // glTF loading & centering
    // -------------------------------------------------------------------------

    private static Mesh LoadGltfMesh(string resPath, float alphaScissor = 0.42f)
    {
        List<(Mesh Mesh, Transform3D ToRoot)> raw = ExtractGltfParts(resPath, alphaScissor);
        if (raw.Count == 0)
            return null!;
        return raw[0].Mesh;
    }

    private static ImageTexture LoadTreeImpostorTexture(string resPath)
    {
        Image image = LoadImageFile(resPath)
            ?? throw new System.IO.FileNotFoundException($"Missing required tree impostor texture: {resPath}");
        image.Convert(Image.Format.Rgba8);
        image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }

    private static ArrayMesh BuildTreeImpostorMesh(ImageTexture imageTexture, bool isFarRing, ImageTexture geometry = null,
        ImageTexture shadow = null)
    {
        bool isDeciduous = geometry == null;
        // All three crossed deciduous cards describe a single crown. Use its projected
        // radius for lighting, independently of which card wins the depth test.
        string crownVertex = @"
    vec3 axis = normalize(MODEL_MATRIX[1].xyz);
    vec3 look = MAIN_CAM_INV_VIEW_MATRIX[3].xyz - inst_world;
    vec3 side = cross(axis, look);
    side = dot(side, side) > 0.000001 ? normalize(side) : normalize(MODEL_MATRIX[0].xyz);
    vec3 facing = cross(side, axis);
    vec3 offset = v_world_pos - inst_world - MODEL_MATRIX[1].xyz * VERTEX.y;
    float across = dot(offset, side) / max(length(MODEL_MATRIX[0].xyz), 0.001);
    vec3 crown_normal = facing + axis * 0.36 + side * (across * 6.0);
    v_crown.xyz = (VIEW_MATRIX * vec4(crown_normal, 0.0)).xyz;
    v_crown.w = abs(dot(normalize(mat3(MODEL_MATRIX) * NORMAL), facing));";
        string snowUniforms = @"
varying vec4 v_crown;
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;
uniform float u_asl_datum_m = 2400.0;
uniform float u_asl_scale = 1.0;
uniform float u_asl_y_offset_m = 0.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;";
        string snowSampleFn = @"
float eval_impostor_snow_amt(float world_y) {
    if (u_snow_lut_enabled > 0.5) {
        float raw_asl = u_asl_datum_m + (world_y - u_asl_y_offset_m) * u_asl_scale;
        float elev_asl = (u_asl_scale > 1.5) ? clamp(raw_asl, u_asl_datum_m, u_asl_datum_m + 1400.0) : raw_asl;
        float band_t = clamp((elev_asl - u_snow_lut_min_elev_m) / max(u_snow_lut_max_elev_m - u_snow_lut_min_elev_m, 1.0), 0.0, 1.0);
        float elev_v = (0.5 + band_t * 7.0) / 8.0;
        float swe_flat = texture(u_snow_lut_tex, vec2(0.5 / 6.0, elev_v)).r;
        float swe_shade = texture(u_snow_lut_tex, vec2(5.5 / 6.0, elev_v)).r;
        float swe_m = mix(swe_flat, swe_shade, 0.50);
        return smoothstep(0.015, 0.12, swe_m);
    }
    return smoothstep(0.08, 0.72, u_prop_snow_cover);
}";
        // A 512px source has a 4â€“6px stem. A hard crown cutoff on filtered
        // trunk pixels leaves a floating silhouette. Reduce the cutoff only
        // below the crown and retain the original alpha holes in the foliage.
        string crownSample = @"
    vec4 tex = texture(u_albedo, UV, -0.85);
    float stem = smoothstep(0.62, 0.73, UV.y);
    float overlap = 1.0 - smoothstep(0.50, 0.87, v_crown.w);
    float coverage_cutoff = mix(0.42, 0.19, stem) + 0.29 * overlap;
    NORMAL = normalize(v_crown.xyz);";
        string code;
        if (!isDeciduous)
        {
            string farCull = isFarRing
                ? @"
    float fade_in = smoothstep(u_impostor_fade_in_m + v_fade_wobble, u_impostor_fade_in_m + 72.0 + v_fade_wobble, v_cam_dist);
    float fade_out = 1.0 - smoothstep(u_impostor_fade_out_m, u_impostor_fade_out_m + 140.0, v_cam_dist);
    float dither = fract(sin(dot(floor(FRAGCOORD.xy), vec2(12.9898, 78.233))) * 43758.5453);
    if (fade_in * fade_out <= dither) {
        discard;
    }"
                : "";
            string farVertExtra = isFarRing
                ? @"
    vec3 rel = inst_world - MAIN_CAM_INV_VIEW_MATRIX[3].xyz;
    v_cam_dist = length(rel);
    float ang = atan(rel.z, rel.x + 0.00001);
    v_fade_wobble = 28.0 * sin(ang * 5.0 + 1.1) + 18.0 * cos(ang * 9.0 - 0.7);"
                : "";
            string farVaryings = isFarRing
                ? "varying float v_cam_dist;\nvarying float v_fade_wobble;"
                : "";

            code = $@"
shader_type spatial;
render_mode cull_disabled, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

#include ""res://Shaders/rockies_lighting.gdshaderinc""

uniform sampler2D u_albedo : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D u_crown_geometry : filter_linear_mipmap, repeat_disable;
uniform sampler2D u_shadow_mask : filter_linear_mipmap, repeat_disable;
uniform float u_impostor_fade_in_m = 276.0;
uniform float u_impostor_fade_out_m = 1320.0;
{snowUniforms}

{farVaryings}
varying vec3 v_inst_color;
varying vec3 v_world_pos;
varying vec3 v_crown_side;
varying vec3 v_crown_up;
varying float v_stem_ratio;
varying float v_width_height;
varying float v_light_elevation;

{snowSampleFn}

void vertex() {{
    // The directional light and perspective camera select independent views.
    vec3 inst_world = MODEL_MATRIX[3].xyz;
    vec3 axis = normalize(MODEL_MATRIX[1].xyz);
    vec3 look = IN_SHADOW_PASS ? INV_VIEW_MATRIX[2].xyz : MAIN_CAM_INV_VIEW_MATRIX[3].xyz - inst_world;
    vec3 side = cross(axis, look);
    side = dot(side, side) > 0.000001 ? normalize(side) : normalize(MODEL_MATRIX[0].xyz);
    vec3 facing = cross(side, axis);
    vec2 local_dir = vec2(dot(facing, normalize(MODEL_MATRIX[0].xyz)),
                          dot(facing, normalize(MODEL_MATRIX[2].xyz)));
    float row = clamp(floor(COLOR.a * 4.0), 0.0, 3.0);
    float packed_ratio = fract(COLOR.a * 4.0);
    v_stem_ratio = packed_ratio / max(1.0 - packed_ratio, 0.00001);
    v_width_height = length(MODEL_MATRIX[0].xyz) / length(MODEL_MATRIX[1].xyz);
    // Atlas framing in source metres. The short, spreading sapling uses
    // twice the horizontal field. Collar and tip lie at tile rows 240 and 16.
    float span = (row > 2.5 ? 20.0 : 10.0) / 19.425;
    float offset = (UV.x - 0.5) * span;
    VERTEX = vec3(local_dir.y * offset, (0.9375 - UV.y) / 0.875, -local_dir.x * offset);
    v_light_elevation = 0.0;
    if (IN_SHADOW_PASS) {{
        // Transform the light ray into source coordinates. X and Z share
        // the crown scale. The projection plane passes through mid-height.
        float elevation = atan(dot(axis, look) * v_width_height, length(cross(axis, look)));
        vec3 up = vec3(-local_dir.x * sin(elevation), cos(elevation), -local_dir.y * sin(elevation));
        VERTEX.y = 0.5;
        VERTEX += up * ((0.5 - UV.y) * 22.2 / 19.425);
        v_light_elevation = clamp(elevation * (6.0 / PI), 0.0, 3.0);
    }}
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;{farVertExtra}
    float az = fract(atan(local_dir.x, local_dir.y) / (2.0 * PI)) * 8.0;
    v_crown = vec4(floor(az), mod(floor(az) + 1.0, 8.0), fract(az), row);
    v_crown_side = (VIEW_MATRIX * vec4(side, 0.0)).xyz;
    v_crown_up = (VIEW_MATRIX * vec4(axis, 0.0)).xyz;
    // Retain inter-tree tint variation about the scanned albedo.
    v_inst_color = COLOR.rgb / vec3(0.63, 0.69, 0.59);
}}

void fragment() {{{farCull}
    vec2 grid = vec2(0.125, 0.25);
    // Invert the projected stem fit. The crown edge stays in place.
    vec2 uv = UV;
    float r = abs(UV.x - 0.5) * 10.0;
    if (r < 3.561 && v_crown.w < 2.5) {{
        float joint = 0.90 * v_stem_ratio;
        float src = r < joint ? r / v_stem_ratio :
                    0.90 + (r - joint) * (3.561 - 0.90) / (3.561 - joint);
        uv.x = 0.5 + sign(UV.x - 0.5) * src * 0.1;
    }}
    vec2 uv0 = (uv + v_crown.xw) * grid;
    vec2 uv1 = (uv + v_crown.yw) * grid;
    vec4 a = texture(u_albedo, uv0, -0.65);
    vec4 b = texture(u_albedo, uv1, -0.65);
    float coverage = mix(a.a, b.a, v_crown.z);
    // Weight the two views by the fraction of visible material in each.
    float w = v_crown.z * b.a / max(coverage, 0.0001);
    vec3 geo = mix(texture(u_crown_geometry, uv0, -0.65).rgb,
                   texture(u_crown_geometry, uv1, -0.65).rgb, w);
    vec2 n = geo.rg * 2.0 - 1.0;
    vec3 crown_face = cross(v_crown_side, v_crown_up);
    float normal_scale = v_width_height * mix(v_stem_ratio, 1.0, geo.b);
    NORMAL = normalize(v_crown_side * n.x + v_crown_up * (n.y * normal_scale) +
                       crown_face * sqrt(max(0.001, 1.0 - dot(n, n))));
    float upward = dot(NORMAL, VIEW_MATRIX[1].xyz);
    // Ground SWE doesn't measure intercepted needle snow. Match the 3D
    // foliage and restrict this ground-based dust to the woody fraction.
    float snow_dust = eval_impostor_snow_amt(v_world_pos.y) * smoothstep(0.06, 0.82, upward)
                     * (0.35 * (1.0 - geo.b)) * mix(1.0, 0.45, clamp(u_prop_snow_melt, 0.0, 1.0));
    ALBEDO = mix(mix(a.rgb, b.rgb, w) * v_inst_color, vec3(0.76, 0.80, 0.86), snow_dust);
    // Sample partial crown coverage in the opaque depth pass. Keep a
    // continuous narrow stem and the sapling's own cutout across mips.
    float trunk_band = smoothstep(0.62, 0.71, UV.y);
    ALPHA = v_crown.w > 2.5
        ? step(mix(0.50, 0.24, trunk_band), coverage)
        : mix(coverage, step(0.24, coverage), trunk_band);
    if (IN_SHADOW_PASS) {{
        vec4 masks = mix(texture(u_shadow_mask, uv0), texture(u_shadow_mask, uv1), v_crown.z);
        int k = min(int(v_light_elevation), 2);
        ALPHA = mix(masks[k], masks[k + 1], v_light_elevation - float(k));
    }}
    ALPHA_HASH_SCALE = 1.0;
    ROUGHNESS = mix(0.92, 0.76, snow_dust);
    SPECULAR = mix(0.05, 0.14, snow_dust);
    BACKLIGHT = vec3(0.08, 0.11, 0.05) * geo.b;
    METALLIC = 0.0;
}}

void light() {{
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_world_pos,
        ROUGHNESS, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}}
";
        }
        else
        {
            string farUniformsAndVert = isFarRing
                ? @"
varying float v_cam_dist;
varying float v_fade_wobble;
varying vec3 v_inst_color;
varying vec2 v_tree_xz;
varying vec3 v_world_pos;

void vertex() {
    vec3 inst_world = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    vec3 rel = inst_world - MAIN_CAM_INV_VIEW_MATRIX[3].xyz;
    v_cam_dist = length(rel);
    float ang = atan(rel.z, rel.x + 0.00001);
    v_fade_wobble = 28.0 * sin(ang * 5.0 + 1.1) + 18.0 * cos(ang * 9.0 - 0.7);
    v_inst_color = pow(max(COLOR.rgb, vec3(0.0)), vec3(2.2));
    v_tree_xz = inst_world.xz + u_world_origin_xz;
    " + crownVertex + @"
}"
                : @"
varying vec3 v_inst_color;
varying vec2 v_tree_xz;
varying vec3 v_world_pos;

void vertex() {
    vec3 inst_world = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_inst_color = pow(max(COLOR.rgb, vec3(0.0)), vec3(2.2));
    v_tree_xz = inst_world.xz + u_world_origin_xz;
    " + crownVertex + @"
}";
            string farCull = isFarRing
                ? @"
    float fade_in = smoothstep(u_impostor_fade_in_m + v_fade_wobble, u_impostor_fade_in_m + 72.0 + v_fade_wobble, v_cam_dist);
    float fade_out = 1.0 - smoothstep(u_impostor_fade_out_m, u_impostor_fade_out_m + 140.0, v_cam_dist);
    float dither = fract(sin(dot(floor(FRAGCOORD.xy), vec2(12.9898, 78.233))) * 43758.5453);
    if (fade_in * fade_out <= dither) {
        discard;
    }"
                : "";

            code = $@"
shader_type spatial;
render_mode cull_disabled, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

#include ""res://Shaders/rockies_lighting.gdshaderinc""

uniform sampler2D u_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_disable;
uniform float u_impostor_fade_in_m = 276.0;
uniform float u_impostor_fade_out_m = 1320.0;
uniform vec2 u_world_origin_xz = vec2(0.0, 0.0);
uniform float u_aspen_leaf_frac = 1.0;
uniform float u_aspen_autumn_frac = 0.0;
uniform float u_aspen_spring_frac = 0.0;
{snowUniforms}

{farUniformsAndVert}

{snowSampleFn}

float hash21_imp(vec2 p) {{
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}}

float vnoise2_imp(vec2 p) {{
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash21_imp(i), hash21_imp(i + vec2(1.0, 0.0)), u.x),
               mix(hash21_imp(i + vec2(0.0, 1.0)), hash21_imp(i + vec2(1.0, 1.0)), u.x), u.y);
}}

void fragment() {{{farCull}
    {crownSample}
    if (tex.a < coverage_cutoff) {{
        discard;
    }}

    float leaf_sig = tex.g - max(tex.r * 1.02, tex.b * 1.08);
    float leaf_mask = smoothstep(0.012, 0.048, leaf_sig);

    float clone_n = vnoise2_imp(v_tree_xz * 0.036);
    float tree_n = hash21_imp(floor(v_tree_xz * 2.0));
    float tree_phase = (clone_n - 0.5) * 0.30 + (tree_n - 0.5) * 0.10;
    float edge_fade = smoothstep(0.0, 0.12, u_aspen_leaf_frac) * smoothstep(1.0, 0.88, u_aspen_leaf_frac);
    float eff_leaf = clamp(u_aspen_leaf_frac + tree_phase * edge_fade, 0.0, 1.0);

    if (leaf_mask > 0.35) {{
        if (u_aspen_leaf_frac <= 0.02) {{
            discard;
        }}
        float cl_n = vnoise2_imp(UV * 16.0 + vec2(tree_n * 31.0, clone_n * 47.0));
        if (cl_n > eff_leaf) {{
            discard;
        }}
    }}

    float crown_top = clamp(1.0 - UV.y, 0.0, 1.0);
    float crown_ao = mix(0.58, 1.0, crown_top);
    vec3 base_col = tex.rgb * v_inst_color * 0.50 * crown_ao;
    float lum = dot(base_col, vec3(0.299, 0.587, 0.114));
    float gold_offset = (clone_n - 0.5) * 0.34 + (tree_n - 0.5) * 0.10;
    float gold_t = clamp(
        u_aspen_autumn_frac + gold_offset * smoothstep(0.0, 0.18, u_aspen_autumn_frac) * smoothstep(1.0, 0.82, u_aspen_autumn_frac),
        0.0, 1.0);

    vec3 spring_leaf = base_col * vec3(0.86, 1.02, 0.50);
    vec3 chart_leaf = base_col * vec3(1.18, 1.08, 0.34);
    vec3 rockies_gold = vec3(lum * 1.65, lum * 1.14, lum * 0.12);
    vec3 warm_amber = vec3(lum * 1.80, lum * 0.92, lum * 0.08);

    vec3 leaf_col = mix(base_col, spring_leaf, u_aspen_spring_frac * 0.72);
    vec3 aut_col = mix(chart_leaf, mix(rockies_gold, warm_amber, smoothstep(0.55, 0.95, clone_n) * 0.65), smoothstep(0.20, 0.75, gold_t));
    leaf_col = mix(leaf_col, aut_col, smoothstep(0.05, 0.92, gold_t));

    vec3 trunk_col = base_col * mix(0.76, 0.66, 1.0 - eff_leaf);
    vec3 final_col = mix(trunk_col, leaf_col * 0.88, leaf_mask);
    float snow_amt = eval_impostor_snow_amt(v_world_pos.y);
    float snow_dust = snow_amt * (0.14 + 0.28 * crown_top) * mix(1.0, 0.35, clamp(u_prop_snow_melt, 0.0, 1.0));
    ALBEDO = mix(final_col, vec3(0.76, 0.80, 0.86), clamp(snow_dust, 0.0, 0.45));
    ALPHA = tex.a;
    ALPHA_SCISSOR_THRESHOLD = coverage_cutoff;
    ROUGHNESS = mix(0.92, 0.78, clamp(snow_dust, 0.0, 1.0));
    SPECULAR = mix(0.05, 0.12, clamp(snow_dust, 0.0, 1.0));
    METALLIC = 0.0;
}}

void light() {{
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_world_pos,
        ROUGHNESS, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}}
";
        }
        Shader shader = new Shader
        {
            Code = code
        };
        ShaderMaterial shaderMaterial = new ShaderMaterial
        {
            Shader = shader
        };
        shaderMaterial.SetShaderParameter("u_albedo", imageTexture);
        if (geometry != null)
            shaderMaterial.SetShaderParameter("u_crown_geometry", geometry);
        if (shadow != null)
            shaderMaterial.SetShaderParameter("u_shadow_mask", shadow);
        shaderMaterial.SetShaderParameter("u_prop_snow_cover", float.IsNaN(s_lastPropSnowCover) ? 0.0f : s_lastPropSnowCover);
        shaderMaterial.SetShaderParameter("u_prop_snow_melt", float.IsNaN(s_lastPropSnowMelt) ? 0.5f : s_lastPropSnowMelt);
        shaderMaterial.SetShaderParameter("u_asl_datum_m", s_propAslDatumM);
        shaderMaterial.SetShaderParameter("u_asl_scale", s_propAslScale);
        shaderMaterial.SetShaderParameter("u_asl_y_offset_m", s_propAslYOffsetM);
        shaderMaterial.SetShaderParameter("u_snow_lut_tex", GetSolidTex1x1(ref s_blackTex1x1, Colors.Black));
        shaderMaterial.SetShaderParameter("u_snow_lut_min_elev_m", 2400.0f);
        shaderMaterial.SetShaderParameter("u_snow_lut_max_elev_m", 4500.0f);
        shaderMaterial.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        s_treeImpostorMaterials.Add(shaderMaterial);
        if (isDeciduous)
            s_decidImpostorMaterials.Add(shaderMaterial);
        int planes = isDeciduous ? 3 : 1;
        Vector3[] array = new Vector3[planes * 4];
        Vector3[] array2 = new Vector3[planes * 4];
        Vector2[] array3 = new Vector2[planes * 4];
        int[] array4 = new int[planes * 6];
        float[] array5 = new float[3]
        {
            0f,
            (float)Math.PI / 3f,
            (float)Math.PI * 2f / 3f
        };
        for (int i = 0; i < planes; i++)
        {
            float num = MathF.Cos(array5[i]);
            float num2 = MathF.Sin(array5[i]);
            Vector3 vector = new Vector3(num, 0f, num2);
            Vector3 vector2 = new Vector3(0f - num2, 0f, num);
            int num3 = i * 4;
            array[num3] = vector * -0.5f + new Vector3(0f, -0.06f, 0f);
            array[num3 + 1] = vector * 0.5f + new Vector3(0f, -0.06f, 0f);
            array[num3 + 2] = vector * 0.5f + new Vector3(0f, 0.96f, 0f);
            array[num3 + 3] = vector * -0.5f + new Vector3(0f, 0.96f, 0f);
            array3[num3] = new Vector2(0f, 1f);
            array3[num3 + 1] = new Vector2(1f, 1f);
            array3[num3 + 2] = new Vector2(1f, 0f);
            array3[num3 + 3] = new Vector2(0f, 0f);
            for (int j = 0; j < 4; j++)
            {
                array2[num3 + j] = vector2;
            }
            int num4 = i * 6;
            array4[num4] = num3;
            array4[num4 + 1] = num3 + 3;
            array4[num4 + 2] = num3 + 2;
            array4[num4 + 3] = num3;
            array4[num4 + 4] = num3 + 2;
            array4[num4 + 5] = num3 + 1;
        }
        global::Godot.Collections.Array array6 = new global::Godot.Collections.Array();
        array6.Resize(13);
        array6[0] = array;
        array6[1] = array2;
        array6[4] = array3;
        array6[12] = array4;
        ArrayMesh arrayMesh = new ArrayMesh();
        arrayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, array6, null, null, (Mesh.ArrayFormat)0L);
        arrayMesh.SurfaceSetMaterial(0, shaderMaterial);
        if (!isDeciduous)
            arrayMesh.CustomAabb = new Aabb(new Vector3(-0.52f, -0.08f, -0.52f), new Vector3(1.04f, 1.16f, 1.04f));
        return arrayMesh;
    }


    private static void BuildWaterProceduralMaps()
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
            int ix = (int)fx;
            int iy = (int)fy;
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
            System.Threading.Tasks.Parallel.For(0, Size, y =>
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
                    rgb[p++] = (byte)Math.Clamp((int)((nx * 0.5f + 0.5f) * 255.0f + 0.5f), 0, 255);
                    rgb[p++] = (byte)Math.Clamp((int)((ny * 0.5f + 0.5f) * 255.0f + 0.5f), 0, 255);
                    rgb[p++] = (byte)Math.Clamp((int)((nz * 0.5f + 0.5f) * 255.0f + 0.5f), 0, 255);
                }
            });
            Image img = Image.CreateFromData(Size, Size, useMipmaps: false, Image.Format.Rgb8, rgb);
            img.GenerateMipmaps();
            return ImageTexture.CreateFromImage(img);
        }

        // 1. WaterNormalMapA: broad multi-scale periodic wave spectrum + tileable value chop
        float[] nA8 = MakeValueGrid(8, 0x9E3779B9u);
        float[] nA16 = MakeValueGrid(16, 0x85EBCA6Bu);
        float[] nA32 = MakeValueGrid(32, 0xC2B2AE35u);
        var hA = new float[Size * Size];
        System.Threading.Tasks.Parallel.For(0, Size, y =>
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
        System.Threading.Tasks.Parallel.For(0, Size, y =>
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

        // 3. WaterFoamCausticsMap (RGBA8):
        //    R = crisp high-contrast lacy cellular whitewater foam web
        //    G = fine micro-bubble foam breakup / spray sparkle
        //    A = organic medium-scale cloud breakup mask
        static float SmoothStep01(float e0, float e1, float v)
        {
            float t = Math.Clamp((v - e0) / (e1 - e0), 0.0f, 1.0f);
            return t * t * (3.0f - 2.0f * t);
        }

        float[] c4 = MakeValueGrid(4, 0x6C8E9CF5u);
        float[] c8 = MakeValueGrid(8, 0x1B873593u);
        float[] c16 = MakeValueGrid(16, 0xCC9E2D51u);
        float[] c32 = MakeValueGrid(32, 0x94D049BBu);
        float[] c64 = MakeValueGrid(64, 0xB5297A4Du);
        float[] c128 = MakeValueGrid(128, 0x68E31DA4u);
        float[] w16 = MakeValueGrid(16, 0x3C6EF372u);
        float[] w32 = MakeValueGrid(32, 0xBB67AE85u);

        var rgba = new byte[Size * Size * 4];
        System.Threading.Tasks.Parallel.For(0, Size, y =>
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

                // Domain-warped organic multi-octave turbulent froth (ZERO geometric Voronoi wireframes!)
                float warpX = (SamplePeriodicValue(w16, 16, fx16, fy16) - 0.5f) * 1.45f
                            + (SamplePeriodicValue(w32, 32, fx32 + 5.3f, fy32 + 1.9f) - 0.5f) * 0.65f;
                float warpY = (SamplePeriodicValue(w16, 16, fx16 + 7.1f, fy16 + 3.7f) - 0.5f) * 1.45f
                            + (SamplePeriodicValue(w32, 32, fx32 + 2.1f, fy32 + 8.4f) - 0.5f) * 0.65f;

                float f1 = SamplePeriodicValue(c16, 16, fx16 + warpX, fy16 + warpY);
                float f2 = SamplePeriodicValue(c32, 32, fx32 + warpX * 1.8f, fy32 + warpY * 1.8f);
                float f3 = SamplePeriodicValue(c64, 64, fx64 + warpX * 2.6f, fy64 + warpY * 2.6f);
                float f4 = SamplePeriodicValue(c128, 128, fx128 + warpX * 3.5f, fy128 + warpY * 3.5f);

                // R: billowy turbulent aerated foam clouds + organic eddy wisps (soft crests, zero polygon mesh)
                float billow = (1.0f - MathF.Abs(f1 * 2.0f - 1.0f)) * 0.42f
                             + (1.0f - MathF.Abs(f2 * 2.0f - 1.0f)) * 0.34f
                             + f3 * 0.24f;
                float frothCloud = SmoothStep01(0.26f, 0.84f, billow * (0.65f + 0.55f * cloud) + f4 * 0.18f - 0.08f);

                // G: fine aerated micro-bubble grain & spray mist
                float microBubbles = Math.Clamp(f3 * 0.48f + f4 * 0.52f + (f2 - 0.45f) * 0.25f, 0.0f, 1.0f);

                rgba[o++] = (byte)Math.Clamp((int)(frothCloud * 255.0f + 0.5f), 0, 255);
                rgba[o++] = (byte)Math.Clamp((int)(microBubbles * 255.0f + 0.5f), 0, 255);
                rgba[o++] = 0;
                rgba[o++] = (byte)Math.Clamp((int)(Math.Clamp(cloud, 0.0f, 1.0f) * 255.0f + 0.5f), 0, 255);
            }
        });
        Image foamImg = Image.CreateFromData(Size, Size, useMipmaps: false, Image.Format.Rgba8, rgba);
        foamImg.GenerateMipmaps();
        WaterFoamCausticsMap = ImageTexture.CreateFromImage(foamImg);
    }

    private static ShaderMaterial BuildHydrologyWaterMaterial()
    {
        var shader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, ambient_light_disabled, specular_disabled, fog_disabled;

#include ""res://Shaders/rockies_lighting.gdshaderinc""

uniform sampler2D depth_tex : hint_depth_texture, repeat_disable, filter_nearest;
uniform sampler2D screen_tex : hint_screen_texture, filter_linear_mipmap, repeat_disable;
uniform sampler2D u_water_normal_a : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_water_normal_b : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_foam_caustics : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_dyn_mask_tex : filter_linear, repeat_disable;

uniform vec2 u_world_origin_mod_xz = vec2(0.0, 0.0);
uniform vec2 u_dyn_mask_origin_xz = vec2(0.0, 0.0);
uniform float u_dyn_mask_span_m = 512.0;
uniform float u_normal_scale = 0.24;
uniform float u_refract_strength = 0.036;
varying vec3 v_direct_radiance;
uniform float u_ssr_strength = 0.64;
uniform vec3 u_sun_dir = vec3(0.452, 0.723, 0.522);
uniform vec3 u_sun_color = vec3(1.15, 1.08, 0.96);
uniform vec3 u_sky_zenith = vec3(0.16, 0.36, 0.68);
uniform vec3 u_sky_horizon = vec3(0.55, 0.70, 0.84);
uniform vec3 u_fog_color = vec3(0.52, 0.66, 0.82);
uniform float u_fog_density = 0.00028;
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;
uniform float u_asl_datum_m = 2400.0;
uniform float u_asl_scale = 1.0;
uniform float u_asl_y_offset_m = 0.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;

varying vec3 v_world_pos;
varying vec4 v_water_data;
varying vec2 v_vel_xz;
varying vec3 v_world_nrm;

float hash21_w(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float vnoise2_w(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(hash21_w(i), hash21_w(i + vec2(1.0, 0.0)), u.x),
        mix(hash21_w(i + vec2(0.0, 1.0)), hash21_w(i + vec2(1.0, 1.0)), u.x),
        u.y);
}

#include ""res://Shaders/water_optics.gdshaderinc""

void vertex() {
    vec3 wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    float depth_m = max(CUSTOM0.r, 0.0);
    float speed_mps = max(CUSTOM0.g, 0.0);
    float edge_a = clamp(CUSTOM0.a, 0.0, 1.0);

    // Gentle wind-swell heave strictly on calm open lakes (zero heave on flowing rivers so near/far stage matches 1:1).
    float calm_w = smoothstep(0.32, 0.06, speed_mps);
    float open_w = smoothstep(0.18, 0.85, depth_m) * edge_a * calm_w;
    float heave = (sin(wpos.x * 0.82 + wpos.z * 0.56 + u_water_motion.w * 1.65)
                 + cos(wpos.x * -0.64 + wpos.z * 1.08 - u_water_motion.w * 1.95))
                 * 0.012 * open_w;
    VERTEX.y += heave;

    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_water_data = CUSTOM0;
    v_vel_xz = UV2;
    v_world_nrm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
    vec2 wp = v_world_pos.xz + u_world_origin_mod_xz;
    // Softly feather DynamicWaterRenderer3D -> HydrologyWater transition (no hard 16 m straight bar seam).
    float dyn_keep = 1.0;
    vec2 dyn_uv = (v_world_pos.xz - u_dyn_mask_origin_xz) / max(u_dyn_mask_span_m, 1.0);
    if (dyn_uv.x > 0.0 && dyn_uv.x < 1.0 && dyn_uv.y > 0.0 && dyn_uv.y < 1.0) {
        float dyn_mask = texture(u_dyn_mask_tex, dyn_uv).r;
        float seam_jitter = (vnoise2_w(wp * 0.35) - 0.5) * 0.14;
        dyn_keep = 1.0 - smoothstep(0.44, 0.88, dyn_mask + seam_jitter);
        if (dyn_keep < 0.01) {
            discard;
        }
    }

    float frag_depth = max(v_water_data.r, 0.0);
    float speed_mps = max(v_water_data.g, 0.0);
    float froude = max(v_water_data.b, 0.0);
    float frag_edge = clamp(v_water_data.a, 0.0, 1.0);
    vec2 vel = v_vel_xz;

    float edge_n = vnoise2_w(wp * 2.8) * 0.65 + vnoise2_w(wp * 7.5) * 0.35 - 0.5;
    float edge_jitter = edge_n * 0.008;
    float depth_fade = smoothstep(0.004, 0.045, frag_depth + edge_jitter);
    float shore_alpha = depth_fade * smoothstep(0.04, 0.45, frag_edge);
    if (shore_alpha < 0.005) {
        discard;
    }

    float depth_m = frag_depth;
    vec3 geom_world_nrm = normalize(v_world_nrm);
    float cam_d = length(v_world_pos - CAMERA_POSITION_WORLD);
    float dist_fade = mix(1.0, 0.42, smoothstep(32.0, 160.0, cam_d));

    vec2 na;
    vec2 nb;
    vec4 fc;
    vec4 fc_fine;
    water_advection(wp, vel, na, nb, fc, fc_fine);

    float rapid_gain = 1.0 + clamp(froude * 0.55, 0.0, 1.35);
    vec2 wave_nrm_xy = (na * 0.62 + nb * 0.46) * rapid_gain;
    float nrm_strength = u_normal_scale * mix(0.65, 1.35, clamp(froude / 1.35, 0.0, 1.0)) * dist_fade;
    vec3 nrm_perturb = vec3(wave_nrm_xy.x, 0.0, wave_nrm_xy.y) * nrm_strength;
    vec3 world_nrm = normalize(geom_world_nrm + nrm_perturb);
    world_nrm.y = max(world_nrm.y, 0.28);
    world_nrm = normalize(world_nrm);
    vec3 view_nrm = normalize((VIEW_MATRIX * vec4(world_nrm, 0.0)).xyz);

    vec3 base_segment = water_scene_position(SCREEN_UV, INV_PROJECTION_MATRIX) - VERTEX;
    float base_thickness = base_segment.z < 0.0 ? length(base_segment) : 0.0;

    float lace_web = clamp(fc.r * 0.62 + fc_fine.r * 0.38, 0.0, 1.0);
    float micro_bubbles = clamp(fc.g * 0.52 + fc_fine.g * 0.48, 0.0, 1.0);
    float cloud_breakup = fc.a;
    float froth_pat = lace_web * 0.52 + micro_bubbles * 0.20 + cloud_breakup * 0.38;

    float riffle_foam = smoothstep(0.68, 1.20, froude) * smoothstep(0.42, 0.90, froth_pat) * 0.34;
    float rapid_foam = smoothstep(0.92, 1.50, froude) * smoothstep(0.36, 0.84, froth_pat + 0.06 * lace_web) * 0.72;
    float foam_raw = max(riffle_foam, rapid_foam);
    float foam_depth_gate = smoothstep(0.065, 0.16, frag_depth) * smoothstep(0.36, 0.82, frag_edge);
    float foam_mask = clamp(foam_raw * foam_depth_gate, 0.0, 0.66);
    float aeration_mask = clamp(
        smoothstep(0.58, 1.25, froude) * (0.45 + 0.55 * cloud_breakup) * 0.55 * foam_depth_gate,
        0.0, 0.80);

    vec2 refracted_uv;
    vec3 bed_segment;
    water_transmission_path(SCREEN_UV, VERTEX, view_nrm,
        (VIEW_MATRIX * vec4(geom_world_nrm, 0.0)).xyz,
        base_segment, PROJECTION_MATRIX, INV_PROJECTION_MATRIX, refracted_uv, bed_segment);
    float optical_depth = length(bed_segment);
    float silt_t = clamp(speed_mps * 0.16 + clamp(froude - 0.45, 0.0, 1.0) * 0.16, 0.0, 0.45);
    vec3 screen_col = textureLod(screen_tex, refracted_uv, clamp(optical_depth * 0.28 + silt_t * 1.1, 0.0, 2.0)).rgb;

    vec3 view_dir_w = normalize(v_world_pos - CAMERA_POSITION_WORLD);
    vec3 sun_dir = normalize(u_sun_dir);
    float cloud_sh = sample_rockies_cloud_shadow(v_world_pos);
    float sun_vis = smoothstep(-0.02, 0.08, sun_dir.y) * cloud_sh;

    // Beer-Lambert optical absorption, alpine teal scatter & subsurface aeration.
    float fog_f = clamp(1.0 - exp(-cam_d * u_fog_density), 0.0, 1.0);
    vec3 extinction = mix(vec3(0.62, 0.24, 0.18), vec3(0.75, 0.42, 0.34), silt_t);
    vec3 transmittance = exp(-optical_depth * extinction);
    float day_scatter = clamp(0.18 + 0.82 * max(sun_dir.y, 0.0) * 1.35, 0.14, 1.0);
    vec3 water_scatter = mix(vec3(0.014, 0.048, 0.058), vec3(0.026, 0.062, 0.066), silt_t) * day_scatter;
    vec3 aerated_subsurface = vec3(0.14, 0.34, 0.38) * day_scatter;
    water_scatter = mix(water_scatter, aerated_subsurface, aeration_mask * 0.75);
    float bubble_mix = aeration_mask * 0.42;
    vec3 volume = mix(water_scatter * (1.0 - transmittance), aerated_subsurface, bubble_mix);
    float immersed_height = 0.0;
    if (view_dir_w.y < 0.0 && bed_segment.z < 0.0 && textureLod(depth_tex, refracted_uv, 0.0).r > 0.0) {
        immersed_height = -(INV_VIEW_MATRIX * vec4(bed_segment, 0.0)).y;
    }
    vec3 ice_background;
    vec3 refracted_col = water_transmitted_radiance(screen_col, transmittance * (1.0 - bubble_mix),
        volume, fog_f, extinction, immersed_height, ice_background);

    float ndv = clamp(dot(world_nrm, -view_dir_w), 0.0, 1.0);
    float fresnel = water_fresnel(ndv);

    // Lightweight SSR reflection march for calm lakes and rivers.
    vec3 ssr_col = vec3(0.0);
    float ssr_hit = 0.0;
    float ssr_weight = u_ssr_strength * (1.0 - smoothstep(0.36, 0.95, froude)) * (1.0 - foam_mask);
    if (ssr_weight > 0.04 && fresnel > 0.04 && cam_d < 420.0) {
        vec3 v_dir = normalize(VERTEX);
        vec3 v_refl = reflect(v_dir, view_nrm);
        if (v_refl.z < -0.02) {
            float march_t = 0.45;
            float prev_t = 0.0;
            for (int step_i = 0; step_i < 14; step_i++) {
                vec3 p_view = VERTEX + v_refl * march_t;
                if (p_view.z > -0.15) break;
                vec4 p_clip = PROJECTION_MATRIX * vec4(p_view, 1.0);
                if (p_clip.w <= 0.05) break;
                vec2 p_uv = (p_clip.xy / p_clip.w) * 0.5 + 0.5;
                if (p_uv.x < 0.005 || p_uv.x > 0.995 || p_uv.y < 0.005 || p_uv.y > 0.995) break;
                float s_dist = sample_scene_dist(p_uv, INV_PROJECTION_MATRIX);
                float r_dist = -p_view.z;
                float dz = r_dist - s_dist;
                float step_span = march_t - prev_t;
                if (dz > 0.03 && dz < min(max(0.65, step_span * 1.25), 5.0)) {
                    float lo = prev_t;
                    float hi = march_t;
                    vec2 hit_uv = p_uv;
                    for (int ref_i = 0; ref_i < 2; ref_i++) {
                        float mid = 0.5 * (lo + hi);
                        vec3 mv = VERTEX + v_refl * mid;
                        vec4 mc = PROJECTION_MATRIX * vec4(mv, 1.0);
                        vec2 muv = clamp((mc.xy / max(mc.w, 1e-5)) * 0.5 + 0.5, vec2(0.002), vec2(0.998));
                        float mdz = (-mv.z) - sample_scene_dist(muv, INV_PROJECTION_MATRIX);
                        if (mdz > 0.0) { hi = mid; hit_uv = muv; } else { lo = mid; }
                    }
                    float edge_fade = smoothstep(0.005, 0.08, hit_uv.x) * (1.0 - smoothstep(0.92, 0.995, hit_uv.x))
                                    * smoothstep(0.005, 0.08, hit_uv.y) * (1.0 - smoothstep(0.92, 0.995, hit_uv.y));
                    float dist_atten = 1.0 - smoothstep(140.0, 420.0, cam_d);
                    ssr_col = textureLod(screen_tex, hit_uv, clamp(froude * 1.6, 0.0, 1.5)).rgb;
                    ssr_hit = edge_fade * dist_atten * ssr_weight;
                    break;
                }
                prev_t = march_t;
                march_t += 0.55 + march_t * 0.38;
            }
        }
    }

    vec3 refl_w = reflect(view_dir_w, world_nrm);
    vec3 sky_refl = mix(u_sky_horizon, u_sky_zenith, pow(max(refl_w.y, 0.0), 0.55));
    sky_refl *= mix(0.68, 1.0, smoothstep(-0.22, 0.06, refl_w.y));
    vec3 refl_col = mix(mix(sky_refl, ssr_col, clamp(ssr_hit, 0.0, 1.0)), u_fog_color, fog_f);
    vec3 water_col = mix(refracted_col, refl_col, fresnel);

    // Analytical GGX sun specular sparkle (identical to dynamic_water.gdshader).
    float ndl = max(dot(world_nrm, sun_dir), 0.0);
    vec3 half_raw = sun_dir - view_dir_w;
    float half_len2 = dot(half_raw, half_raw);
    vec3 half_w = half_len2 > 1e-6 ? (half_raw * inversesqrt(half_len2)) : world_nrm;
    float ndh = max(dot(world_nrm, half_w), 0.0);
    float rough = mix(0.055, 0.16, clamp(froude / 1.35, 0.0, 1.0));
    float a = rough * rough;
    float a2 = a * a;
    float ggx_denom = ndh * ndh * (a2 - 1.0) + 1.0;
    float ggx_d = a2 / max(3.14159265 * ggx_denom * ggx_denom, 1e-5);
    float vdh = max(dot(-view_dir_w, half_w), 0.0);
    float spec_f = water_fresnel(vdh);
    float k_g = (rough + 1.0) * (rough + 1.0) * 0.125;
    float g_v = ndv / max(ndv * (1.0 - k_g) + k_g, 1e-4);
    float g_l = ndl / max(ndl * (1.0 - k_g) + k_g, 1e-4);
    float ggx_spec = (ggx_d * spec_f * g_v * g_l) / max(4.0 * ndv * ndl, 1e-4);
    vec3 reflected_sun = u_sun_color * min(ggx_spec * ndl, 5.0) * sun_vis * (1.0 - foam_mask * 0.85) * (1.0 - fog_f);

    // Subdued natural creek froth streaks shaded with sun + sky + fog (zero stark white marble dots).
    vec3 aerated_tint = vec3(0.44, 0.62, 0.66);
    vec3 whitewater_col = vec3(0.84, 0.88, 0.90);
    vec3 foam_col = mix(aerated_tint, whitewater_col, smoothstep(0.18, 0.56, foam_mask));
    vec3 foam_lit = mix(foam_col * u_sky_horizon * 0.48, u_fog_color, fog_f);
    vec3 foam_sun = foam_col * u_sun_color * (0.28 + 0.72 * ndl) * sun_vis * (1.0 - fog_f);
    v_direct_radiance = mix(reflected_sun, foam_sun, foam_mask);

    vec3 final_col = mix(water_col, foam_lit, foam_mask);
    float thick_alpha = smoothstep(0.0, max(1e-6, fwidth(base_thickness)), base_thickness);
    float final_alpha = clamp(shore_alpha * thick_alpha * dyn_keep, 0.0, 1.0);

    // Matching winter river/lake ice sheen beyond the 16 m DynamicWater boundary so frozen streams never cut off abruptly.
    float hydro_snow_amt = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float raw_asl = u_asl_datum_m + (v_world_pos.y - u_asl_y_offset_m) * u_asl_scale;
        float elev_asl = (u_asl_scale > 1.5) ? clamp(raw_asl, u_asl_datum_m, u_asl_datum_m + 1400.0) : raw_asl;
        float band_t = clamp((elev_asl - u_snow_lut_min_elev_m) / max(u_snow_lut_max_elev_m - u_snow_lut_min_elev_m, 1.0), 0.0, 1.0);
        float elev_v = (0.5 + band_t * 7.0) / 8.0;
        float swe_flat = textureLod(u_snow_lut_tex, vec2(0.5 / 6.0, elev_v), 0.0).r;
        float swe_shade = textureLod(u_snow_lut_tex, vec2(5.5 / 6.0, elev_v), 0.0).r;
        hydro_snow_amt = smoothstep(0.025, 0.16, mix(swe_flat, swe_shade, 0.50));
    } else {
        hydro_snow_amt = smoothstep(0.18, 0.72, u_prop_snow_cover);
    }
    float freeze_env = hydro_snow_amt * (1.0 - clamp(u_prop_snow_melt, 0.0, 1.0) * 0.45)
        * smoothstep(1.45, 0.25, speed_mps) * mix(0.55, 1.0, 1.0 - smoothstep(0.05, 0.40, frag_depth));
    if (freeze_env > 0.02) {
        float ice_scallop = (vnoise2_w(wp * 2.2) * 0.55 + vnoise2_w(wp * 5.8) * 0.30 + vnoise2_w(wp * 13.5) * 0.15 - 0.5) * 0.24;
        float ice_eff = clamp(freeze_env + ice_scallop * freeze_env, 0.0, 1.0);
        float ice_glaze = smoothstep(0.14, 0.42, ice_eff);
        float ice_frost = smoothstep(0.42, 0.82, ice_eff);
        if (ice_glaze > 0.002) {
            float cryst = vnoise2_w(wp * 18.0 + vec2(4.1, 9.3)) * 0.55 + vnoise2_w(wp * 44.0 + vec2(11.7, 2.5)) * 0.45;
            float crack_n1 = 1.0 - abs(vnoise2_w(wp * 3.1 + vec2(vnoise2_w(wp * 1.4) * 0.8)) * 2.0 - 1.0);
            float ice_cracks = smoothstep(0.86, 0.98, crack_n1);
            float bubble_n = vnoise2_w(wp * 4.6) * 0.55 + vnoise2_w(wp * 11.2) * 0.45;
            float bank_frost = (1.0 - smoothstep(0.05, 0.32, frag_depth)) * smoothstep(0.32, 0.78, bubble_n);
            float edge_dark_pool = (1.0 - smoothstep(0.18, 0.62, frag_edge)) * (1.0 - ice_frost * 0.55);
            vec3 dark_pool_col = mix(ice_background, vec3(0.05, 0.09, 0.13), 0.45);
            vec3 window_ice = mix(vec3(0.09, 0.15, 0.21), vec3(0.36, 0.46, 0.55), ice_cracks * 0.52);
            vec3 frost_ice = mix(vec3(0.62, 0.72, 0.82), vec3(0.90, 0.94, 0.98), clamp(bubble_n * 0.55 + bank_frost * 0.40 + ice_cracks * 0.20, 0.0, 1.0))
                           * (0.86 + 0.28 * cryst);
            vec3 ice_alb = mix(window_ice, frost_ice, ice_frost);
            ice_alb = mix(ice_alb, dark_pool_col, edge_dark_pool * 0.48);
            vec3 ice_nrm = normalize(geom_world_nrm + vec3((cryst - 0.5) * 0.12, 0.0, (bubble_n - 0.5) * 0.12));
            float ndv_i = clamp(dot(ice_nrm, -view_dir_w), 0.0, 1.0);
            float ndl_i = max(dot(ice_nrm, sun_dir), 0.0);
            float fresnel_i = 0.025 + 0.975 * pow(1.0 - ndv_i, 5.0);
            vec3 refl_i = mix(u_sky_horizon, u_sky_zenith, pow(max(reflect(view_dir_w, ice_nrm).y, 0.0), 0.55));
            refl_i = mix(refl_i, u_fog_color, fog_f);
            vec3 ice_light = (u_sky_horizon * 0.38 + u_sky_zenith * 0.16) * (0.88 + 0.24 * cryst);
            vec3 ice_shaded = mix(ice_alb * ice_light, refl_i, fresnel_i * mix(0.62, 0.26, ice_frost));
            ice_shaded = mix(ice_shaded, u_fog_color, fog_f);
            float ice_blend = mix(ice_glaze * 0.38, 0.92, ice_frost);
            vec3 ice_sun = ice_alb * u_sun_color * (0.24 + 0.76 * ndl_i) * sun_vis * 0.65
                * (0.88 + 0.24 * cryst) * (1.0 - fresnel_i * mix(0.62, 0.26, ice_frost));
            v_direct_radiance = mix(v_direct_radiance, ice_sun * (1.0 - fog_f), ice_blend);
            final_col = mix(final_col, ice_shaded, ice_blend);
            final_alpha = max(final_alpha, clamp(ice_blend * shore_alpha * thick_alpha * dyn_keep, 0.0, 1.0));
        }
    }

    // The opaque buffer already carries terrain and log shadows. Only
    // direct light at the water interface needs the surface shadow test.
    EMISSION = final_col;
    ALBEDO = vec3(1.0);
    SPECULAR = 0.0;
    ALPHA = final_alpha;
}

void light() {
    if (LIGHT_IS_DIRECTIONAL) {
        DIFFUSE_LIGHT += v_direct_radiance * ATTENUATION;
    }
}
",
        };
        var mat = new ShaderMaterial
        {
            Shader = shader
        };
        mat.SetShaderParameter("u_water_normal_a", WaterNormalMapA);
        mat.SetShaderParameter("u_water_normal_b", WaterNormalMapB);
        mat.SetShaderParameter("u_foam_caustics", WaterFoamCausticsMap);
        mat.SetShaderParameter("u_normal_scale", 0.24f);
        mat.SetShaderParameter("u_refract_strength", 0.036f);
        mat.SetShaderParameter("u_ssr_strength", 0.64f);
        mat.SetShaderParameter("u_sun_dir", new Vector3(0.45f, 0.72f, 0.52f).Normalized());
        mat.SetShaderParameter("u_sun_color", new Vector3(1.15f, 1.08f, 0.96f));
        mat.SetShaderParameter("u_sky_zenith", new Vector3(0.16f, 0.36f, 0.68f));
        mat.SetShaderParameter("u_sky_horizon", new Vector3(0.55f, 0.70f, 0.84f));
        mat.SetShaderParameter("u_fog_color", new Vector3(0.52f, 0.66f, 0.82f));
        mat.SetShaderParameter("u_fog_density", 0.00028f);

        Image blackImg = Image.CreateEmpty(1, 1, false, Image.Format.R8);
        blackImg.Fill(Colors.Black);
        mat.SetShaderParameter("u_world_origin_mod_xz", Vector2.Zero);
        mat.SetShaderParameter("u_dyn_mask_tex", ImageTexture.CreateFromImage(blackImg));
        mat.SetShaderParameter("u_dyn_mask_origin_xz", Vector2.Zero);
        mat.SetShaderParameter("u_dyn_mask_span_m", 512.0f);
        mat.SetShaderParameter("u_prop_snow_cover", 0.0f);
        mat.SetShaderParameter("u_prop_snow_melt", 0.5f);
        mat.SetShaderParameter("u_asl_datum_m", s_propAslDatumM);
        mat.SetShaderParameter("u_asl_scale", s_propAslScale);
        mat.SetShaderParameter("u_asl_y_offset_m", s_propAslYOffsetM);
        mat.SetShaderParameter("u_snow_lut_tex", GetSolidTex1x1(ref s_blackTex1x1, Colors.Black));
        mat.SetShaderParameter("u_snow_lut_min_elev_m", 2400.0f);
        mat.SetShaderParameter("u_snow_lut_max_elev_m", 4500.0f);
        mat.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        return mat;
    }

    private ShaderMaterial BuildWetRiverRockMaterial()
    {
        ShaderMaterial srcMat = null!;
        MeshAsset[] sources = GraniteOutcropVariants.Length > 0 ? GraniteOutcropVariants : BoulderVariants;
        foreach (MeshAsset asset in sources)
        {
            if (asset == null) continue;
            foreach ((Mesh mesh, Transform3D _) in asset.Parts)
            {
                int sc = mesh.GetSurfaceCount();
                for (int s = 0; s < sc; s++)
                {
                    if (mesh.SurfaceGetMaterial(s) is ShaderMaterial sm)
                    {
                        srcMat = sm;
                        break;
                    }
                }
                if (srcMat != null) break;
            }
            if (srcMat != null) break;
        }
        if (srcMat == null)
            return null!;

        Image whiteImg = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
        whiteImg.Fill(Colors.White);
        ImageTexture whiteTex = ImageTexture.CreateFromImage(whiteImg);

        var wetMat = (ShaderMaterial)srcMat.Duplicate();
        wetMat.SetShaderParameter("u_rebase_row1", new Vector4(0f, 1f, 0f, 0f));
        wetMat.SetShaderParameter("u_mesh_up", new Vector3(0f, 1f, 0f));
        wetMat.SetShaderParameter("u_root_plunge", 0.0f);
        wetMat.SetShaderParameter("u_albedo_tex", whiteTex);
        wetMat.SetShaderParameter("u_albedo_color", new Color(0.34f, 0.33f, 0.31f));
        wetMat.SetShaderParameter("u_uv_scale", Vector2.One);
        wetMat.SetShaderParameter("u_uv_offset", Vector2.Zero);
        wetMat.SetShaderParameter("u_is_rock", 1.0f);
        wetMat.SetShaderParameter("u_is_scree", 0.0f);
        wetMat.SetShaderParameter("u_rock_harm", 1.0f);
        wetMat.SetShaderParameter("u_has_normal", 0.0f);
        wetMat.SetShaderParameter("u_has_roughness", 0.0f);
        wetMat.SetShaderParameter("u_has_ao", 0.0f);
        wetMat.SetShaderParameter("u_blend_height", 0.14f);
        wetMat.SetShaderParameter("u_roughness", 0.44f);
        wetMat.SetShaderParameter("u_specular", 0.32f);
        wetMat.SetShaderParameter("u_wet_rock", 1.0f);
        RegisterGroundSeamMaterial(wetMat);
        return wetMat;
    }


    private static MeshAsset TryLoadOptionalGltfAsset(string resPath, bool largestOnly = false, bool generateLods = true)
    {
        string path = ProjectSettings.GlobalizePath(resPath);
        if (!System.IO.File.Exists(path))
        {
            return null;
        }
        return LoadGltfAsset(resPath, largestOnly, generateLods: generateLods);
    }

    private static MeshAsset TryLoadFirstExistingGltfAsset(params string[] resPaths)
    {
        foreach (string text in resPaths)
        {
            string path = ProjectSettings.GlobalizePath(text);
            if (System.IO.File.Exists(path))
            {
                return LoadGltfAsset(text);
            }
        }
        return null;
    }

    private static MeshAsset[] LoadGltfVariants(string resPath)
    {
        List<(Mesh, Transform3D)> list = ExtractGltfParts(resPath);
        if (list.Count == 0)
        {
            return System.Array.Empty<MeshAsset>();
        }
        MeshAsset[] array = new MeshAsset[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            array[i] = BakeRebasedAsset(new List<(Mesh, Transform3D)> { list[i] });
        }
        return array;
    }

    private static MeshAsset FitOutcropScan(MeshAsset scan, MeshAsset envelope)
    {
        // Both assets have a centered XZ footprint and a base at Y=0. Align the
        // scan's long Z axis to the ledge's long X axis without flipping winding.
        // Keep the envelope's dimensions and clearance radius for placement.
        Vector3 native = scan.NativeSizeM;
        Vector3 size = envelope.NativeSizeM;
        var fit = new Transform3D(new Basis(
            new Vector3(0f, 0f, -size.Z / native.X),
            new Vector3(0f, size.Y / native.Y, 0f),
            new Vector3(size.X / native.Z, 0f, 0f)), Vector3.Zero);
        envelope.Parts.Clear();
        foreach (var (mesh, local) in scan.Parts)
            envelope.Parts.Add((mesh, fit * local));
        return envelope;
    }

    private static MeshAsset LoadGltfAsset(string resPath, bool largestOnly = false, float alphaScissor = 0.42f, bool generateLods = true)
    {
        List<(Mesh, Transform3D)> list = ExtractGltfParts(resPath, alphaScissor, generateLods: generateLods);
        if (list.Count == 0)
            throw new System.IO.FileNotFoundException($"Required glTF asset failed to load or had no meshes: {resPath}");
        if (largestOnly && list.Count > 1)
        {
            int index = 0;
            float num = -1f;
            for (int i = 0; i < list.Count; i++)
            {
                float num2 = TransformAabb(list[i].Item2, list[i].Item1.GetAabb()).Size.Length();
                if (num2 > num)
                {
                    num = num2;
                    index = i;
                }
            }
            return BakeRebasedAsset(new List<(Mesh, Transform3D)> { list[index] });
        }
        return BakeRebasedAsset(list);
    }

    private static MeshAsset[] BuildTreeVariants(MeshAsset primary, params (string Path, float RootPlungeM)[] extraGlbSpecs)
    {
        List<MeshAsset> list = new List<MeshAsset>(1 + extraGlbSpecs.Length) { primary };
        for (int i = 0; i < extraGlbSpecs.Length; i++)
        {
            (string Path, float RootPlungeM) tuple = extraGlbSpecs[i];
            string item = tuple.Path;
            float item2 = tuple.RootPlungeM;
            MeshAsset meshAsset = LoadPolyHavenTree(item, item2);
            if (meshAsset != null)
            {
                list.Add(meshAsset);
            }
        }
        return list.ToArray();
    }

    private static MeshAsset LoadPolyHavenTree(string resPath, float rootPlungeM = 0f)
    {
        string path = ProjectSettings.GlobalizePath(resPath);
        if (!System.IO.File.Exists(path))
        {
            return null;
        }
        List<(Mesh, Transform3D)> list = ExtractGltfParts(resPath);
        if (list.Count == 0)
        {
            return null;
        }
        ApplyDarkKeyToRawParts(list, 20, 18, 1f);
        bool flag = resPath.Contains("aspen", StringComparison.OrdinalIgnoreCase);
        foreach (var item2 in list)
        {
            Mesh item = item2.Item1;
            for (int i = 0; i < item.GetSurfaceCount(); i++)
            {
                if (item.SurfaceGetMaterial(i) is StandardMaterial3D standardMaterial3D && (standardMaterial3D.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor || standardMaterial3D.Transparency == BaseMaterial3D.TransparencyEnum.Alpha))
                {
                    standardMaterial3D.Metallic = 0f;
                    standardMaterial3D.Roughness = 0.86f;
                    standardMaterial3D.MetallicSpecular = 0.16f;
                    standardMaterial3D.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                    if (flag)
                    {
                        // Natural muted Colorado summer aspen olive-green (avoids luminous mid-distance glow in shadow)
                        standardMaterial3D.AlbedoColor = new Color(0.74f, 0.74f, 0.56f);
                        standardMaterial3D.Roughness = 0.90f;
                        standardMaterial3D.MetallicSpecular = 0.08f;
                        standardMaterial3D.BacklightEnabled = true;
                        standardMaterial3D.Backlight = new Color(0.16f, 0.20f, 0.08f);
                    }
                    else
                    {
                        // Natural muted Colorado Ponderosa/spruce olive-pine needles (texture carries warm grade; keep tint calm!)
                        standardMaterial3D.AlbedoColor = new Color(0.92f, 0.94f, 0.88f);
                        standardMaterial3D.Roughness = 0.86f;
                        standardMaterial3D.MetallicSpecular = 0.10f;
                        standardMaterial3D.BacklightEnabled = true;
                        standardMaterial3D.Backlight = new Color(0.16f, 0.20f, 0.08f);
                    }
                }
            }
        }
        if (flag)
            StampAspenLeafClusters(list);
        MeshAsset meshAsset = BakeRebasedAsset(list);
        meshAsset.RootPlungeM = rootPlungeM;
        return meshAsset;
    }

    private static void AppendArrayMeshSurface(
        ArrayMesh target,
        int surfaceIndex,
        Mesh.PrimitiveType primType,
        global::Godot.Collections.Array arrays,
        Material mat,
        string surfName)
    {
        target.AddSurfaceFromArrays(primType, arrays, null, null, (Mesh.ArrayFormat)0L);
        if (mat != null)
            target.SurfaceSetMaterial(surfaceIndex, mat);
        if (!string.IsNullOrEmpty(surfName))
            target.SurfaceSetName(surfaceIndex, surfName);
    }

    private static void StampAspenLeafClusters(List<(Mesh Mesh, Transform3D ToRoot)> parts)
    {
        if (parts == null || parts.Count == 0)
            return;

        var rebuiltCache = new Dictionary<Mesh, Mesh>();
        for (int p = 0; p < parts.Count; p++)
        {
            (Mesh srcMesh, Transform3D xform) = parts[p];
            if (srcMesh is not ArrayMesh arrayMesh)
                continue;
            if (rebuiltCache.TryGetValue(srcMesh, out Mesh cached))
            {
                parts[p] = (cached, xform);
                continue;
            }

            int surfaceCount = arrayMesh.GetSurfaceCount();
            bool hasLeafSurface = false;
            for (int s = 0; s < surfaceCount; s++)
            {
                if (arrayMesh.SurfaceGetMaterial(s) is StandardMaterial3D sm
                    && (sm.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor
                        || sm.Transparency == BaseMaterial3D.TransparencyEnum.Alpha))
                {
                    hasLeafSurface = true;
                    break;
                }
            }
            if (!hasLeafSurface)
                continue;

            var built = new ArrayMesh();
            bool rebuiltOk = true;
            for (int s = 0; s < surfaceCount; s++)
            {
                Mesh.PrimitiveType primType = arrayMesh.SurfaceGetPrimitiveType(s);
                Material mat = arrayMesh.SurfaceGetMaterial(s);
                string surfName = arrayMesh.SurfaceGetName(s);
                global::Godot.Collections.Array arrays = arrayMesh.SurfaceGetArrays(s);
                if (primType != Mesh.PrimitiveType.Triangles || arrays == null || arrays.Count == 0)
                {
                    rebuiltOk = false;
                    break;
                }

                bool isLeaf = mat is StandardMaterial3D sm
                    && (sm.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor
                        || sm.Transparency == BaseMaterial3D.TransparencyEnum.Alpha);
                if (isLeaf)
                {
                    Vector3[] verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    int[] indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                    if (verts != null && verts.Length > 0 && indices != null && indices.Length >= 3)
                    {
                        Color[] vertColors = BuildConnectedSprigColors(verts, indices);
                        arrays[(int)Mesh.ArrayType.Color] = vertColors;
                    }
                }
                AppendArrayMeshSurface(built, s, primType, arrays, mat, surfName);
            }
            if (!rebuiltOk)
                continue;

            if (built.GetSurfaceCount() == surfaceCount)
            {
                rebuiltCache[srcMesh] = built;
                parts[p] = (built, xform);
            }
        }
    }

    private static Color[] BuildConnectedSprigColors(Vector3[] verts, int[] indices)
    {
        int n = verts.Length;
        int[] parent = new int[n];
        for (int i = 0; i < n; i++)
            parent[i] = i;

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        for (int t = 0; t + 2 < indices.Length; t += 3)
        {
            int a = Find(indices[t]);
            int b = Find(indices[t + 1]);
            int c = Find(indices[t + 2]);
            if (a != b) parent[b] = a;
            if (a != c) parent[c] = a;
        }

        float minCrownY = float.PositiveInfinity;
        float maxCrownY = float.NegativeInfinity;
        var compAccum = new Dictionary<int, (float SumX, float SumY, float SumZ, int Count)>();
        for (int i = 0; i < n; i++)
        {
            int root = Find(i);
            Vector3 v = verts[i];
            if (v.Y < minCrownY) minCrownY = v.Y;
            if (v.Y > maxCrownY) maxCrownY = v.Y;
            if (compAccum.TryGetValue(root, out var acc))
                compAccum[root] = (acc.SumX + v.X, acc.SumY + v.Y, acc.SumZ + v.Z, acc.Count + 1);
            else
                compAccum[root] = (v.X, v.Y, v.Z, 1);
        }

        float ySpan = MathF.Max(0.5f, maxCrownY - minCrownY);
        var compColors = new Dictionary<int, Color>(compAccum.Count);
        foreach (var kv in compAccum)
        {
            float cx = kv.Value.SumX / kv.Value.Count;
            float cy = kv.Value.SumY / kv.Value.Count;
            float cz = kv.Value.SumZ / kv.Value.Count;

            uint qx = (uint)(int)MathF.Round(cx * 100.0f);
            uint qy = (uint)(int)MathF.Round(cy * 100.0f);
            uint qz = (uint)(int)MathF.Round(cz * 100.0f);
            uint h = (qx * 73856093u) ^ (qy * 19349663u) ^ (qz * 83492791u) ^ (uint)kv.Key;
            h = (h ^ (h >> 16)) * 0x7FEB352Du;
            h = (h ^ (h >> 15)) * 0x846CA68Bu;
            h ^= h >> 16;

            float shedThresh = 0.02f + ((h & 0xFFFFu) / 65535.0f) * 0.96f;
            float yNorm = Math.Clamp((cy - minCrownY) / ySpan, 0.0f, 1.0f);
            float tintVar = ((h >> 16) & 0xFFFFu) / 65535.0f;
            compColors[kv.Key] = new Color(shedThresh, yNorm, tintVar, 1.0f);
        }

        var result = new Color[n];
        for (int i = 0; i < n; i++)
            result[i] = compColors[Find(i)];
        return result;
    }

    // Near-LOD conifer/aspen/sapling crowns keep 85% of authored foliage cards (expand 1.05 [D] restores crown mass);
    // measured on the dev machine: 100% cards = +9% scene primitives and ~+10 ms/frame vs the earlier 62% density,
    // so 85% is the density/cost compromise. Far Lod2 variants stay more heavily card-decimated.
    private const float NearFoliageKeepFraction = 0.85f;
    private const float NearFoliageExpandScale = 1.05f;
    public const float ConiferCollarSinkM = 0.22f;

    // Weathered bark-off standing-dead conifer wood: pine_tree_1_snag diffuse averages ~0.29 linear neutral grey;
    // a warm linear multiplier (0.88/0.74/0.58) yields ~0.22 linear grey-brown (diffuse p95 ~0.38), at the dark end of the ~0.2-0.35 range of
    // weathered bark-off conifer wood.
    private static readonly Color SnagWeatheredWoodTint = new Color(0.88f, 0.74f, 0.58f);

    private static MeshAsset LoadDeadSnag()
    {
        List<(Mesh, Transform3D)> list = ExtractGltfParts("res://assets/models/pine_tree_1/pine_tree_1_snag.glb", 0.42f, forceAlphaScissor: false, "Tree_1");
        if (list.Count == 0)
            throw new System.IO.FileNotFoundException("Missing required dead snag asset: res://assets/models/pine_tree_1/pine_tree_1_snag.glb");
        List<(Mesh, Transform3D)> list2 = new List<(Mesh, Transform3D)>(list.Count);
        foreach (var item3 in list)
        {
            Mesh item = item3.Item1;
            Transform3D item2 = item3.Item2;
            bool flag = false;
            for (int i = 0; i < item.GetSurfaceCount(); i++)
            {
                if (item.SurfaceGetMaterial(i) is StandardMaterial3D standardMaterial3D && (standardMaterial3D.ResourceName.Contains("Tree_1", StringComparison.OrdinalIgnoreCase) || standardMaterial3D.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor || standardMaterial3D.Transparency == BaseMaterial3D.TransparencyEnum.Alpha))
                {
                    flag = true;
                    break;
                }
            }
            if (!flag)
            {
                TintMeshMaterials(item, SnagWeatheredWoodTint);
                list2.Add((item, item2));
            }
        }
        if (list2.Count == 0)
            throw new InvalidOperationException("Dead snag asset res://assets/models/pine_tree_1/pine_tree_1_snag.glb had no valid opaque trunk meshes.");
        MeshAsset meshAsset = BakeRebasedAsset(list2, preserveStemOrigin: true);
        meshAsset.RootPlungeM = 0f;
        return meshAsset;
    }

    private static MeshAsset LoadStandingSnag(MeshAsset shaft)
    {
        // The standing variant supplies welded collars and splintered ends.
        // Keep the intact shaft as the basis for fallen wood contact geometry.
        const string path = "res://assets/models/pine_tree_1/pine_tree_1_snag_standing.glb";
        var parts = ExtractGltfParts(path);
        if (parts.Count != 1 || parts[0].Mesh.GetSurfaceCount() != 1)
            throw new InvalidOperationException($"Expected a single standing snag surface in {path}.");
        parts[0].Mesh.SurfaceSetMaterial(0, shaft.Parts[0].Mesh.SurfaceGetMaterial(0));
        MeshAsset standing = BakeRebasedAsset(parts, preserveStemOrigin: true);
        if (!standing.NativeSizeM.IsEqualApprox(shaft.NativeSizeM)
            || !Mathf.IsEqualApprox(standing.NativeMaxHorizRadiusM, shaft.NativeMaxHorizRadiusM)
            || !Mathf.IsEqualApprox(standing.NativeTrunkBaseRadiusM, shaft.NativeTrunkBaseRadiusM))
            throw new InvalidOperationException($"Standing snag in {path} must match the shaft, base and crown dimensions.");
        return standing;
    }

    /// <summary>
    /// Builds a fallen log from the intact snag shaft that:
    /// (1) trims/compresses downward-sticking (-Z) underside branches so a tipped trunk settles
    ///     directly onto the forest floor without propping up on branch "stilts", and
    /// (2) caps both open hollow cylinder ends (bottom butt + top snap) with solid matte heartwood disks.
    /// </summary>
    private static MeshAsset BuildFallenDeadSnag(MeshAsset standingSnag)
    {
        if (standingSnag == null || standingSnag.Parts == null || standingSnag.Parts.Count == 0)
            return standingSnag;

        float nativeH = MathF.Max(0.5f, standingSnag.NativeHeightM);
        var outMesh = new ArrayMesh();
        var botPts = new List<Vector3>(64);
        var topPts = new List<Vector3>(64);
        float minY = float.PositiveInfinity;
        float maxY = float.NegativeInfinity;
        float maxX = 0.05f;
        float minX = -0.05f;
        float maxZ = 0.05f;
        float minZ = -0.05f;

        foreach (var (partMesh, xform) in standingSnag.Parts)
        {
            if (partMesh == null) continue;
            Basis nrmBasis = xform.Basis.Inverse().Transposed();
            int surfCount = partMesh.GetSurfaceCount();
            for (int s = 0; s < surfCount; s++)
            {
                global::Godot.Collections.Array arrays = partMesh.SurfaceGetArrays(s);
                if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.Vertex)
                    continue;
                Vector3[] srcVerts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                if (srcVerts == null || srcVerts.Length == 0)
                    continue;
                Vector3[] srcNormals = arrays.Count > (int)Mesh.ArrayType.Normal
                    ? arrays[(int)Mesh.ArrayType.Normal].AsVector3Array()
                    : null;
                Vector2[] srcUvs = arrays.Count > (int)Mesh.ArrayType.TexUV
                    ? arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array()
                    : null;
                int[] srcIndices = arrays.Count > (int)Mesh.ArrayType.Index
                    ? arrays[(int)Mesh.ArrayType.Index].AsInt32Array()
                    : null;

                var dstVerts = new Vector3[srcVerts.Length];
                var dstNormals = new Vector3[srcVerts.Length];
                float[] tangents = arrays[(int)Mesh.ArrayType.Tangent].VariantType == Variant.Type.PackedFloat32Array
                    ? arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array() : Array.Empty<float>();
                var isTrimmed = new bool[srcVerts.Length];

                for (int i = 0; i < srcVerts.Length; i++)
                {
                    Vector3 p = xform * srcVerts[i];
                    Vector3 n = (srcNormals != null && i < srcNormals.Length)
                        ? (nrmBasis * srcNormals[i]).Normalized()
                        : Vector3.Up;

                    float hFrac = Math.Clamp(p.Y / nativeH, 0.0f, 1.0f);
                    float expectedTrunkR = Mathf.Lerp(0.36f, 0.14f, hFrac);
                    float trimLimitZ = -(expectedTrunkR + 0.16f);
                    float stubClampZ = -(expectedTrunkR + 0.03f);
                    float maxBranchR = MathF.Max(0.28f, expectedTrunkR * 1.65f);
                    float maxUpZ = expectedTrunkR * 1.05f + 0.04f;
                    float radialDist = MathF.Sqrt(p.X * p.X + p.Z * p.Z);

                    if (p.Z < trimLimitZ)
                    {
                        isTrimmed[i] = true;
                        p.Z = stubClampZ;
                    }
                    else if (p.Z > maxUpZ)
                    {
                        // Keep upper trunk surface flush so snow-buried trunks never poke vertical pegs through snowdrifts.
                        isTrimmed[i] = true;
                        p.Z = expectedTrunkR;
                    }
                    else if (radialDist > maxBranchR)
                    {
                        // Clip oversized arching canopy branches into natural snapped stubs along the fallen trunk.
                        isTrimmed[i] = true;
                        float clampScale = maxBranchR / MathF.Max(radialDist, 1e-4f);
                        p.X *= clampScale;
                        p.Z *= clampScale;
                    }
                    else if (p.Z < stubClampZ)
                    {
                        // Flatten short underside branch stubs flush with the trunk belly.
                        p.Z = stubClampZ;
                    }

                    dstVerts[i] = p;
                    dstNormals[i] = n;
                    if (tangents != null && tangents.Length == srcVerts.Length * 4)
                    {
                        int j = i * 4;
                        Vector3 t = xform.Basis * new Vector3(tangents[j], tangents[j + 1], tangents[j + 2]);
                        t = (t - n * n.Dot(t)).Normalized();
                        tangents[j] = t.X;
                        tangents[j + 1] = t.Y;
                        tangents[j + 2] = t.Z;
                    }
                    if (p.Y < minY) minY = p.Y;
                    if (p.Y > maxY) maxY = p.Y;
                    if (p.X < minX) minX = p.X;
                    if (p.X > maxX) maxX = p.X;
                    if (p.Z < minZ) minZ = p.Z;
                    if (p.Z > maxZ) maxZ = p.Z;

                    if (p.Y <= 0.12f)
                        botPts.Add(p);
                    if (p.Y >= nativeH - 0.14f)
                        topPts.Add(p);
                }

                var keptIndices = new List<int>(srcIndices != null ? srcIndices.Length : srcVerts.Length);
                if (srcIndices != null && srcIndices.Length >= 3)
                {
                    for (int t = 0; t + 2 < srcIndices.Length; t += 3)
                    {
                        int i0 = srcIndices[t];
                        int i1 = srcIndices[t + 1];
                        int i2 = srcIndices[t + 2];
                        if (isTrimmed[i0] || isTrimmed[i1] || isTrimmed[i2])
                            continue;
                        keptIndices.Add(i0);
                        keptIndices.Add(i1);
                        keptIndices.Add(i2);
                    }
                }
                else
                {
                    for (int t = 0; t + 2 < srcVerts.Length; t += 3)
                    {
                        if (isTrimmed[t] || isTrimmed[t + 1] || isTrimmed[t + 2])
                            continue;
                        keptIndices.Add(t);
                        keptIndices.Add(t + 1);
                        keptIndices.Add(t + 2);
                    }
                }

                if (keptIndices.Count < 3)
                    continue;

                var newArrays = new global::Godot.Collections.Array();
                newArrays.Resize((int)Mesh.ArrayType.Max);
                newArrays[(int)Mesh.ArrayType.Vertex] = dstVerts;
                newArrays[(int)Mesh.ArrayType.Normal] = dstNormals;
                if (tangents != null && tangents.Length == srcVerts.Length * 4)
                    newArrays[(int)Mesh.ArrayType.Tangent] = tangents;
                if (srcUvs != null && srcUvs.Length == srcVerts.Length)
                    newArrays[(int)Mesh.ArrayType.TexUV] = srcUvs;
                newArrays[(int)Mesh.ArrayType.Index] = keptIndices.ToArray();

                int dstSurfIdx = outMesh.GetSurfaceCount();
                outMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, newArrays);
                Material origMat = partMesh.SurfaceGetMaterial(s);
                if (origMat != null)
                    outMesh.SurfaceSetMaterial(dstSurfIdx, (Material)origMat.Duplicate());
            }
        }

        // Build solid snapped-heartwood end-caps closing both bottom and top hollow cylinder rings.
        var capVerts = new List<Vector3>(128);
        var capNormals = new List<Vector3>(128);
        var capUvs = new List<Vector2>(128);
        var capIndices = new List<int>(256);

        float botMedianR = AppendSnagEndCap(botPts, isBottom: true, defaultY: MathF.Min(0.02f, minY + 0.015f), defaultR: 0.28f, capVerts, capNormals, capUvs, capIndices);
        AppendSnagEndCap(topPts, isBottom: false, defaultY: MathF.Max(nativeH - 0.04f, maxY - 0.015f), defaultR: 0.14f, capVerts, capNormals, capUvs, capIndices);

        if (capIndices.Count >= 3)
        {
            var capArrays = new global::Godot.Collections.Array();
            capArrays.Resize((int)Mesh.ArrayType.Max);
            capArrays[(int)Mesh.ArrayType.Vertex] = capVerts.ToArray();
            capArrays[(int)Mesh.ArrayType.Normal] = capNormals.ToArray();
            capArrays[(int)Mesh.ArrayType.TexUV] = capUvs.ToArray();
            capArrays[(int)Mesh.ArrayType.Index] = capIndices.ToArray();
            int capSurfIdx = outMesh.GetSurfaceCount();
            outMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, capArrays);
            BuildSnagEndCapTextures(out ImageTexture endCapAlbedo, out ImageTexture endCapNormal);
            var capMat = new StandardMaterial3D
            {
                ResourceName = "FallenSnagEndCapHeartwood",
                AlbedoColor = Colors.White,
                AlbedoTexture = endCapAlbedo,
                NormalEnabled = true,
                NormalTexture = endCapNormal,
                NormalScale = 1.20f,
                Roughness = 0.95f,
                Metallic = 0.0f,
                MetallicSpecular = 0.04f,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            };
            outMesh.SurfaceSetMaterial(capSurfIdx, capMat);
        }

        if (outMesh.GetSurfaceCount() == 0)
            return standingSnag;

        float sizeX = MathF.Max(0.10f, maxX - minX);
        float sizeY = MathF.Max(0.25f, maxY - minY);
        float sizeZ = MathF.Max(0.10f, maxZ - minZ);
        return new MeshAsset
        {
            Parts = new List<(Mesh, Transform3D)> { (outMesh, Transform3D.Identity) },
            NativeHeightM = sizeY,
            NativeSpanM = MathF.Max(sizeX, sizeZ),
            NativeMaxHorizRadiusM = 0.5f * MathF.Sqrt(sizeX * sizeX + sizeZ * sizeZ),
            NativeTrunkBaseRadiusM = Math.Clamp(botMedianR, 0.16f, 0.42f),
            NativeSizeM = new Vector3(sizeX, sizeY, sizeZ),
            RootPlungeM = 0f,
        };
    }

    private static float AppendSnagEndCap(
        List<Vector3> ringPts,
        bool isBottom,
        float defaultY,
        float defaultR,
        List<Vector3> verts,
        List<Vector3> normals,
        List<Vector2> uvs,
        List<int> indices)
    {
        const int Sectors = 24;
        float cx = 0f;
        float cz = 0f;
        float capY = defaultY;
        float[] sectorR = new float[Sectors];
        float sumR = 0f;
        int countR = 0;

        if (ringPts.Count >= 6)
        {
            float sumX = 0f;
            float sumY = 0f;
            float sumZ = 0f;
            for (int i = 0; i < ringPts.Count; i++)
            {
                sumX += ringPts[i].X;
                sumY += ringPts[i].Y;
                sumZ += ringPts[i].Z;
            }
            cx = sumX / ringPts.Count;
            capY = isBottom ? (sumY / ringPts.Count) + 0.015f : (sumY / ringPts.Count) - 0.015f;
            cz = sumZ / ringPts.Count;

            for (int i = 0; i < ringPts.Count; i++)
            {
                float dx = ringPts[i].X - cx;
                float dz = ringPts[i].Z - cz;
                float r = MathF.Sqrt(dx * dx + dz * dz);
                if (r < 0.03f) continue;
                float ang = MathF.Atan2(dz, dx);
                if (ang < 0f) ang += MathF.Tau;
                int bin = Math.Clamp((int)(ang / MathF.Tau * Sectors), 0, Sectors - 1);
                if (r > sectorR[bin]) sectorR[bin] = r;
                sumR += r;
                countR++;
            }
        }

        float fallbackR = countR > 0 ? (sumR / countR) : defaultR;
        for (int s = 0; s < Sectors; s++)
        {
            if (sectorR[s] < 0.04f)
            {
                float prev = sectorR[(s + Sectors - 1) % Sectors];
                float next = sectorR[(s + 1) % Sectors];
                sectorR[s] = (prev > 0.04f && next > 0.04f) ? 0.5f * (prev + next) : fallbackR;
            }
            // Tuck 4% inside outer bark shell so the solid heartwood disk sits cleanly inside the cylinder lip.
            sectorR[s] *= 0.96f;
        }

        Vector3 capNorm = isBottom ? Vector3.Down : Vector3.Up;
        int centerIdx = verts.Count;
        // Concave decayed heartwood pith recess + subtle jagged/splintered rim variation around the snapped log end.
        float signY = isBottom ? 1.0f : -1.0f;
        float centerY = capY + signY * 0.032f;
        verts.Add(new Vector3(cx, centerY, cz));
        normals.Add(capNorm);
        uvs.Add(new Vector2(0.5f, 0.5f));

        int midRingStart = verts.Count;
        for (int s = 0; s < Sectors; s++)
        {
            float ang = (s / (float)Sectors) * MathF.Tau;
            float r = sectorR[s] * 0.52f;
            float splinterMid = (0.014f * MathF.Sin(ang * 3.0f + (isBottom ? 0.4f : 2.1f))
                + 0.008f * MathF.Cos(ang * 7.0f - 0.8f));
            float px = cx + MathF.Cos(ang) * r;
            float pz = cz + MathF.Sin(ang) * r;
            verts.Add(new Vector3(px, capY + signY * (0.012f + splinterMid), pz));
            normals.Add(capNorm);
            uvs.Add(new Vector2(0.5f + 0.24f * MathF.Cos(ang), 0.5f + 0.24f * MathF.Sin(ang)));
        }

        int ringStart = verts.Count;
        for (int s = 0; s < Sectors; s++)
        {
            float ang = (s / (float)Sectors) * MathF.Tau;
            float r = sectorR[s];
            float splinterRim = (0.018f * MathF.Sin(ang * 4.0f + (isBottom ? 1.2f : 3.5f))
                + 0.011f * MathF.Cos(ang * 9.0f + 0.6f));
            float px = cx + MathF.Cos(ang) * r;
            float pz = cz + MathF.Sin(ang) * r;
            verts.Add(new Vector3(px, capY + signY * splinterRim, pz));
            normals.Add(capNorm);
            uvs.Add(new Vector2(0.5f + 0.47f * MathF.Cos(ang), 0.5f + 0.47f * MathF.Sin(ang)));
        }

        for (int s = 0; s < Sectors; s++)
        {
            int nextS = (s + 1) % Sectors;
            int mA = midRingStart + s;
            int mB = midRingStart + nextS;
            int rA = ringStart + s;
            int rB = ringStart + nextS;
            if (isBottom)
            {
                indices.Add(centerIdx); indices.Add(mA); indices.Add(mB);
                indices.Add(mA); indices.Add(rA); indices.Add(rB);
                indices.Add(mA); indices.Add(rB); indices.Add(mB);
            }
            else
            {
                indices.Add(centerIdx); indices.Add(mB); indices.Add(mA);
                indices.Add(mA); indices.Add(rB); indices.Add(rA);
                indices.Add(mA); indices.Add(mB); indices.Add(rB);
            }
        }

        return fallbackR;
    }

    private static void BuildSnagEndCapTextures(out ImageTexture albedoTex, out ImageTexture normalTex)
    {
        const int Size = 256;
        byte[] alb = new byte[Size * Size * 4];
        float[] height = new float[Size * Size];

        // 7 deterministic radial checking/drying crack azimuths radiating from heartwood pith.
        float[] crackAngles = { 0.18f, 1.07f, 1.94f, 2.86f, 3.79f, 4.62f, 5.51f };
        float[] crackReach = { 0.94f, 0.72f, 0.88f, 0.64f, 0.96f, 0.78f, 0.84f };

        for (int y = 0; y < Size; y++)
        {
            float vy = (y + 0.5f) / Size * 2.0f - 1.0f;
            for (int x = 0; x < Size; x++)
            {
                float vx = (x + 0.5f) / Size * 2.0f - 1.0f;
                float r = MathF.Sqrt(vx * vx + vy * vy);
                float ang = MathF.Atan2(vy, vx);
                if (ang < 0f) ang += MathF.Tau;

                // Organic ring wobble (asymmetrical tree growth + knot swell).
                float warp = 0.036f * MathF.Sin(ang * 2.0f + 0.7f)
                           + 0.022f * MathF.Cos(ang * 5.0f - 1.1f)
                           + 0.012f * MathF.Sin(ang * 9.0f + r * 6.0f);
                float rw = MathF.Max(0.0f, r + warp * Math.Clamp(r * 1.4f, 0.0f, 1.0f));

                // Concentric growth rings: warm earlywood vs dark dense latewood bands.
                float ringPhase = rw * 24.0f + 0.45f * MathF.Sin(rw * 7.5f + ang * 2.0f);
                float ringFract = ringPhase - MathF.Floor(ringPhase);
                float latewood = GodotMath.SmoothStep01(0.68f, 0.92f, ringFract) * (1.0f - GodotMath.SmoothStep01(0.92f, 1.0f, ringFract));

                // Fine wood-fiber grain & pith speckle.
                uint h = (uint)(x * 374761393 + y * 668265263);
                h = (h ^ (h >> 13)) * 1274126177u;
                float grain = ((h ^ (h >> 16)) & 0xFFFFu) / 65535.0f;
                float rayFiber = 0.5f + 0.5f * MathF.Sin(ang * 42.0f + rw * 8.0f);

                // Heartwood rot core (r < 0.30) -> warm aged heartwood -> weathered grey sapwood -> dark outer bark collar.
                float rotMask = 1.0f - GodotMath.SmoothStep01(0.08f, 0.34f, rw + (grain - 0.5f) * 0.06f);
                float sapwoodMask = GodotMath.SmoothStep01(0.64f, 0.86f, rw);
                float barkRim = GodotMath.SmoothStep01(0.87f, 0.96f, rw);

                float cr = Mathf.Lerp(0.45f, 0.23f, latewood);
                float cg = Mathf.Lerp(0.35f, 0.16f, latewood);
                float cb = Mathf.Lerp(0.24f, 0.10f, latewood);

                // Blend weathered pale-grey sapwood outer ring.
                cr = Mathf.Lerp(cr, Mathf.Lerp(0.40f, 0.28f, latewood), sapwoodMask * 0.72f);
                cg = Mathf.Lerp(cg, Mathf.Lerp(0.37f, 0.26f, latewood), sapwoodMask * 0.72f);
                cb = Mathf.Lerp(cb, Mathf.Lerp(0.32f, 0.22f, latewood), sapwoodMask * 0.72f);

                // Darken decaying pith / heartwood rot in center.
                float rotDepth = rotMask * (0.65f + 0.35f * grain);
                cr = Mathf.Lerp(cr, 0.13f, rotDepth * 0.82f);
                cg = Mathf.Lerp(cg, 0.09f, rotDepth * 0.82f);
                cb = Mathf.Lerp(cb, 0.06f, rotDepth * 0.82f);

                // Dark bark collar at outer perimeter.
                cr = Mathf.Lerp(cr, 0.16f, barkRim * 0.85f);
                cg = Mathf.Lerp(cg, 0.13f, barkRim * 0.85f);
                cb = Mathf.Lerp(cb, 0.10f, barkRim * 0.85f);

                // Radial checking/drying cracks.
                float crackMask = 0.0f;
                for (int ci = 0; ci < crackAngles.Length; ci++)
                {
                    float ca = crackAngles[ci] + 0.055f * MathF.Sin(r * 10.0f + ci * 1.9f);
                    float da = MathF.Abs(ang - ca);
                    if (da > MathF.PI) da = MathF.Tau - da;
                    float arcDist = da * MathF.Max(r, 0.05f);
                    float width = Mathf.Lerp(0.024f, 0.006f, Math.Clamp(r / crackReach[ci], 0.0f, 1.0f));
                    float reachGate = 1.0f - GodotMath.SmoothStep01(crackReach[ci] - 0.10f, crackReach[ci], r);
                    float cHit = (1.0f - GodotMath.SmoothStep01(width * 0.35f, width, arcDist)) * reachGate;
                    if (cHit > crackMask) crackMask = cHit;
                }

                float microVar = 0.88f + 0.16f * grain + 0.06f * rayFiber;
                cr = Mathf.Lerp(cr * microVar, 0.045f, crackMask * 0.92f);
                cg = Mathf.Lerp(cg * microVar, 0.035f, crackMask * 0.92f);
                cb = Mathf.Lerp(cb * microVar, 0.025f, crackMask * 0.92f);

                int idx = (y * Size + x) * 4;
                alb[idx + 0] = GodotMath.ClampByte(cr);
                alb[idx + 1] = GodotMath.ClampByte(cg);
                alb[idx + 2] = GodotMath.ClampByte(cb);
                alb[idx + 3] = 255;

                height[y * Size + x] = (1.0f - latewood * 0.25f) * (1.0f - rotDepth * 0.55f) * (1.0f - crackMask * 0.95f) + grain * 0.08f;
            }
        }

        byte[] nrm = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
        {
            int y0 = Math.Max(0, y - 1);
            int y1 = Math.Min(Size - 1, y + 1);
            for (int x = 0; x < Size; x++)
            {
                int x0 = Math.Max(0, x - 1);
                int x1 = Math.Min(Size - 1, x + 1);
                float dx = (height[y * Size + x1] - height[y * Size + x0]) * 3.8f;
                float dy = (height[y1 * Size + x] - height[y0 * Size + x]) * 3.8f;
                Vector3 n = new Vector3(-dx, -dy, 1.0f).Normalized();
                int idx = (y * Size + x) * 4;
                nrm[idx + 0] = GodotMath.ClampByte(n.X * 0.5f + 0.5f);
                nrm[idx + 1] = GodotMath.ClampByte(n.Y * 0.5f + 0.5f);
                nrm[idx + 2] = GodotMath.ClampByte(n.Z * 0.5f + 0.5f);
                nrm[idx + 3] = 255;
            }
        }

        Image albImg = Image.CreateFromData(Size, Size, false, Image.Format.Rgba8, alb);
        albImg.GenerateMipmaps();
        albedoTex = ImageTexture.CreateFromImage(albImg);

        Image nrmImg = Image.CreateFromData(Size, Size, false, Image.Format.Rgba8, nrm);
        nrmImg.GenerateMipmaps();
        normalTex = ImageTexture.CreateFromImage(nrmImg);
    }

    private static MeshAsset[] LoadFlatGltfVariants(string resPath)
    {
        List<(Mesh, Transform3D)> list = ExtractGltfParts(resPath);
        if (list.Count == 0)
            throw new System.IO.FileNotFoundException($"Required flat glTF asset failed to load or had no meshes: {resPath}");
        MeshAsset[] array = new MeshAsset[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            var (mesh, transform3D) = list[i];
            Vector3 size = TransformAabb(transform3D, mesh.GetAabb()).Size;
            Basis basis = Basis.Identity;
            if (size.X <= size.Y && size.X <= size.Z)
            {
                basis = Basis.FromEuler(new Vector3(0f, 0f, (float)Math.PI / 2f), EulerOrder.Yxz);
            }
            else if (size.Z <= size.Y && size.Z <= size.X)
            {
                basis = Basis.FromEuler(new Vector3(-(float)Math.PI / 2f, 0f, 0f), EulerOrder.Yxz);
            }
            Transform3D item = new Transform3D(basis, Vector3.Zero) * transform3D;
            array[i] = BakeRebasedAsset(new List<(Mesh, Transform3D)> { (mesh, item) });
        }
        return array;
    }

    /// <summary>
    /// Builds intact-card hardware LOD index buffers for high-poly alpha-card foliage surfaces (trees & large bushes)
    /// without collapsing vertices or mangling 2D quads into spiky slivers. Every kept card stays 100% intact.
    /// </summary>
    private static global::Godot.Collections.Dictionary BuildCardPreservingLodDict(
        int[] baseIdx, Vector3[] verts, float lodScaleMultiplier = 1.0f, List<int> treePatches = null)
    {
        if (baseIdx == null || baseIdx.Length < 1800 || verts == null || verts.Length == 0)
            return null!;

        Vector3 bMin = verts[0];
        Vector3 bMax = verts[0];
        for (int i = 1; i < verts.Length; i++)
        {
            Vector3 v = verts[i];
            if (v.X < bMin.X) bMin.X = v.X; else if (v.X > bMax.X) bMax.X = v.X;
            if (v.Y < bMin.Y) bMin.Y = v.Y; else if (v.Y > bMax.Y) bMax.Y = v.Y;
            if (v.Z < bMin.Z) bMin.Z = v.Z; else if (v.Z > bMax.Z) bMax.Z = v.Z;
        }
        float aabbSpan = MathF.Max(0.25f, (bMax - bMin).Length());

        // Tree triangles carry their original patch membership through compaction.
        // Other vegetation uses adjacent triangles to reconstruct simple quads.
        int triCount = baseIdx.Length / 3;
        var lod1 = new List<int>(baseIdx.Length / 2);
        var lod2 = new List<int>(baseIdx.Length / 4);
        var lod3 = new List<int>(baseIdx.Length / 7);
        var lod4 = new List<int>(baseIdx.Length / 12);

        uint cardIndex = 0;
        int t = 0;
        while (t < triCount)
        {
            int a0 = baseIdx[t * 3 + 0];
            int a1 = baseIdx[t * 3 + 1];
            int a2 = baseIdx[t * 3 + 2];
            bool isQuad = false;
            int b0 = 0, b1 = 0, b2 = 0;
            if (treePatches == null && t + 1 < triCount)
            {
                b0 = baseIdx[(t + 1) * 3 + 0];
                b1 = baseIdx[(t + 1) * 3 + 1];
                b2 = baseIdx[(t + 1) * 3 + 2];
                int shared = 0;
                if (b0 == a0 || b0 == a1 || b0 == a2) shared++;
                if (b1 == a0 || b1 == a1 || b1 == a2) shared++;
                if (b2 == a0 || b2 == a1 || b2 == a2) shared++;
                if (shared >= 2)
                    isQuad = true;
            }

            uint patch = treePatches == null ? cardIndex++ : (uint)treePatches[a0];
            uint h = ((patch + 1u) * 2654435761u) >> 24;

            static void Emit(List<int> dst, int x0, int x1, int x2, bool quad, int y0, int y1, int y2)
            {
                dst.Add(x0); dst.Add(x1); dst.Add(x2);
                if (quad) { dst.Add(y0); dst.Add(y1); dst.Add(y2); }
            }

            if (h < 140u) Emit(lod1, a0, a1, a2, isQuad, b0, b1, b2); // ~55% intact cards
            if (h < 72u)  Emit(lod2, a0, a1, a2, isQuad, b0, b1, b2); // ~28% intact cards
            if (h < 36u)  Emit(lod3, a0, a1, a2, isQuad, b0, b1, b2); // ~14% intact cards
            if (h < 18u)  Emit(lod4, a0, a1, a2, isQuad, b0, b1, b2); // ~7% intact cards (far 150-340 m)

            t += isQuad ? 2 : 1;
        }

        var lodDict = new global::Godot.Collections.Dictionary();
        if (lod1.Count >= 3 && lod1.Count < baseIdx.Length)
            lodDict[aabbSpan * 0.006f * lodScaleMultiplier] = lod1.ToArray();
        if (lod2.Count >= 3 && lod2.Count < lod1.Count)
            lodDict[aabbSpan * 0.016f * lodScaleMultiplier] = lod2.ToArray();
        if (lod3.Count >= 3 && lod3.Count < lod2.Count)
            lodDict[aabbSpan * 0.038f * lodScaleMultiplier] = lod3.ToArray();
        if (lod4.Count >= 3 && lod4.Count < lod3.Count)
            lodDict[aabbSpan * 0.085f * lodScaleMultiplier] = lod4.ToArray();
        return lodDict.Count > 0 ? lodDict : null!;
    }

    private static Mesh BuildCardPreservingLodsForHighPolyFoliage(Mesh mesh, float lodScaleMultiplier = 1.6f)
    {
        if (mesh is not ArrayMesh arrayMesh)
            return mesh;
        int surfaceCount = arrayMesh.GetSurfaceCount();
        if (surfaceCount == 0)
            return mesh;

        bool anyBuilt = false;
        var built = new ArrayMesh();
        for (int s = 0; s < surfaceCount; s++)
        {
            Mesh.PrimitiveType prim = arrayMesh.SurfaceGetPrimitiveType(s);
            Material mat = arrayMesh.SurfaceGetMaterial(s);
            string surfName = arrayMesh.SurfaceGetName(s);
            global::Godot.Collections.Array arr = arrayMesh.SurfaceGetArrays(s);
            if (prim != Mesh.PrimitiveType.Triangles || arr == null || arr.Count == 0)
                return mesh;

            global::Godot.Collections.Dictionary lodDict = null!;
            if (arr[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil
                && arr[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.Nil)
            {
                int[] idx = arr[(int)Mesh.ArrayType.Index].AsInt32Array();
                // Only add far-distance intact-card LODs to very high-poly bushes (>= 2500 tris);
                // lean grass/wildflower/sorrel cards (< 1000 tris) stay 100% LOD-free!
                if (idx != null && idx.Length >= 7500)
                {
                    Vector3[] verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    lodDict = BuildCardPreservingLodDict(idx, verts, lodScaleMultiplier);
                    if (lodDict != null)
                        anyBuilt = true;
                }
            }

            built.AddSurfaceFromArrays(prim, arr, null, lodDict, (Mesh.ArrayFormat)0L);
            built.SurfaceSetName(s, surfName);
            if (mat != null) built.SurfaceSetMaterial(s, mat);
        }
        return anyBuilt && built.GetSurfaceCount() == surfaceCount ? built : mesh;
    }

    private static MeshAsset[] LoadFoliageVariants(string resPath, float alphaScissor = 0.42f, bool forceAlphaScissor = false, string excludeNameSubstr = null, int blackThreshold = 20, int rampWidth = 18, float brighten = 1f)
    {
        List<(Mesh, Transform3D)> list = ExtractGltfParts(resPath, alphaScissor, forceAlphaScissor, excludeNameSubstr, generateLods: false);
        FilterLowPolyCards(list, 20);
        if (list.Count == 0)
        {
            return System.Array.Empty<MeshAsset>();
        }
        ApplyDarkKeyToRawParts(list, blackThreshold, rampWidth, brighten);
        MeshAsset[] array = new MeshAsset[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            Mesh optimized = BuildCardPreservingLodsForHighPolyFoliage(list[i].Item1, lodScaleMultiplier: 1.8f);
            array[i] = BakeRebasedAsset(new List<(Mesh, Transform3D)> { (optimized, list[i].Item2) });
        }
        return array;
    }

    private static void FilterLowPolyCards(List<(Mesh Mesh, Transform3D ToRoot)> parts, int minVertices)
    {
        for (int num = parts.Count - 1; num >= 0; num--)
        {
            if (parts[num].Mesh is ArrayMesh arrayMesh)
            {
                int num2 = 0;
                for (int i = 0; i < arrayMesh.GetSurfaceCount(); i++)
                {
                    num2 += arrayMesh.SurfaceGetArrayLen(i);
                }
                if (num2 < minVertices)
                {
                    parts.RemoveAt(num);
                }
            }
        }
    }

    private static void ApplyDarkKeyToRawParts(List<(Mesh Mesh, Transform3D ToRoot)> raw, int blackThreshold, int rampWidth, float brighten)
    {
        HashSet<Material> hashSet = new HashSet<Material>();
        foreach (var item2 in raw)
        {
            Mesh item = item2.Mesh;
            for (int i = 0; i < item.GetSurfaceCount(); i++)
            {
                if (item.SurfaceGetMaterial(i) is StandardMaterial3D standardMaterial3D && hashSet.Add(standardMaterial3D))
                {
                    KeyDarkBackgroundToAlpha(standardMaterial3D, blackThreshold, rampWidth, brighten);
                }
            }
        }
    }

    private static void KeyDarkBackgroundToAlpha(
        StandardMaterial3D sm, int blackThreshold = 20, int rampWidth = 18, float brighten = 1.0f)
    {
        if (sm.AlbedoTexture == null) return;
        string matName = sm.ResourceName ?? "";
        if (matName.Contains("bark", StringComparison.OrdinalIgnoreCase)
            || matName.Contains("wood", StringComparison.OrdinalIgnoreCase)
            || matName.Contains("trunk", StringComparison.OrdinalIgnoreCase))
            return;

        Image src = sm.AlbedoTexture.GetImage();
        if (src == null || src.IsEmpty()) return;

        if (src.DetectAlpha() != Image.AlphaMode.None)
            return;

        Image img = (Image)src.Duplicate();
        if (img.IsCompressed())
            img.Decompress();
        img.Convert(Image.Format.Rgba8);

        int w = img.GetWidth();
        int h = img.GetHeight();
        byte[] bytes = img.GetData();
        int rampEnd = blackThreshold + Math.Max(1, rampWidth);
        bool anyModified = brighten != 1.0f;
        bool anyAlphaZero = false;

        for (int i = 0; i + 3 < bytes.Length; i += 4)
        {
            int r = bytes[i];
            int g = bytes[i + 1];
            int b = bytes[i + 2];
            int maxC = Math.Max(r, Math.Max(g, b));

            if (r <= blackThreshold && g <= blackThreshold && b <= blackThreshold)
            {
                bytes[i + 3] = 0;
                anyModified = true;
                anyAlphaZero = true;
            }
            else if (maxC < rampEnd)
            {
                float alpha = Math.Clamp((maxC - blackThreshold) / (float)rampWidth, 0.0f, 1.0f);
                bytes[i + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255.0f), 0, 255);
                anyModified = true;
                if (bytes[i + 3] == 0)
                    anyAlphaZero = true;
            }
            else
            {
                bytes[i + 3] = 255;
            }

            if (brighten != 1.0f)
            {
                bytes[i] = (byte)Math.Clamp((int)MathF.Round(r * brighten), 0, 255);
                bytes[i + 1] = (byte)Math.Clamp((int)MathF.Round(g * brighten), 0, 255);
                bytes[i + 2] = (byte)Math.Clamp((int)MathF.Round(b * brighten), 0, 255);
            }
        }

        if (!anyModified || !anyAlphaZero)
            return;

        sm.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
        sm.AlphaScissorThreshold = 0.42f;
        sm.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
        sm.Roughness = 0.86f;

        DilateTransparentRgb(bytes, w, h, passes: 3);

        Image rgba = Image.CreateFromData(w, h, useMipmaps: false, Image.Format.Rgba8, bytes);
        rgba.GenerateMipmaps();
        sm.AlbedoTexture = ImageTexture.CreateFromImage(rgba);
    }

    private static void DilateTransparentRgb(byte[] bytes, int w, int h, int passes)
    {
        int num = w * h;
        bool[] array = new bool[num];
        for (int i = 0; i < num; i++)
        {
            array[i] = bytes[i * 4 + 3] > 24;
        }
        bool[] array2 = new bool[num];
        byte[] array3 = new byte[num * 3];
        for (int j = 0; j < passes; j++)
        {
            System.Array.Copy(array, array2, num);
            bool flag = false;
            for (int k = 0; k < h; k++)
            {
                int num2 = Math.Max(0, k - 1);
                int num3 = Math.Min(h - 1, k + 1);
                for (int l = 0; l < w; l++)
                {
                    int num4 = k * w + l;
                    int num5 = num4 * 4;
                    int num6 = num4 * 3;
                    if (array[num4])
                    {
                        array3[num6] = bytes[num5];
                        array3[num6 + 1] = bytes[num5 + 1];
                        array3[num6 + 2] = bytes[num5 + 2];
                        continue;
                    }
                    int num7 = 0;
                    int num8 = 0;
                    int num9 = 0;
                    int num10 = 0;
                    int num11 = Math.Max(0, l - 1);
                    int num12 = Math.Min(w - 1, l + 1);
                    for (int m = num2; m <= num3; m++)
                    {
                        int num13 = m * w;
                        for (int n = num11; n <= num12; n++)
                        {
                            int num14 = num13 + n;
                            if (array[num14])
                            {
                                int num15 = num14 * 4;
                                num7 += bytes[num15];
                                num8 += bytes[num15 + 1];
                                num9 += bytes[num15 + 2];
                                num10++;
                            }
                        }
                    }
                    if (num10 > 0)
                    {
                        array3[num6] = (byte)(num7 / num10);
                        array3[num6 + 1] = (byte)(num8 / num10);
                        array3[num6 + 2] = (byte)(num9 / num10);
                        array2[num4] = true;
                        flag = true;
                    }
                    else
                    {
                        array3[num6] = bytes[num5];
                        array3[num6 + 1] = bytes[num5 + 1];
                        array3[num6 + 2] = bytes[num5 + 2];
                    }
                }
            }
            for (int num16 = 0; num16 < num; num16++)
            {
                int num17 = num16 * 4;
                int num18 = num16 * 3;
                bytes[num17] = array3[num18];
                bytes[num17 + 1] = array3[num18 + 1];
                bytes[num17 + 2] = array3[num18 + 2];
            }
            System.Array.Copy(array2, array, num);
            if (!flag)
            {
                break;
            }
        }
    }

    private static MeshAsset[] LoadGrassTuftVariants()
    {
        string[] customPaths =
        {
            "res://assets/models/colorado_grass/grass_0.glb",
            "res://assets/models/colorado_grass/grass_1.glb",
            "res://assets/models/colorado_grass/grass_2.glb",
        };
        var customList = new List<MeshAsset>(customPaths.Length);
        foreach (string p in customPaths)
            customList.Add(LoadGltfAsset(p, generateLods: false));
        return customList.ToArray();
    }

    private static MeshAsset[] LoadWildflowerVariants()
    {
        string[] paths =
        {
            "res://assets/models/colorado_wildflowers/wildflower_arnica.glb",
            "res://assets/models/colorado_wildflowers/wildflower_lupine.glb",
            "res://assets/models/colorado_wildflowers/wildflower_yarrow.glb",
            "res://assets/models/colorado_wildflowers/wildflower_paintbrush.glb",
        };
        var list = new List<MeshAsset>();
        foreach (string p in paths)
        {
            MeshAsset a = TryLoadOptionalGltfAsset(p, generateLods: false);
            if (a != null)
                list.Add(a);
        }
        return list.ToArray();
    }

    private static List<(Mesh Mesh, Transform3D ToRoot)> ExtractGltfParts(string resPath, float alphaScissor = 0.42f, bool forceAlphaScissor = false, string excludeNameSubstr = null, bool generateLods = true)
    {
        List<(Mesh, Transform3D)> list = new List<(Mesh, Transform3D)>();
        string text = ProjectSettings.GlobalizePath(resPath);
        if (!System.IO.File.Exists(text))
        {
            GD.PushWarning($"WildernessAssets: missing glTF model at '{resPath}' ({text}).");
            return list;
        }
        GltfDocument gltfDocument = new GltfDocument();
        GltfState state = new GltfState();
        Error error = gltfDocument.AppendFromFile(text, state);
        if (error != Error.Ok)
        {
            GD.PushWarning($"WildernessAssets: GltfDocument.AppendFromFile failed for '{resPath}' ({error}).");
            return list;
        }
        Node node = gltfDocument.GenerateScene(state);
        if (node == null)
        {
            GD.PushWarning("WildernessAssets: GltfDocument.GenerateScene returned null for '" + resPath + "'.");
            return list;
        }
        try
        {
            CollectMeshInstances(node, Transform3D.Identity, isRoot: true, excludeNameSubstr, list);
            System.Collections.Generic.Dictionary<Mesh, Mesh> dictionary = new System.Collections.Generic.Dictionary<Mesh, Mesh>();
            for (int i = 0; i < list.Count; i++)
            {
                var (mesh, item) = list[i];
                if (!dictionary.TryGetValue(mesh, out var value))
                {
                    NormalizeGltfMaterials(mesh, alphaScissor, forceAlphaScissor);
                    value = generateLods ? GenerateHardwareLods(mesh,
                        resPath.StartsWith("res://assets/models/colorado_conifer/", StringComparison.Ordinal)) : mesh;
                    dictionary[mesh] = value;
                }
                list[i] = (value, item);
            }
        }
        finally
        {
            node.Free();
        }
        if (list.Count == 0)
        {
            GD.PushWarning("WildernessAssets: no MeshInstance3D nodes found in '" + resPath + "'.");
        }
        return list;
    }

    private static void CollectMeshInstances(Node node, Transform3D parentToRoot, bool isRoot, string excludeNameSubstr, List<(Mesh Mesh, Transform3D ToRoot)> output)
    {
        Transform3D transform3D = (isRoot ? Transform3D.Identity : ((node is Node3D node3D) ? (parentToRoot * node3D.Transform) : parentToRoot));
        if (node is MeshInstance3D { Mesh: not null } meshInstance3D && (string.IsNullOrEmpty(excludeNameSubstr) || !meshInstance3D.Name.ToString().Contains(excludeNameSubstr, StringComparison.OrdinalIgnoreCase)))
        {
            output.Add((meshInstance3D.Mesh, transform3D));
        }
        foreach (Node child in node.GetChildren())
        {
            CollectMeshInstances(child, transform3D, isRoot: false, excludeNameSubstr, output);
        }
    }

    private static MeshAsset[] BuildDecimatedFoliageAssetArray(MeshAsset[] sources, float keepFraction, float expandScale)
    {
        if (sources == null || sources.Length == 0)
            return Array.Empty<MeshAsset>();
        var result = new MeshAsset[sources.Length];
        for (int i = 0; i < sources.Length; i++)
            result[i] = BuildDecimatedFoliageAsset(sources[i], keepFraction, expandScale);
        return result;
    }

    private static MeshAsset BuildDecimatedFoliageAsset(MeshAsset source, float keepFraction, float expandScale)
    {
        if (source == null || source.Parts == null || source.Parts.Count == 0)
            return source;

        var newParts = new List<(Mesh Mesh, Transform3D LocalTransform)>(source.Parts.Count);
        for (int p = 0; p < source.Parts.Count; p++)
        {
            (Mesh mesh, Transform3D xform) = source.Parts[p];
            newParts.Add((DecimateFoliageCardSurfaces(mesh, keepFraction, expandScale), xform));
        }

        return new MeshAsset
        {
            Parts = newParts,
            NativeHeightM = source.NativeHeightM,
            NativeSpanM = source.NativeSpanM,
            NativeMaxHorizRadiusM = source.NativeMaxHorizRadiusM,
            NativeTrunkBaseRadiusM = source.NativeTrunkBaseRadiusM,
            NativeTrunkBaseOffsetXZ = source.NativeTrunkBaseOffsetXZ,
            NativeSizeM = source.NativeSizeM,
            RootPlungeM = source.RootPlungeM,
            RootBarkMaterial = source.RootBarkMaterial,
        };
    }

    // Needles and leaves are clipped polygons with interior vertices. Triangles
    // sharing a vertex must remain together, regardless of index-buffer order.
    private static int[] FoliagePatchIds(int vertexCount, int[] triangles, out int patchCount)
    {
        var parents = new int[vertexCount];
        Array.Fill(parents, -1);
        foreach (int v in triangles)
            parents[v] = v;

        int Find(int v)
        {
            while (parents[v] != v)
            {
                parents[v] = parents[parents[v]];
                v = parents[v];
            }
            return v;
        }
        for (int i = 0; i < triangles.Length; i += 3)
        {
            int root = Find(triangles[i]);
            parents[Find(triangles[i + 1])] = root;
            parents[Find(triangles[i + 2])] = root;
        }
        var ids = new int[vertexCount];
        var rootIds = new int[vertexCount];
        Array.Fill(rootIds, -1);
        patchCount = 0;
        for (int v = 0; v < vertexCount; v++)
        {
            if (parents[v] < 0) { ids[v] = -1; continue; }
            int root = Find(v);
            if (rootIds[root] < 0) rootIds[root] = patchCount++;
            ids[v] = rootIds[root];
        }
        return ids;
    }

    private static Mesh DecimateFoliageCardSurfaces(Mesh mesh, float keepFraction, float expandScale)
    {
        if (mesh is not ArrayMesh arrayMesh)
            return mesh;
        int surfaceCount = arrayMesh.GetSurfaceCount();
        if (surfaceCount == 0)
            return mesh;

        bool anyFoliageSurface = false;
        bool anyColorAttr = false;
        for (int s = 0; s < surfaceCount; s++)
        {
            if (arrayMesh.SurfaceGetMaterial(s) is StandardMaterial3D sm
                && (sm.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor
                    || sm.Transparency == BaseMaterial3D.TransparencyEnum.Alpha))
            {
                anyFoliageSurface = true;
            }
            if ((arrayMesh.SurfaceGetFormat(s) & Mesh.ArrayFormat.FormatColor) != 0)
                anyColorAttr = true;
        }
        if (!anyFoliageSurface)
            return mesh;

        uint keepCutoff = (uint)Math.Clamp((int)MathF.Round(keepFraction * 256.0f), 1, 256);
        // Simplify wood separately. Foliage LODs drop whole cards to preserve UVs and silhouettes.
        var directBuilt = new ArrayMesh();

        void AddBuiltSurface(int sIdx, Mesh.PrimitiveType pType, global::Godot.Collections.Array surfArr, Material m, string sName, bool allowSolidLod, List<int> treePatches = null)
        {
            if (allowSolidLod && !anyColorAttr && pType == Mesh.PrimitiveType.Triangles && !IsAlphaFoliageSurfaceMaterial(m))
            {
                Vector3[] vArr = surfArr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                if (vArr != null && vArr.Length > 200)
                {
                    var imp = new ImporterMesh();
                    imp.AddSurface(pType, surfArr, null, null, m, sName, 0uL);
                    imp.GenerateLods(Mathf.DegToRad(25f), Mathf.DegToRad(60f), new global::Godot.Collections.Array());
                    int lodCount = imp.GetSurfaceLodCount(0);
                    if (lodCount > 0)
                    {
                        var lodDict = new global::Godot.Collections.Dictionary();
                        for (int l = 0; l < lodCount; l++)
                        {
                            float lodSize = imp.GetSurfaceLodSize(0, l);
                            int[] lodIndices = imp.GetSurfaceLodIndices(0, l);
                            if (lodIndices != null && lodIndices.Length >= 3)
                                lodDict[lodSize] = lodIndices;
                        }
                        if (lodDict.Count > 0)
                        {
                            directBuilt.AddSurfaceFromArrays(pType, imp.GetSurfaceArrays(0), null, lodDict, (Mesh.ArrayFormat)0L);
                            directBuilt.SurfaceSetName(sIdx, sName);
                            if (m != null) directBuilt.SurfaceSetMaterial(sIdx, m);
                            return;
                        }
                    }
                }
            }
            if (pType == Mesh.PrimitiveType.Triangles && IsAlphaFoliageSurfaceMaterial(m)
                && surfArr[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil)
            {
                var cards = BuildCardPreservingLodDict(surfArr[(int)Mesh.ArrayType.Index].AsInt32Array(),
                    surfArr[(int)Mesh.ArrayType.Vertex].AsVector3Array(), treePatches: treePatches);
                if (cards != null && cards.Count > 0)
                {
                    directBuilt.AddSurfaceFromArrays(pType, surfArr, null, cards, (Mesh.ArrayFormat)0L);
                    directBuilt.SurfaceSetName(sIdx, sName);
                    directBuilt.SurfaceSetMaterial(sIdx, m);
                    return;
                }
            }
            AppendArrayMeshSurface(directBuilt, sIdx, pType, surfArr, m, sName);
        }

        for (int s = 0; s < surfaceCount; s++)
        {
            Mesh.PrimitiveType primType = arrayMesh.SurfaceGetPrimitiveType(s);
            Material mat = arrayMesh.SurfaceGetMaterial(s);
            string surfName = arrayMesh.SurfaceGetName(s);
            global::Godot.Collections.Array srcArrays = arrayMesh.SurfaceGetArrays(s);
            if (primType != Mesh.PrimitiveType.Triangles || srcArrays == null || srcArrays.Count == 0)
                return mesh;

            bool isFoliage = mat is StandardMaterial3D sm
                && (sm.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor
                    || sm.Transparency == BaseMaterial3D.TransparencyEnum.Alpha);

            if (!isFoliage)
            {
                AddBuiltSurface(s, primType, srcArrays, mat, surfName, allowSolidLod: true);
                continue;
            }

            Vector3[] srcVerts = srcArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            int[] srcIdx = srcArrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            if (srcVerts == null || srcVerts.Length == 0 || srcIdx == null || srcIdx.Length < 6)
            {
                AddBuiltSurface(s, primType, srcArrays, mat, surfName, allowSolidLod: false);
                continue;
            }

            Vector3[] srcNormals = srcArrays[(int)Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil
                ? srcArrays[(int)Mesh.ArrayType.Normal].AsVector3Array() : null!;
            float[] srcTangents = srcArrays[(int)Mesh.ArrayType.Tangent].VariantType != Variant.Type.Nil
                ? srcArrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array() : null!;
            Color[] srcColors = srcArrays[(int)Mesh.ArrayType.Color].VariantType != Variant.Type.Nil
                ? srcArrays[(int)Mesh.ArrayType.Color].AsColorArray() : null!;
            Vector2[] srcUv = srcArrays[(int)Mesh.ArrayType.TexUV].VariantType != Variant.Type.Nil
                ? srcArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array() : null!;
            Vector2[] srcUv2 = srcArrays[(int)Mesh.ArrayType.TexUV2].VariantType != Variant.Type.Nil
                ? srcArrays[(int)Mesh.ArrayType.TexUV2].AsVector2Array() : null!;

            int estVerts = (int)(srcVerts.Length * keepFraction) + 64;
            var outVerts = new List<Vector3>(estVerts);
            var outNormals = srcNormals != null ? new List<Vector3>(estVerts) : null!;
            var outTangents = srcTangents != null ? new List<float>(estVerts * 4) : null!;
            var outColors = srcColors != null ? new List<Color>(estVerts) : null!;
            var outUv = srcUv != null ? new List<Vector2>(estVerts) : null!;
            var outUv2 = srcUv2 != null ? new List<Vector2>(estVerts) : null!;
            var outIdx = new List<int>((int)(srcIdx.Length * keepFraction) + 64);

            int[] patches = FoliagePatchIds(srcVerts.Length, srcIdx, out int patchCount);
            var centers = new Vector3[patchCount];
            var counts = new int[patchCount];
            for (int v = 0; v < patches.Length; v++)
            {
                int p = patches[v];
                if (p < 0) continue;
                centers[p] += srcVerts[v];
                counts[p]++;
            }

            var retained = new int[patchCount];
            int kept = 0;
            for (int p = 0; p < patchCount; p++)
            {
                centers[p] /= counts[p];
                uint rank = (((uint)p + 1u) * 2654435761u) >> 24;
                retained[p] = rank < keepCutoff ? kept++ : -1;
            }

            var vertexMap = new int[srcVerts.Length];
            var treePatches = new List<int>(estVerts);
            for (int v = 0; v < srcVerts.Length; v++)
            {
                int p = patches[v];
                if (p < 0 || retained[p] < 0) continue;
                vertexMap[v] = outVerts.Count;
                treePatches.Add(retained[p]);
                outVerts.Add(centers[p] + (srcVerts[v] - centers[p]) * expandScale);
                if (outNormals != null) outNormals.Add(srcNormals[v]);
                if (outTangents != null)
                    for (int j = 0; j < 4; j++) outTangents.Add(srcTangents[4 * v + j]);
                if (outColors != null) outColors.Add(srcColors[v]);
                if (outUv != null) outUv.Add(srcUv[v]);
                if (outUv2 != null) outUv2.Add(srcUv2[v]);
            }
            foreach (int v in srcIdx)
                if (retained[patches[v]] >= 0)
                    outIdx.Add(vertexMap[v]);

            if (outIdx.Count == 0)
            {
                AddBuiltSurface(s, primType, srcArrays, mat, surfName, allowSolidLod: false);
                continue;
            }

            var dstArrays = new global::Godot.Collections.Array();
            dstArrays.Resize((int)Mesh.ArrayType.Max);
            Vector3[] outVertsArr = outVerts.ToArray();
            int[] outIdxArr = outIdx.ToArray();
            dstArrays[(int)Mesh.ArrayType.Vertex] = outVertsArr;
            if (outNormals != null) dstArrays[(int)Mesh.ArrayType.Normal] = outNormals.ToArray();
            if (outTangents != null) dstArrays[(int)Mesh.ArrayType.Tangent] = outTangents.ToArray();
            if (outColors != null) dstArrays[(int)Mesh.ArrayType.Color] = outColors.ToArray();
            if (outUv != null) dstArrays[(int)Mesh.ArrayType.TexUV] = outUv.ToArray();
            if (outUv2 != null) dstArrays[(int)Mesh.ArrayType.TexUV2] = outUv2.ToArray();
            dstArrays[(int)Mesh.ArrayType.Index] = outIdxArr;

            AddBuiltSurface(s, primType, dstArrays, mat, surfName,
                allowSolidLod: false, treePatches: treePatches);
        }

        return directBuilt.GetSurfaceCount() == surfaceCount ? directBuilt : mesh;
    }

    private static bool IsAlphaFoliageSurfaceMaterial(Material mat)
    {
        if (mat is StandardMaterial3D std)
            return std.Transparency != BaseMaterial3D.TransparencyEnum.Disabled;
        if (mat is ShaderMaterial sm && sm.Shader != null)
        {
            string code = sm.Shader.Code ?? "";
            return code.Contains("ALPHA_SCISSOR_THRESHOLD", StringComparison.Ordinal)
                || code.Contains("u_alpha_scissor", StringComparison.Ordinal);
        }
        return false;
    }

    // The shared Colorado crown has disconnected, open-ended tubes at its base.
    // Keep the complete bole down to its buried ring. Only terrain-fitted runners
    // supply exposed roots. Restrict removal to whole disconnected components.
    private static void PrepareConiferStem(global::Godot.Collections.Array arrays)
    {
        Vector3[] points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        int[] faces = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        if (faces == null || faces.Length == 0) return;
        Vector2[] uv = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        var attached = new bool[points.Length];
        var branch = new bool[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            attached[i] = points[i].Y >= 0.20f || points[i].Y <= -0.30f;
            // Each stub begins its own UV chart above the buttress.
            branch[i] = points[i].Y >= 1.05f && uv[i].Y == 0f;
        }

        bool changed;
        do
        {
            changed = false;
            for (int i = 0; i < faces.Length; i += 3)
            {
                int a = faces[i], b = faces[i + 1], c = faces[i + 2];
                if (branch[a] != branch[b] || branch[b] != branch[c])
                {
                    branch[a] = branch[b] = branch[c] = true;
                    changed = true;
                }
                if (attached[a] == attached[b] && attached[b] == attached[c]) continue;
                attached[a] = attached[b] = attached[c] = true;
                changed = true;
            }
        } while (changed);

        int count = 0;
        foreach (int v in faces)
            if (attached[v]) faces[count++] = v;
        if (count > 0 && count < faces.Length)
        {
            Array.Resize(ref faces, count);
            arrays[(int)Mesh.ArrayType.Index] = faces;
        }

        // Taper the valleys between buttresses into the lowest metre of the bole.
        // Use the angular derivative of the fluting for the shading normals [D].
        Vector3[] normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 p = points[i];
            if (!attached[i]) continue;
            Vector3 radial = new Vector3(p.X, 0, p.Z).Normalized();
            if (p.Y >= 1.05f)
            {
                if (branch[i])
                {
                    float outside = new Vector2(p.X, p.Z).Length() - (0.50f - p.Y * 0.024f);
                    float collar = MathF.Exp(-outside * outside / 0.0081f);
                    points[i] += normals[i] * (0.024f * collar);
                    normals[i] = normals[i].Lerp(radial, 0.64f * collar).Normalized();
                    uv[i].X *= 0.10f;
                }
                continue;
            }
            float theta = MathF.Atan2(p.Z, p.X);
            float t = (1.05f - p.Y) / 1.51f;
            float groove = 0.055f * MathF.Cos(4 * theta) + 0.018f * MathF.Sin(7 * theta);
            float slope = -0.220f * MathF.Sin(4 * theta) + 0.126f * MathF.Cos(7 * theta);
            points[i] += radial * ((groove - 0.055f) * t);
            Vector3 around = new Vector3(-radial.Z, 0, radial.X);
            normals[i] = (radial - around * (slope * t / p.Length())
                + Vector3.Up * (0.16f + groove / 1.51f)).Normalized();
        }
        arrays[(int)Mesh.ArrayType.Vertex] = points;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.TexUV] = uv;
    }

    private static Mesh GenerateHardwareLods(Mesh mesh, bool coloradoConifer = false)
    {
        if (!(mesh is ArrayMesh arrayMesh))
        {
            return mesh;
        }
        int surfaceCount = arrayMesh.GetSurfaceCount();
        if (surfaceCount == 0)
        {
            return mesh;
        }

        bool anyEligibleSolid = false;
        bool allEligibleSolid = true;
        int solidVerts = 0;
        var eligible = new bool[surfaceCount];
        for (int i = 0; i < surfaceCount; i++)
        {
            Mesh.PrimitiveType primitiveType = arrayMesh.SurfaceGetPrimitiveType(i);
            Material mat = arrayMesh.SurfaceGetMaterial(i);
            int vLen = arrayMesh.SurfaceGetArrayLen(i);
            bool isSolid = primitiveType == Mesh.PrimitiveType.Triangles
                && !IsAlphaFoliageSurfaceMaterial(mat)
                && vLen > 200;
            eligible[i] = isSolid;
            if (isSolid)
            {
                anyEligibleSolid = true;
                solidVerts += vLen;
            }
            else
            {
                allEligibleSolid = false;
            }
        }
        if (!anyEligibleSolid || solidVerts <= 200)
        {
            return mesh;
        }

        if (allEligibleSolid)
        {
            ImporterMesh importerMesh = new ImporterMesh();
            for (int j = 0; j < surfaceCount; j++)
            {
                global::Godot.Collections.Array array = arrayMesh.SurfaceGetArrays(j);
                if (array == null || array.Count == 0)
                    return mesh;
                importerMesh.AddSurface(Mesh.PrimitiveType.Triangles, array, null, null, arrayMesh.SurfaceGetMaterial(j), arrayMesh.SurfaceGetName(j), 0uL);
            }
            importerMesh.GenerateLods(Mathf.DegToRad(25f), Mathf.DegToRad(60f), new global::Godot.Collections.Array());
            ArrayMesh mesh2 = importerMesh.GetMesh();
            return (mesh2 != null && mesh2.GetSurfaceCount() == surfaceCount) ? mesh2 : mesh;
        }

        // Mixed mesh (e.g., solid tree trunk + 2D alpha leaf cards): generate 25-deg LODs ONLY on solid opaque
        // surfaces and keep all 2D alpha foliage cards verbatim so leaf cards never collapse or pop.
        var dst = new ArrayMesh();
        for (int j = 0; j < surfaceCount; j++)
        {
            Mesh.PrimitiveType primitiveType = arrayMesh.SurfaceGetPrimitiveType(j);
            Material mat = arrayMesh.SurfaceGetMaterial(j);
            string surfName = arrayMesh.SurfaceGetName(j);
            global::Godot.Collections.Array array = arrayMesh.SurfaceGetArrays(j);
            if (array == null || array.Count == 0)
                return mesh;

            if (!eligible[j])
            {
                dst.AddSurfaceFromArrays(primitiveType, array, null, null, (Mesh.ArrayFormat)0L);
                dst.SurfaceSetName(j, surfName);
                if (mat != null) dst.SurfaceSetMaterial(j, mat);
                continue;
            }

            if (coloradoConifer && j == 0)
                PrepareConiferStem(array);
            var imp = new ImporterMesh();
            imp.AddSurface(primitiveType, array, null, null, mat, surfName, 0uL);
            imp.GenerateLods(Mathf.DegToRad(25f), Mathf.DegToRad(60f), new global::Godot.Collections.Array());
            int lodCount = imp.GetSurfaceLodCount(0);
            if (lodCount > 0)
            {
                var lodDict = new global::Godot.Collections.Dictionary();
                for (int l = 0; l < lodCount; l++)
                {
                    float lodSize = imp.GetSurfaceLodSize(0, l);
                    int[] lodIndices = imp.GetSurfaceLodIndices(0, l);
                    if (lodIndices != null && lodIndices.Length >= 3)
                        lodDict[lodSize] = lodIndices;
                }
                dst.AddSurfaceFromArrays(primitiveType, imp.GetSurfaceArrays(0), null, lodDict.Count > 0 ? lodDict : null, (Mesh.ArrayFormat)0L);
            }
            else
            {
                dst.AddSurfaceFromArrays(primitiveType, array, null, null, (Mesh.ArrayFormat)0L);
            }
            dst.SurfaceSetName(j, surfName);
            if (mat != null) dst.SurfaceSetMaterial(j, mat);
        }
        return dst.GetSurfaceCount() == surfaceCount ? dst : mesh;
    }

    private static void NormalizeGltfMaterials(Mesh mesh, float alphaScissor, bool forceAlphaScissor)
    {
        int surfaceCount = mesh.GetSurfaceCount();
        for (int i = 0; i < surfaceCount; i++)
        {
            Material material = mesh.SurfaceGetMaterial(i);
            if (material is StandardMaterial3D standardMaterial3D && (forceAlphaScissor || standardMaterial3D.Transparency == BaseMaterial3D.TransparencyEnum.Alpha || standardMaterial3D.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor))
            {
                standardMaterial3D.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                standardMaterial3D.AlphaScissorThreshold = alphaScissor;
                standardMaterial3D.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                if (standardMaterial3D.Roughness < 0.8f)
                {
                    standardMaterial3D.Roughness = 0.85f;
                }
            }
        }
    }

    private static void TintMeshMaterials(Mesh mesh, Color albedoMultiplier, HashSet<Material> visited = null)
    {
        int surfaceCount = mesh.GetSurfaceCount();
        for (int i = 0; i < surfaceCount; i++)
        {
            if (mesh.SurfaceGetMaterial(i) is StandardMaterial3D standardMaterial3D && (visited == null || visited.Add(standardMaterial3D)))
            {
                standardMaterial3D.AlbedoColor = new Color(standardMaterial3D.AlbedoColor.R * albedoMultiplier.R, standardMaterial3D.AlbedoColor.G * albedoMultiplier.G, standardMaterial3D.AlbedoColor.B * albedoMultiplier.B, standardMaterial3D.AlbedoColor.A);
            }
        }
    }

    private static void ClampMatteAsset(MeshAsset asset, float minRoughness, float maxSpecular, bool clearRoughnessMap)
    {
        if (asset == null)
        {
            return;
        }
        foreach (var part in asset.Parts)
        {
            Mesh item = part.Mesh;
            int surfaceCount = item.GetSurfaceCount();
            for (int i = 0; i < surfaceCount; i++)
            {
                if (item.SurfaceGetMaterial(i) is StandardMaterial3D standardMaterial3D)
                {
                    standardMaterial3D.Roughness = MathF.Max(standardMaterial3D.Roughness, minRoughness);
                    standardMaterial3D.Metallic = 0f;
                    standardMaterial3D.MetallicSpecular = MathF.Min(standardMaterial3D.MetallicSpecular, maxSpecular);
                    if (clearRoughnessMap)
                    {
                        standardMaterial3D.RoughnessTexture = null;
                        standardMaterial3D.OrmTexture = null;
                    }
                }
            }
        }
    }

    private static void TintMeshAsset(MeshAsset asset, Color albedoMultiplier, HashSet<Material> visited)
    {
        if (asset == null)
        {
            return;
        }
        foreach (var part in asset.Parts)
        {
            Mesh item = part.Mesh;
            int surfaceCount = item.GetSurfaceCount();
            for (int i = 0; i < surfaceCount; i++)
            {
                if (item.SurfaceGetMaterial(i) is StandardMaterial3D standardMaterial3D && visited.Add(standardMaterial3D))
                {
                    standardMaterial3D.AlbedoColor = new Color(standardMaterial3D.AlbedoColor.R * albedoMultiplier.R, standardMaterial3D.AlbedoColor.G * albedoMultiplier.G, standardMaterial3D.AlbedoColor.B * albedoMultiplier.B, standardMaterial3D.AlbedoColor.A);
                }
            }
        }
    }

    private static void HarmonizeFoliageMaterials(MeshAsset[] assets, Color albedoMultiplier, float roughness, float metallicSpecular, HashSet<Material> visited, bool enableBacklight = false)
    {
        if (assets == null)
        {
            return;
        }
        foreach (MeshAsset meshAsset in assets)
        {
            if (meshAsset == null)
            {
                continue;
            }
            foreach (var part in meshAsset.Parts)
            {
                Mesh item = part.Mesh;
                int surfaceCount = item.GetSurfaceCount();
                for (int j = 0; j < surfaceCount; j++)
                {
                    if (item.SurfaceGetMaterial(j) is StandardMaterial3D standardMaterial3D && visited.Add(standardMaterial3D))
                    {
                        standardMaterial3D.AlbedoColor = new Color(standardMaterial3D.AlbedoColor.R * albedoMultiplier.R, standardMaterial3D.AlbedoColor.G * albedoMultiplier.G, standardMaterial3D.AlbedoColor.B * albedoMultiplier.B, standardMaterial3D.AlbedoColor.A);
                        standardMaterial3D.Roughness = roughness;
                        standardMaterial3D.MetallicSpecular = metallicSpecular;
                        if (enableBacklight)
                        {
                            standardMaterial3D.BacklightEnabled = true;
                            standardMaterial3D.Backlight = new Color(0.24f, 0.28f, 0.14f);
                        }
                    }
                }
            }
        }
    }

    private static MeshAsset BakeRebasedAsset(List<(Mesh Mesh, Transform3D ToRoot)> parts, bool preserveStemOrigin = false)
    {
        float num = float.PositiveInfinity;
        float num2 = float.PositiveInfinity;
        float num3 = float.PositiveInfinity;
        float num4 = float.NegativeInfinity;
        float num5 = float.NegativeInfinity;
        float num6 = float.NegativeInfinity;
        foreach (var part in parts)
        {
            Mesh item = part.Mesh;
            Transform3D item2 = part.ToRoot;
            Aabb aabb = TransformAabb(item2, item.GetAabb());
            Vector3 position = aabb.Position;
            Vector3 vector = aabb.Position + aabb.Size;
            num = MathF.Min(num, position.X);
            num2 = MathF.Min(num2, position.Y);
            num3 = MathF.Min(num3, position.Z);
            num4 = MathF.Max(num4, vector.X);
            num5 = MathF.Max(num5, vector.Y);
            num6 = MathF.Max(num6, vector.Z);
        }
        // A snag's local origin is its basal ring center. Both standing and
        // downed wood must rotate around this axis even with asymmetric limbs.
        float num7 = preserveStemOrigin ? 0f : (num + num4) * 0.5f;
        float num8 = preserveStemOrigin ? 0f : (num3 + num6) * 0.5f;
        Transform3D transform3D = new Transform3D(Basis.Identity, new Vector3(0f - num7, 0f - num2, 0f - num8));
        List<(Mesh, Transform3D)> list = new List<(Mesh, Transform3D)>(parts.Count);
        foreach (var (item3, transform3D2) in parts)
        {
            list.Add((item3, transform3D * transform3D2));
        }
        float x = MathF.Max(0.005f, num4 - num);
        float num9 = MathF.Max(0.005f, num5 - num2);
        float num10 = MathF.Max(0.005f, num6 - num3);
        float trunkCutY = MathF.Min(1.25f, 0.12f * num9);
        bool useColumnSlice = num9 >= 4.0f;
        float colMinY = useColumnSlice ? MathF.Min(0.85f, 0.06f * num9) : 0f;
        float colMaxY = useColumnSlice ? MathF.Min(1.45f, 0.14f * num9) : MathF.Min(1.0f, 0.12f * num9);
        float maxHorizRSq = 0f;
        float trunkBaseRSq = 0f;
        float trunkSumX = 0f;
        float trunkSumZ = 0f;
        int trunkVertCount = 0;
        bool sawAnyVertex = false;
        bool sawTrunkVertex = false;
        foreach (var (m, xform) in list)
        {
            if (m == null) continue;
            int surfCount = m.GetSurfaceCount();
            for (int s = 0; s < surfCount; s++)
            {
                bool isFoliageSurf = m.SurfaceGetMaterial(s) is StandardMaterial3D sm
                    && (sm.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor
                        || sm.Transparency == BaseMaterial3D.TransparencyEnum.Alpha);
                global::Godot.Collections.Array arrays = m.SurfaceGetArrays(s);
                if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.Vertex)
                    continue;
                Vector3[] verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                if (verts == null || verts.Length == 0)
                    continue;
                for (int vi = 0; vi < verts.Length; vi++)
                {
                    Vector3 p = xform * verts[vi];
                    float rSq = p.X * p.X + p.Z * p.Z;
                    if (!sawAnyVertex || rSq > maxHorizRSq)
                    {
                        maxHorizRSq = rSq;
                        sawAnyVertex = true;
                    }
                    if (p.Y <= trunkCutY && (!sawTrunkVertex || rSq > trunkBaseRSq))
                    {
                        trunkBaseRSq = rSq;
                        sawTrunkVertex = true;
                    }
                    if (!isFoliageSurf && p.Y >= colMinY && p.Y <= colMaxY)
                    {
                        trunkSumX += p.X;
                        trunkSumZ += p.Z;
                        trunkVertCount++;
                    }
                }
            }
        }
        float maxHorizR = sawAnyVertex
            ? MathF.Sqrt(maxHorizRSq)
            : 0.5f * MathF.Sqrt(x * x + num10 * num10);
        float trunkBaseR = sawTrunkVertex
            ? MathF.Sqrt(trunkBaseRSq)
            : maxHorizR;
        Vector2 trunkBaseOffsetXZ = trunkVertCount > 0
            ? new Vector2(trunkSumX / trunkVertCount, trunkSumZ / trunkVertCount)
            : Vector2.Zero;
        return new MeshAsset
        {
            Parts = list,
            NativeHeightM = num9,
            NativeSpanM = MathF.Max(x, num10),
            NativeMaxHorizRadiusM = maxHorizR,
            NativeTrunkBaseRadiusM = trunkBaseR,
            NativeTrunkBaseOffsetXZ = preserveStemOrigin ? Vector2.Zero : trunkBaseOffsetXZ,
            NativeSizeM = new Vector3(x, num9, num10)
        };
    }

    private static Aabb TransformAabb(Transform3D xform, Aabb box)
    {
        Vector3 position = box.Position;
        Vector3 size = box.Size;
        Vector3 vector = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        Vector3 vector2 = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        for (int i = 0; i < 2; i++)
        {
            for (int j = 0; j < 2; j++)
            {
                for (int k = 0; k < 2; k++)
                {
                    Vector3 vector3 = new Vector3(position.X + ((i == 1) ? size.X : 0f), position.Y + ((j == 1) ? size.Y : 0f), position.Z + ((k == 1) ? size.Z : 0f));
                    Vector3 with = xform * vector3;
                    vector = vector.Min(with);
                    vector2 = vector2.Max(with);
                }
            }
        }
        return new Aabb(vector, vector2 - vector);
    }

    private static ImageTexture LoadHdriTexture(string resPath)
    {
        Image image = LoadImageFile(resPath)
            ?? throw new System.IO.FileNotFoundException($"Missing required HDRI texture: {resPath}");
        return ImageTexture.CreateFromImage(image);
    }

    private static Image LoadImageFile(string resPath)
    {
        string text = ProjectSettings.GlobalizePath(resPath);
        if (!System.IO.File.Exists(text))
        {
            GD.PushWarning($"WildernessAssets: missing texture '{resPath}' ({text}).");
            return null;
        }
        Image image = Image.LoadFromFile(text);
        if (image == null || image.IsEmpty())
        {
            GD.PushWarning("WildernessAssets: failed to load image '" + resPath + "'.");
            return null;
        }
        return image;
    }

    public void LoadSnowBenchOnly()
    {
        s_groundSeamMaterials.Clear();
        TerrainMaterial = BuildTerrainMaterial(snowBenchOnly: true);
        ClearSkyHdri = LoadHdriTexture("res://assets/hdri/clear_sky.hdr");
    }

    internal const string SnowAtlasCode = @"
void snow_atlas(vec2 world_xz, float freshness, inout vec3 color, inout vec3 wn) {
    mat2 rot = mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8));
    vec2 uv = world_xz * 0.525;
    vec2 uv2 = rot * world_xz * 0.19;
    vec3 scan = mix(texture(albedo_arr, vec3(uv, 3.0)).rgb,
                    texture(albedo_arr, vec3(uv2, 3.0)).rgb, 0.35);
    float aged = 1.0 - smoothstep(0.05, 0.50, freshness);
    vec3 bulk = mix(color, vec3(0.68, 0.72, 0.78), 0.45 * aged);
    float residual = dot(scan, vec3(0.2126, 0.7152, 0.0722)) - 0.377;
    color = clamp(bulk + vec3(residual * 0.65), vec3(0.0), vec3(1.0));

    // Remove the measured mean inclination of the scan. Register both
    // projections in world space before applying their tangent perturbation.
    vec2 center = vec2(0.575, 0.576);
    // OpenGL tangent Y points up the image, opposite projected +Z.
    vec2 xy = (texture(normal_arr, vec3(uv, 3.0)).rg - center) * vec2(1.0, -1.0);
    vec2 xy2 = (texture(normal_arr, vec3(uv2, 3.0)).rg - center) * vec2(1.0, -1.0);
    vec2 slope = mix(xy, transpose(rot) * xy2, 0.35) * 2.0;
    vec3 delta = vec3(slope.x, 0.0, slope.y);
    wn = normalize(wn + (delta - wn * dot(delta, wn)) * mix(0.46, 0.78, aged));
}
";

    private static ShaderMaterial BuildTerrainMaterial(bool snowBenchOnly = false)
    {
        Texture2DArray albedoArr = BuildGroundTextureArray("_diff.jpg", new Color(0.35f, 0.42f, 0.28f), snowBenchOnly);
        Texture2DArray normalArr = BuildGroundTextureArray("_nor.jpg", new Color(0.5f, 0.5f, 1.0f), snowBenchOnly);
        TerrainAlbedoArray = albedoArr;
        TerrainNormalArray = normalArr;

        var shader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

#include ""res://Shaders/rockies_lighting.gdshaderinc""

uniform sampler2DArray albedo_arr : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2DArray normal_arr : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
" + SnowAtlasCode + @"
uniform sampler2D u_dyn_surface_tex : filter_linear, repeat_disable;
uniform vec2 u_dyn_surface_origin_xz = vec2(0.0, 0.0);
uniform float u_dyn_surface_span_m = 128.0;
uniform sampler2D u_surf_hydro_tex : filter_linear, repeat_disable;
uniform vec4 u_surf_hydro_origin_span = vec4(0.0, 0.0, 0.001953125, 0.0);
uniform float u_asl_datum_m = 2400.0;
uniform float u_asl_scale = 1.0;
uniform float u_asl_y_offset_m = 0.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
uniform float u_snow_cover = 0.0;
uniform float u_snow_melt = 0.5;
uniform float u_snow_freshness = 0.75;
uniform vec2 u_wind_dir_xz = vec2(0.97, 0.24);
uniform float u_wind_speed_mps = 4.0;
uniform sampler2D u_snow_track_tex : filter_linear, repeat_disable;
uniform vec2 u_snow_track_origin_xz = vec2(0.0, 0.0);
uniform float u_snow_track_span_m = 20.0;
uniform float u_snow_track_enabled = 0.0;
uniform sampler2D u_snow_track_far_tex : filter_linear, repeat_disable;
uniform vec2 u_snow_track_far_origin_xz = vec2(0.0, 0.0);
uniform float u_snow_track_far_span_m = 128.0;
uniform sampler2D u_clod_shadow_tex : filter_linear, repeat_disable;
uniform float u_clod_shadow_enabled = 0.0;
uniform vec3 u_sun_dir = vec3(0.45, 0.72, 0.53);
uniform float u_sun_direct_frac = 0.85;
uniform float u_grass_curing_frac = 0.25;
uniform vec2 u_grass_fade_m = vec2(27.0, 54.0);
uniform vec4 u_grass_ring = vec4(0.0, 0.0, 1.0, 2.0);
uniform float u_impostor_fade_in_m = 276.0;
uniform float u_impostor_fade_out_m = 1320.0;

varying vec4 v_w0;
varying vec4 v_w1;
varying vec3 v_world_norm;
varying vec3 v_world_pos;
varying vec3 v_tri_pos;
varying vec2 v_eco;
varying vec4 v_snow_info;
varying vec2 v_bank_slope;
varying vec3 v_tree_well;
varying float v_grass_cover;
varying vec2 v_bare_grad;

float hash31(vec3 p) {
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.x + p.y) * p.z);
}

float vnoise3(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    float n000 = hash31(i + vec3(0.0, 0.0, 0.0));
    float n100 = hash31(i + vec3(1.0, 0.0, 0.0));
    float n010 = hash31(i + vec3(0.0, 1.0, 0.0));
    float n110 = hash31(i + vec3(1.0, 1.0, 0.0));
    float n001 = hash31(i + vec3(0.0, 0.0, 1.0));
    float n101 = hash31(i + vec3(1.0, 0.0, 1.0));
    float n011 = hash31(i + vec3(0.0, 1.0, 1.0));
    float n111 = hash31(i + vec3(1.0, 1.0, 1.0));
    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);
    float nxy0 = mix(nx00, nx10, u.y);
    float nxy1 = mix(nx01, nx11, u.y);
    return mix(nxy0, nxy1, u.z);
}

float fbm4(vec3 p) {
    float v = 0.0;
    float a = 0.50;
    for (int i = 0; i < 4; i++) {
        v += a * vnoise3(p);
        p = p * 2.13 + vec3(17.3, 31.7, 11.1);
        a *= 0.50;
    }
    return v;
}

vec3 hash33(vec3 p) {
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.xxy + p.yxx) * p.zyx);
}

vec2 voronoi3_edge(vec3 p) {
    vec3 n = floor(p);
    vec3 f = fract(p);
    float d1 = 8.0;
    float d2 = 8.0;
    float cid = 0.0;
    for (int k = -1; k <= 1; k++) {
        for (int j = -1; j <= 1; j++) {
            for (int i = -1; i <= 1; i++) {
                vec3 g = vec3(float(i), float(j), float(k));
                vec3 o = hash33(n + g);
                vec3 r = g + (0.12 + 0.76 * o) - f;
                float d = dot(r, r);
                if (d < d1) {
                    d2 = d1;
                    d1 = d;
                    cid = o.x;
                } else if (d < d2) {
                    d2 = d;
                }
            }
        }
    }
    return vec2(sqrt(d2) - sqrt(d1), cid);
}

vec2 voronoi3(vec3 p) {
    vec3 n = floor(p);
    vec3 f = fract(p);
    float min_d = 8.0;
    float cell_id = 0.0;
    for (int k = -1; k <= 1; k++) {
        for (int j = -1; j <= 1; j++) {
            for (int i = -1; i <= 1; i++) {
                vec3 g = vec3(float(i), float(j), float(k));
                vec3 o = hash33(n + g);
                vec3 r = g + (0.15 + 0.70 * o) - f;
                float d = dot(r, r);
                if (d < min_d) {
                    min_d = d;
                    cell_id = o.x;
                }
            }
        }
    }
    return vec2(sqrt(min_d), cell_id);
}

void eval_lichen_scan(vec3 p, float world_ny, float keep, vec3 lichen_alb, out vec3 out_col, out float out_mask) {
    // Exposed rock controls the footprint. Local texture and mineral boundaries
    // come from the same scan as the normal, so the lighting follows the crust.
    float patchiness = fbm4(p * 0.82 + vec3(4.2, 1.8, 7.3));
    float exposure = smoothstep(0.12, 0.52, world_ny);
    float y = dot(lichen_alb, vec3(0.2126, 0.7152, 0.0722));
    float pale = smoothstep(0.048, 0.16, y);
    float crust = smoothstep(0.27, 0.56, patchiness + 0.20 * pale);
    out_mask = keep * exposure * crust;
    out_col = lichen_alb * (1.0 + 0.65 * (1.0 - pale));
}

vec3 hash23(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yxz + 33.33);
    return fract((p3.xxy + p3.yzz) * p3.zyx);
}

// Scan green points up the image. Terrain V and its bitangent point
// down the image, so convert before pulling a normal through UV rotation.
mat2 ground_macro_rotation() {
    return mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8));
}

void sample_stochastic_layer(vec2 uv, vec2 duv_dx, vec2 duv_dy, float layer, out vec3 out_alb, out vec3 out_nrm) {
    vec2 uv_w = uv + vec2(sin(uv.y * 0.35), cos(uv.x * 0.31)) * 0.25;

    mat2 skew = mat2(vec2(1.0, 0.0), vec2(-0.57735027, 1.15470054));
    vec2 p = skew * uv_w;
    vec2 ip = floor(p);
    vec2 fp = fract(p);

    vec2 i1, i2, i3;
    vec3 bw;
    if (fp.x + fp.y <= 1.0) {
        i1 = ip;
        i2 = ip + vec2(1.0, 0.0);
        i3 = ip + vec2(0.0, 1.0);
        bw = vec3(1.0 - fp.x - fp.y, fp.x, fp.y);
    } else {
        i1 = ip + vec2(1.0, 1.0);
        i2 = ip + vec2(1.0, 0.0);
        i3 = ip + vec2(0.0, 1.0);
        bw = vec3(fp.x + fp.y - 1.0, 1.0 - fp.y, 1.0 - fp.x);
    }

    bw = pow(max(bw, vec3(0.0)), vec3(3.0));
    bw /= max(bw.x + bw.y + bw.z, 0.0001);

    vec3 h1 = hash23(i1);
    float ang1 = h1.z * 6.2831853;
    float c1 = cos(ang1);
    float s1 = sin(ang1);
    mat2 R1 = mat2(vec2(c1, s1), vec2(-s1, c1));
    vec2 uv1 = R1 * uv_w + h1.xy;
    float jit1 = mix(0.91, 1.09, fract((h1.x * 19.31 + h1.y * 37.13) * 7.13));
    vec3 a1 = textureGrad(albedo_arr, vec3(uv1, layer), R1 * duv_dx, R1 * duv_dy).rgb * jit1;
    vec3 n1 = textureGrad(normal_arr, vec3(uv1, layer), R1 * duv_dx, R1 * duv_dy).rgb * 2.0 - 1.0;
    n1.xy = transpose(R1) * vec2(n1.x, -n1.y);

    vec3 h2 = hash23(i2);
    float ang2 = h2.z * 6.2831853;
    float c2 = cos(ang2);
    float s2 = sin(ang2);
    mat2 R2 = mat2(vec2(c2, s2), vec2(-s2, c2));
    vec2 uv2 = R2 * uv_w + h2.xy;
    float jit2 = mix(0.91, 1.09, fract((h2.x * 19.31 + h2.y * 37.13) * 7.13));
    vec3 a2 = textureGrad(albedo_arr, vec3(uv2, layer), R2 * duv_dx, R2 * duv_dy).rgb * jit2;
    vec3 n2 = textureGrad(normal_arr, vec3(uv2, layer), R2 * duv_dx, R2 * duv_dy).rgb * 2.0 - 1.0;
    n2.xy = transpose(R2) * vec2(n2.x, -n2.y);

    vec3 h3 = hash23(i3);
    float ang3 = h3.z * 6.2831853;
    float c3 = cos(ang3);
    float s3 = sin(ang3);
    mat2 R3 = mat2(vec2(c3, s3), vec2(-s3, c3));
    vec2 uv3 = R3 * uv_w + h3.xy;
    float jit3 = mix(0.91, 1.09, fract((h3.x * 19.31 + h3.y * 37.13) * 7.13));
    vec3 a3 = textureGrad(albedo_arr, vec3(uv3, layer), R3 * duv_dx, R3 * duv_dy).rgb * jit3;
    vec3 n3 = textureGrad(normal_arr, vec3(uv3, layer), R3 * duv_dx, R3 * duv_dy).rgb * 2.0 - 1.0;
    n3.xy = transpose(R3) * vec2(n3.x, -n3.y);

    out_alb = a1 * bw.x + a2 * bw.y + a3 * bw.z;
    vec3 n_mix = normalize(n1 * bw.x + n2 * bw.y + n3 * bw.z);
    out_nrm = n_mix * 0.5 + 0.5;
}

void sample_ground_projection(
    vec2 uv, vec2 duv_dx, vec2 duv_dy,
    vec2 uv_macro, vec2 duv_m_dx, vec2 duv_m_dy, mat2 macro_rot,
    float macro_w, float stoch_w, float layer,
    out vec3 out_alb, out vec3 out_nrm) {
    if (stoch_w >= 0.998) {
        sample_stochastic_layer(uv, duv_dx, duv_dy, layer, out_alb, out_nrm);
        return;
    }
    vec3 a_far = mix(textureGrad(albedo_arr, vec3(uv, layer), duv_dx, duv_dy).rgb,
                     textureGrad(albedo_arr, vec3(uv_macro, layer), duv_m_dx, duv_m_dy).rgb, macro_w);
    vec3 n_base = textureGrad(normal_arr, vec3(uv, layer), duv_dx, duv_dy).rgb;
    vec3 n_macro = textureGrad(normal_arr, vec3(uv_macro, layer), duv_m_dx, duv_m_dy).rgb;
    n_base.y = 1.0 - n_base.y;
    n_macro.xy = transpose(macro_rot) * vec2(n_macro.x - 0.5, 0.5 - n_macro.y) + 0.5;
    vec3 n_far = mix(n_base, n_macro, macro_w);
    if (stoch_w <= 0.002) {
        out_alb = a_far;
        out_nrm = n_far;
        return;
    }
    vec3 a_stoch, n_stoch;
    sample_stochastic_layer(uv, duv_dx, duv_dy, layer, a_stoch, n_stoch);
    out_alb = mix(a_far, a_stoch, stoch_w);
    out_nrm = normalize(mix(n_far, n_stoch, stoch_w) * 2.0 - 1.0) * 0.5 + 0.5;
}

void sample_ground_layer(
    vec2 uv, vec2 duv_dx, vec2 duv_dy,
    vec2 uv_macro, vec2 duv_m_dx, vec2 duv_m_dy,
    float macro_w, float stoch_w, float layer,
    out vec3 out_alb, out vec3 out_nrm) {
    sample_ground_projection(uv, duv_dx, duv_dy, uv_macro, duv_m_dx, duv_m_dy,
        ground_macro_rotation(), macro_w, stoch_w, layer, out_alb, out_nrm);
}

void sample_ground_layer_triplanar(
    vec3 tri_w, vec3 world_t, vec3 world_b,
    vec2 uv_x, vec2 dx_x, vec2 dy_x,
    vec2 uv_y, vec2 dx_y, vec2 dy_y,
    vec2 uv_z, vec2 dx_z, vec2 dy_z,
    float macro_w, float stoch_w, float layer,
    out vec3 out_alb, out vec3 out_nrm) {
    vec3 tw = max(tri_w - vec3(0.12), vec3(0.0));
    tw /= max(tw.x + tw.y + tw.z, 0.0001);
    mat2 axes = mat2(vec2(1.0, 0.0), vec2(0.0, 1.0));
    vec3 a = vec3(0.0);
    vec3 n = vec3(0.0);
    if (tw.x > 0.0001) {
        vec3 ax, nx;
        sample_ground_projection(uv_x, dx_x, dy_x, uv_x * 0.21, dx_x * 0.21, dy_x * 0.21, axes, macro_w, stoch_w, layer, ax, nx);
        a += ax * tw.x;
        nx = nx * 2.0 - 1.0;
        n += vec3(dot(nx.xy, world_t.zy), dot(nx.xy, world_b.zy), nx.z) * tw.x;
    }
    if (tw.y > 0.0001) {
        vec3 ay, ny;
        sample_ground_projection(uv_y, dx_y, dy_y, uv_y * 0.21, dx_y * 0.21, dy_y * 0.21, axes, macro_w, stoch_w, layer, ay, ny);
        a += ay * tw.y;
        ny = ny * 2.0 - 1.0;
        n += vec3(dot(ny.xy, world_t.xz), dot(ny.xy, world_b.xz), ny.z) * tw.y;
    }
    if (tw.z > 0.0001) {
        vec3 az, nz;
        sample_ground_projection(uv_z, dx_z, dy_z, uv_z * 0.21, dx_z * 0.21, dy_z * 0.21, axes, macro_w, stoch_w, layer, az, nz);
        a += az * tw.z;
        nz = nz * 2.0 - 1.0;
        n += vec3(dot(nz.xy, world_t.xy), dot(nz.xy, world_b.xy), nz.z) * tw.z;
    }
    out_alb = a;
    out_nrm = normalize(n) * 0.5 + 0.5;
}

float eval_granite_macro_h(vec3 p, out float out_rib, out float out_ledge, out float out_crack) {
    vec3 w = vec3(
        vnoise3(p * 0.0085 + vec3(2.1, 4.7, 1.3)),
        vnoise3(p * 0.0085 + vec3(19.3, 8.1, 14.5)),
        vnoise3(p * 0.0085 + vec3(41.7, 3.2, 27.9))
    ) - vec3(0.5);
    // Multi-octave rotated ridged-granite buttresses (no single-octave zero-crossing wireframe loops).
    vec3 dp1 = vec3(p.x * 0.018 + p.y * 0.011, p.y * 0.010 - p.x * 0.007 + p.z * 0.008, p.z * 0.018 - p.y * 0.010) + w * 1.45;
    vec3 dp2 = vec3(p.x * 0.031 - p.z * 0.024, p.y * 0.022 + p.z * 0.012, p.z * 0.031 + p.x * 0.024) + w * 1.15 + vec3(5.2, 2.7, 8.9);
    vec3 dp3 = vec3(p.x * 0.049 + p.z * 0.037, p.y * 0.034 - p.x * 0.019, p.z * 0.049 - p.x * 0.037) + w * 0.85 + vec3(11.4, 6.1, 3.3);
    float r1 = 1.0 - abs(vnoise3(dp1) * 2.0 - 1.0);
    float r2 = 1.0 - abs(vnoise3(dp2) * 2.0 - 1.0);
    float r3 = 1.0 - abs(vnoise3(dp3) * 2.0 - 1.0);
    float ridge_sum = r1 * 0.52 + r2 * 0.32 + r3 * 0.16;
    out_rib = smoothstep(0.30, 0.78, ridge_sum);

    // Broad warped granite bench/shelf tendency without periodic horizontal zebra rings.
    float shelf_n = vnoise3(vec3(p.x * 0.014 + w.x * 0.9, p.y * 0.045 + w.y * 1.2, p.z * 0.014 + w.z * 0.9));
    float shelf_b = vnoise3(vec3(p.x * 0.029 - w.z * 0.7, p.y * 0.085 - w.x * 0.8, p.z * 0.029 + w.y * 0.7));
    out_ledge = smoothstep(0.28, 0.74, shelf_n * 0.65 + shelf_b * 0.35);

    // Irregular fracture clefts gated by macro fracture zones (never a uniform net).
    float cleft_zone = smoothstep(0.32, 0.72, vnoise3(p * 0.015 + vec3(7.4, 2.1, 9.8)));
    float vf1 = abs(vnoise3(vec3(p.x * 0.026 + w.z * 1.1, p.y * 0.008, p.z * 0.026 - w.x * 1.1)) - 0.5) * 2.0;
    float vf2 = abs(vnoise3(vec3(p.x * 0.043 - w.x * 0.9, p.y * 0.015, p.z * 0.043 + w.y * 0.9) + vec3(3.1, 8.7, 5.4)) - 0.5) * 2.0;
    out_crack = cleft_zone * (1.0 - smoothstep(0.0, 0.24, vf1 * 0.6 + vf2 * 0.4));
    return ridge_sum * 0.68 + out_ledge * 0.24 - out_crack * 0.28;
}

float eval_granite_meso_h(vec3 p, out float out_rib, out float out_ledge, out float out_crack) {
    vec3 w = vec3(
        vnoise3(p * 0.045 + vec3(3.4, 7.1, 2.8)),
        vnoise3(p * 0.045 + vec3(11.4, 5.2, 18.6)),
        vnoise3(p * 0.045 + vec3(27.1, 9.3, 6.4))
    ) - vec3(0.5);
    vec3 jp1 = vec3(p.x * 0.088 + p.y * 0.052, p.y * 0.046 - p.x * 0.041, p.z * 0.088 - p.y * 0.049) + w * 1.35;
    vec3 jp2 = vec3(p.x * 0.145 - p.z * 0.112, p.y * 0.095 + p.z * 0.058, p.z * 0.145 + p.x * 0.112) + w * 1.05 + vec3(9.3, 4.1, 6.7);
    float a1 = 1.0 - abs(vnoise3(jp1) * 2.0 - 1.0);
    float a2 = 1.0 - abs(vnoise3(jp2) * 2.0 - 1.0);
    float blk = a1 * 0.62 + a2 * 0.38;
    out_rib = smoothstep(0.32, 0.78, blk);

    float sh1 = vnoise3(vec3(p.x * 0.075 + w.y * 0.9, p.y * 0.22 + w.x * 1.1, p.z * 0.075 - w.z * 0.9));
    float sh2 = vnoise3(vec3(p.x * 0.14 - w.z * 0.7, p.y * 0.38 + w.y * 0.8, p.z * 0.14 + w.x * 0.7));
    out_ledge = smoothstep(0.30, 0.74, sh1 * 0.65 + sh2 * 0.35);

    float crack_zone = smoothstep(0.34, 0.74, vnoise3(p * 0.065 + vec3(12.2, 4.5, 1.9)));
    float f1 = abs(vnoise3(vec3(p.x * 0.12 + w.z * 1.0, p.y * 0.036, p.z * 0.12 - w.x * 1.0)) - 0.5) * 2.0;
    float f2 = abs(vnoise3(vec3(p.x * 0.21 - w.x * 0.8, p.y * 0.055, p.z * 0.21 + w.y * 0.8) + vec3(4.2, 1.8, 9.1)) - 0.5) * 2.0;
    out_crack = crack_zone * (1.0 - smoothstep(0.0, 0.22, f1 * 0.58 + f2 * 0.42));
    return blk * 0.64 + out_ledge * 0.24 - out_crack * 0.30;
}

float eval_granite_fine_h(vec3 p, out float out_rib, out float out_crack) {
    float w = (vnoise3(p * 0.22 + vec3(1.7, 5.3, 2.9)) - 0.5) * 0.95;
    float r1 = 1.0 - abs(vnoise3(vec3(p.x * 0.48 + p.y * 0.29, p.y * 0.25 - p.x * 0.20, p.z * 0.48 - p.y * 0.27) + vec3(w)) * 2.0 - 1.0);
    float r2 = 1.0 - abs(vnoise3(vec3(p.x * 0.86 - p.z * 0.58, p.y * 0.54, p.z * 0.86 + p.x * 0.58) + vec3(w * 0.8 + 7.1)) * 2.0 - 1.0);
    out_rib = smoothstep(0.32, 0.78, r1 * 0.60 + r2 * 0.40);
    float c1 = abs(vnoise3(vec3(p.x * 0.62 + w, p.y * 0.18, p.z * 0.62 - w) + vec3(3.4, 8.2, 1.9)) - 0.5) * 2.0;
    float c2 = abs(vnoise3(vec3(p.x * 1.05 - w * 0.7, p.y * 0.32, p.z * 1.05 + w * 0.7) + vec3(8.1, 2.4, 5.3)) - 0.5) * 2.0;
    out_crack = 1.0 - smoothstep(0.0, 0.22, c1 * 0.6 + c2 * 0.4);
    return out_rib * 0.65 - out_crack * 0.36;
}

void eval_alpine_granite_relief(
    vec3 wp,
    vec3 wn,
    float cam_dist,
    out vec3 out_rock_wn,
    out float out_ledge,
    out float out_crack,
    out float out_ridge_rib) {
    float w_fine  = 1.0 - smoothstep(20.0, 120.0, cam_dist);
    float w_meso  = 1.0 - smoothstep(90.0, 1500.0, cam_dist);
    float w_macro = 1.0 - smoothstep(350.0, 22000.0, cam_dist);

    vec3 grad_total = vec3(0.0);
    float rib_macro = 0.5;
    float ledge_macro = 0.45;
    float crack_macro = 0.0;
    if (w_macro > 0.002) {
        const float eps_m = 3.6;
        float h0 = eval_granite_macro_h(wp, rib_macro, ledge_macro, crack_macro);
        float d1, d2, d3;
        float hx = eval_granite_macro_h(wp + vec3(eps_m, 0.0, 0.0), d1, d2, d3);
        float hy = eval_granite_macro_h(wp + vec3(0.0, eps_m, 0.0), d1, d2, d3);
        float hz = eval_granite_macro_h(wp + vec3(0.0, 0.0, eps_m), d1, d2, d3);
        grad_total += (vec3(hx - h0, hy - h0, hz - h0) / eps_m) * (18.0 * w_macro);
    }

    float rib_meso = 0.5;
    float ledge_meso = 0.45;
    float crack_meso = 0.0;
    if (w_meso > 0.002) {
        const float eps_s = 0.72;
        float h0 = eval_granite_meso_h(wp, rib_meso, ledge_meso, crack_meso);
        float d1, d2, d3;
        float hx = eval_granite_meso_h(wp + vec3(eps_s, 0.0, 0.0), d1, d2, d3);
        float hy = eval_granite_meso_h(wp + vec3(0.0, eps_s, 0.0), d1, d2, d3);
        float hz = eval_granite_meso_h(wp + vec3(0.0, 0.0, eps_s), d1, d2, d3);
        grad_total += (vec3(hx - h0, hy - h0, hz - h0) / eps_s) * (3.6 * w_meso);
    }

    float rib_fine = 0.5;
    float crack_fine = 0.0;
    if (w_fine > 0.002) {
        const float eps_f = 0.15;
        float h0 = eval_granite_fine_h(wp, rib_fine, crack_fine);
        float d1, d2;
        float hx = eval_granite_fine_h(wp + vec3(eps_f, 0.0, 0.0), d1, d2);
        float hy = eval_granite_fine_h(wp + vec3(0.0, eps_f, 0.0), d1, d2);
        float hz = eval_granite_fine_h(wp + vec3(0.0, 0.0, eps_f), d1, d2);
        grad_total += (vec3(hx - h0, hy - h0, hz - h0) / eps_f) * (0.65 * w_fine);
    }

    vec3 grad_tangent = grad_total - wn * dot(grad_total, wn);
    float gt_len = length(grad_tangent);
    if (gt_len > 0.95) {
        grad_tangent *= (0.95 / gt_len);
    }
    const float relief_strength = 0.68;
    out_rock_wn = normalize(wn - grad_tangent * relief_strength);

    float w_lm = w_meso * 0.68 + w_macro * 0.32;
    out_ledge = w_lm > 0.001
        ? clamp((ledge_meso * w_meso * 0.68 + ledge_macro * w_macro * 0.32) / w_lm, 0.0, 1.0)
        : 0.45;
    float w_all = w_fine * 0.32 + w_meso * 0.44 + w_macro * 0.24;
    out_crack = w_all > 0.001
        ? clamp((crack_fine * w_fine * 0.32 + crack_meso * w_meso * 0.44 + crack_macro * w_macro * 0.24) / w_all, 0.0, 1.0)
        : 0.0;
    out_ridge_rib = w_all > 0.001
        ? clamp((rib_fine * w_fine * 0.32 + rib_meso * w_meso * 0.44 + rib_macro * w_macro * 0.24) / w_all, 0.0, 1.0)
        : 0.5;
}

vec3 reorient_triplanar_world_nrm(
    vec3 wn, vec3 tw,
    vec3 t_x, vec3 t_y, vec3 t_z) {
    vec3 nx_w = vec3(wn.x * max(t_x.z, 0.05), wn.y + t_x.y, wn.z + t_x.x);
    vec3 ny_w = vec3(wn.x + t_y.x, wn.y * max(t_y.z, 0.05), wn.z + t_y.y);
    vec3 nz_w = vec3(wn.x + t_z.x, wn.y + t_z.y, wn.z * max(t_z.z, 0.05));
    vec3 blended = nx_w * tw.x + ny_w * tw.y + nz_w * tw.z;
    return length(blended) > 0.0001 ? normalize(blended) : wn;
}

vec3 eval_colorado_granite_albedo(
    vec3 wp, vec3 rock_alb_base,
    float ledge, float crack, float ridge_rib,
    float cam_dist, float steep_cliff) {
    float c_feld = smoothstep(0.24, 0.76, fbm4(wp * 0.22 + vec3(4.1, 1.3, 7.9)) * 0.65 + fbm4(wp * 0.015 + vec3(8.2, 1.4, 11.7)) * 0.35);
    // Preserve the measured mineral range in linear light. The ground atlas
    // has mean Y=0.036, the boulder atlas has median Y=0.122.
    float rock_l = dot(rock_alb_base, vec3(0.2126, 0.7152, 0.0722));
    float ratio = rock_l / 0.036;
    float scan_contrast = 2.0 * ratio * ratio / (1.0 + ratio * ratio);
    vec3 silver_granite = vec3(0.089, 0.095, 0.103);
    vec3 buff_granite = vec3(0.172, 0.124, 0.090);
    vec3 a = mix(silver_granite, buff_granite, c_feld) * scan_contrast;

    // Crisp +-25-35% facet contrast driven by protruding granite ribs and stepped strata ledges.
    float facet_contrast = mix(0.74, 1.30, clamp(ridge_rib * 0.62 + ledge * 0.38, 0.0, 1.0));
    a *= facet_contrast;

    // Iron-stained vertical meltwater streaks on steep alpine cliffs.
    float streak_n = fbm4(vec3(wp.x * 0.055 + 2.1, wp.y * 0.0075, wp.z * 0.055 - 3.7));
    float streak_fine = vnoise3(vec3(wp.x * 0.18, wp.y * 0.018, wp.z * 0.18));
    float water_streak = smoothstep(0.52, 0.80, streak_n * 0.68 + streak_fine * 0.32) * smoothstep(0.15, 0.65, steep_cliff);
    a = mix(a, a * vec3(0.60, 0.52, 0.44), water_streak * 0.62);

    // Keep the mineral signal in crevices.
    float micro_frac = 1.0 - smoothstep(0.023, 0.046, rock_l);
    float crevice_w = clamp(crack * mix(0.62, 0.92, micro_frac) * (0.68 + 0.28 * steep_cliff), 0.0, 0.88);
    a *= 1.0 - crevice_w * 0.67;

    float close_granite = 1.0 - smoothstep(10.0, 32.0, cam_dist);
    if (close_granite > 0.002) {
        float c_mica = vnoise3(wp * 34.0) * 0.55 + vnoise3(wp * 78.0) * 0.45;
        a *= mix(1.0, 0.76 + 0.46 * c_mica, close_granite * 0.62);
    }
    return a;
}

void sample_rock_triplanar(
    vec3 tri_pos, vec3 tri_w, vec3 world_norm,
    vec2 uv_x, vec2 uv_y, vec2 uv_z,
    vec2 dx_x, vec2 dy_x,
    vec2 dx_y, vec2 dy_y,
    vec2 dx_z, vec2 dy_z,
    out vec3 out_alb, out vec3 out_world_nrm) {
    vec3 tw = max(tri_w - vec3(0.12), vec3(0.0));
    tw /= max(tw.x + tw.y + tw.z, 0.0001);

    mat2 macro_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
    vec3 alb_acc = vec3(0.0);
    vec3 t_x = vec3(0.0, 0.0, 1.0);
    vec3 t_y = vec3(0.0, 0.0, 1.0);
    vec3 t_z = vec3(0.0, 0.0, 1.0);

    if (tw.x > 0.0001) {
        vec3 a_t, n_t;
        sample_stochastic_layer(uv_x, dx_x, dy_x, 2.0, a_t, n_t);
        vec2 muv = (macro_rot * uv_x) * 0.13 + vec2(0.37, 0.71);
        vec3 a_m = textureGrad(albedo_arr, vec3(muv, 2.0), (macro_rot * dx_x) * 0.13, (macro_rot * dy_x) * 0.13).rgb;
        alb_acc += mix(a_t, a_m, 0.24) * tw.x;
        t_x = n_t * 2.0 - 1.0;
    }
    if (tw.y > 0.0001) {
        vec3 a_t, n_t;
        sample_stochastic_layer(uv_y, dx_y, dy_y, 2.0, a_t, n_t);
        vec2 muv = (macro_rot * uv_y) * 0.13 + vec2(0.53, 0.19);
        vec3 a_m = textureGrad(albedo_arr, vec3(muv, 2.0), (macro_rot * dx_y) * 0.13, (macro_rot * dy_y) * 0.13).rgb;
        alb_acc += mix(a_t, a_m, 0.24) * tw.y;
        t_y = n_t * 2.0 - 1.0;
    }
    if (tw.z > 0.0001) {
        vec3 a_t, n_t;
        sample_stochastic_layer(uv_z, dx_z, dy_z, 2.0, a_t, n_t);
        vec2 muv = (macro_rot * uv_z) * 0.13 + vec2(0.17, 0.83);
        vec3 a_m = textureGrad(albedo_arr, vec3(muv, 2.0), (macro_rot * dx_z) * 0.13, (macro_rot * dy_z) * 0.13).rgb;
        alb_acc += mix(a_t, a_m, 0.24) * tw.z;
        t_z = n_t * 2.0 - 1.0;
    }

    out_alb = alb_acc;
    out_world_nrm = reorient_triplanar_world_nrm(world_norm, tw, t_x, t_y, t_z);
}

// Validity-weighted 4-tap bilinear sample of u_surf_hydro_tex (sentinel R < -0.25 marks uncovered sub-basins).
// Prevents linear filtering from bleeding -1.0 sentinel values into snow depth across covered/uncovered borders
// while returning valid_cov in [0..1] for seamless fallback to u_snow_lut_tex.
vec4 sample_surf_hydro_valid(vec2 uv, out float valid_cov) {
    vec2 tex_size = vec2(textureSize(u_surf_hydro_tex, 0));
    vec2 tc = uv * tex_size - vec2(0.5);
    ivec2 p0 = ivec2(floor(tc));
    vec2 f = clamp(tc - vec2(p0), vec2(0.0), vec2(1.0));
    ivec2 max_p = ivec2(tex_size) - ivec2(1);
    ivec2 p00 = clamp(p0, ivec2(0), max_p);
    ivec2 p10 = clamp(p0 + ivec2(1, 0), ivec2(0), max_p);
    ivec2 p01 = clamp(p0 + ivec2(0, 1), ivec2(0), max_p);
    ivec2 p11 = clamp(p0 + ivec2(1, 1), ivec2(0), max_p);

    vec4 s00 = texelFetch(u_surf_hydro_tex, p00, 0);
    vec4 s10 = texelFetch(u_surf_hydro_tex, p10, 0);
    vec4 s01 = texelFetch(u_surf_hydro_tex, p01, 0);
    vec4 s11 = texelFetch(u_surf_hydro_tex, p11, 0);

    float w00 = (1.0 - f.x) * (1.0 - f.y) * step(-0.25, s00.r);
    float w10 = f.x * (1.0 - f.y) * step(-0.25, s10.r);
    float w01 = (1.0 - f.x) * f.y * step(-0.25, s01.r);
    float w11 = f.x * f.y * step(-0.25, s11.r);

    valid_cov = w00 + w10 + w01 + w11;
    if (valid_cov <= 0.0001) {
        return vec4(0.0);
    }
    return (s00 * w00 + s10 * w10 + s01 * w01 + s11 * w11) / valid_cov;
}

void vertex() {
    v_w0 = COLOR;
    v_w1 = CUSTOM0;
    vec3 bare_norm = normalize(NORMAL);
    vec3 bare_world_norm = normalize((MODEL_MATRIX * vec4(bare_norm, 0.0)).xyz);
    v_world_norm = bare_world_norm;
    v_bare_grad = vec2(-bare_world_norm.x, -bare_world_norm.z) / max(bare_world_norm.y, 0.15);
    float bare_y = VERTEX.y;
    vec3 snow_wp = vec3(UV.x * 8.0, bare_y, UV.y * 8.0);
    v_tri_pos = snow_wp;
    v_eco = UV2;

    float canopy_shade = clamp(UV2.y, 0.0, 1.0);
    float dist_water_m = clamp(CUSTOM1.x, 0.0, 6.0);
    vec2 water_dist_grad = CUSTOM2.xy;
    float canopy_deficit = clamp(CUSTOM1.y, 0.0, 1.0);
    float berm_gain = clamp(CUSTOM1.z, 0.0, 1.0);
    float trunk_melt_prox = clamp(CUSTOM3.x, 0.0, 1.0);
    float emergent_drift_mult = max(0.15, CUSTOM1.w);
    vec2 snow_mult_grad = CUSTOM2.zw;
    v_tree_well = vec3(canopy_deficit, berm_gain, trunk_melt_prox);
    v_grass_cover = CUSTOM3.y;

    float pixel_swe_m = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float raw_asl = u_asl_datum_m + (bare_y - u_asl_y_offset_m) * u_asl_scale;
        float elev_asl = (u_asl_scale > 1.5) ? clamp(raw_asl, u_asl_datum_m, u_asl_datum_m + 1400.0) : raw_asl;
        float v_cam_d = length((MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz - CAMERA_POSITION_WORLD);
        float v_lut_warp_w = smoothstep(120.0, 260.0, v_cam_d);
        if (v_lut_warp_w > 0.001) {
            float v_sw = (vnoise3(snow_wp * 0.0085) - 0.5) * 95.0 + (vnoise3(snow_wp * 0.022) - 0.5) * 42.0;
            vec3 v_cp = vec3(snow_wp.x * 0.016 + snow_wp.z * 0.012, snow_wp.y * 0.005, snow_wp.z * 0.016 - snow_wp.x * 0.012);
            float v_couloir = 1.0 - abs(vnoise3(v_cp) * 2.0 - 1.0);
            float v_north = clamp(-bare_world_norm.z, 0.0, 1.0);
            float v_south = clamp(bare_world_norm.z, 0.0, 1.0) * (1.0 - canopy_shade * 0.75);
            elev_asl += (v_sw * 0.85 + (v_couloir - 0.45) * 80.0 * (0.55 + 0.45 * v_north - 0.25 * v_south)) * v_lut_warp_w;
        }
        float band_t = clamp((elev_asl - u_snow_lut_min_elev_m) / max(u_snow_lut_max_elev_m - u_snow_lut_min_elev_m, 1.0), 0.0, 1.0);
        float v_band = (0.5 + band_t * 7.0) / 8.0;
        float swe_flat  = textureLod(u_snow_lut_tex, vec2(0.5 / 6.0, v_band), 0.0).r;
        float swe_south = textureLod(u_snow_lut_tex, vec2(1.5 / 6.0, v_band), 0.0).r;
        float swe_north = textureLod(u_snow_lut_tex, vec2(2.5 / 6.0, v_band), 0.0).r;
        float swe_east  = textureLod(u_snow_lut_tex, vec2(3.5 / 6.0, v_band), 0.0).r;
        float swe_west  = textureLod(u_snow_lut_tex, vec2(4.5 / 6.0, v_band), 0.0).r;
        float swe_shade = textureLod(u_snow_lut_tex, vec2(5.5 / 6.0, v_band), 0.0).r;

        float sin_slope = sqrt(max(0.0, 1.0 - bare_world_norm.y * bare_world_norm.y));
        float slope_tilt = clamp(sin_slope / 0.42261826, 0.0, 1.0);
        float w_s = max(0.0, bare_world_norm.z);
        float w_n = max(0.0, -bare_world_norm.z);
        float w_e = max(0.0, bare_world_norm.x);
        float w_w = max(0.0, -bare_world_norm.x);
        float w_sum = w_s + w_n + w_e + w_w;
        float swe_slope = w_sum > 0.0001
            ? (w_s * swe_south + w_n * swe_north + w_e * swe_east + w_w * swe_west) / w_sum
            : swe_flat;
        float swe_open = mix(swe_flat, swe_slope, slope_tilt);
        pixel_swe_m = mix(swe_open, swe_shade, canopy_shade);
    } else {
        pixel_swe_m = smoothstep(0.06, 0.85, u_snow_cover) * 0.24;
    }

    float cliff_ok = smoothstep(0.52, 0.78, bare_world_norm.y);
    const float snow_density = 310.0;
    float tree_well_factor = max(0.08, 1.0 - canopy_deficit + berm_gain);
    float total_snow_mult = emergent_drift_mult * tree_well_factor;
    float local_swe_m = max(0.0, pixel_swe_m * total_snow_mult);
    float base_depth_m = local_swe_m * (1000.0 / snow_density);
    // Authoritative 2 m GPU watershed clipmap snow depth (0..220 m, feathered smoothly into u_snow_lut_tex over 220..254 m).
    if (u_surf_hydro_origin_span.w > 0.5) {
        vec3 bare_wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
        vec2 sh_uv = (bare_wp.xz - u_surf_hydro_origin_span.xy) * u_surf_hydro_origin_span.z;
        if (sh_uv.x > 0.004 && sh_uv.x < 0.996 && sh_uv.y > 0.004 && sh_uv.y < 0.996) {
            float sh_edge = smoothstep(0.004, 0.045, min(min(sh_uv.x, 1.0 - sh_uv.x), min(sh_uv.y, 1.0 - sh_uv.y)));
            float sh_rad = 1.0 - smoothstep(220.0, 254.0, length(bare_wp.xz - CAMERA_POSITION_WORLD.xz));
            float sh_w = sh_edge * sh_rad;
            if (sh_w > 0.001) {
                float sh_cov = 0.0;
                vec4 sh_v = sample_surf_hydro_valid(sh_uv, sh_cov);
                sh_w *= sh_cov;
                if (sh_w > 0.001) {
                    float gpu_snow_m = max(sh_v.r, 0.0) * tree_well_factor;
                    base_depth_m = mix(base_depth_m, gpu_snow_m, sh_w);
                }
            }
        }
    }
    float d_full = base_depth_m * cliff_ok;

    // Model taper in vertical thickness per horizontal metre from open water.
    const float TAN_SNOW_REPOSE = 0.62486935;
    float d_repose = dist_water_m * TAN_SNOW_REPOSE;
    float snow_depth_m = d_full;
    float d_repose_slope = 0.0;
    float h_rep = 1.0;
    float k_creep = min(d_full, max(0.06, d_full * 0.35));
    if (dist_water_m < 5.95 && d_full > 0.001 && d_repose < d_full + k_creep) {
        h_rep = clamp(0.5 + 0.5 * (d_repose - d_full) / k_creep, 0.0, 1.0);
        snow_depth_m = max(0.0, mix(d_repose, d_full, h_rep) - k_creep * h_rep * (1.0 - h_rep));
        d_repose_slope = (1.0 - h_rep) * TAN_SNOW_REPOSE;
    }

    VERTEX.y += snow_depth_m;
    if (snow_depth_m > 0.004 || d_repose_slope > 0.01) {
        float bare_y_safe = max(bare_norm.y, 0.08);
        float bare_gx = -bare_norm.x / bare_y_safe;
        float bare_gz = -bare_norm.z / bare_y_safe;
        float base_scale_m = pixel_swe_m * (1000.0 / snow_density) * cliff_ok;
        float snow_gx = h_rep * (base_scale_m * snow_mult_grad.x) + d_repose_slope * water_dist_grad.x;
        float snow_gz = h_rep * (base_scale_m * snow_mult_grad.y) + d_repose_slope * water_dist_grad.y;
        vec3 displaced_norm = normalize(vec3(-(bare_gx + snow_gx), 1.0, -(bare_gz + snow_gz)));
        NORMAL = normalize(mix(bare_norm, displaced_norm, smoothstep(0.004, 0.12, snow_depth_m)));
    }
    vec3 world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;

    v_world_pos = world_pos;
    v_snow_info = vec4(pixel_swe_m, snow_depth_m, dist_water_m, emergent_drift_mult);
    v_bank_slope = d_repose_slope * water_dist_grad;
}

float hash21(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float qnoise2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    float a = hash21(i + vec2(0.0, 0.0));
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));
    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

float hash31_snow(vec3 p) {
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.x + p.y) * p.z);
}

float qnoise3_snow(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    float n000 = hash31_snow(i + vec3(0.0, 0.0, 0.0));
    float n100 = hash31_snow(i + vec3(1.0, 0.0, 0.0));
    float n010 = hash31_snow(i + vec3(0.0, 1.0, 0.0));
    float n110 = hash31_snow(i + vec3(1.0, 1.0, 0.0));
    float n001 = hash31_snow(i + vec3(0.0, 0.0, 1.0));
    float n101 = hash31_snow(i + vec3(1.0, 0.0, 1.0));
    float n011 = hash31_snow(i + vec3(0.0, 1.0, 1.0));
    float n111 = hash31_snow(i + vec3(1.0, 1.0, 1.0));
    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);
    float nxy0 = mix(nx00, nx10, u.y);
    float nxy1 = mix(nx01, nx11, u.y);
    return mix(nxy0, nxy1, u.z);
}

// Analytical exact gradient + value of 3D quintic noise (1 evaluation vs 4 tetrahedral taps = 4x faster, identical visual output).
vec4 qnoise3_grad(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    vec3 du = 30.0 * f * f * (f * (f - 2.0) + 1.0);
    float a  = hash31_snow(i + vec3(0.0, 0.0, 0.0));
    float b  = hash31_snow(i + vec3(1.0, 0.0, 0.0));
    float c  = hash31_snow(i + vec3(0.0, 1.0, 0.0));
    float d  = hash31_snow(i + vec3(1.0, 1.0, 0.0));
    float e  = hash31_snow(i + vec3(0.0, 0.0, 1.0));
    float f0 = hash31_snow(i + vec3(1.0, 0.0, 1.0));
    float g  = hash31_snow(i + vec3(0.0, 1.0, 1.0));
    float h  = hash31_snow(i + vec3(1.0, 1.0, 1.0));
    float k0 = a;
    float k1 = b - a;
    float k2 = c - a;
    float k3 = e - a;
    float k4 = a - b - c + d;
    float k5 = a - c - e + g;
    float k6 = a - b - e + f0;
    float k7 = -a + b + c - d + e - f0 - g + h;
    float val = k0 + k1 * u.x + k2 * u.y + k3 * u.z
              + k4 * u.x * u.y + k5 * u.y * u.z + k6 * u.z * u.x
              + k7 * u.x * u.y * u.z;
    vec3 grad = du * vec3(
        k1 + k4 * u.y + k6 * u.z + k7 * u.y * u.z,
        k2 + k5 * u.z + k4 * u.x + k7 * u.z * u.x,
        k3 + k6 * u.x + k5 * u.y + k7 * u.x * u.y);
    return vec4(grad, val);
}

void eval_snow_3d_grain(
    vec3 wp,
    vec3 wn,
    float cam_dist,
    float pixel_m,
    float target_amp,
    out vec3 out_pert_wn,
    out vec3 out_vals) {
    mat3 rot2 = mat3(
        vec3( 0.7986355,  0.0000000, -0.6018150),
        vec3( 0.2917657,  0.8746197,  0.3871862),
        vec3( 0.5263593, -0.4848096,  0.6985023)
    );
    float drift_val = qnoise3_snow(wp * 0.35 + vec3(3.7, 1.2, 9.1));
    // Crisp sunlit granular snow crust relief (22 m^-1 & 55 m^-1, matched identically to SnowDeformMesh3D).
    float dimp_fade = 1.0 - smoothstep(18.0, 56.0, cam_dist);
    float grn_fade  = 1.0 - smoothstep(8.0, 32.0, cam_dist);

    vec3 g_raw = vec3(0.0);
    float n1_val = 0.5;
    if (dimp_fade > 0.005) {
        vec4 n1 = qnoise3_grad(wp * 22.0 + vec3(3.1, 1.7, 7.4));
        g_raw += n1.xyz * (target_amp * 0.56 * dimp_fade);
        n1_val = mix(0.5, n1.w, dimp_fade);
    }
    float n2_val = 0.5;
    if (grn_fade > 0.005) {
        vec4 n2 = qnoise3_grad(rot2 * (wp * 55.0) + vec3(7.3, 13.1, 4.7));
        vec3 g2_w = transpose(rot2) * n2.xyz;
        g_raw += g2_w * (target_amp * 0.46 * grn_fade);
        n2_val = mix(0.5, n2.w, grn_fade);
    }

    vec3 g_tan = g_raw - wn * dot(g_raw, wn);
    float g_len = length(g_tan);
    if (g_len > target_amp) {
        g_tan *= (target_amp / g_len);
    }

    vec2 wdir = length(u_wind_dir_xz) > 0.001 ? normalize(u_wind_dir_xz) : vec2(0.8320503, 0.5547002);
    vec3 wdir3 = vec3(wdir.x, 0.0, wdir.y);
    mat3 rotA = mat3(
        vec3( 0.6689,  0.2214, -0.7097),
        vec3(-0.3418,  0.9389, -0.0412),
        vec3( 0.6572,  0.2699,  0.7033)
    );
    mat3 rotB = mat3(
        vec3(-0.5417,  0.2891,  0.7893),
        vec3( 0.4126,  0.9094, -0.0531),
        vec3(-0.7324,  0.2966, -0.6117)
    );
    // Gentle world-space wind-elongation (1.45:1 along wind) applied before full 3D rotation + strong domain warp
    // so zero integer-lattice axes align into straight parallel stripes.
    vec3 wp_wind = wp - wdir3 * (0.31 * dot(wp, wdir3));

    // Close-range organic wind-sculpted sastrugi ripples (0..72 m).
    vec3 g_sast = vec3(0.0);
    if (cam_dist < 72.0) {
        float sast_fade = 1.0 - smoothstep(32.0, 72.0, cam_dist);
        vec3 sw = vec3(
            qnoise3_snow(wp * 0.17 + vec3(1.9, 0.4, 5.2)),
            qnoise3_snow(wp * 0.17 + vec3(11.3, 4.8, 2.7)),
            qnoise3_snow(wp * 0.17 + vec3(7.3, 1.8, 13.1))
        ) - vec3(0.5);
        vec3 sp1 = rotA * (wp_wind * 0.42) + sw * 2.1 + vec3(2.3, 0.9, 6.1);
        vec3 sp2 = rotB * (wp_wind * 0.95) - sw * 1.9 + vec3(13.7, 4.2, 8.9);
        vec4 s1 = qnoise3_grad(sp1);
        vec4 s2 = qnoise3_grad(sp2);
        vec3 g1 = transpose(rotA) * (s1.xyz * 0.42);
        vec3 g2 = transpose(rotB) * (s2.xyz * 0.95);
        vec3 gs_w = (g1 * 0.65 + g2 * 0.35);
        gs_w -= wdir3 * (0.31 * dot(gs_w, wdir3));
        vec3 gs_raw = vec3(gs_w.x, gs_w.y * 0.35, gs_w.z) * (0.14 * sast_fade);
        vec3 gs_tan = gs_raw - wn * dot(gs_raw, wn);
        float sl = length(gs_tan);
        if (sl > 0.115) {
            gs_tan *= (0.115 / sl);
        }
        g_sast = gs_tan;
    }

    // Keep resolved drift normals on distant slopes. Fade each band from
    // four to two pixels per shortest wavelength, including oblique views.
    vec3 g_meso_wind = vec3(0.0);
    float meso_fade = smoothstep(6.0, 26.0, cam_dist) * (1.0 - smoothstep(0.25, 0.5, pixel_m * 0.19));
    if (meso_fade > 0.005) {
        vec3 mw = vec3(
            qnoise3_snow(wp * 0.045 + vec3(5.3, 1.1, 8.7)),
            qnoise3_snow(wp * 0.045 + vec3(17.2, 6.4, 3.3)),
            qnoise3_snow(wp * 0.045 + vec3(12.1, 3.4, 21.9))
        ) - vec3(0.5);
        vec3 mp1 = rotA * (wp_wind * 0.11) + mw * 2.4 + vec3(4.1, 1.8, 7.3);
        vec3 mp2 = rotB * (wp_wind * 0.19) - mw * 2.1 + vec3(9.7, 5.2, 3.4);
        vec4 mn1 = qnoise3_grad(mp1);
        vec4 mn2 = qnoise3_grad(mp2);
        vec3 gm1 = transpose(rotA) * (mn1.xyz * 0.11);
        vec3 gm2 = transpose(rotB) * (mn2.xyz * 0.19);
        vec3 gm_w = (gm1 * (0.64 * (0.75 + 0.50 * mn1.w)) + gm2 * 0.36);
        gm_w -= wdir3 * (0.31 * dot(gm_w, wdir3));
        vec3 gm_raw = vec3(gm_w.x, gm_w.y * 0.30, gm_w.z) * (0.85 * meso_fade);
        vec3 gm_tan = gm_raw - wn * dot(gm_raw, wn);
        float ml = length(gm_tan);
        if (ml > 0.13) {
            gm_tan *= (0.13 / ml);
        }
        g_meso_wind = gm_tan;
    }

    // Macro snow-drift swells (~0.025 m^-1, ~40 m scale).
    vec3 g_macro_drift = vec3(0.0);
    float macro_fade = smoothstep(35.0, 95.0, cam_dist) * (1.0 - smoothstep(0.25, 0.5, pixel_m * 0.046));
    if (macro_fade > 0.005) {
        vec3 kw = vec3(
            qnoise3_snow(wp * 0.011 + vec3(2.4, 0.9, 6.1)),
            qnoise3_snow(wp * 0.011 + vec3(14.1, 5.2, 9.7)),
            qnoise3_snow(wp * 0.011 + vec3(8.7, 3.1, 19.5))
        ) - vec3(0.5);
        vec3 kp1 = rotA * (wp_wind * 0.025) + kw * 2.1 + vec3(11.3, 3.7, 5.9);
        vec3 kp2 = rotB * (wp_wind * 0.046) - kw * 1.8 + vec3(2.9, 8.4, 14.1);
        vec4 kn1 = qnoise3_grad(kp1);
        vec4 kn2 = qnoise3_grad(kp2);
        vec3 gk1 = transpose(rotA) * (kn1.xyz * 0.025);
        vec3 gk2 = transpose(rotB) * (kn2.xyz * 0.046);
        vec3 gk_w = gk1 * 0.64 + gk2 * 0.36;
        gk_w -= wdir3 * (0.31 * dot(gk_w, wdir3));
        vec3 gk_raw = vec3(gk_w.x, gk_w.y * 0.30, gk_w.z) * (4.6 * macro_fade);
        vec3 gk_tan = gk_raw - wn * dot(gk_raw, wn);
        float kl = length(gk_tan);
        if (kl > 0.19) {
            gk_tan *= (0.19 / kl);
        }
        g_macro_drift = gk_tan;
        drift_val = mix(drift_val, clamp(kn1.w * 0.65 + kn2.w * 0.35, 0.0, 1.0), smoothstep(24.0, 90.0, cam_dist));
    }

    out_pert_wn = normalize(wn - g_tan - g_sast - g_meso_wind - g_macro_drift);
    out_vals = vec3(drift_val, n1_val, n2_val);
}

float eval_snow_sparkle(vec3 wp, vec3 pert_wn, vec3 view_dir, vec3 sun_dir, float snow_fresh, float sun_direct_frac, float cam_dist, float lo_thr, float hi_thr) {
    if (cam_dist >= 26.0 || sun_direct_frac <= 0.005 || snow_fresh <= 0.005) {
        return 0.0;
    }
    vec3 half_vec = normalize(sun_dir + view_dir);
    float sun_facet = smoothstep(0.76, 0.98, dot(pert_wn, half_vec));
    if (sun_facet <= 0.002) {
        return 0.0;
    }
    mat3 rot2 = mat3(
        vec3( 0.7986355,  0.0000000, -0.6018150),
        vec3( 0.2917657,  0.8746197,  0.3871862),
        vec3( 0.5263593, -0.4848096,  0.6985023)
    );
    float grn_fade = 1.0 - smoothstep(6.0, 26.0, cam_dist);
    float crystal_a = qnoise3_snow(wp * 58.0 + view_dir * 0.45 + vec3(5.1, 8.7, 2.3));
    float crystal_b = qnoise3_snow(rot2 * (wp * 124.0) - view_dir * 0.55 + vec3(13.4, 2.9, 6.8));
    return sun_facet * smoothstep(lo_thr, hi_thr, crystal_a * 0.52 + crystal_b * 0.48)
         * snow_fresh * sun_direct_frac * grn_fade;
}

// Kubelka-Munk layer over a reflecting substrate. Return the per-channel
// fraction of the distance from backing reflectance to semi-infinite snow.
// tau is scattering coefficient times snow water equivalent normal to the bank.
vec3 bank_snow_fraction(vec3 bulk, vec3 soil, float tau) {
    vec3 a = clamp(bulk, vec3(0.0001), vec3(1.0));
    vec3 z = tau * (1.0 - a * a) / a;
    // Stable in the lossless limit a -> 1.
    vec3 ratio = mix((1.0 - exp(-z)) / max(z, vec3(0.0001)),
                     1.0 - z * 0.5, 1.0 - step(vec3(0.0001), z));
    vec3 c = (tau / a) * ratio;
    vec3 g = clamp(soil, vec3(0.0), vec3(1.0));
    return c * (1.0 - a * g) / (1.0 + c * a * (a - g));
}

void fragment() {

    vec3 base_vert_view_nrm = NORMAL;
    float pixel_m = max(length(dFdx(v_world_pos)), length(dFdy(v_world_pos)));
    vec4 w0 = max(v_w0, vec4(0.0));
    vec4 w1 = max(v_w1, vec4(0.0));
    float total = w0.x + w0.y + w0.z + w0.w + w1.x + w1.y + w1.z + w1.w;
    float inv = total > 0.0001 ? 1.0 / total : 1.0;
    w0 *= inv;
    w1 *= inv;

    float v_cam_dist = length(v_world_pos - CAMERA_POSITION_WORLD);

    // Height-based organic splat transition blending: wherever two or more terrain surfaces
    // meet (0 < w < 1), warp & sharpen the boundary using multi-scale world-space rock/tuft/scree
    // relief so transitions read as natural interlocking clumps, stones & crevices instead of
    // straight 1-meter airbrushed vertex gradients!
    float w_max_raw = max(max(max(w0.x, w0.y), max(w0.z, w0.w)), max(max(w1.x, w1.y), max(w1.z, w1.w)));
    if (w_max_raw < 0.995 && v_cam_dist < 600.0) {
        vec3 wp_t = v_tri_pos;
        float t_macro = fbm4(wp_t * 0.28 + vec3(2.1, 0.4, 5.7));       // ~3.5m organic drift edge
        float t_mid   = fbm4(wp_t * 1.15 + vec3(8.3, 1.2, 3.1));       // ~0.9m grass-clump / boulder-apron lobes
        float t_fine  = v_cam_dist < 70.0
            ? (vnoise3(wp_t * 5.5) * 0.6 + vnoise3(wp_t * 14.0) * 0.4)
            : 0.5;
        float t_crag  = fbm4(wp_t * 0.65 + vec3(4.7, 2.3, 9.1));

        // Distinct organic height profiles per surface so stones poke through soil, grass clumps invade
        // gravel/dirt in ragged tufts, and wet mud fills low pockets cleanly:
        vec4 h0 = vec4(
            t_macro * 0.42 + t_mid * 0.36 + t_fine * 0.22,              // x: grass clumps
            (1.0 - t_macro) * 0.34 + t_mid * 0.36 + (1.0 - t_fine) * 0.30, // y: dirt / needle duff
            t_crag * 0.52 + t_fine * 0.30 + 0.14,                       // z: solid granite outcrops
            t_macro * 0.55 + t_mid * 0.30 + 0.10                        // w: snow drifts
        );
        vec4 h1 = vec4(
            (1.0 - t_crag) * 0.36 + t_fine * 0.44 + t_mid * 0.20,       // x: angular scree/gravel cobbles
            0.48 + t_fine * 0.22,                                       // y: packed dirt trail
            t_macro * 0.38 + (1.0 - t_mid) * 0.34 + t_fine * 0.28,      // z: alluvial bank silt
            (1.0 - t_macro) * 0.45 + (1.0 - t_mid) * 0.35 + (1.0 - t_fine) * 0.20 // w: low recessed creek mud
        );

        // Apply multi-scale edge perturbation strictly to active layers, fading smoothly out to 600 m
        float splat_fade = 1.0 - smoothstep(180.0, 600.0, v_cam_dist);
        float trans_str = mix(0.56, 0.30, smoothstep(45.0, 240.0, v_cam_dist)) * (0.40 + 0.60 * splat_fade);
        vec4 act0 = smoothstep(vec4(0.0), vec4(0.06), w0);
        vec4 act1 = smoothstep(vec4(0.0), vec4(0.06), w1);
        vec4 eff0 = w0 + act0 * (h0 * trans_str);
        vec4 eff1 = w1 + act1 * (h1 * trans_str);
        float eff_max = max(max(max(eff0.x, eff0.y), max(eff0.z, eff0.w)), max(max(eff1.x, eff1.y), max(eff1.z, eff1.w)));
        // Crisp 0.22 blend window: soft enough to avoid pixel aliasing, sharp enough to eliminate muddy airbrushing!
        float win = 0.22;
        vec4 bw0 = max(eff0 - vec4(eff_max - win), vec4(0.0)) * act0;
        vec4 bw1 = max(eff1 - vec4(eff_max - win), vec4(0.0)) * act1;
        float bsum = bw0.x + bw0.y + bw0.z + bw0.w + bw1.x + bw1.y + bw1.z + bw1.w;
        if (bsum > 0.0001) {
            w0 = mix(w0, bw0 / bsum, splat_fade);
            w1 = mix(w1, bw1 / bsum, splat_fade);
        }
    }

    float macro_w = 0.24 * smoothstep(6.0, 22.0, v_cam_dist);
    float stoch_w = 1.0 - smoothstep(35.0, 50.0, v_cam_dist);

    vec2 uv_base = UV * 4.2;
    // Both forest floor scans span two metres. One terrain UV spans eight.
    vec2 uv_duff = UV * 4.0;
    vec2 uv_micro = UV * 13.5;
    vec2 uv_macro = ground_macro_rotation() * UV * 0.88;
    vec2 duv_b_dx = dFdx(uv_base);
    vec2 duv_b_dy = dFdy(uv_base);
    vec2 duv_d_dx = dFdx(uv_duff);
    vec2 duv_d_dy = dFdy(uv_duff);
    vec2 duv_mi_dx = dFdx(uv_micro);
    vec2 duv_mi_dy = dFdy(uv_micro);
    vec2 duv_m_dx = dFdx(uv_macro);
    vec2 duv_m_dy = dFdy(uv_macro);

    // Match triplanar Y scale exactly to planar uv_base (UV * 4.2 = v_tri_pos.xz * 4.2/8.0 = 0.525 cycles/m)
    // so there is ZERO UV scale jump when smoothly blending planar -> triplanar on steep slopes.
    vec2 tri_uv_x = v_tri_pos.zy * 0.525;
    vec2 tri_uv_y = v_tri_pos.xz * 0.525;
    vec2 tri_uv_z = v_tri_pos.xy * 0.525;
    vec2 dtx_dx = dFdx(tri_uv_x);
    vec2 dtx_dy = dFdy(tri_uv_x);
    vec2 dty_dx = dFdx(tri_uv_y);
    vec2 dty_dy = dFdy(tri_uv_y);
    vec2 dtz_dx = dFdx(tri_uv_z);
    vec2 dtz_dy = dFdy(tri_uv_z);
    vec2 lichen_uv_x = v_tri_pos.zy * 1.4;
    vec2 lichen_uv_y = v_tri_pos.xz * 1.4;
    vec2 lichen_uv_z = v_tri_pos.xy * 1.4;
    vec2 dlx_dx = dFdx(lichen_uv_x);
    vec2 dlx_dy = dFdy(lichen_uv_x);
    vec2 dly_dx = dFdx(lichen_uv_y);
    vec2 dly_dy = dFdy(lichen_uv_y);
    vec2 dlz_dx = dFdx(lichen_uv_z);
    vec2 dlz_dy = dFdy(lichen_uv_z);
    vec3 tri_w = pow(abs(v_world_norm), vec3(4.0));
    tri_w /= max(tri_w.x + tri_w.y + tri_w.z, 0.0001);
    float tri_blend = 1.0 - smoothstep(0.76, 0.90, abs(v_world_norm.y));
    vec3 ground_t = normalize((INV_VIEW_MATRIX * vec4(TANGENT, 0.0)).xyz);
    vec3 ground_b = normalize((INV_VIEW_MATRIX * vec4(BINORMAL, 0.0)).xyz);

    vec3 alb = vec3(0.0);
    vec3 nrm = vec3(0.0);
    float rgh = 0.0;

    if (w0.x > 0.001) {
        vec3 a, n;
        sample_ground_layer(uv_duff, duv_d_dx, duv_d_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 0.0, a, n);
        vec3 ma, mn;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 8.0, ma, mn);
        float meadow_var = fbm4(v_tri_pos * 0.085 + vec3(3.7, 1.1, 6.2));
        vec3 lush_meadow = mix(vec3(0.30, 0.44, 0.21), vec3(0.40, 0.50, 0.24), smoothstep(0.28, 0.72, meadow_var));
        vec3 cured_meadow = mix(vec3(0.34, 0.34, 0.24), vec3(0.54, 0.49, 0.36), smoothstep(0.28, 0.72, meadow_var));
        float site_south = clamp(v_world_norm.z, -1.0, 1.0);
        float creek_damp = v_snow_info.z < 5.5 ? (1.0 - smoothstep(1.5, 5.5, v_snow_info.z)) : 0.0;
        float terrain_cure = clamp(u_grass_curing_frac + site_south * 0.18 - creek_damp * 0.32, 0.0, 1.0);
        float cured = smoothstep(0.06, 0.92, terrain_cure);
        vec3 meadow_tint = mix(lush_meadow, cured_meadow, cured);
        // Linear G/R, P20 and P80 of forrest_ground_01. Use an achromatic
        // exposure for the dry fraction so twigs retain their photographed hue.
        float turf = smoothstep(0.698, 1.065, a.g / max(a.r, 0.001));
        float moss_weight = 0.18 * turf;
        float dry_gain = dot(meadow_tint, vec3(0.2126, 0.7152, 0.0722));
        a = mix(a, ma, moss_weight) * mix(vec3(dry_gain), meadow_tint, turf);
        n = normalize(mix(n, mn, moss_weight) * 2.0 - 1.0) * 0.5 + 0.5;
        alb += a * w0.x;
        nrm += n * w0.x;
        rgh += 0.92 * w0.x;
    }
    if (w0.y > 0.001) {
        vec3 a = vec3(0.0);
        vec3 n = vec3(0.5, 0.5, 1.0);
        if (tri_blend < 0.999) {
            sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 1.0, a, n);
        }
        if (tri_blend > 0.001) {
            vec3 at, nt;
            sample_ground_layer_triplanar(
                tri_w, ground_t, ground_b,
                tri_uv_x, dtx_dx, dtx_dy,
                tri_uv_y, dty_dx, dty_dy,
                tri_uv_z, dtz_dx, dtz_dy,
                macro_w, stoch_w, 1.0, at, nt);
            a = tri_blend >= 0.999 ? at : mix(a, at, tri_blend);
            n = tri_blend >= 0.999 ? nt : normalize(mix(n, nt, tri_blend) * 2.0 - 1.0) * 0.5 + 0.5;
        }
        float dl_y = dot(a, vec3(0.299, 0.587, 0.114));
        // forest_ground_06 is already dark soil (~0.068 linear). Retain
        // the photographed pores and let the moisture fields darken it.
        a = mix(vec3(dl_y), a, 0.67);
        alb += a * w0.y;
        nrm += n * w0.y;
        rgh += 0.94 * w0.y;
    }
    // Origin-safe world coordinates (v_tri_pos.xz is baked from absolute world meters, invariant across origin rebases).
    vec3 snow_wp = v_tri_pos;
    float northness = clamp(-v_world_norm.z, 0.0, 1.0);
    float southness = clamp(v_world_norm.z, 0.0, 1.0);
    float canopy_shade = clamp(v_eco.y, 0.0, 1.0);
    float hollow_ao = clamp(1.0 - v_eco.x, 0.0, 1.0);
    float cold_shelter = clamp(northness * 0.75 + canopy_shade * 0.42 + hollow_ao * 0.28, 0.0, 1.25);
    float sun_exposure = southness * (1.0 - canopy_shade * 0.75);

    vec3 wn_snow = normalize(v_world_norm);
    float emergent_drift = max(0.15, v_snow_info.w);
    float emergent_drift_bias = clamp(emergent_drift - 1.0, -0.65, 0.85);
    float frag_raw_asl = u_asl_datum_m + (v_tri_pos.y - u_asl_y_offset_m) * u_asl_scale;
    float frag_elev_asl = (u_asl_scale > 1.5) ? clamp(frag_raw_asl, u_asl_datum_m, u_asl_datum_m + 1400.0) : frag_raw_asl;
    float snow_warp = 0.0;
    float lut_couloir_offset = 0.0;
    float lut_warp_w = smoothstep(120.0, 260.0, v_cam_dist);
    if (w0.w > 0.001 || (v_cam_dist > 38.0 && frag_elev_asl > 2500.0) || (u_snow_lut_enabled > 0.5 && lut_warp_w > 0.001)) {
        snow_warp = (fbm4(v_tri_pos * 0.0085) - 0.5) * 95.0 + (fbm4(v_tri_pos * 0.022) - 0.5) * 42.0;
        if (u_snow_lut_enabled > 0.5 && lut_warp_w > 0.001) {
            vec3 c_p = vec3(v_tri_pos.x * 0.016 + v_tri_pos.z * 0.012, v_tri_pos.y * 0.005, v_tri_pos.z * 0.016 - v_tri_pos.x * 0.012);
            float couloir_ch = 1.0 - abs(fbm4(c_p) * 2.0 - 1.0);
            lut_couloir_offset = (couloir_ch - 0.45) * 85.0 * (0.55 + 0.45 * northness - 0.25 * sun_exposure);
        }
    }
    float pixel_swe_m = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float lut_elev_asl = frag_elev_asl + (snow_warp * 0.85 + lut_couloir_offset) * lut_warp_w;
        float band_t = clamp((lut_elev_asl - u_snow_lut_min_elev_m) / max(u_snow_lut_max_elev_m - u_snow_lut_min_elev_m, 1.0), 0.0, 1.0);
        float v_band = (0.5 + band_t * 7.0) / 8.0;
        float swe_flat  = texture(u_snow_lut_tex, vec2(0.5 / 6.0, v_band)).r;
        float swe_south = texture(u_snow_lut_tex, vec2(1.5 / 6.0, v_band)).r;
        float swe_north = texture(u_snow_lut_tex, vec2(2.5 / 6.0, v_band)).r;
        float swe_east  = texture(u_snow_lut_tex, vec2(3.5 / 6.0, v_band)).r;
        float swe_west  = texture(u_snow_lut_tex, vec2(4.5 / 6.0, v_band)).r;
        float swe_shade = texture(u_snow_lut_tex, vec2(5.5 / 6.0, v_band)).r;

        float sin_slope = sqrt(max(0.0, 1.0 - wn_snow.y * wn_snow.y));
        float slope_tilt = clamp(sin_slope / 0.42261826, 0.0, 1.0);
        float w_s = max(0.0, wn_snow.z);
        float w_n = max(0.0, -wn_snow.z);
        float w_e = max(0.0, wn_snow.x);
        float w_w = max(0.0, -wn_snow.x);
        float w_sum = w_s + w_n + w_e + w_w;
        float swe_slope = w_sum > 0.0001
            ? (w_s * swe_south + w_n * swe_north + w_e * swe_east + w_w * swe_west) / w_sum
            : swe_flat;
        float swe_open = mix(swe_flat, swe_slope, slope_tilt);
        pixel_swe_m = mix(swe_open, swe_shade, canopy_shade);
    }

    // Fine micro-grain (< 1.5 cm) strictly for waterline / melt-toe edge breakup.
    float snow_fine = (w0.w > 0.001 || pixel_swe_m > 0.002 || u_snow_cover > 0.005)
        ? (vnoise3(snow_wp * 0.92 + vec3(3.1, 0.7, 5.4)) * 0.60
           + vnoise3(snow_wp * 2.10 + vec3(8.4, 2.1, 1.9)) * 0.40)
        : 0.5;

    // Slope thresholds: cos(40 deg) = 0.766 (no bare rock above this), cos(50 deg) = 0.643 (full exposure below this);
    // soil-mantled slopes stay vegetated up to ~35-40 deg and bedrock dominates beyond ~50 deg.
    float steep_bare_slope = 1.0 - smoothstep(0.643, 0.766, v_world_norm.y);
    float steep_open_ground = 1.0 - smoothstep(0.25, 0.65, clamp(v_eco.y, 0.0, 1.0));
    float steep_hill_w = (w0.y + w0.x) * steep_bare_slope * steep_open_ground;
    float alpine_w = clamp(w0.z + w0.w + w1.x + steep_hill_w, 0.0, 1.0);
    float alpine_gravel = smoothstep(3150.0, 3380.0, frag_elev_asl);
    float rock_relief_w = clamp(w0.z + w0.w + w1.x * (0.45 + 0.55 * alpine_gravel) + steep_hill_w, 0.0, 1.0);

    vec3 base_wn = normalize(v_world_norm);
    vec3 rock_wn = base_wn;
    float rock_ledge = 0.45;
    float rock_crack = 0.0;
    float rock_ridge_rib = 0.5;
    if (rock_relief_w > 0.002 || v_world_norm.y < 0.85) {
        eval_alpine_granite_relief(v_tri_pos, base_wn, v_cam_dist, rock_wn, rock_ledge, rock_crack, rock_ridge_rib);
    }

    // Apply rock normal snow-shedding strictly on rocky cliffs/steep faces; deep SurfSnow basins remain continuous
    // without carving thin contour-line nets across snowy slopes.
    float snow_rock_mask = clamp(rock_relief_w * max(w0.z + w1.x * 0.65, 1.0 - smoothstep(0.64, 0.78, v_world_norm.y)), 0.0, 1.0);
    float eff_ny = mix(v_world_norm.y, rock_wn.y, snow_rock_mask * 0.62)
                 + (rock_ledge - 0.45) * 0.09 * snow_rock_mask
                 - rock_crack * 0.04 * snow_rock_mask;
    float cliff_shed_smooth = smoothstep(0.56, 0.74, v_world_norm.y);
    float cliff_shed_rock = smoothstep(0.55, 0.67, eff_ny);
    float cliff_shed = mix(cliff_shed_smooth, cliff_shed_rock, snow_rock_mask);
    float north_crevice_hold = northness * smoothstep(0.42, 0.62, eff_ny) * 0.42;
    float slope_snow_ok = clamp(max(cliff_shed, north_crevice_hold), 0.0, 1.0);
    float snow_w = 0.0;
    if (w0.w > 0.001) {
        float steep_snow_ok = mix(smoothstep(0.70, 0.84, v_world_norm.y), smoothstep(0.60, 0.72, eff_ny), snow_rock_mask);
        float high_elev_snow = smoothstep(3750.0, 4050.0, frag_elev_asl + snow_warp * 1.4 + northness * 90.0 - sun_exposure * 85.0 + emergent_drift_bias * 95.0);
        float bowl_snow = mix(smoothstep(0.76, 0.88, v_world_norm.y), smoothstep(0.66, 0.78, eff_ny), snow_rock_mask)
                        * smoothstep(3650.0, 3950.0, frag_elev_asl + snow_warp * 1.05 + northness * 75.0 + emergent_drift_bias * 80.0);
        snow_w = w0.w * max(high_elev_snow * max(steep_snow_ok, north_crevice_hold * 0.65), bowl_snow);
        if (u_snow_lut_enabled > 0.5) {
            snow_w *= smoothstep(0.004, 0.075, pixel_swe_m);
        }
    }
    float exposed_rock_from_snow = max(w0.w - snow_w, 0.0);

    bool need_rock = (w0.z > 0.001) || (exposed_rock_from_snow > 0.001) || (w1.x > 0.001 && (alpine_gravel > 0.002 || v_world_norm.y < 0.85));
    vec3 rock_alb_base = vec3(0.0);
    vec3 rock_world_nrm_base = rock_wn;
    if (need_rock) {
        sample_rock_triplanar(
            v_tri_pos, tri_w,
            normalize(mix(base_wn, rock_wn, smoothstep(9.0, 65.0, v_cam_dist))),
            tri_uv_x, tri_uv_y, tri_uv_z,
            dtx_dx, dtx_dy,
            dty_dx, dty_dy,
            dtz_dx, dtz_dy,
            rock_alb_base, rock_world_nrm_base);
    }

    vec3 rock_world_nrm = rock_world_nrm_base;
    float rock_nrm_bypass = 0.0;
    float steep_cliff_amt = 1.0 - smoothstep(0.54, 0.84, v_world_norm.y);

    if (w0.z > 0.001) {
        vec3 a = eval_colorado_granite_albedo(
            v_tri_pos, rock_alb_base, rock_ledge, rock_crack, rock_ridge_rib, v_cam_dist, steep_cliff_amt);
        vec3 n = vec3(0.5, 0.5, 1.0);

        float rock_rgh = 0.89;
        float lichen_elev_keep = 1.0 - smoothstep(3300.0, 3550.0, frag_elev_asl);
        float lichen_keep = (1.0 - smoothstep(0.016, 0.040, pixel_m)) * (1.0 - smoothstep(45.0, 95.0, v_cam_dist)) * smoothstep(0.25, 0.65, w0.z) * lichen_elev_keep;
        if (lichen_keep > 0.002 && v_world_norm.y > 0.12) {
            vec3 la_x, la_y, la_z, ln_x, ln_y, ln_z;
            sample_stochastic_layer(lichen_uv_x, dlx_dx, dlx_dy, 9.0, la_x, ln_x);
            sample_stochastic_layer(lichen_uv_y, dly_dx, dly_dy, 9.0, la_y, ln_y);
            sample_stochastic_layer(lichen_uv_z, dlz_dx, dlz_dy, 9.0, la_z, ln_z);
            vec3 lichen_alb = la_x * tri_w.x + la_y * tri_w.y + la_z * tri_w.z;
            vec3 lichen_world = reorient_triplanar_world_nrm(rock_world_nrm, tri_w,
                ln_x * 2.0 - 1.0, ln_y * 2.0 - 1.0, ln_z * 2.0 - 1.0);
            vec3 lichen_col;
            float lichen_any;
            float rock_crevice_ok = smoothstep(0.045, 0.115, dot(a, vec3(0.299, 0.587, 0.114)));
            eval_lichen_scan(v_tri_pos, v_world_norm.y, lichen_keep * rock_crevice_ok, lichen_alb, lichen_col, lichen_any);
            a = mix(a, lichen_col, lichen_any);
            rock_world_nrm = normalize(mix(rock_world_nrm, lichen_world, lichen_any));
            rock_rgh = mix(rock_rgh, 0.94, lichen_any);
        }

        alb += a * w0.z;
        nrm += n * w0.z;
        rgh += rock_rgh * w0.z;
        rock_nrm_bypass += w0.z;
    }
    if (snow_w > 0.001) {
        vec3 a, n;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 3.0, a, n);
        alb += a * snow_w;
        nrm += n * snow_w;
        rgh += 0.55 * snow_w;
    }
    if (exposed_rock_from_snow > 0.001) {
        vec3 a = eval_colorado_granite_albedo(
            v_tri_pos, rock_alb_base, rock_ledge, rock_crack, rock_ridge_rib, v_cam_dist, steep_cliff_amt);
        alb += a * exposed_rock_from_snow;
        nrm += vec3(0.5, 0.5, 1.0) * exposed_rock_from_snow;
        rgh += 0.90 * exposed_rock_from_snow;
        rock_nrm_bypass += exposed_rock_from_snow;
    }
    if (w1.x > 0.001) {
        vec3 a = vec3(0.0);
        vec3 n = vec3(0.5, 0.5, 1.0);
        if (tri_blend < 0.999) {
            sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 4.0, a, n);
        }
        if (tri_blend > 0.001) {
            vec3 at, nt;
            sample_ground_layer_triplanar(
                tri_w, ground_t, ground_b,
                tri_uv_x, dtx_dx, dtx_dy,
                tri_uv_y, dty_dx, dty_dy,
                tri_uv_z, dtz_dx, dtz_dy,
                macro_w, stoch_w, 4.0, at, nt);
            a = tri_blend >= 0.999 ? at : mix(a, at, tri_blend);
            n = tri_blend >= 0.999 ? nt : normalize(mix(n, nt, tri_blend) * 2.0 - 1.0) * 0.5 + 0.5;
        }
        float gl = dot(a, vec3(0.299, 0.587, 0.114));
        float gv_m = fbm4(v_tri_pos * 0.14 + vec3(2.3, 0.7, 5.1));
        float gv_s = fbm4(v_tri_pos * 0.58 + vec3(7.1, 1.9, 3.4));
        float gv_feld = smoothstep(0.26, 0.74, fbm4(v_tri_pos * 0.24 + vec3(4.1, 1.3, 7.9)));
        // Preserve the scan's dark interstices and small colored clasts.
        vec3 gravel_tint = mix(vec3(0.60, 0.64, 0.70), vec3(0.88, 0.74, 0.63), gv_feld);
        a = mix(vec3(gl), a, 0.34) * gravel_tint * mix(0.76, 1.18, gv_m * 0.60 + gv_s * 0.40);
        float steep_rock = 1.0 - smoothstep(0.72, 0.84, v_world_norm.y);
        float gravel_rock_mix = max(steep_rock * 0.82, alpine_gravel * 0.55);
        if (gravel_rock_mix > 0.002) {
            vec3 unified_rock = eval_colorado_granite_albedo(
                v_tri_pos, rock_alb_base, rock_ledge, rock_crack, rock_ridge_rib, v_cam_dist, steep_cliff_amt);
            a = mix(a, unified_rock, gravel_rock_mix);
        }
        alb += a * w1.x;
        nrm += n * w1.x;
        rgh += 0.92 * w1.x;
        rock_nrm_bypass += w1.x * gravel_rock_mix;
    }
    if (w1.y > 0.001) {
        vec3 a, n;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 5.0, a, n);
        float road_l = dot(a, vec3(0.299, 0.587, 0.114));
        a = mix(vec3(road_l) * vec3(0.42, 0.39, 0.35), a * vec3(0.32, 0.30, 0.27), 0.32);
        vec3 g_a, g_n;
        sample_ground_layer(uv_micro * 0.55, duv_mi_dx * 0.55, duv_mi_dy * 0.55, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 4.0, g_a, g_n);
        float g_gl = dot(g_a, vec3(0.299, 0.587, 0.114));
        g_a = mix(vec3(0.24, 0.22, 0.20), vec3(g_gl) * vec3(0.50, 0.45, 0.40), 0.42);
        float grit_n = fbm4(v_tri_pos * 2.6 + vec3(9.1, 2.4, 5.7));
        float pebble_mask = smoothstep(0.24, 0.60, grit_n) * 0.52;
        float edge_duff = (1.0 - smoothstep(0.45, 0.92, w1.y)) * smoothstep(0.34, 0.66, fbm4(v_tri_pos * 1.4));
        if (edge_duff > 0.002) {
            vec3 d_a, d_n;
            sample_ground_layer(uv_duff, duv_d_dx, duv_d_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 10.0, d_a, d_n);
            float edl = dot(d_a, vec3(0.299, 0.587, 0.114));
            d_a = mix(vec3(edl), d_a, 0.40) * vec3(0.48, 0.43, 0.37);
            a = mix(a, d_a, edge_duff * 0.65);
            n = mix(n, d_n, edge_duff * 0.60);
        }
        a = mix(a, g_a, pebble_mask);
        vec3 n_road = n * 2.0 - 1.0;
        vec3 n_grit = g_n * 2.0 - 1.0;
        n = normalize(vec3(n_road.xy + n_grit.xy * (0.45 + pebble_mask * 0.40), max(n_road.z, 0.15))) * 0.5 + 0.5;
        float rut_grain = vnoise3(v_tri_pos * 12.0) * 0.5 + vnoise3(v_tri_pos * 32.0) * 0.5;
        a *= 0.82 + 0.34 * rut_grain;
        alb += a * w1.y;
        nrm += n * w1.y;
        rgh += 0.93 * w1.y;
    }
    if (w1.z > 0.001) {
        vec3 a, n;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 6.0, a, n);
        // Natural Colorado stream-bank granite silt & damp alluvial gravel (not bright yellow beach sand!)
        float sl = dot(a, vec3(0.299, 0.587, 0.114));
        float bank_damp = smoothstep(0.05, 0.55, w1.w + 0.35 * fbm4(v_tri_pos * 0.45));
        vec3 dry_silt = mix(vec3(sl), a, 0.34) * vec3(0.32, 0.295, 0.255);
        vec3 damp_silt = dry_silt * vec3(0.52, 0.50, 0.46);
        a = mix(dry_silt, damp_silt, bank_damp * 0.72);
        alb += a * w1.z;
        nrm += n * w1.z;
        rgh += mix(0.88, 0.62, bank_damp * 0.65) * w1.z;
    }
    if (w1.w > 0.001) {
        vec3 a, n;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 7.0, a, n);
        // Mix damp stream-bank cobbles & gravelly mountain silt into creek-margin soil.
        vec3 c_a, c_n;
        sample_ground_layer(uv_base * 1.15, duv_b_dx * 1.15, duv_b_dy * 1.15, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 4.0, c_a, c_n);
        float cobble_m = smoothstep(0.28, 0.72, fbm4(v_tri_pos * 0.85 + vec3(3.1, 0.4, 7.7)));
        float damp_var = fbm4(v_tri_pos * 0.36 + vec3(1.9, 0.2, 5.4));
        float silt_grain = vnoise3(v_tri_pos * 18.0) * 0.55 + vnoise3(v_tri_pos * 48.0) * 0.45;
        vec3 wet_mud = a * vec3(0.24, 0.21, 0.175);
        vec3 wet_cob = c_a * vec3(0.22, 0.20, 0.18);
        a = mix(wet_mud, wet_cob, cobble_m * 0.62) * mix(0.80, 1.14, damp_var) * mix(0.84, 1.14, silt_grain);
        n = normalize(mix(n, c_n, cobble_m * 0.62) * 2.0 - 1.0) * 0.5 + 0.5;
        float mud_rgh = mix(0.56, 0.78, damp_var * 0.65 + cobble_m * 0.35);

        alb += a * w1.w;
        nrm += n * w1.w;
        rgh += mud_rgh * w1.w;
    }

    float wood_w = w0.x + w0.y;
    float duff_mask = 0.0;
    float moss_mask = 0.0;
    // The streamer's conifer litter collar already contributes to the soil
    // fraction. v_tree_well.z holds trunk proximity, x is interception.
    float trunk_prox = clamp(v_tree_well.z, 0.0, 1.0);
    float crown = max(canopy_shade, trunk_prox);
    if (wood_w > 0.002 && crown > 0.001) {
        float patch_scale = fbm4(v_tri_pos * 0.61 + vec3(4.7, 1.2, 8.3));
        float small_patch = vnoise3(v_tri_pos * 6.4);
        float duff_patch = mix(patch_scale, small_patch, 0.32);
        // The conifer interception footprint also marks the inner crown.
        // Radiative melt alone is weak even immediately beside a trunk.
        float inner_crown = max(trunk_prox, v_tree_well.x);
        float litter_cover = w0.y + w0.x * mix(0.54, 1.0, inner_crown);
        float crown_weight = smoothstep(0.0, 0.58, crown);
        duff_mask = crown_weight * litter_cover * smoothstep(0.24, 0.54, duff_patch + inner_crown * 0.28);

        float moss_patch = mix(1.0 - patch_scale, small_patch, 0.40);
        float needle_suppress = 1.0 - smoothstep(0.32, 0.74, duff_mask);
        float damp_zone = smoothstep(0.12, 0.55, canopy_shade) * (1.0 - smoothstep(0.35, 0.78, trunk_prox));
        // Montane forest floors carry patchy moss in moist, shaded hollows (damp_zone is canopy shade away from trunks,
        // needle_suppress yields to thick duff); [D] cap 0.35 so moss never becomes a continuous wet carpet.
        const float moss_cover_max = 0.35;
        moss_mask = clamp(
            wood_w * smoothstep(0.52, 0.80, moss_patch) * damp_zone * needle_suppress,
            0.0, moss_cover_max);
        if (moss_mask > 0.002) {
            vec3 moss_alb, moss_nrm;
            sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 8.0, moss_alb, moss_nrm);
            moss_alb *= vec3(0.54, 0.66, 0.42);
            alb = mix(alb, moss_alb, moss_mask);
            nrm = mix(nrm, moss_nrm, moss_mask);
            rgh = mix(rgh, 0.94, moss_mask);
        }

        if (duff_mask > 0.002) {
            vec3 duff_alb = vec3(0.0);
            vec3 duff_nrm = vec3(0.5, 0.5, 1.0);
            if (tri_blend < 0.999) {
                sample_ground_layer(uv_duff, duv_d_dx, duv_d_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 10.0, duff_alb, duff_nrm);
            }
            if (tri_blend > 0.001) {
                const float duff_tri_s = 4.0 / 4.2;
                vec3 dat, dnt;
                sample_ground_layer_triplanar(
                    tri_w, ground_t, ground_b,
                    tri_uv_x * duff_tri_s, dtx_dx * duff_tri_s, dtx_dy * duff_tri_s,
                    tri_uv_y * duff_tri_s, dty_dx * duff_tri_s, dty_dy * duff_tri_s,
                    tri_uv_z * duff_tri_s, dtz_dx * duff_tri_s, dtz_dy * duff_tri_s,
                    macro_w, stoch_w, 10.0, dat, dnt);
                duff_alb = tri_blend >= 0.999 ? dat : mix(duff_alb, dat, tri_blend);
                duff_nrm = tri_blend >= 0.999 ? dnt : normalize(mix(duff_nrm, dnt, tri_blend) * 2.0 - 1.0) * 0.5 + 0.5;
            }
            // Light fibers stand out against decomposed humus. Use the
            // same photographed features for color, coverage and normals.
            // The scan has median linear luminance 0.249 and 90th percentile
            // 0.429. Keep the dark gaps opaque beneath the brighter fibers.
            float fibers = smoothstep(0.249, 0.429, dot(duff_alb, vec3(0.299, 0.587, 0.114)));
            vec3 layered_duff = duff_alb * mix(vec3(0.20, 0.19, 0.17), vec3(0.65, 0.58, 0.46), fibers);
            duff_mask += fibers * duff_mask * (1.0 - duff_mask);
            alb = mix(alb, layered_duff, duff_mask);
            nrm = mix(nrm, duff_nrm, duff_mask);
            rgh = mix(rgh, 0.96, duff_mask);
        }

    }

    // The ribbons and their terrain representation split optical depth.
    // CUSTOM3.y encodes vertical cover. Project the missing leaf area along
    // the view ray, correcting for horizontal area on inclined terrain.
    float mesh_fade = smoothstep(u_grass_fade_m.x, u_grass_fade_m.y, v_cam_dist);
    float density = (w0.x + 0.4 * w0.y) * (1.0 - duff_mask);
    if (mesh_fade > 0.0 && v_grass_cover > 0.0 && density > 0.0 && wn_snow.y > 0.0) {
        vec3 eye = normalize(CAMERA_POSITION_WORLD - v_world_pos);
        float mu = max(abs(dot(wn_snow, eye)), 0.00001);
        float gap = pow(max(1.0 - v_grass_cover, 0.0), mesh_fade * density * wn_snow.y / mu);
        float horizon = smoothstep(u_grass_ring.z, u_grass_ring.w, length(v_world_pos.xz - u_grass_ring.xy));
        float cured = smoothstep(0.06, 0.92, u_grass_curing_frac + v_world_norm.z * 0.18 - canopy_shade * 0.14);
        // Linear albedos weighted by side-projected area of grass_0/1/2.
        vec3 sward = mix(vec3(0.123, 0.166, 0.035), vec3(0.149, 0.123, 0.064), cured);
        alb = mix(alb, sward, (1.0 - gap) * wood_w * (1.0 - horizon));
    }

    float close_floor = (1.0 - smoothstep(8.0, 26.0, v_cam_dist)) * clamp(w0.y + duff_mask + moss_mask, 0.0, 1.0);
    float close_soil = close_floor * (1.0 - duff_mask);
    if (close_soil > 0.002) {
        float mg1 = vnoise3(v_tri_pos * 14.0);
        float mg2 = vnoise3(v_tri_pos * 38.0);
        float micro_grain = mg1 * 0.55 + mg2 * 0.45;
        vec3 micro_nrm = mix(
            textureGrad(normal_arr, vec3(uv_micro, 10.0), duv_mi_dx, duv_mi_dy).rgb,
            textureGrad(normal_arr, vec3(uv_micro, 1.0), duv_mi_dx, duv_mi_dy).rgb,
            clamp(w0.y, 0.0, 1.0) * 0.5);
        vec3 n_base = nrm * 2.0 - 1.0;
        vec3 n_det = micro_nrm * 2.0 - 1.0;
        n_det.y = -n_det.y;
        n_base = normalize(vec3(n_base.xy + n_det.xy * (close_soil * 0.62), max(n_base.z, 0.08)));
        nrm = n_base * 0.5 + 0.5;
        alb *= mix(1.0, 0.74 + 0.50 * micro_grain, close_soil * 0.76);
    }

    // Mid-far mountain rock detail: exposed granite follows the model's surface class (rock w0.z, snow-rock w0.w,
    // gravel/talus w1.x) and physical slope only. Grass/dirt ground turns to bare rock solely on genuinely steep,
    // uncanopied faces; vegetated slopes (soil-mantled to ~35-40 deg, forest canopy, tundra turf) keep their turf.
    // Distance only selects the texture scale (near layer sampling -> world-space triplanar granite), never the amount of rock.
    // Cover rock faces using world-space coordinates (v_tri_pos) so FarRing & distant LOD cells have crisp
    // fractured granite matching 3D boulders!
    float mid_far_alpine = smoothstep(38.0, 115.0, v_cam_dist) * alpine_w * alpine_w;
    float mid_far_snow_w = 0.0;
    if (mid_far_alpine > 0.002) {
        vec3 wp = v_tri_pos;
        vec3 tw_m = max(tri_w - vec3(0.10), vec3(0.0));
        tw_m /= max(tw_m.x + tw_m.y + tw_m.z, 0.0001);
        mat2 rot1 = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
        mat2 rot2 = mat2(vec2(0.52, -0.854), vec2(0.854, 0.52));

        // 3 distance-adaptive true-triplanar scales of real photographed fractured granite
        float s1 = 0.16;
        float s2 = 0.045;
        float s3 = 0.013;
        vec2 ux1 = wp.zy * s1; vec2 uy1 = wp.xz * s1; vec2 uz1 = wp.xy * s1;
        vec2 ux2 = (rot1 * wp.zy) * s2 + vec2(0.37, 0.71);
        vec2 uy2 = (rot1 * wp.xz) * s2 + vec2(0.53, 0.19);
        vec2 uz2 = (rot1 * wp.xy) * s2 + vec2(0.17, 0.83);
        vec2 ux3 = (rot2 * wp.zy) * s3 + vec2(0.21, 0.64);
        vec2 uy3 = (rot2 * wp.xz) * s3 + vec2(0.77, 0.31);
        vec2 uz3 = (rot2 * wp.xy) * s3 + vec2(0.41, 0.89);

        vec3 alb1 = vec3(0.0); vec3 alb2 = vec3(0.0); vec3 alb3 = vec3(0.0);
        vec3 n1_x = vec3(0.0, 0.0, 1.0); vec3 n2_x = vec3(0.0, 0.0, 1.0); vec3 n3_x = vec3(0.0, 0.0, 1.0);
        vec3 n1_y = vec3(0.0, 0.0, 1.0); vec3 n2_y = vec3(0.0, 0.0, 1.0); vec3 n3_y = vec3(0.0, 0.0, 1.0);
        vec3 n1_z = vec3(0.0, 0.0, 1.0); vec3 n2_z = vec3(0.0, 0.0, 1.0); vec3 n3_z = vec3(0.0, 0.0, 1.0);
        if (tw_m.x > 0.001) {
            alb1 += textureGrad(albedo_arr, vec3(ux1, 2.0), dFdx(ux1), dFdy(ux1)).rgb * tw_m.x;
            n1_x = textureGrad(normal_arr, vec3(ux1, 2.0), dFdx(ux1), dFdy(ux1)).rgb * 2.0 - 1.0;
            vec3 a2_x;
            sample_stochastic_layer(ux2, dFdx(ux2), dFdy(ux2), 2.0, a2_x, n2_x);
            alb2 += a2_x * tw_m.x;
            n2_x = n2_x * 2.0 - 1.0;
            n2_x.xy = transpose(rot1) * n2_x.xy;
            vec3 a3_x;
            sample_stochastic_layer(ux3, dFdx(ux3), dFdy(ux3), 2.0, a3_x, n3_x);
            alb3 += a3_x * tw_m.x;
            n3_x = n3_x * 2.0 - 1.0;
            n3_x.xy = transpose(rot2) * n3_x.xy;
        }
        if (tw_m.y > 0.001) {
            alb1 += textureGrad(albedo_arr, vec3(uy1, 2.0), dFdx(uy1), dFdy(uy1)).rgb * tw_m.y;
            n1_y = textureGrad(normal_arr, vec3(uy1, 2.0), dFdx(uy1), dFdy(uy1)).rgb * 2.0 - 1.0;
            vec3 a2_y;
            sample_stochastic_layer(uy2, dFdx(uy2), dFdy(uy2), 2.0, a2_y, n2_y);
            alb2 += a2_y * tw_m.y;
            n2_y = n2_y * 2.0 - 1.0;
            n2_y.xy = transpose(rot1) * n2_y.xy;
            vec3 a3_y;
            sample_stochastic_layer(uy3, dFdx(uy3), dFdy(uy3), 2.0, a3_y, n3_y);
            alb3 += a3_y * tw_m.y;
            n3_y = n3_y * 2.0 - 1.0;
            n3_y.xy = transpose(rot2) * n3_y.xy;
        }
        if (tw_m.z > 0.001) {
            alb1 += textureGrad(albedo_arr, vec3(uz1, 2.0), dFdx(uz1), dFdy(uz1)).rgb * tw_m.z;
            n1_z = textureGrad(normal_arr, vec3(uz1, 2.0), dFdx(uz1), dFdy(uz1)).rgb * 2.0 - 1.0;
            vec3 a2_z;
            sample_stochastic_layer(uz2, dFdx(uz2), dFdy(uz2), 2.0, a2_z, n2_z);
            alb2 += a2_z * tw_m.z;
            n2_z = n2_z * 2.0 - 1.0;
            n2_z.xy = transpose(rot1) * n2_z.xy;
            vec3 a3_z;
            sample_stochastic_layer(uz3, dFdx(uz3), dFdy(uz3), 2.0, a3_z, n3_z);
            alb3 += a3_z * tw_m.z;
            n3_z = n3_z * 2.0 - 1.0;
            n3_z.xy = transpose(rot2) * n3_z.xy;
        }

        float d_mid = smoothstep(95.0, 260.0, v_cam_dist);
        float d_far = smoothstep(220.0, 720.0, v_cam_dist);
        float w_m2 = mix(0.32, 0.72, d_mid);
        float w_f3 = d_far * 0.68;
        vec3 photo_rock = mix(mix(alb1, alb2, w_m2), alb3, w_f3);

        float n_m2 = mix(0.32, 0.70, d_mid);
        float n_f3 = d_far * 0.62;
        float n_boost = 1.15 + 0.45 * steep_cliff_amt;
        vec3 tx = mix(mix(n1_x, n2_x, n_m2), n3_x, n_f3); tx.xy *= n_boost;
        vec3 ty = mix(mix(n1_y, n2_y, n_m2), n3_y, n_f3); ty.xy *= n_boost;
        vec3 tz = mix(mix(n1_z, n2_z, n_m2), n3_z, n_f3); tz.xy *= n_boost;
        vec3 alpine_world_nrm = reorient_triplanar_world_nrm(rock_wn, tw_m, tx, ty, tz);

        // Organic domain-warped granite strata joints & fissures (no straight-line polygonal Voronoi tile grid).
        vec3 p_m = wp * 0.009;
        vec3 w_m = vec3(fbm4(p_m + vec3(3.1, 7.2, 1.8)), fbm4(p_m + vec3(9.4, 2.5, 6.3)), fbm4(p_m + vec3(5.2, 8.9, 4.1))) - vec3(0.5);
        float slab_crack = 0.0;
        float crack_keep = 1.0 - smoothstep(0.8, 3.0, pixel_m);
        if (crack_keep > 0.0) {
            vec3 p_d = wp * 0.055;
            vec3 detail_warp = vec3(fbm4(p_d + vec3(1.7, 4.9, 8.2)), fbm4(p_d + vec3(6.1, 2.3, 9.7)), fbm4(p_d + vec3(4.4, 8.1, 3.5))) - vec3(0.5);
            vec3 crag_p1 = vec3(wp.x * 0.042 + wp.y * 0.025, wp.y * 0.055, wp.z * 0.042 - wp.y * 0.022) + w_m * 1.9 + detail_warp * 0.85;
            vec3 crag_p2 = vec3(wp.x * 0.115 - wp.y * 0.045, wp.y * 0.130, wp.z * 0.115 + wp.y * 0.040) + w_m * 1.4 + detail_warp * 1.15;
            vec2 vor1 = voronoi3_edge(crag_p1);
            vec2 vor2 = voronoi3_edge(crag_p2);
            slab_crack = crack_keep * ((1.0 - smoothstep(0.015, 0.14, vor1.x)) * 0.58 + (1.0 - smoothstep(0.015, 0.12, vor2.x)) * 0.42);
        }

        float rock_l = dot(photo_rock, vec3(0.299, 0.587, 0.114));
        float combined_crack = clamp(max(rock_crack, slab_crack * 0.85), 0.0, 1.0);
        vec3 mountain_rock = eval_colorado_granite_albedo(
            wp, photo_rock, rock_ledge, combined_crack, rock_ridge_rib, v_cam_dist, steep_cliff_amt);

        // Crisp couloir snow chutes & summit ledges driven by macro slope, broad granite facets & shelf catch.
        vec3 chute_coord = vec3(wp.x * 0.018 + wp.z * 0.014, wp.y * 0.0055, wp.z * 0.018 - wp.x * 0.014);
        float chute_n = 1.0 - abs(fbm4(chute_coord + w_m * 0.65) * 2.0 - 1.0);
        float rock_ny_catch = mix(v_world_norm.y, rock_wn.y, 0.35) + (rock_ledge - 0.45) * 0.09;
        float couloir_ribbon = smoothstep(0.60, 0.85, chute_n) * smoothstep(0.42, 0.74, rock_ny_catch);
        float high_summit_cap = smoothstep(0.64, 0.78, rock_ny_catch) * smoothstep(3780.0, 4120.0, frag_elev_asl + snow_warp * 0.75 + northness * 75.0 - sun_exposure * 65.0 + emergent_drift_bias * 85.0);
        float high_chute_elev = smoothstep(3550.0, 3880.0, frag_elev_asl + snow_warp * 0.60 + northness * 70.0 - sun_exposure * 65.0 + emergent_drift_bias * 85.0);
        float snow_gully = clamp(max(couloir_ribbon * high_chute_elev * smoothstep(0.08, 0.45, w0.w + 0.25 * high_chute_elev), high_summit_cap * w0.w), 0.0, 1.0);
        if (u_snow_lut_enabled > 0.5) {
            snow_gully *= smoothstep(0.004, 0.075, pixel_swe_m);
        }
        float snow_gully_mask = smoothstep(0.36, 0.52, snow_gully);
        vec3 snow_gully_col = mix(vec3(0.78, 0.82, 0.88), vec3(0.90, 0.92, 0.96), smoothstep(0.25, 0.72, rock_l));
        vec3 far_alpine_col = mix(mountain_rock, snow_gully_col, snow_gully_mask);

        float blend_amt = mid_far_alpine * mix(0.74, 0.96, smoothstep(75.0, 220.0, v_cam_dist));
        alb = mix(alb, far_alpine_col, blend_amt);
        rgh = mix(rgh, mix(0.91, 0.60, snow_gully_mask), blend_amt * 0.88);
        rock_world_nrm = normalize(mix(rock_world_nrm, alpine_world_nrm, blend_amt * 0.92));
        rock_nrm_bypass = clamp(mix(rock_nrm_bypass, 1.0 - snow_gully_mask, blend_amt), 0.0, 1.0);
        mid_far_snow_w = blend_amt * snow_gully_mask;
    }

    // Apply perturbed rock world normal directly to view-space NORMAL on rock/cliff/mid_far_alpine faces,
    // bypassing sheared TANGENT = (1, gx, 0) on steep slopes while leaving forest/grass/mud untouched.
    rock_nrm_bypass = clamp(rock_nrm_bypass, 0.0, 1.0);
    if (rock_nrm_bypass > 0.002) {
        vec3 rock_view_nrm = normalize((VIEW_MATRIX * vec4(rock_world_nrm, 0.0)).xyz);
        NORMAL = normalize(mix(NORMAL, rock_view_nrm, rock_nrm_bypass));
    }

    float dyn_snow_mod = 0.0;
    float dyn_wet_melt = 0.0;
    float seep_albedo = 1.0;
    vec2 dyn_s_uv = (v_world_pos.xz - u_dyn_surface_origin_xz) / max(u_dyn_surface_span_m, 1.0);
    if (dyn_s_uv.x > 0.004 && dyn_s_uv.x < 0.996 && dyn_s_uv.y > 0.004 && dyn_s_uv.y < 0.996) {
        vec4 surf_st = texture(u_dyn_surface_tex, dyn_s_uv);
        float edge_fade = smoothstep(0.004, 0.04, min(min(dyn_s_uv.x, 1.0 - dyn_s_uv.x), min(dyn_s_uv.y, 1.0 - dyn_s_uv.y)));
        surf_st *= edge_fade;

        // Live subsurface Darcy seepage wetness (G): darker damp soil & slicker surface.
        float wet_seep = smoothstep(0.18, 0.92, surf_st.g);
        if (wet_seep > 0.002) {
            seep_albedo = mix(1.0, 0.44, wet_seep * 0.85);
            alb *= seep_albedo;
            rgh = mix(rgh, 0.34, wet_seep * 0.78);
        }

        // Freshly deposited loose gravel/sand bars (B): light tan alluvial sediment.
        float dep_w = smoothstep(0.06, 0.72, surf_st.b);
        if (dep_w > 0.002) {
            vec3 dep_a, dep_n;
            sample_ground_layer(uv_base * 1.10, duv_b_dx * 1.10, duv_b_dy * 1.10, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 6.0, dep_a, dep_n);
            float dl = dot(dep_a, vec3(0.299, 0.587, 0.114));
            vec3 tan_gravel = mix(vec3(dl), dep_a, 0.38) * vec3(0.56, 0.49, 0.39);
            alb = mix(alb, tan_gravel, dep_w * 0.82);
            nrm = mix(nrm, dep_n, dep_w * 0.70);
            rgh = mix(rgh, 0.86, dep_w * 0.60);
        }

        // Dynamic water snowpack & seepage only gently modulate the continuous snow field (zero 16 m square edges).
        float lut_gate = u_snow_lut_enabled > 0.5 ? smoothstep(0.005, 0.08, pixel_swe_m) : smoothstep(0.05, 0.30, u_snow_cover);
        dyn_snow_mod = surf_st.r * 0.16 * lut_gate;
        dyn_wet_melt = wet_seep * 0.08 * u_snow_melt;
    }

    // Unified 2 m GPU watershed clipmap (R=snowDepthM, G=soilSat[0..1], B=surfaceWaterDepthM, A=flowSpeed/regMask).
    float sh_weight = 0.0;
    float sh_snow_depth_m = 0.0;
    float sh_soil_sat = 0.0;
    float sh_surf_depth_m = 0.0;
    float sh_alpha_ch = 0.0;
    if (u_surf_hydro_origin_span.w > 0.5) {
        vec2 sh_uv = (v_world_pos.xz - u_surf_hydro_origin_span.xy) * u_surf_hydro_origin_span.z;
        if (sh_uv.x > 0.004 && sh_uv.x < 0.996 && sh_uv.y > 0.004 && sh_uv.y < 0.996) {
            float sh_edge = smoothstep(0.004, 0.045, min(min(sh_uv.x, 1.0 - sh_uv.x), min(sh_uv.y, 1.0 - sh_uv.y)));
            float sh_rad = 1.0 - smoothstep(220.0, 254.0, length(v_world_pos.xz - CAMERA_POSITION_WORLD.xz));
            float sh_base_w = sh_edge * sh_rad;
            if (sh_base_w > 0.001) {
                float sh_cov = 0.0;
                vec4 sh = sample_surf_hydro_valid(sh_uv, sh_cov);
                sh_weight = sh_base_w * sh_cov;
                if (sh_weight > 0.001) {
                    sh_snow_depth_m = max(sh.r, 0.0);
                    sh_soil_sat = clamp(sh.g, 0.0, 1.0);
                    sh_surf_depth_m = max(sh.b, 0.0);
                    sh_alpha_ch = clamp(sh.a, 0.0, 1.0);
                }
            }
        }
    }

    // Continuous world-space snow field + conifer tree-well pits/berms + damp melt-rims.
    float env_snow = 0.0;
    float bare_melt_rim = 0.0;
    float combined_snow = snow_w;
    float creek_snow_keep = 1.0;
    float near_creek = 0.0;
    // Use the displaced vertical thickness. The conservative scattering
    // limit gates the material evaluation, then the actual scan and substrate
    // determine the RGB response. No snow support outside the resolved layer.
    // Effective scattering per metre SWE from Warren (2019), Fig. 5a.
    float vertical_tau = 124.0 * (310.0 / 1000.0) * v_snow_info.y;
    float optical_snow = vertical_tau / (1.0 + vertical_tau);
    if (v_snow_info.z < 5.5) {
        near_creek = 1.0 - smoothstep(2.8, 5.2, v_snow_info.z);
        creek_snow_keep = mix(1.0, optical_snow, near_creek);
    }
    float canopy_deficit = clamp(v_tree_well.x, 0.0, 1.0);
    float berm_gain = clamp(v_tree_well.y, 0.0, 1.0);
    float trunk_melt_prox = clamp(v_tree_well.z, 0.0, 1.0);
    float frag_tree_well = max(0.08, 1.0 - canopy_deficit + berm_gain);
    const float frag_snow_density = 310.0;
    float spring_melt_gate = smoothstep(0.12, 0.55, clamp(u_snow_melt, 0.0, 1.0));
    float rock_outcrop_expose = clamp(w0.z + (1.0 - smoothstep(0.68, 0.80, v_world_norm.y)), 0.0, 1.0);
    float rib_cut = ((rock_ridge_rib - 0.56) * 0.14 - (rock_ledge - 0.50) * 0.08) * rock_outcrop_expose;
    if (u_snow_lut_enabled > 0.5) {
        float rock_shed_smooth = smoothstep(0.55, 0.95, w0.z) * 0.055;
        float rock_shed_alpine = clamp(w0.z * 0.045 + max(rib_cut, 0.0) * 0.35, 0.0, 0.14);
        float rock_shed = mix(rock_shed_smooth, rock_shed_alpine, alpine_w) * (1.0 - smoothstep(0.10, 0.32, pixel_swe_m));
        float trunk_melt_clear = trunk_melt_prox * spring_melt_gate * mix(0.035, 0.115, clamp(u_snow_melt, 0.0, 1.0));
        float local_swe_m = max(0.0, pixel_swe_m * emergent_drift * frag_tree_well + dyn_snow_mod * 0.06 - dyn_wet_melt * 0.04 - rock_shed - trunk_melt_clear);
        float env_gate = smoothstep(0.0015, 0.012, pixel_swe_m + dyn_snow_mod * 0.02);
        float local_depth_m = local_swe_m * (1000.0 / frag_snow_density);
        if (sh_weight > 0.001) {
            float gpu_depth_m = max(0.0, sh_snow_depth_m * frag_tree_well - rock_shed * 2.0 - trunk_melt_clear * 2.2);
            local_depth_m = mix(local_depth_m, gpu_depth_m, sh_weight);
            env_gate = mix(env_gate, smoothstep(0.004, 0.025, gpu_depth_m), sh_weight);
        }
        float far_toe_t = smoothstep(80.0, 460.0, v_cam_dist);
        float dist_toe_scale = mix(0.014, mix(0.095, 0.042, alpine_w), far_toe_t);
        float toe_macro_round = far_toe_t > 0.001 ? ((vnoise3(snow_wp * 0.065) - 0.5) * 0.075 * far_toe_t) : 0.0;
        float toe_macro = mix(toe_macro_round, -rib_cut, alpine_w);
        float local_toe_perturb = ((snow_fine - 0.5) * dist_toe_scale + toe_macro) * smoothstep(0.004, 0.045, local_depth_m);
        float dist_t = smoothstep(140.0, 520.0, v_cam_dist);
        float opt_hi = mix(mix(0.045, 0.145, dist_t), mix(0.032, 0.075, dist_t), alpine_w);
        float opt_from_swe = smoothstep(mix(0.008, 0.010, alpine_w), opt_hi, local_depth_m + local_toe_perturb);
        env_snow = opt_from_swe * env_gate * slope_snow_ok * creek_snow_keep;
        env_snow = max(env_snow, optical_snow * near_creek);
        combined_snow = clamp(max(max(env_snow, snow_w * creek_snow_keep), mid_far_snow_w), 0.0, 1.0);
        bare_melt_rim = smoothstep(0.004, 0.014, local_swe_m) * (1.0 - smoothstep(0.014, 0.036, local_swe_m))
                      * env_gate * slope_snow_ok * creek_snow_keep * mix(0.30, 1.0, u_snow_melt) * (1.0 - combined_snow);
    } else {
        float env_gate = smoothstep(0.0, 0.08, u_snow_cover);
        float rock_shed_smooth = smoothstep(0.55, 0.95, w0.z) * 0.28;
        float rock_shed_alpine = clamp(w0.z * 0.16 + rib_cut * 0.95, -0.14, 0.36);
        float rock_shed = mix(rock_shed_smooth, rock_shed_alpine, alpine_w) * (1.0 - u_snow_cover);
        float snow_raw = u_snow_cover
                       + cold_shelter * mix(0.28, 0.14, u_snow_cover)
                       - sun_exposure * mix(0.24, 0.10, u_snow_cover)
                       + smoothstep(2720.0, 3450.0, frag_elev_asl) * 0.16
                       + dyn_snow_mod
                       - dyn_wet_melt
                       - rock_shed
                       + emergent_drift_bias * 0.45
                       + (frag_tree_well - 1.0) * 0.35
                       - trunk_melt_prox * spring_melt_gate * mix(0.10, 0.30, clamp(u_snow_melt, 0.0, 1.0));
        env_snow = max(smoothstep(mix(0.41, 0.45, alpine_w), mix(0.57, 0.51, alpine_w), snow_raw) * env_gate * slope_snow_ok * creek_snow_keep, optical_snow * near_creek);
        combined_snow = clamp(max(max(env_snow, snow_w * creek_snow_keep), mid_far_snow_w), 0.0, 1.0);
        bare_melt_rim = smoothstep(0.29, 0.41, snow_raw) * (1.0 - smoothstep(0.41, 0.50, snow_raw))
                      * env_gate * slope_snow_ok * creek_snow_keep * mix(0.30, 1.0, u_snow_melt) * (1.0 - combined_snow);
    }

    // A resolved creek uses the measured wet substrate underneath its snow.
    float finite_bank = near_creek * (1.0 - snow_w) * (1.0 - mid_far_snow_w);
    bare_melt_rim *= 1.0 - finite_bank;
    // Narrow darkened damp melt-rim on bare soil/pine duff right outside melting snow edges.
    if (bare_melt_rim > 0.002) {
        float rim_noise = vnoise3(snow_wp * 2.8) * 0.55 + 0.45;
        float rim_w = bare_melt_rim * rim_noise;
        alb *= mix(1.0, 0.48, rim_w * 0.85);
        rgh = mix(rgh, 0.38, rim_w * 0.72);
    }

    // Authoritative 2 m soil saturation mud darkening & visible meltwater trickle / rain puddle / ponded water sheen.
    float sh_puddle_spec = 0.0;
    if (sh_weight > 0.002 && (combined_snow < 0.92 || finite_bank > 0.0)) {
        float bare_ground_w = 1.0 - combined_snow;
        float reg_wet_w = (sh_surf_depth_m > 0.004) ? 1.0 : mix(0.35, 1.0, sh_alpha_ch);
        float soil_mud_w = smoothstep(0.54, 0.94, sh_soil_sat) * sh_weight * mix(bare_ground_w, 1.0, finite_bank) * reg_wet_w;
        if (soil_mud_w > 0.002) {
            // Both fields describe the same wet soil. Apply the stronger attenuation once.
            alb *= min(1.0, mix(1.0, 0.62, soil_mud_w * 0.86) / seep_albedo);
            rgh = mix(rgh, max(rgh * 0.78, 0.55), soil_mud_w * 0.80);
        }
        // Visible shallow 2 m meltwater trickles, rain puddles, wet hollows & spring exfiltration sheen (depth > 8 mm).
        // The resolved creek surface supplies the optical interface. Keep
        // wet gravel visible beneath it instead of shading a second puddle.
        float puddle_w = smoothstep(0.008, 0.045, sh_surf_depth_m) * sh_weight * bare_ground_w
                       * smoothstep(0.55, 0.82, v_world_norm.y) * smoothstep(0.0, 1.0, v_snow_info.z) * (1.0 - finite_bank);
        if (puddle_w > 0.002) {
            float ripple_t = TIME * (0.85 + 2.4 * sh_alpha_ch);
            float rip1 = vnoise3(vec3(snow_wp.x * 4.5 + ripple_t * 0.35, 0.0, snow_wp.z * 4.5 - ripple_t * 0.28));
            float rip2 = vnoise3(vec3(snow_wp.x * 9.2 - ripple_t * 0.52, 1.7, snow_wp.z * 9.2 + ripple_t * 0.41));
            float rip_mod = 0.5 + 0.5 * (rip1 * 0.55 + rip2 * 0.45);
            vec3 wet_bed_tint = mix(alb * vec3(0.46, 0.50, 0.54), vec3(0.055, 0.088, 0.115), smoothstep(0.02, 0.22, sh_surf_depth_m) * 0.55);
            alb = mix(alb, wet_bed_tint, puddle_w * 0.78);
            nrm = mix(nrm, normalize(vec3((rip1 - 0.5) * 0.08, (rip2 - 0.5) * 0.08, 1.0)) * 0.5 + 0.5, puddle_w * 0.85);
            rgh = mix(rgh, mix(0.06, 0.18, rip_mod * sh_alpha_ch), puddle_w * 0.90);
            sh_puddle_spec = puddle_w * 0.58;
        }
    }

    float snow_spec = 0.11;
    float track_ao = 1.0;
    float track_nrm_damp = 1.0;
    vec3 snow_backlight = vec3(0.0);
    if (combined_snow > 0.002) {
        float snow_fresh = clamp(u_snow_freshness, 0.0, 1.0);
        vec3 snow_tri_p = vec3(snow_wp.x, v_world_pos.y, snow_wp.z);
        vec3 wn_surf = normalize((INV_VIEW_MATRIX * vec4(base_vert_view_nrm, 0.0)).xyz);
        // At a toe the displaced vertex normal fades into bare ground. Recover
        // the measured bank slope for snow alone, leaving gravel normals intact.
        vec3 bank_normal = normalize(v_world_norm - v_world_norm.y * vec3(v_bank_slope.x, 0.0, v_bank_slope.y));
        wn_surf = normalize(mix(wn_surf, bank_normal, near_creek * (1.0 - smoothstep(0.004, 0.12, v_snow_info.y))));

        vec3 pert_wn;
        vec3 det_c;
        eval_snow_3d_grain(snow_tri_p, wn_surf, v_cam_dist, pixel_m, 0.20, pert_wn, det_c);
        vec3 fresh_snow_alb = vec3(0.84, 0.87, 0.91)
                            * (0.980 + 0.040 * det_c.z)
                            * (0.985 + 0.030 * det_c.y)
                            * (0.988 + 0.024 * det_c.x);

        vec3 safe_sun = length(u_sun_dir) > 0.001 ? normalize(u_sun_dir) : vec3(0.45, 0.72, 0.53);
        float wind_pack = clamp(smoothstep(3050.0, 3550.0, frag_elev_asl) * 0.65 + (1.0 - smoothstep(0.65, 0.92, wn_surf.y)) * 0.35, 0.0, 1.0) * (1.0 - canopy_shade * 0.85);
        float alpine_snow_tone = wind_pack * smoothstep(14.0, 48.0, v_cam_dist);
        if (alpine_snow_tone > 0.002) {
            float sun_align = dot(pert_wn, safe_sun);
            float hollow_cool = (1.0 - smoothstep(0.05, 0.55, sun_align)) * (0.45 + 0.55 * hollow_ao);
            float crest_warm = smoothstep(0.35, 0.85, sun_align);
            fresh_snow_alb = mix(fresh_snow_alb, fresh_snow_alb * vec3(0.88, 0.93, 1.01), hollow_cool * alpine_snow_tone * 0.65);
            fresh_snow_alb = mix(fresh_snow_alb, fresh_snow_alb * vec3(1.02, 1.00, 0.97), crest_warm * alpine_snow_tone * 0.55);
        }

        vec3 snow_alb = fresh_snow_alb;
        vec3 snow_nrm = vec3(0.5, 0.5, 1.0);
        snow_atlas(snow_tri_p.xz, snow_fresh, snow_alb, pert_wn);

        // Sunlit micro-facet crystal sparkle glints matched identically to SnowDeformMesh3D (shadow-gated via SPECULAR/ROUGHNESS).
        vec3 snow_view_dir = normalize(CAMERA_POSITION_WORLD - v_world_pos);
        float snow_glint = eval_snow_sparkle(snow_tri_p, pert_wn, snow_view_dir, safe_sun, snow_fresh, u_sun_direct_frac, v_cam_dist, 0.62, 0.87);

        // Match SnowDeformMesh3D grazing-angle normal clamp identically so the 13.5 m patch border has 0.000% seam.
        float snow_ndv = dot(pert_wn, snow_view_dir);
        if (snow_ndv < 0.14) {
            pert_wn = normalize(pert_wn + snow_view_dir * (0.14 - snow_ndv));
        }
        vec3 fresh_snow_view_nrm = normalize((VIEW_MATRIX * vec4(pert_wn, 0.0)).xyz);

        float base_cover = combined_snow;
        vec3 layer_fraction = vec3(base_cover);
        if (finite_bank > 0.0) {
            float tau = vertical_tau * max(wn_surf.y, 0.0);
            layer_fraction = bank_snow_fraction(snow_alb, alb, tau);
            float response = dot(layer_fraction, vec3(0.2126, 0.7152, 0.0722));
            combined_snow = mix(combined_snow, response, finite_bank);
        }
        float wind_crust_rgh = mix(0.72, 0.54, clamp(det_c.x, 0.0, 1.0));
        float snow_surf_rgh = mix(0.76, wind_crust_rgh, wind_pack);
        snow_surf_rgh = mix(snow_surf_rgh, 0.10, snow_glint * 0.92);

        // Apply 3D isotropic snow normal directly so open snow matches SnowDeformMesh3D identically.
        NORMAL = normalize(mix(NORMAL, fresh_snow_view_nrm, combined_snow));

        float add_snow = combined_snow > snow_w ? clamp((combined_snow - snow_w) / max(1.0 - snow_w, 0.001), 0.0, 1.0) : 0.0;
        float base_add = max(0.0, base_cover - snow_w) / max(1.0 - snow_w, 0.001);
        alb = mix(alb, snow_alb, mix(vec3(base_add), layer_fraction, finite_bank));
        nrm = mix(nrm, snow_nrm, add_snow);
        rgh = mix(rgh, snow_surf_rgh, add_snow);
        if (snow_w > 0.002 && add_snow < 0.999) {
            float unif_w = snow_w * (1.0 - add_snow);
            alb = mix(alb, snow_alb, unif_w);
            nrm = mix(nrm, vec3(0.5, 0.5, 1.0), unif_w);
            rgh = mix(rgh, snow_surf_rgh, unif_w);
        }
        float wind_crust_spec = mix(0.11, 0.24, wind_pack * (0.40 + 0.60 * clamp(det_c.x, 0.0, 1.0)));
        snow_spec = clamp(wind_crust_spec + snow_glint * 0.82, 0.0, 0.95);
        snow_backlight = vec3(0.32, 0.42, 0.54) * combined_snow * mix(0.78, 1.0, snow_fresh);

        // Cascade 1: Far Trail Clipmap (+-64 m = 210 ft radius) carrying trails seamlessly outside the 18 m SnowDeformMesh3D patch.
        if (u_snow_track_enabled > 0.5 && v_snow_info.y > 0.015) {
            float snow_d_safe = max(v_snow_info.y, 0.015);
            float max_indent = snow_d_safe * 0.94;
            float far_inv_span = 1.0 / max(u_snow_track_far_span_m, 1.0);
            vec2 far_uv = (v_world_pos.xz - u_snow_track_far_origin_xz) * far_inv_span;
            if (far_uv.x > 0.005 && far_uv.x < 0.995 && far_uv.y > 0.005 && far_uv.y < 0.995) {
                float far_edge = smoothstep(0.005, 0.08, min(min(far_uv.x, 1.0 - far_uv.x), min(far_uv.y, 1.0 - far_uv.y)));
                float far_w = far_edge * combined_snow;
                vec4 far_tr = textureLod(u_snow_track_far_tex, far_uv, 0.0);
                float far_d = min(far_tr.r, max_indent);
                float far_rim = far_tr.g;

                if (far_w > 0.002 && (far_d > 0.002 || far_rim > 0.002)) {
                    const float far_texel = 1.0 / 1024.0;
                    vec2 f_l = textureLod(u_snow_track_far_tex, clamp(far_uv + vec2(-far_texel, 0.0), vec2(0.001), vec2(0.999)), 0.0).rg;
                    vec2 f_r = textureLod(u_snow_track_far_tex, clamp(far_uv + vec2( far_texel, 0.0), vec2(0.001), vec2(0.999)), 0.0).rg;
                    vec2 f_u = textureLod(u_snow_track_far_tex, clamp(far_uv + vec2(0.0, -far_texel), vec2(0.001), vec2(0.999)), 0.0).rg;
                    vec2 f_d = textureLod(u_snow_track_far_tex, clamp(far_uv + vec2(0.0,  far_texel), vec2(0.001), vec2(0.999)), 0.0).rg;
                    float fh_l = f_l.g - min(f_l.r, max_indent);
                    float fh_r = f_r.g - min(f_r.r, max_indent);
                    float fh_u = f_u.g - min(f_u.r, max_indent);
                    float fh_d = f_d.g - min(f_d.r, max_indent);
                    float far_half_step = max(u_snow_track_far_span_m * far_texel, 0.05);
                    float f_dhdx = clamp((fh_r - fh_l) / (2.0 * far_half_step), -1.8, 1.8);
                    float f_dhdz = clamp((fh_d - fh_u) / (2.0 * far_half_step), -1.8, 1.8);

                    vec3 f_base_world_nrm = normalize((INV_VIEW_MATRIX * vec4(NORMAL, 0.0)).xyz);
                    vec3 f_raw_pert = vec3(-f_dhdx * 1.25, 0.0, -f_dhdz * 1.25);
                    vec3 f_tan_pert = f_raw_pert - f_base_world_nrm * dot(f_raw_pert, f_base_world_nrm);
                    vec3 f_world_nrm = normalize(f_base_world_nrm + f_tan_pert);
                    vec3 f_view_nrm = normalize((VIEW_MATRIX * vec4(f_world_nrm, 0.0)).xyz);

                    float far_pit_mask = smoothstep(0.003, 0.038, far_d);
                    float far_rim_mask = smoothstep(0.002, 0.020, far_rim) * (1.0 - far_pit_mask);
                    float far_nrm_w = clamp(max(far_pit_mask, far_rim_mask * 0.78) * far_w, 0.0, 1.0);
                    NORMAL = normalize(mix(NORMAL, f_view_nrm, far_nrm_w));
                    track_nrm_damp = min(track_nrm_damp, mix(1.0, 0.32, far_pit_mask * far_w));
                    // Rely primarily on real slope-relative 3D normal perturbation so sunlit tracks catch warm light
                    // and cast-shadow tracks stay soft, low-contrast cool shadow-blue (never dark navy ink or bright cyan ribbon).
                    alb *= mix(vec3(1.0), vec3(0.95, 0.97, 0.995), far_pit_mask * far_w * 0.50);
                    track_ao = min(track_ao, mix(1.0, 0.91, far_pit_mask * far_w));
                }
            }
        }
    }

    // Cast shadows already resolve direct sunlight. Limit contact and canopy
    // occlusion to the indirect term. Snow matches SnowDeformMesh3D.
    float ground_ao = clamp(v_eco.x, 0.0, 1.0) * (1.0 - canopy_shade * 0.28);
    vec3 snow_tint = mix(vec3(1.0), vec3(0.58, 0.65, 0.76), canopy_shade * 0.72);
    alb *= mix(vec3(1.0), snow_tint, combined_snow);

    // UV2.y = 0.68 * totalCanopyCover on the horizon mesh. Unresolved
    // foliage obscures snow and litter alike as the individual trees fade.
    float far_forest = smoothstep(u_impostor_fade_out_m, u_impostor_fade_out_m + 140.0, v_cam_dist)
                     * wood_w * min(canopy_shade / 0.68, 1.0);
    if (far_forest > 0.002) {
        float stand = vnoise3(v_tri_pos * 0.018);
        float foliage = mix(stand, vnoise3(v_tri_pos * 0.19), 0.60 * (1.0 - smoothstep(1.0, 5.0, pixel_m)));
        vec3 canopy_col = mix(vec3(0.012, 0.022, 0.015), vec3(0.065, 0.108, 0.040), foliage);
        float dust = combined_snow * (1.0 - 0.55 * u_snow_melt) * mix(0.05, 0.26, foliage);
        canopy_col = mix(canopy_col, vec3(0.76, 0.80, 0.86), dust);
        alb = mix(alb, canopy_col, far_forest);
        rgh = mix(rgh, 0.97, far_forest);
    }
    ALBEDO = alb;
    AO = track_ao * mix(ground_ao, 1.0, combined_snow);
    AO_LIGHT_AFFECT = combined_snow * 0.12;
    NORMAL_MAP = nrm;
    NORMAL_MAP_DEPTH = mix(1.0, 1.28, close_floor) * (1.0 - combined_snow) * track_nrm_damp * (1.0 - rock_nrm_bypass);
    ROUGHNESS = rgh;
    float ground_spec = clamp(mix(0.10, 0.20, w1.w) + bare_melt_rim * 0.12 + sh_puddle_spec, 0.0, 0.78);
    SPECULAR = mix(ground_spec, snow_spec, combined_snow);
    BACKLIGHT = snow_backlight;
}

void light() {
    // The cast footprint of a lifted clod can cross onto untouched snow.
    float atten = ATTENUATION;
    if (LIGHT_IS_DIRECTIONAL && u_clod_shadow_enabled > 0.5) {
        vec2 uv = (v_world_pos.xz - u_snow_track_origin_xz) / u_snow_track_span_m;
        if (uv.x > 0.002 && uv.x < 0.998 && uv.y > 0.002 && uv.y < 0.998) {
            float edge = smoothstep(0.002, 0.03, min(min(uv.x, 1.0 - uv.x), min(uv.y, 1.0 - uv.y)));
            atten *= 1.0 - clamp(texture(u_clod_shadow_tex, uv).r * edge * 1.15, 0.0, 0.96);
        }
    }
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, atten, LIGHT_IS_DIRECTIONAL, v_world_pos,
        ROUGHNESS, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
",
        };

        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("albedo_arr", albedoArr);
        mat.SetShaderParameter("normal_arr", normalArr);
        Image blankSurfImg = Image.CreateEmpty(4, 4, false, Image.Format.Rgb8);
        blankSurfImg.Fill(new Color(0f, 0f, 0f, 0f));
        mat.SetShaderParameter("u_dyn_surface_tex", ImageTexture.CreateFromImage(blankSurfImg));
        mat.SetShaderParameter("u_dyn_surface_origin_xz", Vector2.Zero);
        mat.SetShaderParameter("u_dyn_surface_span_m", 128.0f);
        Image blankHydroImg = Image.CreateEmpty(4, 4, false, Image.Format.Rgbah);
        blankHydroImg.Fill(new Color(-1f, 0f, 0f, 0f));
        mat.SetShaderParameter("u_surf_hydro_tex", ImageTexture.CreateFromImage(blankHydroImg));
        mat.SetShaderParameter("u_surf_hydro_origin_span", new Vector4(0f, 0f, 1.0f / 512.0f, 0f));
        Image blankTrackImg = Image.CreateEmpty(4, 4, false, Image.Format.Rgbaf);
        blankTrackImg.Fill(new Color(0f, 0f, 0f, 0f));
        Texture2D blankTrackTex = ImageTexture.CreateFromImage(blankTrackImg);
        mat.SetShaderParameter("u_snow_track_tex", blankTrackTex);
        mat.SetShaderParameter("u_sun_dir", new Vector3(0.45f, 0.72f, 0.53f).Normalized());
        mat.SetShaderParameter("u_sun_direct_frac", 0.85f);
        mat.SetShaderParameter("u_snow_track_origin_xz", Vector2.Zero);
        mat.SetShaderParameter("u_snow_track_span_m", SnowTracks3D.NearSpanMeters);
        mat.SetShaderParameter("u_snow_track_enabled", 0.0f);
        mat.SetShaderParameter("u_snow_track_far_tex", blankTrackTex);
        mat.SetShaderParameter("u_snow_track_far_origin_xz", Vector2.Zero);
        mat.SetShaderParameter("u_snow_track_far_span_m", 128.0f);

        Image blankSnowLut = Image.CreateEmpty(6, 8, false, Image.Format.Rf);
        blankSnowLut.Fill(new Color(0f, 0f, 0f, 1f));
        mat.SetShaderParameter("u_asl_datum_m", 2400.0f);
        mat.SetShaderParameter("u_asl_scale", 1.0f);
        mat.SetShaderParameter("u_asl_y_offset_m", 0.0f);
        mat.SetShaderParameter("u_snow_lut_tex", ImageTexture.CreateFromImage(blankSnowLut));
        mat.SetShaderParameter("u_snow_lut_min_elev_m", 2400.0f);
        mat.SetShaderParameter("u_snow_lut_max_elev_m", 4500.0f);
        mat.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        mat.SetShaderParameter("u_snow_cover", 0.0f);
        mat.SetShaderParameter("u_snow_melt", 0.5f);
        mat.SetShaderParameter("u_snow_freshness", 0.75f);
        mat.SetShaderParameter("u_wind_dir_xz", new Vector2(0.97f, 0.24f).Normalized());
        mat.SetShaderParameter("u_wind_speed_mps", 4.0f);
        mat.SetShaderParameter("u_grass_curing_frac", 0.25f);
        return mat;
    }

    private static Texture2DArray BuildGroundTextureArray(string suffix, Color fallbackColor, bool snowBenchOnly = false)
    {
        int layerSizePx = snowBenchOnly ? 1024 : 2048;
        int count = GroundSurfaceNames.Length;
        var resPaths = new string[count];
        var absPaths = new string[count];
        for (int i = 0; i < count; i++)
        {
            resPaths[i] = $"res://assets/textures/ground/{GroundSurfaceNames[i]}{suffix}";
            absPaths[i] = ProjectSettings.GlobalizePath(resPaths[i]);
        }

        // Decode JPGs, convert to RGB8, resize, and generate CPU mipmaps in parallel across cores;
        // GPU upload happens once on the main thread via Texture2DArray.CreateFromImages.
        var decoded = new Image[count];
        var errors = new string[count];
        System.Threading.Tasks.Parallel.For(0, count, i =>
        {
            Image img = null!;
            if (snowBenchOnly && i != 3)
            {
                img = Image.CreateEmpty(layerSizePx, layerSizePx, useMipmaps: false, Image.Format.Rgb8);
                img.Fill(fallbackColor);
            }
            else if (!System.IO.File.Exists(absPaths[i]))
            {
                errors[i] = $"WildernessAssets: missing required ground texture '{resPaths[i]}' ({absPaths[i]}).";
                return;
            }
            else
            {
                img = Image.LoadFromFile(absPaths[i]);
                if (img == null || img.IsEmpty())
                {
                    errors[i] = $"WildernessAssets: failed to decode ground texture '{resPaths[i]}'.";
                    return;
                }
                if (img.GetFormat() != Image.Format.Rgb8)
                    img.Convert(Image.Format.Rgb8);
                if (img.GetWidth() != layerSizePx || img.GetHeight() != layerSizePx)
                    img.Resize(layerSizePx, layerSizePx, Image.Interpolation.Bilinear);
            }
            img.GenerateMipmaps();
            decoded[i] = img;
        });

        var images = new global::Godot.Collections.Array<Image>();
        for (int i = 0; i < count; i++)
        {
            if (errors[i] != null)
                throw new System.IO.FileNotFoundException(errors[i]);
            images.Add(decoded[i]);
        }

        var texArray = new Texture2DArray();
        Error err = texArray.CreateFromImages(images);
        if (err != Error.Ok)
            GD.PushWarning($"WildernessAssets: Texture2DArray.CreateFromImages failed for '{suffix}' ({err}).");
        return texArray;
    }

    // -------------------------------------------------------------------------
    // Ground-seam PBR shader blending for opaque trunks, roots, stumps, boulders
    // -------------------------------------------------------------------------

    private static Shader s_groundSeamShaderCullBack = null!;
    private static Shader s_groundSeamShaderCullDisabled = null!;
    private static Shader s_foliageFadeShader = null!;
    private static Shader s_aspenLeafShader = null!;
    private static Shader s_deciduousShrubShader = null!;
    private static Shader s_grassSeasonalShader = null!;
    private static Shader s_wildflowerSeasonalShader = null!;
    private static readonly List<ShaderMaterial> s_groundSeamMaterials = new();
    private static readonly List<ShaderMaterial> s_aspenLeafMaterials = new();
    private static readonly List<ShaderMaterial> s_deciduousShrubMaterials = new();
    private static readonly List<ShaderMaterial> s_grassSeasonalMaterials = new();
    private static readonly List<ShaderMaterial> s_wildflowerSeasonalMaterials = new();
    private static readonly List<ShaderMaterial> s_foliageFadeHerbMaterials = new();
    private static readonly List<ShaderMaterial> s_decidImpostorMaterials = new();
    private static readonly List<ShaderMaterial> s_treeImpostorMaterials = new();
    private static ShaderMaterial s_activeTerrainMaterial = null!;
    private static float s_lastPropSnowCover = float.NaN;
    private static float s_lastPropSnowMelt = float.NaN;
    private static float s_lastSeasonAspenLeaf = float.NaN;
    private static float s_lastSeasonAspenAutumn = float.NaN;
    private static float s_lastSeasonAspenSpring = float.NaN;
    private static float s_lastSeasonShrubLeaf = float.NaN;
    private static float s_lastSeasonShrubAutumn = float.NaN;
    private static float s_lastSeasonShrubSpring = float.NaN;
    private static float s_lastSeasonGrassCure = float.NaN;
    private static float s_lastSeasonWildflowerBloom = float.NaN;
    private static ImageTexture s_whiteTex1x1 = null!;
    private static ImageTexture s_blackTex1x1 = null!;
    private static ImageTexture s_flatNormalTex1x1 = null!;
    private static ImageTexture s_lichenAlbedoTex = null!;
    private static ImageTexture s_lichenNormalTex = null!;
    private static ImageTexture s_groundDirtTex = null!;
    private static ImageTexture s_groundMossTex = null!;
    private static ImageTexture s_groundSnowTex = null!;
    private static ImageTexture s_groundGravelTex = null!;
    private static ImageTexture s_detailRockAlbedoTex = null!;
    private static ImageTexture s_detailRockNormalTex = null!;
    private static ImageTexture s_detailDirtNormalTex = null!;

    private static Shader GetGroundSeamShader(bool doubleSided)
    {
        if (doubleSided && s_groundSeamShaderCullDisabled != null)
            return s_groundSeamShaderCullDisabled;
        if (!doubleSided && s_groundSeamShaderCullBack != null)
            return s_groundSeamShaderCullBack;

        string cullMode = doubleSided ? "cull_disabled" : "cull_back";
        var shader = new Shader
        {
            Code = $@"
shader_type spatial;
render_mode {cullMode}, diffuse_burley, specular_schlick_ggx;

#include ""res://Shaders/rockies_lighting.gdshaderinc""
#include ""res://Shaders/conifer_fit.gdshaderinc""

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_lichen_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_lichen_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ground_dirt : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ground_moss : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_snow_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_gravel_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_rock_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_detail_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_detail_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.85;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.5;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform vec3 u_soil_color = vec3(0.14, 0.13, 0.09);
uniform float u_blend_height = 0.45;
uniform float u_root_plunge = 0.0;
uniform vec4 u_rebase_row1 = vec4(0.0, 1.0, 0.0, 0.0);
uniform vec3 u_mesh_up = vec3(0.0, 1.0, 0.0);
uniform float u_is_rock = 0.0;
uniform float u_rock_harm = 0.86;
uniform vec2 u_world_origin_xz = vec2(0.0);
uniform float u_is_scree = 0.0;
uniform float u_is_deadwood = 0.0;
uniform float u_conifer_bark = 0.0;
uniform float u_collar_sink_m = 0.0;
uniform float u_snag_grain = 0.0;
uniform float u_is_stick = 0.0;
uniform float u_is_root = 0.0;
uniform float u_wet_rock = 0.0;
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;
uniform float u_asl_datum_m = 2400.0;
uniform float u_asl_scale = 1.0;
uniform float u_asl_y_offset_m = 0.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;

varying float v_height_m;
varying vec3 v_world_pos;
varying vec3 v_world_norm;
varying vec4 v_inst_color;

float hash31(vec3 p) {{
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.x + p.y) * p.z);
}}

float vnoise3(vec3 p) {{
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    float n000 = hash31(i + vec3(0.0, 0.0, 0.0));
    float n100 = hash31(i + vec3(1.0, 0.0, 0.0));
    float n010 = hash31(i + vec3(0.0, 1.0, 0.0));
    float n110 = hash31(i + vec3(1.0, 1.0, 0.0));
    float n001 = hash31(i + vec3(0.0, 0.0, 1.0));
    float n101 = hash31(i + vec3(1.0, 0.0, 1.0));
    float n011 = hash31(i + vec3(0.0, 1.0, 1.0));
    float n111 = hash31(i + vec3(1.0, 1.0, 1.0));
    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);
    float nxy0 = mix(nx00, nx10, u.y);
    float nxy1 = mix(nx01, nx11, u.y);
    return mix(nxy0, nxy1, u.z);
}}

float fbm4(vec3 p) {{
    float v = 0.0;
    float a = 0.50;
    for (int i = 0; i < 4; i++) {{
        v += a * vnoise3(p);
        p = p * 2.13 + vec3(17.3, 31.7, 11.1);
        a *= 0.50;
    }}
    return v;
}}

vec3 hash33(vec3 p) {{
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.xxy + p.yxx) * p.zyx);
}}

vec2 voronoi3(vec3 p) {{
    vec3 n = floor(p);
    vec3 f = fract(p);
    float min_d = 8.0;
    float cell_id = 0.0;
    for (int k = -1; k <= 1; k++) {{
        for (int j = -1; j <= 1; j++) {{
            for (int i = -1; i <= 1; i++) {{
                vec3 g = vec3(float(i), float(j), float(k));
                vec3 o = hash33(n + g);
                vec3 r = g + (0.15 + 0.70 * o) - f;
                float d = dot(r, r);
                if (d < min_d) {{
                    min_d = d;
                    cell_id = o.x;
                }}
            }}
        }}
    }}
    return vec2(sqrt(min_d), cell_id);
}}

void eval_lichen_scan(vec3 p, float world_ny, float keep, vec3 lichen_alb, out vec3 out_col, out float out_mask) {{
    // Exposed rock controls the footprint. Local texture and mineral boundaries
    // come from the same scan as the normal, so the lighting follows the crust.
    float patchiness = fbm4(p * 0.82 + vec3(4.2, 1.8, 7.3));
    float exposure = smoothstep(0.12, 0.52, world_ny);
    float y = dot(lichen_alb, vec3(0.2126, 0.7152, 0.0722));
    float pale = smoothstep(0.048, 0.16, y);
    float crust = smoothstep(0.27, 0.56, patchiness + 0.20 * pale);
    out_mask = keep * exposure * crust;
    out_col = lichen_alb * (1.0 + 0.65 * (1.0 - pale));
}}

void vertex() {{
    float rebased_y = dot(u_rebase_row1.xyz, VERTEX) + u_rebase_row1.w;
    vec3 mesh_up_world = (MODEL_MATRIX * vec4(u_mesh_up, 0.0)).xyz;
    float up_scale = length(mesh_up_world);
    float stem_ratio = 1.0;
    bool standing_snag = u_snag_grain > 0.5 && u_is_deadwood < 0.5;
    if (standing_snag) {{
        // Measured basal envelope and longest branch in native GLB metres.
        stem_ratio = fit_tree_radius(fract(COLOR.a * 2.0), 0.32, 1.718768, VERTEX, NORMAL, TANGENT, BINORMAL);
    }} else if (u_conifer_fit) {{
        stem_ratio = fit_tree_radius(COLOR.a, 0.90, 3.561, VERTEX, NORMAL, TANGENT, BINORMAL);
    }}
    if (u_conifer_bark > 0.5) {{
        // The scan covers 2 m. A whole number of turns keeps the back seam closed.
        // V spans 1.47 m per repeat on the stem, 0.40 m on the forked runners.
        vec3 axis_x = MODEL_MATRIX[0].xyz;
        float radial_scale = length(axis_x) * stem_ratio;
        vec2 phase = normalize(axis_x.xz);
        if (u_is_root > 0.5) {{
            // The runner's UV cut crosses its upper ridge. Wrap at the buried
            // underside so the narrower collar can use the same scale as bark.
            UV.x -= UV.x > 1.0 ? 2.0 : 0.0;
            UV *= vec2(0.24 * radial_scale, 0.20 * length(MODEL_MATRIX[2].xyz));
        }} else {{
            float turns = max(1.0, round(PI * 0.50 * radial_scale));
            UV *= vec2(turns, 0.735 * up_scale);
        }}
        UV += phase;
    }}
    if (u_snag_grain > 0.5) {{
        // The 0.56 by 0.90 m exposed-grain patch follows physical length even
        // when the intact log is tipped and stretched into its model dimensions.
        float wood_radius_scale = length(MODEL_MATRIX[0].xyz) * stem_ratio;
        UV *= vec2(max(1.0, round(1.72 * wood_radius_scale)), 1.58 * up_scale);
    }}
    float mesh_up_y_dot = up_scale > 0.0001 ? abs(mesh_up_world.y / up_scale) : 1.0;
    if (u_is_deadwood > 0.5 && u_is_stick < 0.5 && mesh_up_y_dot < 0.5) {{
        // Upright snag mesh tipped horizontally into a fallen log: compute vertical height relative to trunk centerline instead of along axial length.
        float approx_rad_m = max(0.08, length((MODEL_MATRIX * vec4(0.0, 0.0, 0.26, 0.0)).xyz));
        v_height_m = (MODEL_MATRIX * vec4(VERTEX.x, 0.0, VERTEX.z, 0.0)).y + approx_rad_m;
    }} else {{
        v_height_m = (rebased_y - u_root_plunge) * up_scale - u_collar_sink_m;
    }}
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_world_norm = normalize(MODEL_NORMAL_MATRIX * NORMAL);
    v_inst_color = COLOR;
    if (standing_snag) {{
        v_inst_color.a = COLOR.a < 0.5 ? 0.20 : 1.0;
    }} else if (u_conifer_fit) {{
        // The red channel still distinguishes the existing lightning tint.
        v_inst_color.a = COLOR.r < 0.8 ? 0.20 : 1.0;
    }}

    // Snow burial for cell-owned fallen sticks (> 0.08 m snowpack hides sticks, melt uncovers them).
    if (u_is_stick > 0.5 && COLOR.a < 0.75) {{
        vec3 inst_world = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
        float snow_depth_m = 0.0;
        if (u_snow_lut_enabled > 0.5) {{
            float raw_asl = u_asl_datum_m + (inst_world.y - u_asl_y_offset_m) * u_asl_scale;
            float elev_asl = (u_asl_scale > 1.5) ? clamp(raw_asl, u_asl_datum_m, u_asl_datum_m + 1400.0) : raw_asl;
            float band_t = clamp((elev_asl - u_snow_lut_min_elev_m) / max(u_snow_lut_max_elev_m - u_snow_lut_min_elev_m, 1.0), 0.0, 1.0);
            float v_band = (0.5 + band_t * 7.0) / 8.0;
            float swe_flat = textureLod(u_snow_lut_tex, vec2(0.5 / 6.0, v_band), 0.0).r;
            float swe_shade = textureLod(u_snow_lut_tex, vec2(5.5 / 6.0, v_band), 0.0).r;
            float local_swe = mix(swe_flat, swe_shade, 0.35);
            const float snow_density = 310.0;
            snow_depth_m = local_swe * (1000.0 / snow_density);
        }} else {{
            snow_depth_m = smoothstep(0.08, 0.85, u_prop_snow_cover) * 0.28;
        }}
        float stick_bury = smoothstep(0.055, 0.085, snow_depth_m);
        if (stick_bury >= 0.99) {{
            VERTEX = vec3(0.0);
        }} else if (stick_bury > 0.001) {{
            VERTEX.y -= stick_bury * 0.04;
        }}
    }}
}}

// Reconstruct the three projected slope vectors in the same world frame.
// U follows the first axis of each projection. Texture V grows downward.
vec3 mineral_gradient(vec2 nx, vec2 ny, vec2 nz, vec3 weights) {{
    return vec3(0.0, -nx.y, nx.x) * weights.x
         + vec3(ny.x, 0.0, -ny.y) * weights.y
         + vec3(nz.x, -nz.y, 0.0) * weights.z;
}}

void fragment() {{
    vec3 surface_p = v_world_pos;
    if (u_is_rock > 0.5) surface_p.xz += u_world_origin_xz;
    vec3 rock_gradient = vec3(0.0);
    float pixel_m = max(length(dFdx(surface_p)), length(dFdy(surface_p)));
    vec2 uv = UV * u_uv_scale + u_uv_offset;
    // The snag's U covers two turns of the texture and V spans the 9.25 m
    // shaft. Reflect an interior strip of the dead_tree_trunk scan at each edge.
    // Carry the reflection signs into the tangent frame for a continuous surface.
    vec2 grain_sign = vec2(1.0);
    if (u_snag_grain > 0.5) {{
        vec2 fibre_uv = uv * vec2(1.0, 6.5);
        fibre_uv.x += 0.10 * fibre_uv.y + 0.028 * sin(fibre_uv.y * 4.1);
        fibre_uv.y += 0.16 * sin(fibre_uv.x * PI);
        vec2 fold = fract(fibre_uv * 0.5) * 2.0 - 1.0;
        uv = vec2(0.055, 0.47) + vec2(0.28, 0.45) * (1.0 - abs(fold));
        grain_sign = -sign(fold);
    }}
    // Detect pale aspen bark via an upper trunk sample.
    float is_aspen_bark = 0.0;
    if (u_is_rock < 0.5 && u_is_root < 0.5 && u_is_deadwood < 0.5 && u_snag_grain < 0.5 && u_conifer_bark < 0.5) {{
        float upper_bark_luma = dot(texture(u_albedo_tex, vec2(uv.x, 0.35)).rgb * u_albedo_color.rgb, vec3(0.299, 0.587, 0.114));
        is_aspen_bark = smoothstep(0.35, 0.55, upper_bark_luma);
    }}
    vec3 surface_rgb = texture(u_albedo_tex, uv).rgb;
    vec3 alb = surface_rgb * u_albedo_color.rgb;
    float rgh = u_has_roughness > 0.5
        ? dot(texture(u_roughness_tex, uv), u_roughness_mask) * u_roughness
        : u_roughness;
    vec3 nrm = u_has_normal > 0.5
        ? texture(u_normal_tex, uv).rgb
        : vec3(0.5, 0.5, 1.0);
    float nrm_depth = u_has_normal > 0.5 ? u_normal_scale : 1.0;

    vec3 tri_w = pow(abs(v_world_norm), vec3(4.0));
    tri_w /= max(tri_w.x + tri_w.y + tri_w.z, 0.0001);

    float detail_w = (1.0 - smoothstep(8.0, 22.0, length(v_world_pos - CAMERA_POSITION_WORLD))) * (1.0 - is_aspen_bark);
    if (u_snag_grain > 0.5) {{
        // The dark decayed scan has median linear luminance 0.029. Preserve its
        // grain contrast at the grey-brown reflectance of bark-free standing wood.
        float grain = dot(surface_rgb, vec3(0.213, 0.715, 0.072));
        alb = vec3(0.26, 0.28, 0.32) * u_albedo_color.rgb * pow(grain / 0.029, 0.69);
        // Exposed deadfall retains the warmer wood chroma of the fallen trunk
        // scan. The moisture and decay tint is applied with the instance data.
        if (u_is_deadwood > 0.5) {{
            alb = mix(alb, surface_rgb * u_albedo_color.rgb, 0.28);
        }}
        nrm.xy = (nrm.xy - 0.5) * grain_sign + 0.5;
        nrm_depth = 1.1;
    }} else if (u_is_rock > 0.5 && detail_w > 0.002) {{
        // Contact-scale relief on scanned blocks, independent of mesh UV seams.
        vec3 p = surface_p * 1.65;
        vec2 nx = texture(u_detail_normal, p.zy).xy * 2.0 - 1.0;
        vec2 ny = texture(u_detail_normal, p.xz).xy * 2.0 - 1.0;
        vec2 nz = texture(u_detail_normal, p.xy).xy * 2.0 - 1.0;
        rock_gradient = mineral_gradient(nx, ny, nz, tri_w) * detail_w;
    }} else if (u_conifer_bark < 0.5 && detail_w > 0.002) {{
        mat2 d_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
        vec2 det_uv_x = surface_p.zy * 1.65;
        vec2 det_uv_y = surface_p.xz * 1.65;
        vec2 det_uv_z = surface_p.xy * 1.65;
        vec2 det2_uv_x = (d_rot * surface_p.zy) * 0.58 + vec2(0.37, 0.71);
        vec2 det2_uv_y = (d_rot * surface_p.xz) * 0.58 + vec2(0.53, 0.19);
        vec2 det2_uv_z = (d_rot * surface_p.xy) * 0.58 + vec2(0.17, 0.83);
        vec3 det_alb1 = texture(u_detail_albedo, det_uv_x).rgb * tri_w.x
                      + texture(u_detail_albedo, det_uv_y).rgb * tri_w.y
                      + texture(u_detail_albedo, det_uv_z).rgb * tri_w.z;
        vec3 det_alb2 = texture(u_detail_albedo, det2_uv_x).rgb * tri_w.x
                      + texture(u_detail_albedo, det2_uv_y).rgb * tri_w.y
                      + texture(u_detail_albedo, det2_uv_z).rgb * tri_w.z;
        vec3 det_alb = mix(det_alb1, det_alb2, 0.48);
        vec3 det_nrm1 = texture(u_detail_normal, det_uv_x).rgb * tri_w.x
                      + texture(u_detail_normal, det_uv_y).rgb * tri_w.y
                      + texture(u_detail_normal, det_uv_z).rgb * tri_w.z;
        vec3 det_nrm2 = texture(u_detail_normal, det2_uv_x).rgb * tri_w.x
                      + texture(u_detail_normal, det2_uv_y).rgb * tri_w.y
                      + texture(u_detail_normal, det2_uv_z).rgb * tri_w.z;
        vec3 det_nrm = normalize((det_nrm1 * 2.0 - 1.0) * 0.55 + (det_nrm2 * 2.0 - 1.0) * 0.45) * 0.5 + 0.5;
        float det_alb_strength = 0.42;
        float det_nrm_strength = u_is_root > 0.5 ? 0.80 : 0.65;
        float det_l = dot(det_alb, vec3(0.3333));
        alb *= mix(1.0, 0.72 + 0.56 * det_l, detail_w * det_alb_strength);
        vec3 n_tan = nrm * 2.0 - 1.0;
        n_tan = normalize(vec3(n_tan.xy + (det_nrm.xy * 2.0 - 1.0) * (detail_w * det_nrm_strength), max(n_tan.z, 0.05)));
        nrm = n_tan * 0.5 + 0.5;
    }}

    float h_above = max(v_height_m, 0.0);
    vec2 ground_uv = surface_p.xz * 0.52;
    vec3 raw_dirt = texture(u_ground_dirt, ground_uv).rgb;
    float drl = dot(raw_dirt, vec3(0.299, 0.587, 0.114));
    vec3 dirt_col = mix(vec3(drl), raw_dirt, 0.38) * vec3(0.56, 0.52, 0.46);
    vec3 moss_col = texture(u_ground_moss, ground_uv).rgb * vec3(0.54, 0.60, 0.46);
    float ground_moss_n = fbm4(surface_p * 1.15 + vec3(2.4, 0.7, 5.1));
    float ground_moss_mix = smoothstep(0.36, 0.68, ground_moss_n + smoothstep(0.1, 0.7, v_world_norm.y) * 0.22);
    vec3 ground_col = mix(dirt_col, moss_col, ground_moss_mix);
    float ao_noise = (fbm4(surface_p * 4.5 + vec3(1.9, 0.4, 3.7)) - 0.5) * 0.08;
    float h_ao = max(h_above + ao_noise, 0.0);
    float p_raw_asl = u_asl_datum_m + (surface_p.y - u_asl_y_offset_m) * u_asl_scale;
    float p_elev_asl = (u_asl_scale > 1.5) ? clamp(p_raw_asl, u_asl_datum_m, u_asl_datum_m + 1400.0) : p_raw_asl;
    float prop_snow_amt = 0.0;
    if (u_is_rock > 0.5 || u_is_deadwood > 0.5 || u_is_root > 0.5) {{
        prop_snow_amt = u_prop_snow_cover;
        if (u_snow_lut_enabled > 0.5) {{
            float p_band_t = clamp((p_elev_asl - u_snow_lut_min_elev_m) / max(u_snow_lut_max_elev_m - u_snow_lut_min_elev_m, 1.0), 0.0, 1.0);
            float p_v_band = (0.5 + p_band_t * 7.0) / 8.0;
            float p_swe_flat  = texture(u_snow_lut_tex, vec2(0.5 / 6.0, p_v_band)).r;
            float p_swe_south = texture(u_snow_lut_tex, vec2(1.5 / 6.0, p_v_band)).r;
            float p_swe_north = texture(u_snow_lut_tex, vec2(2.5 / 6.0, p_v_band)).r;
            float p_swe_east  = texture(u_snow_lut_tex, vec2(3.5 / 6.0, p_v_band)).r;
            float p_swe_west  = texture(u_snow_lut_tex, vec2(4.5 / 6.0, p_v_band)).r;
            vec3 p_wn = normalize(v_world_norm);
            float p_sin_slope = sqrt(max(0.0, 1.0 - p_wn.y * p_wn.y));
            float p_tilt = clamp(p_sin_slope / 0.42261826, 0.0, 1.0);
            float pw_s = max(0.0, p_wn.z);
            float pw_n = max(0.0, -p_wn.z);
            float pw_e = max(0.0, p_wn.x);
            float pw_w = max(0.0, -p_wn.x);
            float pw_sum = pw_s + pw_n + pw_e + pw_w;
            float p_swe_slope = pw_sum > 0.0001
                ? (pw_s * p_swe_south + pw_n * p_swe_north + pw_e * p_swe_east + pw_w * p_swe_west) / pw_sum
                : p_swe_flat;
            float p_swe = mix(p_swe_flat, p_swe_slope, p_tilt);
            prop_snow_amt = smoothstep(0.012, 0.14, p_swe);
        }}
    }}
    float deadwood_snow_lift = (u_is_deadwood > 0.5) ? smoothstep(0.08, 0.45, prop_snow_amt) : 0.0;
    float contact_ao = u_is_rock > 0.5
        ? mix(0.66, 1.0, smoothstep(0.0, u_blend_height * 0.32, h_ao))
        : (u_is_deadwood > 0.5
            ? mix(mix(0.50, 1.0, smoothstep(0.0, 0.18, h_ao)), 1.0, deadwood_snow_lift * 0.85)
            : (u_is_root > 0.5
                ? mix(0.74, 1.0, smoothstep(0.0, 0.10, h_ao))
                : mix(0.42, 1.0, smoothstep(0.0, 0.34, h_ao))));

    if (u_is_rock > 0.5) {{
        // Retain the UV scan on detached stones. The bedrock signal is a
        // secondary material influence and supplies the untextured wet mesh.
        float alpine_f = smoothstep(3080.0, 3260.0, p_elev_asl);
        vec3 raw_rock = texture(u_rock_tex, surface_p.zy * 0.525).rgb * tri_w.x
                      + texture(u_rock_tex, surface_p.xz * 0.525).rgb * tri_w.y
                      + texture(u_rock_tex, surface_p.xy * 0.525).rgb * tri_w.z;
        float yl = dot(raw_rock, vec3(0.2126, 0.7152, 0.0722));
        vec3 host = vec3(0.128, 0.115, 0.103) * (4.0 * yl / (yl + 3.0 * 0.036));
        float rock_mix = u_wet_rock > 0.0 ? u_rock_harm : u_rock_harm * 0.26;
        alb = mix(alb, host, rock_mix);

        // 2 & 3. Crustose lichen across rocky hills, talus slopes, boulders, and crags below high alpine snowline
        float bio_elev_fade = (1.0 - smoothstep(3150.0, 3260.0, p_elev_asl)) * (1.0 - alpine_f);
        float cam_dist_fade = 1.0 - smoothstep(45.0, 90.0, length(v_world_pos - CAMERA_POSITION_WORLD));
        float lichen_keep = (1.0 - smoothstep(0.016, 0.040, pixel_m)) * (1.0 - smoothstep(3300.0, 3550.0, p_elev_asl)) * cam_dist_fade * (u_is_scree > 0.5 ? 0.60 : 1.0);
        float lichen_any = 0.0;
        if (lichen_keep > 0.002 && v_world_norm.y > 0.12) {{
            vec2 l_uv_x = surface_p.zy * 1.4;
            vec2 l_uv_y = surface_p.xz * 1.4;
            vec2 l_uv_z = surface_p.xy * 1.4;
            mat2 l_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
            vec2 l_uv2_x = (l_rot * surface_p.zy) * 0.62;
            vec2 l_uv2_y = (l_rot * surface_p.xz) * 0.62;
            vec2 l_uv2_z = (l_rot * surface_p.xy) * 0.62;

            vec3 lichen_alb1 = texture(u_lichen_albedo, l_uv_x).rgb * tri_w.x
                             + texture(u_lichen_albedo, l_uv_y).rgb * tri_w.y
                             + texture(u_lichen_albedo, l_uv_z).rgb * tri_w.z;
            vec3 lichen_alb2 = texture(u_lichen_albedo, l_uv2_x).rgb * tri_w.x
                             + texture(u_lichen_albedo, l_uv2_y).rgb * tri_w.y
                             + texture(u_lichen_albedo, l_uv2_z).rgb * tri_w.z;
            vec3 lichen_alb = mix(lichen_alb1, lichen_alb2, 0.42);

            vec2 lx = texture(u_lichen_normal, l_uv_x).xy * 2.0 - 1.0;
            vec2 ly = texture(u_lichen_normal, l_uv_y).xy * 2.0 - 1.0;
            vec2 lz = texture(u_lichen_normal, l_uv_z).xy * 2.0 - 1.0;

            float scale_f = u_is_scree > 0.5 ? 1.55 : 1.0;
            vec3 wp = surface_p * scale_f;
            vec3 lichen_col;
            float rock_crevice_ok = smoothstep(0.050, 0.120, dot(alb, vec3(0.299, 0.587, 0.114)));
            eval_lichen_scan(wp, v_world_norm.y, lichen_keep * rock_crevice_ok, lichen_alb, lichen_col, lichen_any);
            alb = mix(alb, lichen_col, lichen_any);
            rock_gradient = mix(rock_gradient, mineral_gradient(lx, ly, lz, tri_w), lichen_any);
            rgh = mix(rgh, 0.94, lichen_any);
        }}

        // Photographed forest moss on lower-elevation non-scree boulders.
        if (bio_elev_fade > 0.002 && u_is_scree < 0.5) {{
            float moss_noise = fbm4(surface_p * 2.2 + vec3(3.1, 8.4, 1.7));
            float lower_shade = 1.0 - smoothstep(0.04, 0.42, h_above);
            float moss_cap = bio_elev_fade * smoothstep(0.62, 0.78, v_world_norm.y) * smoothstep(0.54, 0.74, moss_noise) * 0.55;
            float moss_crevice = bio_elev_fade * lower_shade * smoothstep(0.15, 0.65, v_world_norm.y) * smoothstep(0.46, 0.72, moss_noise) * 0.68;
            float moss_mask = clamp(max(moss_cap, moss_crevice), 0.0, 0.72);
            alb = mix(alb, moss_col, moss_mask);
            rgh = mix(rgh, 0.95, moss_mask);
        }}

        // Contact material is confined to the soil-facing foot. The actual
        // terrain depth buffer clips the buried portion of each clast.
        float seam_height = u_blend_height * mix(0.32, 0.12, u_is_scree);
        float collar = 1.0 - smoothstep(0.0, seam_height, h_ao);
        collar *= 1.0 - smoothstep(0.15, 0.80, v_world_norm.y);
        vec3 grit = texture(u_gravel_tex, surface_p.xz * 0.55).rgb;
        vec3 contact = mix(grit, ground_col, bio_elev_fade * (1.0 - u_is_scree));
        alb = mix(alb, contact, collar * 0.32);
        rgh = mix(rgh, 0.92, collar * 0.55);
        vec3 grad_view = (VIEW_MATRIX * vec4(rock_gradient, 0.0)).xyz;
        vec2 slopes = vec2(dot(grad_view, TANGENT), dot(grad_view, BINORMAL));
        vec2 uv_normal = nrm.xy * 2.0 - 1.0;
        float normal_z = sqrt(max(0.0, 1.0 - dot(uv_normal, uv_normal)));
        nrm = normalize(vec3(uv_normal + slopes * normal_z, normal_z)) * 0.5 + 0.5;
        if (u_wet_rock > 0.01) {{
            float wet_var = clamp(0.84 + 0.30 * fbm4(surface_p * 2.8 + vec3(1.3, 4.1, 2.7)), 0.72, 1.0);
            float wet_m = clamp(u_wet_rock * wet_var, 0.0, 1.0);
            alb *= mix(1.0, 0.52, wet_m);
            rgh = mix(rgh, 0.38, wet_m);
        }}
    }} else {{
        if (u_is_deadwood > 0.5) {{
            float dl = dot(alb, vec3(0.299, 0.587, 0.114));
            if (u_is_stick < 0.5) {{
                // Subtle weathered Colorado deadwood silvering without washing out bark/heartwood contrast.
                vec3 weathered = vec3(dl * 1.06, dl * 1.03, dl * 0.99) + vec3(0.015, 0.014, 0.012);
                alb = mix(alb, weathered, 0.22);
                float dw_crevice = smoothstep(0.42, 0.14, dl);
                alb *= 1.0 - dw_crevice * 0.18;

                // Semi-arid Rockies nurse logs carry only sparse, muted dark-olive lichen/moss patches (never bright lime green).
                float dw_moss_n = fbm4(surface_p * 2.1 + vec3(7.3, 2.1, 4.9));
                float up_dw = smoothstep(0.58, 0.86, v_world_norm.y);
                float dw_moss = up_dw * smoothstep(0.58, 0.82, dw_moss_n) * 0.22;
                float dw_tex_v = clamp(dot(texture(u_ground_moss, ground_uv).rgb, vec3(0.333)) * 1.15, 0.55, 1.05);
                vec3 dw_moss_col = mix(vec3(0.08, 0.10, 0.05), vec3(0.12, 0.14, 0.07), fbm4(surface_p * 3.7)) * dw_tex_v;
                alb = mix(alb, dw_moss_col, dw_moss);
                rgh = mix(rgh, 0.95, dw_moss);
            }} else {{
                // Dry fallen branches/sticks: natural weathered grey-brown Rockies deadwood, zero lime-green moss paint.
                vec3 stick_wood = vec3(dl * 1.04, dl * 0.98, dl * 0.90);
                alb = mix(alb, stick_wood, 0.35);
                rgh = max(rgh, 0.93);
            }}
        }}

        if (u_is_root > 0.5) {{
            if (u_albedo_color.r < 1.5) {{
                float r_luma = dot(alb, vec3(0.299, 0.587, 0.114));
                float r_dark = 1.0 - smoothstep(0.03, 0.11, r_luma);
                if (r_dark > 0.002) {{
                    vec3 r_lifted = pow(max(alb, vec3(0.004)), vec3(0.70)) * vec3(0.40, 0.36, 0.32);
                    alb = mix(alb, max(alb, r_lifted), r_dark * 0.65);
                }}
            }}
            float root_moss = smoothstep(0.56, 0.84, v_world_norm.y)
                            * smoothstep(0.52, 0.80, fbm4(surface_p * 2.6));
            vec3 root_moss_col = mix(ground_col * 0.92, vec3(0.10, 0.12, 0.06), 0.32);
            alb = mix(alb, root_moss_col, root_moss * 0.14);
            rgh = max(mix(rgh, 0.95, root_moss * 0.14), 0.90);
        }}

        if (u_is_root < 0.5 && u_is_deadwood < 0.5) {{
            if (is_aspen_bark > 0.01) {{
                // Weathered pale cream-grey Colorado aspen bark (capped at 0.40 linear under AgX so trunks never glow in storms)
                // with stronger dark horizontal lenticel bands and branch knot scars so mid-distance trunks sit naturally in shadow.
                float tint_var = fbm4(surface_p * 0.32 + vec3(2.1, 0.4, 5.7));
                vec3 aspen_hue = mix(vec3(0.48, 0.46, 0.42), vec3(0.40, 0.38, 0.35), smoothstep(0.26, 0.74, tint_var));
                vec3 bark_muted = min(alb * aspen_hue, vec3(0.40, 0.38, 0.35));
                float lenticel_n = fbm4(vec3(surface_p.x * 2.4, surface_p.y * 15.0, surface_p.z * 2.4) + vec3(1.7, 0.3, 4.1));
                float knot_n = fbm4(vec3(surface_p.x * 1.4, surface_p.y * 3.8, surface_p.z * 1.4) + vec3(8.3, 2.9, 1.2));
                float dark_scars = clamp(smoothstep(0.64, 0.86, lenticel_n) * 0.62 + smoothstep(0.72, 0.88, knot_n) * 0.72, 0.0, 0.82);
                bark_muted = mix(bark_muted, vec3(0.16, 0.145, 0.125), dark_scars);
                alb = mix(alb, bark_muted, is_aspen_bark * 0.94);
                rgh = mix(rgh, max(rgh, 0.91), is_aspen_bark);
            }} else if (u_conifer_bark < 0.5) {{
                // Preserve shadow contrast on wood with a calibrated bark scan.
                float c_luma = dot(alb, vec3(0.299, 0.587, 0.114));
                float too_dark = 1.0 - smoothstep(0.03, 0.11, c_luma);
                if (too_dark > 0.002) {{
                    vec3 lifted = pow(max(alb, vec3(0.004)), vec3(0.70)) * vec3(0.40, 0.36, 0.32);
                    alb = mix(alb, max(alb, lifted), too_dark * 0.65);
                }}
                rgh = max(rgh, 0.90);
            }}
        }}
        if (u_is_deadwood < 0.5) {{
            float seam_scale = mix(0.78, 0.36, is_aspen_bark);
            float tree_h_warp = max(h_above + (ground_moss_n - 0.5) * 0.10, 0.0);
            float seam = 1.0 - smoothstep(0.0, u_blend_height * mix(0.92, 0.64, is_aspen_bark), tree_h_warp);
            float up_root = smoothstep(0.05, 0.65, v_world_norm.y);
            float moss_reach = u_blend_height * mix(1.15, 0.52, is_aspen_bark);
            float bark_moss = (1.0 - smoothstep(0.04, moss_reach, h_above))
                * clamp(0.30 + 0.70 * up_root, 0.0, 1.0)
                * smoothstep(0.42, 0.74, ground_moss_n + seam * 0.25)
                * mix(0.46, 0.22, is_aspen_bark);
            vec3 seam_col = mix(ground_col, moss_col, clamp(bark_moss + up_root * 0.35 * seam, 0.0, 1.0));
            alb = mix(alb, seam_col, clamp(max(seam * mix(0.46, 0.34, is_aspen_bark), bark_moss), 0.0, 0.56));
            rgh = mix(rgh, 0.94, clamp(max(seam, bark_moss) * 0.72, 0.0, 1.0));
        }} else if (u_is_deadwood > 0.5) {{
            float dw_edge = max(h_above + (ground_moss_n - 0.5) * 0.09, 0.0);
            float dw_seam = (1.0 - smoothstep(0.0, 0.18, dw_edge))
                          * (1.0 - smoothstep(0.40, 0.78, v_world_norm.y))
                          * (1.0 - deadwood_snow_lift);
            vec3 dw_bed = mix(ground_col, moss_col * 0.70, smoothstep(0.55, 0.85, ground_moss_n) * 0.22);
            alb = mix(alb, dw_bed, dw_seam * 0.62);
            rgh = mix(rgh, 0.96, dw_seam * 0.75);
        }}
        alb *= contact_ao;
        alb *= v_inst_color.rgb;
        if (v_inst_color.a < 0.35) {{
            float char_mask = smoothstep(0.35, 0.20, v_inst_color.a);
            float char_streak = smoothstep(0.32, 0.68, fbm4(surface_p * vec3(1.9, 0.48, 1.9) + vec3(3.7, 1.1, 8.3)));
            vec3 charred = alb * vec3(0.14, 0.12, 0.11) + vec3(0.014, 0.013, 0.012);
            alb = mix(alb, charred, char_mask * mix(0.45, 0.92, char_streak));
            rgh = mix(rgh, 0.97, char_mask * 0.85);
        }}
    }}

    if (u_is_rock > 0.5 || u_is_deadwood > 0.5 || u_is_root > 0.5) {{
        if (prop_snow_amt > 0.01) {{
            float p_north = clamp(-v_world_norm.z, 0.0, 1.0);
            float p_south = clamp(v_world_norm.z, 0.0, 1.0);
            float cap_n = fbm4(surface_p * 1.45 + vec3(3.1, 0.7, 5.9)) * 0.65
                        + vnoise3(surface_p * 5.2) * 0.35;
            float aspect_bias = p_north * 0.20 - p_south * 0.24 * mix(0.35, 1.0, u_prop_snow_melt);
            float cover_gate = smoothstep(0.04, 0.36, prop_snow_amt);
            float wet_suppress = 1.0 - clamp(u_wet_rock, 0.0, 1.0) * (1.0 - smoothstep(0.22, 0.60, h_above));
            float edge_breakup = smoothstep(0.28, 0.62, cap_n + prop_snow_amt * 0.55);
            float snow_cap = 0.0;
            if (u_is_rock > 0.5) {{
                float h_rock_warp = max(h_above + (cap_n - 0.5) * 0.22, 0.0);
                float up_mask = smoothstep(0.44, 0.70, v_world_norm.y + aspect_bias + (cap_n - 0.5) * 0.26);
                snow_cap = clamp(up_mask * cover_gate * wet_suppress * edge_breakup, 0.0, 1.0);
                float snow_drift_str = mix(0.68, 0.96, smoothstep(0.42, 0.88, prop_snow_amt));
                float snow_collar = smoothstep(0.14, 0.44, prop_snow_amt)
                                  * (1.0 - smoothstep(0.14, 0.58, h_rock_warp))
                                  * smoothstep(-0.22, 0.32, v_world_norm.y)
                                  * wet_suppress * edge_breakup * snow_drift_str;
                snow_cap = max(snow_cap, snow_collar);
            }} else {{
                // Keep snow caps on deadfall logs natural and patchy, while wrapping flared log butts smoothly at the snowline.
                float log_patch = cap_n * 0.60 + fbm4(surface_p * 3.8 + vec3(1.7, 4.3, 2.9)) * 0.40;
                float up_mask = smoothstep(0.46, 0.78, v_world_norm.y + aspect_bias + (log_patch - 0.5) * 0.26);
                float log_breakup = smoothstep(0.28, 0.66, log_patch + prop_snow_amt * 0.46);
                snow_cap = clamp(up_mask * cover_gate * wet_suppress * log_breakup, 0.0, 1.0) * mix(0.76, 0.94, deadwood_snow_lift);
                float h_collar = max(h_above + (cap_n - 0.5) * 0.10, 0.0);
                float log_collar = smoothstep(0.12, 0.42, prop_snow_amt)
                                 * (1.0 - smoothstep(0.08, 0.52, h_collar))
                                 * smoothstep(-0.35, 0.30, v_world_norm.y)
                                 * wet_suppress * edge_breakup * mix(0.76, 0.96, deadwood_snow_lift);
                snow_cap = max(snow_cap, log_collar);
                if (u_is_root > 0.5) {{
                    snow_cap *= 0.28;
                }}
            }}
            if (snow_cap > 0.002) {{
                float grain = vnoise3(surface_p * 16.0) * 0.55 + vnoise3(surface_p * 38.0) * 0.45;
                vec3 snow_tex_alb = texture(u_snow_tex, surface_p.zy * 0.16).rgb * tri_w.x
                                  + texture(u_snow_tex, surface_p.xz * 0.16).rgb * tri_w.y
                                  + texture(u_snow_tex, surface_p.xy * 0.16).rgb * tri_w.z;
                vec3 cap_col = snow_tex_alb * mix(vec3(0.92, 0.96, 1.03), vec3(1.03, 1.05, 1.09), grain * 0.65 + cap_n * 0.35);
                float forest_band = 1.0 - smoothstep(3220.0, 3480.0, p_elev_asl);
                float canopy_shade_w = forest_band * mix(0.46, 0.28, clamp(u_prop_snow_melt, 0.0, 1.0)) * mix(0.65, 1.0, clamp(v_world_norm.y, 0.0, 1.0));
                cap_col *= mix(vec3(1.0), vec3(0.58, 0.65, 0.76), canopy_shade_w);
                cap_col *= mix(1.0, contact_ao, (u_is_deadwood > 0.5 || u_is_rock > 0.5) ? 0.18 : 0.55);
                alb = mix(alb, cap_col, snow_cap);
                float snow_nrm_mix = u_is_root > 0.5 ? min(snow_cap * 0.18, 0.20) : snow_cap * 0.72;
                nrm = mix(nrm, vec3(0.5, 0.5, 1.0), snow_nrm_mix);
                float snow_rgh = u_is_root > 0.5 ? mix(0.86, 0.94, grain) : mix(0.58, 0.68, grain);
                rgh = mix(rgh, snow_rgh, snow_cap);
            }}
        }}
    }}

    // Match distant boulders to terrain atmospheric perspective so mountain boulders
    // sit naturally inside the rock slope instead of popping out with dark close-up shadows!
    if (u_is_rock > 0.5) {{
        float b_cam_dist = length(v_world_pos - CAMERA_POSITION_WORLD);
        float b_far = smoothstep(140.0, 480.0, b_cam_dist);
        // Lift harsh underside crevice darkness slightly at distance (atmospheric haze comes from the Environment fog only)
        vec3 far_rock_match = mix(vec3(0.13, 0.135, 0.145), vec3(0.18, 0.175, 0.170), 0.45);
        alb = mix(alb, mix(alb, far_rock_match, 0.34), b_far);
    }}
    ALBEDO = alb;
    ROUGHNESS = clamp(rgh, 0.04, 1.0);
    float char_spec_atten = v_inst_color.a < 0.35 ? (1.0 - smoothstep(0.35, 0.20, v_inst_color.a) * 0.80) : 1.0;
    SPECULAR = u_is_rock > 0.5 ? mix(0.10, 0.58, clamp(u_wet_rock, 0.0, 1.0)) : u_specular * char_spec_atten;
    METALLIC = u_metallic;
    NORMAL_MAP = nrm;
    NORMAL_MAP_DEPTH = nrm_depth;
    float footprint_ao = u_is_rock > 0.5 ? contact_ao : 1.0;
    AO = footprint_ao;
    if (u_has_ao > 0.5) {{
        AO = dot(texture(u_ao_tex, uv), u_ao_mask) * footprint_ao;
        AO_LIGHT_AFFECT = u_ao_light_affect;
    }}
}}

void light() {{
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_world_pos,
        ROUGHNESS, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}}
",
        };

        if (doubleSided) s_groundSeamShaderCullDisabled = shader;
        else s_groundSeamShaderCullBack = shader;
        return shader;
    }

    private static ImageTexture LoadPineMap(string channel)
    {
        string path = $"res://assets/textures/bark/pine_bark_{channel}_1k.jpg";
        Image image = LoadImageFile(path)
            ?? throw new System.IO.FileNotFoundException($"Missing conifer bark texture: {path}");
        image.GenerateMipmaps(channel == "nor_gl");
        return ImageTexture.CreateFromImage(image);
    }

    private static ImageTexture GetLichenTexture(ref ImageTexture slot, string resPath, Color _)
    {
        if (slot != null) return slot;
        Image img = LoadImageFile(resPath)
            ?? throw new System.IO.FileNotFoundException($"Missing required rock/ground detail texture: {resPath}");
        img.Convert(Image.Format.Rgb8);
        img.GenerateMipmaps();
        slot = ImageTexture.CreateFromImage(img);
        return slot;
    }

    private static ImageTexture GetSolidTex1x1(ref ImageTexture slot, Color color)
    {
        if (slot != null) return slot;
        Image img = Image.CreateEmpty(1, 1, useMipmaps: false, Image.Format.Rgba8);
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

    public static void ApplyGroundSeamBlend(
        MeshAsset asset, Color soilColor, float blendHeightM = 0.45f, bool isRock = false, float rootPlungeM = 0.0f, bool isScree = false, bool isDeadwood = false, bool isRoot = false, bool isStick = false)
    {
        if (asset == null) return;
        foreach ((Mesh mesh, Transform3D local) in asset.Parts)
            ApplyGroundSeamBlend(mesh, local, soilColor, blendHeightM, isRock, rootPlungeM, isScree, isDeadwood, isRoot, isStick);
    }

    public static void ApplyGroundSeamBlend(
        Mesh mesh, Color soilColor, float blendHeightM = 0.45f, bool isRock = false, float rootPlungeM = 0.0f, bool isScree = false, bool isDeadwood = false, bool isRoot = false, bool isStick = false)
        => ApplyGroundSeamBlend(mesh, Transform3D.Identity, soilColor, blendHeightM, isRock, rootPlungeM, isScree, isDeadwood, isRoot, isStick);

    private static void ApplyGroundSeamBlend(
        Mesh mesh, Transform3D local, Color soilColor, float blendHeightM, bool isRock, float rootPlungeM, bool isScree, bool isDeadwood, bool isRoot, bool isStick)
    {
        if (mesh == null) return;

        Vector4 rebaseRow1;
        Vector3 meshUp;
        if (local == Transform3D.Identity)
        {
            float minY = mesh.GetAabb().Position.Y;
            rebaseRow1 = new Vector4(0f, 1f, 0f, -minY);
            meshUp = Vector3.Up;
        }
        else
        {
            rebaseRow1 = new Vector4(local.Basis.Row1.X, local.Basis.Row1.Y, local.Basis.Row1.Z, local.Origin.Y);
            meshUp = local.Basis.Inverse() * Vector3.Up;
        }

        ImageTexture whiteTex = GetSolidTex1x1(ref s_whiteTex1x1, Colors.White);
        ImageTexture flatNormTex = GetSolidTex1x1(ref s_flatNormalTex1x1, new Color(0.5f, 0.5f, 1.0f));
        Texture2D lichenAlbedo = isRock
            ? GetLichenTexture(ref s_lichenAlbedoTex, "res://assets/textures/ground/lichen_rock_diff.jpg", new Color(0.45f, 0.50f, 0.42f))
            : whiteTex;
        Texture2D lichenNormal = isRock
            ? GetLichenTexture(ref s_lichenNormalTex, "res://assets/textures/ground/lichen_rock_nor.jpg", new Color(0.5f, 0.5f, 1.0f))
            : flatNormTex;
        Texture2D groundDirt = GetLichenTexture(
            ref s_groundDirtTex, "res://assets/textures/ground/dirt_diff.jpg", new Color(0.14f, 0.13f, 0.09f));
        Texture2D groundMoss = GetLichenTexture(
            ref s_groundMossTex, "res://assets/textures/ground/moss_diff.jpg", new Color(0.16f, 0.22f, 0.10f));
        Texture2D groundSnow = GetLichenTexture(
            ref s_groundSnowTex, "res://assets/textures/ground/snow_diff.jpg", new Color(0.65f, 0.65f, 0.67f));
        Texture2D groundGravel = isRock
            ? GetLichenTexture(ref s_groundGravelTex, "res://assets/textures/ground/gravel_diff.jpg", new Color(0.32f, 0.30f, 0.28f))
            : groundDirt;
        Texture2D rockTex = GetLichenTexture(
            ref s_detailRockAlbedoTex, "res://assets/textures/ground/rock_diff.jpg", new Color(0.42f, 0.42f, 0.44f));
        Texture2D detailAlbedo = isRock
            ? rockTex
            : groundDirt;
        Texture2D detailNormal = isRock
            ? GetLichenTexture(ref s_detailRockNormalTex, "res://assets/textures/ground/rock_nor.jpg", new Color(0.5f, 0.5f, 1.0f))
            : GetLichenTexture(ref s_detailDirtNormalTex, "res://assets/textures/ground/dirt_nor.jpg", new Color(0.5f, 0.5f, 1.0f));

        int surfaceCount = mesh.GetSurfaceCount();
        for (int s = 0; s < surfaceCount; s++)
        {
            if (mesh.SurfaceGetMaterial(s) is not StandardMaterial3D sm)
                continue;
            if (sm.Transparency != BaseMaterial3D.TransparencyEnum.Disabled)
                continue;

            bool doubleSided = sm.CullMode == BaseMaterial3D.CullModeEnum.Disabled;
            var mat = new ShaderMaterial { Shader = GetGroundSeamShader(doubleSided) };

            mat.SetShaderParameter("u_albedo_tex", sm.AlbedoTexture ?? (Texture2D)whiteTex);
            mat.SetShaderParameter("u_albedo_color", sm.AlbedoColor);
            mat.SetShaderParameter("u_uv_scale", new Vector2(sm.Uv1Scale.X, sm.Uv1Scale.Y));
            mat.SetShaderParameter("u_uv_offset", new Vector2(sm.Uv1Offset.X, sm.Uv1Offset.Y));

            bool hasNorm = sm.NormalEnabled && sm.NormalTexture != null;
            mat.SetShaderParameter("u_normal_tex", hasNorm ? sm.NormalTexture : (Texture2D)flatNormTex);
            mat.SetShaderParameter("u_has_normal", hasNorm ? 1.0f : 0.0f);
            mat.SetShaderParameter("u_normal_scale", sm.NormalScale);

            Texture2D rghTex = sm.RoughnessTexture ?? sm.OrmTexture;
            bool hasRgh = rghTex != null;
            Vector4 rghMask = sm.RoughnessTexture != null
                ? TextureChannelMask(sm.RoughnessTextureChannel)
                : new Vector4(0f, 1f, 0f, 0f);
            mat.SetShaderParameter("u_roughness_tex", hasRgh ? rghTex : (Texture2D)whiteTex);
            mat.SetShaderParameter("u_has_roughness", hasRgh ? 1.0f : 0.0f);
            mat.SetShaderParameter("u_roughness_mask", rghMask);
            mat.SetShaderParameter("u_roughness", isRoot ? MathF.Max(sm.Roughness, 0.92f) : sm.Roughness);
            mat.SetShaderParameter("u_metallic", sm.Metallic);
            mat.SetShaderParameter("u_specular", (isRock || isRoot) ? 0.06f : sm.MetallicSpecular);

            Texture2D aoTex = sm.AOTexture ?? sm.OrmTexture;
            bool hasAo = (sm.AOEnabled && sm.AOTexture != null) || sm.OrmTexture != null;
            Vector4 aoMask = sm.AOTexture != null
                ? TextureChannelMask(sm.AOTextureChannel)
                : new Vector4(1f, 0f, 0f, 0f);
            mat.SetShaderParameter("u_ao_tex", hasAo ? aoTex : (Texture2D)whiteTex);
            mat.SetShaderParameter("u_has_ao", hasAo ? 1.0f : 0.0f);
            mat.SetShaderParameter("u_ao_mask", aoMask);
            mat.SetShaderParameter("u_ao_light_affect", sm.AOLightAffect);

            mat.SetShaderParameter("u_lichen_albedo", lichenAlbedo);
            mat.SetShaderParameter("u_lichen_normal", lichenNormal);
            mat.SetShaderParameter("u_ground_dirt", groundDirt);
            mat.SetShaderParameter("u_ground_moss", groundMoss);
            mat.SetShaderParameter("u_snow_tex", groundSnow);
            mat.SetShaderParameter("u_gravel_tex", groundGravel);
            mat.SetShaderParameter("u_rock_tex", rockTex);
            mat.SetShaderParameter("u_detail_albedo", detailAlbedo);
            mat.SetShaderParameter("u_detail_normal", detailNormal);
            mat.SetShaderParameter("u_soil_color", new Vector3(soilColor.R, soilColor.G, soilColor.B));
            mat.SetShaderParameter("u_blend_height", blendHeightM);
            mat.SetShaderParameter("u_root_plunge", rootPlungeM);
            mat.SetShaderParameter("u_rebase_row1", rebaseRow1);
            mat.SetShaderParameter("u_mesh_up", meshUp);
            mat.SetShaderParameter("u_is_rock", isRock ? 1.0f : 0.0f);
            mat.SetShaderParameter("u_rock_harm", isScree ? 0.92f : 0.86f);
            mat.SetShaderParameter("u_is_scree", isScree ? 1.0f : 0.0f);
            mat.SetShaderParameter("u_is_deadwood", isDeadwood ? 1.0f : 0.0f);
            mat.SetShaderParameter("u_is_stick", isStick ? 1.0f : 0.0f);
            mat.SetShaderParameter("u_is_root", isRoot ? 1.0f : 0.0f);
            mat.SetShaderParameter("u_prop_snow_cover", 0.0f);
            mat.SetShaderParameter("u_prop_snow_melt", 0.5f);
            mat.SetShaderParameter("u_asl_datum_m", s_propAslDatumM);
            mat.SetShaderParameter("u_asl_scale", s_propAslScale);
            mat.SetShaderParameter("u_asl_y_offset_m", s_propAslYOffsetM);
            mat.SetShaderParameter("u_snow_lut_tex", GetSolidTex1x1(ref s_blackTex1x1, Colors.Black));
            mat.SetShaderParameter("u_snow_lut_min_elev_m", 2400.0f);
            mat.SetShaderParameter("u_snow_lut_max_elev_m", 4500.0f);
            mat.SetShaderParameter("u_snow_lut_enabled", 0.0f);

            RegisterGroundSeamMaterial(mat);
            mesh.SurfaceSetMaterial(s, mat);
        }
    }

    private static void RegisterGroundSeamMaterial(ShaderMaterial mat)
    {
        if (mat != null && !s_groundSeamMaterials.Contains(mat))
            s_groundSeamMaterials.Add(mat);
    }

    public static void SetPropSnowCover(float snowCover, float snowMelt)
    {
        if (!float.IsNaN(s_lastPropSnowCover)
            && MathF.Abs(snowCover - s_lastPropSnowCover) < 0.002f
            && MathF.Abs(snowMelt - s_lastPropSnowMelt) < 0.002f)
        {
            return;
        }
        s_lastPropSnowCover = snowCover;
        s_lastPropSnowMelt = snowMelt;
        PushSnowCoverToList(s_groundSeamMaterials, snowCover, snowMelt);
        PushSnowCoverToList(s_grassSeasonalMaterials, snowCover, snowMelt);
        PushSnowCoverToList(s_wildflowerSeasonalMaterials, snowCover, snowMelt);
        PushSnowCoverToList(s_foliageFadeHerbMaterials, snowCover, snowMelt);
        PushSnowCoverToList(s_deciduousShrubMaterials, snowCover, snowMelt);
        PushSnowCoverToList(s_treeImpostorMaterials, snowCover, snowMelt);
        if (HydrologyWaterMaterial != null && GodotObject.IsInstanceValid(HydrologyWaterMaterial))
        {
            HydrologyWaterMaterial.SetShaderParameter("u_prop_snow_cover", snowCover);
            HydrologyWaterMaterial.SetShaderParameter("u_prop_snow_melt", snowMelt);
        }
    }

    private static void PushSnowCoverToList(List<ShaderMaterial> mats, float snowCover, float snowMelt)
    {
        for (int i = 0; i < mats.Count; i++)
        {
            ShaderMaterial sm = mats[i];
            if (!GodotObject.IsInstanceValid(sm)) continue;
            sm.SetShaderParameter("u_prop_snow_cover", snowCover);
            sm.SetShaderParameter("u_prop_snow_melt", snowMelt);
        }
    }

    private static float s_propAslDatumM = 2400.0f;
    private static float s_propAslScale = 1.0f;
    private static float s_propAslYOffsetM = 0.0f;

    public void SetTerrainAslMapping(float datumMeters, float scale, float yOffsetMeters)
    {
        if (TerrainMaterial == null || !GodotObject.IsInstanceValid(TerrainMaterial)) return;
        TerrainMaterial.SetShaderParameter("u_asl_datum_m", datumMeters);
        TerrainMaterial.SetShaderParameter("u_asl_scale", scale);
        TerrainMaterial.SetShaderParameter("u_asl_y_offset_m", yOffsetMeters);
    }

    public void SetTerrainSurfaceHydroClipmap(Texture2D tex, float originRelXMeters, float originRelZMeters, float spanMeters, bool enabled)
    {
        if (TerrainMaterial == null || !GodotObject.IsInstanceValid(TerrainMaterial)) return;
        if (tex != null)
            TerrainMaterial.SetShaderParameter("u_surf_hydro_tex", tex);
        float invSpan = spanMeters > 1.0f ? (1.0f / spanMeters) : (1.0f / 512.0f);
        TerrainMaterial.SetShaderParameter("u_surf_hydro_origin_span",
            new Vector4(originRelXMeters, originRelZMeters, invSpan, enabled ? 1.0f : 0.0f));
    }

    public static void SetPropAslMapping(float datumMeters, float scale, float yOffsetMeters)
    {
        s_propAslDatumM = datumMeters;
        s_propAslScale = scale;
        s_propAslYOffsetM = yOffsetMeters;
        PushAslMappingToList(s_groundSeamMaterials, datumMeters, scale, yOffsetMeters);
        PushAslMappingToList(s_grassSeasonalMaterials, datumMeters, scale, yOffsetMeters);
        PushAslMappingToList(s_wildflowerSeasonalMaterials, datumMeters, scale, yOffsetMeters);
        PushAslMappingToList(s_foliageFadeHerbMaterials, datumMeters, scale, yOffsetMeters);
        PushAslMappingToList(s_deciduousShrubMaterials, datumMeters, scale, yOffsetMeters);
        PushAslMappingToList(s_treeImpostorMaterials, datumMeters, scale, yOffsetMeters);
        if (HydrologyWaterMaterial != null && GodotObject.IsInstanceValid(HydrologyWaterMaterial))
        {
            HydrologyWaterMaterial.SetShaderParameter("u_asl_datum_m", datumMeters);
            HydrologyWaterMaterial.SetShaderParameter("u_asl_scale", scale);
            HydrologyWaterMaterial.SetShaderParameter("u_asl_y_offset_m", yOffsetMeters);
        }
    }

    private static void PushAslMappingToList(List<ShaderMaterial> mats, float datumMeters, float scale, float yOffsetMeters)
    {
        for (int i = 0; i < mats.Count; i++)
        {
            ShaderMaterial sm = mats[i];
            if (!GodotObject.IsInstanceValid(sm)) continue;
            sm.SetShaderParameter("u_asl_datum_m", datumMeters);
            sm.SetShaderParameter("u_asl_scale", scale);
            sm.SetShaderParameter("u_asl_y_offset_m", yOffsetMeters);
        }
    }

    public static void SetPropSnowLut(Texture2D lutTex, float minElevM, float maxElevM, bool enabled)
    {
        PushSnowLutToList(s_groundSeamMaterials, lutTex, minElevM, maxElevM, enabled);
        PushSnowLutToList(s_grassSeasonalMaterials, lutTex, minElevM, maxElevM, enabled);
        PushSnowLutToList(s_wildflowerSeasonalMaterials, lutTex, minElevM, maxElevM, enabled);
        PushSnowLutToList(s_foliageFadeHerbMaterials, lutTex, minElevM, maxElevM, enabled);
        PushSnowLutToList(s_deciduousShrubMaterials, lutTex, minElevM, maxElevM, enabled);
        PushSnowLutToList(s_treeImpostorMaterials, lutTex, minElevM, maxElevM, enabled);
        if (HydrologyWaterMaterial != null && GodotObject.IsInstanceValid(HydrologyWaterMaterial))
        {
            if (lutTex != null)
                HydrologyWaterMaterial.SetShaderParameter("u_snow_lut_tex", lutTex);
            HydrologyWaterMaterial.SetShaderParameter("u_snow_lut_min_elev_m", minElevM);
            HydrologyWaterMaterial.SetShaderParameter("u_snow_lut_max_elev_m", maxElevM);
            HydrologyWaterMaterial.SetShaderParameter("u_snow_lut_enabled", enabled ? 1.0f : 0.0f);
        }
    }

    private static void PushSnowLutToList(List<ShaderMaterial> mats, Texture2D lutTex, float minElevM, float maxElevM, bool enabled)
    {
        for (int i = 0; i < mats.Count; i++)
        {
            ShaderMaterial sm = mats[i];
            if (!GodotObject.IsInstanceValid(sm)) continue;
            if (lutTex != null)
                sm.SetShaderParameter("u_snow_lut_tex", lutTex);
            sm.SetShaderParameter("u_snow_lut_min_elev_m", minElevM);
            sm.SetShaderParameter("u_snow_lut_max_elev_m", maxElevM);
            sm.SetShaderParameter("u_snow_lut_enabled", enabled ? 1.0f : 0.0f);
        }
    }

    public static void SetFoliageWorldOrigin(float originX, float originZ)
    {
        var origin = new Vector2(originX, originZ);
        void PushOrigin(List<ShaderMaterial> mats)
        {
            for (int i = 0; i < mats.Count; i++)
            {
                ShaderMaterial sm = mats[i];
                if (GodotObject.IsInstanceValid(sm))
                    sm.SetShaderParameter("u_world_origin_xz", origin);
            }
        }
        PushOrigin(s_groundSeamMaterials);
        PushOrigin(s_aspenLeafMaterials);
        PushOrigin(s_deciduousShrubMaterials);
        PushOrigin(s_decidImpostorMaterials);
        PushOrigin(s_grassSeasonalMaterials);
        PushOrigin(s_wildflowerSeasonalMaterials);
    }

    private static float s_impostorFadeInMeters = 276.0f;
    private static float s_impostorFadeOutMeters = 1320.0f;

    private static void EnsureFarImpostorUniforms()
    {
        SetFarTreeImpostorFadeMeters(s_impostorFadeInMeters, s_impostorFadeOutMeters);
    }

    private void EnsureFarRockProxies()
    {
        if (Boulder01 == null || Boulder01.Parts.Count == 0)
            throw new InvalidOperationException("Boulder01 must be loaded before building FarBoulderProxyMesh.");
        if (GraniteOutcropVariants == null || GraniteOutcropVariants.Length == 0 || GraniteOutcropVariants[0].Parts.Count == 0)
            throw new InvalidOperationException("GraniteOutcropVariants[0] must be loaded before building FarOutcropProxyMesh.");

        // Linear granite reflectance matching TerrainMaterial's mid_far_alpine (~0.105-0.145 base, 0.055-0.075 shade).
        FarBoulderProxyMesh = BuildFarRockProxyMesh(
            Boulder01,
            baseAlbedo: new Color(0.118f, 0.120f, 0.124f),
            shadeTint: new Color(0.058f, 0.060f, 0.065f));
        FarOutcropProxyMesh = BuildFarRockProxyMesh(
            GraniteOutcropVariants[0],
            baseAlbedo: new Color(0.138f, 0.140f, 0.144f),
            shadeTint: new Color(0.068f, 0.070f, 0.076f));
    }

    /// <summary>
    /// Builds a single-sided 80-triangle geodesic rock proxy fitted directly to the real vertex hull
    /// of <paramref name="sourceAsset"/> and shaded with a lightweight lit + snow-cap spatial shader
    /// (zero triplanar fbm4 / lichen at 1-19 km).
    /// </summary>
    private static ArrayMesh BuildFarRockProxyMesh(MeshAsset sourceAsset, Color baseAlbedo, Color shadeTint)
    {
        // Build level-1 subdivided icosahedron (42 vertices, 80 triangles, outward CCW winding).
        float phi = (1.0f + MathF.Sqrt(5.0f)) * 0.5f;
        var dirs = new List<Vector3>(42)
        {
            new Vector3(-1f,  phi, 0f).Normalized(), new Vector3( 1f,  phi, 0f).Normalized(),
            new Vector3(-1f, -phi, 0f).Normalized(), new Vector3( 1f, -phi, 0f).Normalized(),
            new Vector3(0f, -1f,  phi).Normalized(), new Vector3(0f,  1f,  phi).Normalized(),
            new Vector3(0f, -1f, -phi).Normalized(), new Vector3(0f,  1f, -phi).Normalized(),
            new Vector3( phi, 0f, -1f).Normalized(), new Vector3( phi, 0f,  1f).Normalized(),
            new Vector3(-phi, 0f, -1f).Normalized(), new Vector3(-phi, 0f,  1f).Normalized(),
        };
        int[] baseTris =
        {
            0,11,5,  0,5,1,   0,1,7,   0,7,10,  0,10,11,
            1,5,9,   5,11,4,  11,10,2, 10,7,6,  7,1,8,
            3,9,4,   3,4,2,   3,2,6,   3,6,8,   3,8,9,
            4,9,5,   2,4,11,  6,2,10,  8,6,7,   9,8,1,
        };
        var midCache = new Dictionary<long, int>(64);
        int MidPoint(int a, int b)
        {
            int lo = Math.Min(a, b);
            int hi = Math.Max(a, b);
            long key = ((long)lo << 32) | (uint)hi;
            if (midCache.TryGetValue(key, out int idx))
                return idx;
            Vector3 mid = (dirs[a] + dirs[b]).Normalized();
            idx = dirs.Count;
            dirs.Add(mid);
            midCache[key] = idx;
            return idx;
        }
        var indices = new int[80 * 3];
        int outPtr = 0;
        for (int t = 0; t < baseTris.Length; t += 3)
        {
            int v0 = baseTris[t];
            int v1 = baseTris[t + 1];
            int v2 = baseTris[t + 2];
            int a = MidPoint(v0, v1);
            int b = MidPoint(v1, v2);
            int c = MidPoint(v2, v0);
            // Godot spatial front-face winding is CW when viewed from outside (cross(v1-v0, v2-v0) points inward).
            indices[outPtr++] = v0; indices[outPtr++] = c; indices[outPtr++] = a;
            indices[outPtr++] = v1; indices[outPtr++] = a; indices[outPtr++] = b;
            indices[outPtr++] = v2; indices[outPtr++] = b; indices[outPtr++] = c;
            indices[outPtr++] = a;  indices[outPtr++] = c; indices[outPtr++] = b;
        }

        // Fit each geodesic vertex direction directly to the real source mesh vertex cloud.
        Aabb totalAabb = default;
        bool hasAabb = false;
        var srcPts = new List<Vector3>(4096);
        foreach ((Mesh partMesh, Transform3D localXform) in sourceAsset.Parts)
        {
            if (partMesh == null) continue;
            Aabb pAabb = TransformAabb(localXform, partMesh.GetAabb());
            totalAabb = hasAabb ? totalAabb.Merge(pAabb) : pAabb;
            hasAabb = true;
            for (int s = 0; s < partMesh.GetSurfaceCount(); s++)
            {
                global::Godot.Collections.Array arr = partMesh.SurfaceGetArrays(s);
                if (arr == null || arr.Count == 0) continue;
                Vector3[] pVerts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                int step = Math.Max(1, pVerts.Length / 4096);
                for (int i = 0; i < pVerts.Length; i += step)
                    srcPts.Add(localXform * pVerts[i]);
            }
        }

        Vector3 center = hasAabb ? (totalAabb.Position + totalAabb.Size * 0.5f) : new Vector3(0f, 0.5f, 0f);
        Vector3 halfExt = hasAabb ? (totalAabb.Size * 0.5f) : Vector3.One * 0.5f;
        var radii = new float[dirs.Count];
        for (int i = 0; i < dirs.Count; i++)
        {
            Vector3 d = dirs[i];
            float fallbackR = MathF.Sqrt(
                (d.X * halfExt.X) * (d.X * halfExt.X)
                + (d.Y * halfExt.Y) * (d.Y * halfExt.Y)
                + (d.Z * halfExt.Z) * (d.Z * halfExt.Z));
            float maxProj = 0f;
            for (int p = 0; p < srcPts.Count; p++)
            {
                Vector3 rel = srcPts[p] - center;
                float len = rel.Length();
                if (len < 1e-4f) continue;
                float cosA = rel.Dot(d) / len;
                if (cosA >= 0.80f)
                {
                    float proj = rel.Dot(d);
                    if (proj > maxProj) maxProj = proj;
                }
            }
            radii[i] = maxProj > 1e-3f ? maxProj : fallbackR;
        }

        var rawVerts = new Vector3[dirs.Count];
        var smoothNormals = new Vector3[dirs.Count];
        for (int i = 0; i < dirs.Count; i++)
        {
            Vector3 d = dirs[i];
            // Crisp angular crag perturbation so far rock proxies read as fractured granite, never smooth spheres.
            float crag = MathF.Sin(d.X * 7.3f + d.Y * 5.1f) * MathF.Cos(d.Z * 6.7f - d.Y * 4.3f);
            float ridge = 1.0f - MathF.Abs(MathF.Sin(d.X * 11.7f - d.Z * 9.3f + d.Y * 4.1f));
            float faceting = 1.0f + crag * 0.13f + (ridge - 0.5f) * 0.10f;
            rawVerts[i] = center + d * (radii[i] * faceting);
        }

        // RockScale uses the dimensions and ground pivot of the source asset.
        // Enforce those bounds after hull approximation and before computing normals.
        var hull = new Aabb(rawVerts[0], Vector3.Zero);
        for (int i = 1; i < rawVerts.Length; i++)
            hull = hull.Expand(rawVerts[i]);
        Vector3 fit = sourceAsset.NativeSizeM / hull.Size;
        Vector3 pivot = new Vector3(-halfExt.X, 0f, -halfExt.Z);
        for (int i = 0; i < rawVerts.Length; i++)
            rawVerts[i] = pivot + (rawVerts[i] - hull.Position) * fit;

        // Verify outward winding and accumulate smooth vertex normals for facet-blending.
        var faceNormals = new Vector3[indices.Length / 3];
        for (int t = 0; t < indices.Length; t += 3)
        {
            int i0 = indices[t];
            int i1 = indices[t + 1];
            int i2 = indices[t + 2];
            Vector3 v0 = rawVerts[i0];
            Vector3 v1 = rawVerts[i1];
            Vector3 v2 = rawVerts[i2];
            Vector3 faceN = (v2 - v0).Cross(v1 - v0);
            Vector3 centroidOut = ((v0 + v1 + v2) / 3.0f) - center;
            if (faceN.Dot(centroidOut) < 0f)
            {
                indices[t + 1] = i2;
                indices[t + 2] = i1;
                faceN = -faceN;
            }
            smoothNormals[i0] += faceN;
            smoothNormals[i1] += faceN;
            smoothNormals[i2] += faceN;
            faceNormals[t / 3] = faceN.LengthSquared() > 1e-8f ? faceN.Normalized() : dirs[i0];
        }
        for (int i = 0; i < smoothNormals.Length; i++)
            smoothNormals[i] = smoothNormals[i].LengthSquared() > 1e-8f ? smoothNormals[i].Normalized() : dirs[i];

        // Split vertices per triangle (240 verts, 80 tris) with 72% flat-blended normals for crisp angular rock facets.
        var verts = new Vector3[indices.Length];
        var normals = new Vector3[indices.Length];
        var flatIndices = new int[indices.Length];
        for (int t = 0; t < indices.Length; t += 3)
        {
            Vector3 fn = faceNormals[t / 3];
            for (int k = 0; k < 3; k++)
            {
                int srcIdx = indices[t + k];
                verts[t + k] = rawVerts[srcIdx];
                normals[t + k] = smoothNormals[srcIdx].Lerp(fn, 0.72f).Normalized();
                flatIndices[t + k] = t + k;
            }
        }
        indices = flatIndices;

        var shader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode cull_back, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

#include ""res://Shaders/rockies_lighting.gdshaderinc""

uniform vec3 u_base_albedo = vec3(0.118, 0.120, 0.124);
uniform vec3 u_shade_tint = vec3(0.058, 0.060, 0.065);
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;
uniform float u_asl_datum_m = 2400.0;
uniform float u_asl_scale = 1.0;
uniform float u_asl_y_offset_m = 0.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;

varying vec3 v_world_nrm;
varying vec3 v_world_pos;

float fr_hash31(vec3 p) {
    p = fract(p * vec3(443.8975, 397.2973, 491.1871));
    p += dot(p, p.yxz + 19.19);
    return fract((p.x + p.y) * p.z);
}

float fr_vnoise3(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    float n000 = fr_hash31(i);
    float n100 = fr_hash31(i + vec3(1.0, 0.0, 0.0));
    float n010 = fr_hash31(i + vec3(0.0, 1.0, 0.0));
    float n110 = fr_hash31(i + vec3(1.0, 1.0, 0.0));
    float n001 = fr_hash31(i + vec3(0.0, 0.0, 1.0));
    float n101 = fr_hash31(i + vec3(1.0, 0.0, 1.0));
    float n011 = fr_hash31(i + vec3(0.0, 1.0, 1.0));
    float n111 = fr_hash31(i + vec3(1.0, 1.0, 1.0));
    return mix(
        mix(mix(n000, n100, u.x), mix(n010, n110, u.x), u.y),
        mix(mix(n001, n101, u.x), mix(n011, n111, u.x), u.y),
        u.z);
}

void vertex() {
    vec4 wp = MODEL_MATRIX * vec4(VERTEX, 1.0);
    v_world_pos = wp.xyz;
    v_world_nrm = normalize(transpose(inverse(mat3(MODEL_MATRIX))) * NORMAL);
}

void fragment() {
    vec3 facet_normal = normalize(v_world_nrm);
    NORMAL = mat3(VIEW_MATRIX) * facet_normal;
    float up_f = clamp(facet_normal.y, 0.0, 1.0);
    // Lightweight world-space procedural granite grain + ridge crack darkening matching TerrainMaterial mid_far_alpine.
    float n_macro = fr_vnoise3(v_world_pos * 0.14 + vec3(2.3, 1.1, 4.7));
    float n_mid = fr_vnoise3(v_world_pos * 0.46 + vec3(7.1, 3.4, 2.9));
    float n_fine = fr_vnoise3(v_world_pos * 1.85 + vec3(5.2, 8.1, 1.7));
    float grain_fbm = n_macro * 0.45 + n_mid * 0.35 + n_fine * 0.20;
    float crack_ridge = 1.0 - abs(n_mid * 2.0 - 1.0);
    float crack_dark = smoothstep(0.76, 0.96, crack_ridge);

    vec3 cool_tint = u_base_albedo * vec3(0.92, 0.95, 1.02);
    vec3 warm_tint = u_base_albedo * vec3(1.08, 1.03, 0.97);
    vec3 granite_base = mix(cool_tint, warm_tint, smoothstep(0.28, 0.72, n_macro));
    vec3 rock_col = mix(u_shade_tint, granite_base, 0.32 + 0.68 * up_f);
    rock_col *= mix(0.74, 1.22, grain_fbm) * mix(1.0, 0.46, crack_dark * 0.78);

    float snow_amt = u_prop_snow_cover;
    if (u_snow_lut_enabled > 0.5) {
        float raw_asl = u_asl_datum_m + (v_world_pos.y - u_asl_y_offset_m) * u_asl_scale;
        float elev_asl = (u_asl_scale > 1.5) ? clamp(raw_asl, u_asl_datum_m, u_asl_datum_m + 1400.0) : raw_asl;
        elev_asl += (n_macro - 0.5) * 65.0;
        float band_t = clamp((elev_asl - u_snow_lut_min_elev_m) / max(u_snow_lut_max_elev_m - u_snow_lut_min_elev_m, 1.0), 0.0, 1.0);
        float elev_v = (0.5 + band_t * 7.0) / 8.0;
        float swe_flat = texture(u_snow_lut_tex, vec2(0.5 / 6.0, elev_v)).r;
        float swe_south = texture(u_snow_lut_tex, vec2(1.5 / 6.0, elev_v)).r;
        float swe_north = texture(u_snow_lut_tex, vec2(2.5 / 6.0, elev_v)).r;
        float south_t = clamp(0.5 + 0.5 * facet_normal.z, 0.0, 1.0);
        float aspect_swe = mix(swe_north, swe_south, south_t);
        float swe_m = mix(swe_flat, aspect_swe, 1.0 - up_f);
        snow_amt = smoothstep(0.015, 0.14, swe_m);
    }

    float snow_cap = snow_amt * smoothstep(0.42, 0.78, up_f);
    ALBEDO = mix(rock_col, vec3(0.78, 0.81, 0.85), snow_cap);
    float rock_rgh = clamp(mix(0.84, 0.96, 1.0 - grain_fbm * 0.65 + crack_dark * 0.35), 0.84, 0.97);
    ROUGHNESS = mix(rock_rgh, 0.68, snow_cap);
    SPECULAR = mix(0.06, 0.20, snow_cap);
    METALLIC = 0.0;
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_world_pos,
        ROUGHNESS, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
",
        };
        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("u_base_albedo", new Vector3(baseAlbedo.R, baseAlbedo.G, baseAlbedo.B));
        mat.SetShaderParameter("u_shade_tint", new Vector3(shadeTint.R, shadeTint.G, shadeTint.B));
        mat.SetShaderParameter("u_prop_snow_cover", float.IsNaN(s_lastPropSnowCover) ? 0.0f : s_lastPropSnowCover);
        mat.SetShaderParameter("u_prop_snow_melt", float.IsNaN(s_lastPropSnowMelt) ? 0.5f : s_lastPropSnowMelt);
        mat.SetShaderParameter("u_asl_datum_m", s_propAslDatumM);
        mat.SetShaderParameter("u_asl_scale", s_propAslScale);
        mat.SetShaderParameter("u_asl_y_offset_m", s_propAslYOffsetM);
        mat.SetShaderParameter("u_snow_lut_tex", GetSolidTex1x1(ref s_blackTex1x1, Colors.Black));
        mat.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        RegisterGroundSeamMaterial(mat);

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        var proxyMesh = new ArrayMesh();
        proxyMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        proxyMesh.SurfaceSetMaterial(0, mat);
        return proxyMesh;
    }

    public static void SetFarTreeImpostorFadeMeters(float fadeInMeters, float fadeOutMeters = 1320.0f)
    {
        s_impostorFadeInMeters = fadeInMeters;
        s_impostorFadeOutMeters = fadeOutMeters;

        static void ApplyToMesh(ArrayMesh mesh, float fadeIn, float fadeOut)
        {
            if (mesh == null || mesh.GetSurfaceCount() <= 0)
                return;
            if (mesh.SurfaceGetMaterial(0) is ShaderMaterial sm && GodotObject.IsInstanceValid(sm))
            {
                sm.SetShaderParameter("u_impostor_fade_in_m", fadeIn);
                sm.SetShaderParameter("u_impostor_fade_out_m", fadeOut);
            }
        }

        ApplyToMesh(ConiferImpostorMesh, fadeInMeters, fadeOutMeters);
        ApplyToMesh(DeciduousImpostorMesh, fadeInMeters, fadeOutMeters);
        if (s_activeTerrainMaterial != null && GodotObject.IsInstanceValid(s_activeTerrainMaterial))
        {
            s_activeTerrainMaterial.SetShaderParameter("u_impostor_fade_in_m", fadeInMeters);
            s_activeTerrainMaterial.SetShaderParameter("u_impostor_fade_out_m", fadeOutMeters);
        }
    }

    public void SetPlantsAndGrassFadeMeters(float maxDistanceMeters)
    {
        float fadeStart;
        float fadeEnd;
        if (float.IsPositiveInfinity(maxDistanceMeters))
        {
            fadeStart = 100000.0f;
            fadeEnd = 100001.0f;
        }
        else if (maxDistanceMeters <= 0f)
        {
            fadeStart = -1.0f;
            fadeEnd = -0.5f;
        }
        else
        {
            fadeEnd = maxDistanceMeters;
            fadeStart = MathF.Max(2.0f, maxDistanceMeters * 0.72f);
        }

        static void PushFade(List<ShaderMaterial> mats, float startM, float endM)
        {
            for (int i = 0; i < mats.Count; i++)
            {
                ShaderMaterial sm = mats[i];
                if (!GodotObject.IsInstanceValid(sm)) continue;
                sm.SetShaderParameter("u_fade_start", startM);
                sm.SetShaderParameter("u_fade_end", endM);
            }
        }

        float grassStart = float.IsFinite(maxDistanceMeters) && maxDistanceMeters > 0f
            ? maxDistanceMeters * 0.5f : fadeStart;
        if (TerrainMaterial != null && GodotObject.IsInstanceValid(TerrainMaterial))
            TerrainMaterial.SetShaderParameter("u_grass_fade_m", new Vector2(grassStart, fadeEnd));
        PushFade(s_grassSeasonalMaterials, grassStart, fadeEnd);
        PushFade(s_wildflowerSeasonalMaterials, fadeStart, fadeEnd);
        PushFade(s_foliageFadeHerbMaterials, fadeStart, fadeEnd);
        PushFade(s_deciduousShrubMaterials, fadeStart, fadeEnd);

        static void PushAssetArrayFade(MeshAsset[] assets, float startM, float endM)
        {
            if (assets == null) return;
            for (int a = 0; a < assets.Length; a++)
            {
                MeshAsset asset = assets[a];
                if (asset?.Parts == null) continue;
                for (int p = 0; p < asset.Parts.Count; p++)
                {
                    Mesh m = asset.Parts[p].Mesh;
                    if (m == null) continue;
                    int sc = m.GetSurfaceCount();
                    for (int s = 0; s < sc; s++)
                    {
                        if (m.SurfaceGetMaterial(s) is ShaderMaterial sm && GodotObject.IsInstanceValid(sm))
                        {
                            sm.SetShaderParameter("u_fade_start", startM);
                            sm.SetShaderParameter("u_fade_end", endM);
                        }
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

    public static void SetSeasonalFoliageState(
        float aspenLeafFrac,
        float aspenAutumnFrac,
        float aspenSpringFrac,
        float shrubLeafFrac,
        float shrubAutumnFrac,
        float shrubSpringFrac,
        float grassCuringFrac,
        float wildflowerBloomFrac)
    {
        if (!float.IsNaN(s_lastSeasonAspenLeaf)
            && MathF.Abs(aspenLeafFrac - s_lastSeasonAspenLeaf) < 0.002f
            && MathF.Abs(aspenAutumnFrac - s_lastSeasonAspenAutumn) < 0.002f
            && MathF.Abs(aspenSpringFrac - s_lastSeasonAspenSpring) < 0.002f
            && MathF.Abs(shrubLeafFrac - s_lastSeasonShrubLeaf) < 0.002f
            && MathF.Abs(shrubAutumnFrac - s_lastSeasonShrubAutumn) < 0.002f
            && MathF.Abs(shrubSpringFrac - s_lastSeasonShrubSpring) < 0.002f
            && MathF.Abs(grassCuringFrac - s_lastSeasonGrassCure) < 0.002f
            && MathF.Abs(wildflowerBloomFrac - s_lastSeasonWildflowerBloom) < 0.002f)
        {
            return;
        }

        s_lastSeasonAspenLeaf = aspenLeafFrac;
        s_lastSeasonAspenAutumn = aspenAutumnFrac;
        s_lastSeasonAspenSpring = aspenSpringFrac;
        s_lastSeasonShrubLeaf = shrubLeafFrac;
        s_lastSeasonShrubAutumn = shrubAutumnFrac;
        s_lastSeasonShrubSpring = shrubSpringFrac;
        s_lastSeasonGrassCure = grassCuringFrac;
        s_lastSeasonWildflowerBloom = wildflowerBloomFrac;

        void PushAspen(List<ShaderMaterial> mats)
        {
            for (int i = 0; i < mats.Count; i++)
            {
                ShaderMaterial sm = mats[i];
                if (!GodotObject.IsInstanceValid(sm)) continue;
                sm.SetShaderParameter("u_aspen_leaf_frac", aspenLeafFrac);
                sm.SetShaderParameter("u_aspen_autumn_frac", aspenAutumnFrac);
                sm.SetShaderParameter("u_aspen_spring_frac", aspenSpringFrac);
            }
        }
        PushAspen(s_aspenLeafMaterials);
        PushAspen(s_decidImpostorMaterials);

        for (int i = 0; i < s_deciduousShrubMaterials.Count; i++)
        {
            ShaderMaterial sm = s_deciduousShrubMaterials[i];
            if (!GodotObject.IsInstanceValid(sm)) continue;
            sm.SetShaderParameter("u_shrub_leaf_frac", shrubLeafFrac);
            sm.SetShaderParameter("u_shrub_autumn_frac", shrubAutumnFrac);
            sm.SetShaderParameter("u_shrub_spring_frac", shrubSpringFrac);
        }

        for (int i = 0; i < s_grassSeasonalMaterials.Count; i++)
        {
            ShaderMaterial sm = s_grassSeasonalMaterials[i];
            if (!GodotObject.IsInstanceValid(sm)) continue;
            sm.SetShaderParameter("u_grass_curing_frac", grassCuringFrac);
        }

        for (int i = 0; i < s_wildflowerSeasonalMaterials.Count; i++)
        {
            ShaderMaterial sm = s_wildflowerSeasonalMaterials[i];
            if (!GodotObject.IsInstanceValid(sm)) continue;
            sm.SetShaderParameter("u_wildflower_bloom_frac", wildflowerBloomFrac);
            sm.SetShaderParameter("u_grass_curing_frac", grassCuringFrac);
        }

        for (int i = 0; i < s_foliageFadeHerbMaterials.Count; i++)
        {
            ShaderMaterial sm = s_foliageFadeHerbMaterials[i];
            if (!GodotObject.IsInstanceValid(sm)) continue;
            sm.SetShaderParameter("u_grass_curing_frac", grassCuringFrac);
        }
    }

    private static void BuildRootBarkMaterialFromTree(MeshAsset treeAsset, Color soilColor, bool isAspen = false, MeshAsset darkRootFallback = null)
    {
        if (treeAsset == null) return;

        static ShaderMaterial FindFirstBarkShaderMaterial(MeshAsset asset)
        {
            if (asset == null) return null!;
            foreach ((Mesh mesh, Transform3D _) in asset.Parts)
            {
                int surfaceCount = mesh.GetSurfaceCount();
                for (int s = 0; s < surfaceCount; s++)
                {
                    if (mesh.SurfaceGetMaterial(s) is ShaderMaterial sm)
                        return sm;
                }
            }
            return null!;
        }

        // For aspens, NEVER bind flat chalk-white aspen_bark onto exposed root flares â€” use dark fissured PineRoots/root bark.
        ShaderMaterial srcMat = isAspen
            ? FindFirstBarkShaderMaterial(darkRootFallback) ?? FindFirstBarkShaderMaterial(treeAsset)
            : FindFirstBarkShaderMaterial(treeAsset);
        if (srcMat == null)
            return;

        var rootMat = (ShaderMaterial)srcMat.Duplicate();
        if (isAspen)
        {
            // pine_roots_a_diff averages ~0.020 linear; lift cleanly to ~0.06-0.07 linear dark earthy corky brown.
            bool usingFallback = darkRootFallback != null && FindFirstBarkShaderMaterial(darkRootFallback) == srcMat;
            rootMat.SetShaderParameter("u_albedo_color", usingFallback ? new Color(2.85f, 3.05f, 3.40f) : new Color(0.085f, 0.072f, 0.058f));
        }
        rootMat.SetShaderParameter("u_specular", 0.06f);
        rootMat.SetShaderParameter("u_roughness", 0.92f);
        rootMat.SetShaderParameter("u_uv_scale", new Vector2(1.0f, 1.0f));
        rootMat.SetShaderParameter("u_uv_offset", Vector2.Zero);
        rootMat.SetShaderParameter("u_blend_height", 0.09f);
        rootMat.SetShaderParameter("u_root_plunge", 0.08f);
        rootMat.SetShaderParameter("u_rebase_row1", new Vector4(0f, 1f, 0f, 0.08f));
        rootMat.SetShaderParameter("u_mesh_up", Vector3.Up);
        rootMat.SetShaderParameter("u_is_rock", 0.0f);
        rootMat.SetShaderParameter("u_is_deadwood", 0.0f);
        rootMat.SetShaderParameter("u_is_root", 1.0f);
        rootMat.SetShaderParameter("u_collar_sink_m", 0.0f);
        rootMat.SetShaderParameter("u_soil_color", new Vector3(soilColor.R, soilColor.G, soilColor.B));
        RegisterGroundSeamMaterial(rootMat);
        treeAsset.RootBarkMaterial = rootMat;
    }

    private static Shader GetAspenLeafShader()
    {
        if (s_aspenLeafShader != null)
            return s_aspenLeafShader;

        s_aspenLeafShader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode cull_disabled, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

#include ""res://Shaders/rockies_lighting.gdshaderinc""

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.88;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.12;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform float u_alpha_scissor = 0.42;
uniform float u_has_backlight = 1.0;
uniform vec3 u_backlight = vec3(0.16, 0.20, 0.08);

uniform vec2 u_world_origin_xz = vec2(0.0, 0.0);
uniform float u_aspen_leaf_frac = 1.0;
uniform float u_aspen_autumn_frac = 0.0;
uniform float u_aspen_spring_frac = 0.0;

varying float v_clonal_gold;
varying float v_sprig_var;
varying float v_crown_y;
varying float v_shed;
varying vec3 v_world_pos;

float hash21_al(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float vnoise2_al(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash21_al(i), hash21_al(i + vec2(1.0, 0.0)), u.x),
               mix(hash21_al(i + vec2(0.0, 1.0)), hash21_al(i + vec2(1.0, 1.0)), u.x), u.y);
}

void vertex() {
    vec3 tree_local = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    vec2 tree_xz = tree_local.xz + u_world_origin_xz;
    float clone_n = vnoise2_al(tree_xz * 0.036);
    float tree_n = hash21_al(floor(tree_xz * 2.0));

    float tree_phase = (clone_n - 0.5) * 0.30 + (tree_n - 0.5) * 0.10;
    float edge_fade = smoothstep(0.0, 0.12, u_aspen_leaf_frac) * smoothstep(1.0, 0.88, u_aspen_leaf_frac);
    float eff_leaf = clamp(u_aspen_leaf_frac + tree_phase * edge_fade, 0.0, 1.0);

    float crown_bias = (COLOR.g - 0.5) * 0.10;
    float sprig_thresh = clamp(COLOR.r - crown_bias * (1.0 - u_aspen_spring_frac), 0.01, 0.99);
    if (u_aspen_leaf_frac <= 0.02 || eff_leaf <= sprig_thresh) {
        VERTEX = vec3(0.0);
        v_shed = 1.0;
    } else {
        v_shed = 0.0;
    }

    float gold_offset = (clone_n - 0.5) * 0.34 + (tree_n - 0.5) * 0.10;
    float gold_edge = smoothstep(0.0, 0.18, u_aspen_autumn_frac) * smoothstep(1.0, 0.82, u_aspen_autumn_frac);
    v_clonal_gold = clamp(u_aspen_autumn_frac + gold_offset * gold_edge, 0.0, 1.0);
    v_sprig_var = COLOR.b;
    v_crown_y = COLOR.g;
}

void fragment() {
    if (v_shed > 0.5) {
        discard;
    }

    vec2 uv = UV * u_uv_scale + u_uv_offset;
    vec4 alb = texture(u_albedo_tex, uv);
    float alpha = alb.a * u_albedo_color.a;
    if (alpha < u_alpha_scissor) {
        discard;
    }

    vec3 summer_col = alb.rgb * u_albedo_color.rgb;
    float lum = dot(alb.rgb, vec3(0.299, 0.587, 0.114));
    vec3 tex_detail = alb.rgb / max(lum, 0.06);

    vec3 spring_col = alb.rgb * vec3(1.08, 1.15, 0.42);
    vec3 col = mix(summer_col, spring_col, clamp(u_aspen_spring_frac, 0.0, 1.0) * 0.72);

    float local_gold = clamp(v_clonal_gold + (v_sprig_var - 0.5) * 0.16 + (v_crown_y - 0.5) * 0.10, 0.0, 1.0);
    if (local_gold > 0.005) {
        vec3 chartreuse = alb.rgb * vec3(1.22, 1.16, 0.30);
        vec3 rockies_gold = vec3(lum * 2.02, lum * 1.40, lum * 0.09) * mix(vec3(1.0), tex_detail, 0.22);
        vec3 warm_amber = vec3(lum * 2.24, lum * 1.08, lum * 0.06) * mix(vec3(1.0), tex_detail, 0.20);
        float amber_mix = smoothstep(0.55, 0.96, v_sprig_var * 0.65 + v_crown_y * 0.35) * 0.70;
        vec3 peak_gold = mix(rockies_gold, warm_amber, amber_mix);
        vec3 aut_col = mix(chartreuse, peak_gold, smoothstep(0.18, 0.72, local_gold));
        col = mix(col, aut_col, smoothstep(0.04, 0.90, local_gold));
    }

    // Subtle crown-bottom forest self-shadowing so shaded mid-distance aspens sit naturally in canopy shadow.
    ALBEDO = col * mix(0.78, 0.96, clamp(v_crown_y, 0.0, 1.0));
    float rgh = u_roughness;
    if (u_has_roughness > 0.5) {
        rgh *= dot(texture(u_roughness_tex, uv), u_roughness_mask);
    }
    ROUGHNESS = clamp(rgh, 0.04, 1.0);
    METALLIC = u_metallic;
    SPECULAR = u_specular;
    if (u_has_normal > 0.5) {
        NORMAL_MAP = texture(u_normal_tex, uv).rgb;
        NORMAL_MAP_DEPTH = u_normal_scale;
    }
    if (u_has_ao > 0.5) {
        AO = dot(texture(u_ao_tex, uv), u_ao_mask);
        AO_LIGHT_AFFECT = u_ao_light_affect;
    }
    if (u_has_backlight > 0.5) {
        vec3 bl = mix(u_backlight, vec3(0.22, 0.25, 0.09), clamp(u_aspen_spring_frac, 0.0, 1.0) * 0.70);
        bl = mix(bl, vec3(0.38, 0.26, 0.05), local_gold * 0.88);
        BACKLIGHT = bl;
    }
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_world_pos,
        ROUGHNESS, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
",
        };
        return s_aspenLeafShader;
    }

    private static Shader GetDeciduousShrubShader()
    {
        if (s_deciduousShrubShader != null)
            return s_deciduousShrubShader;

        s_deciduousShrubShader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode cull_disabled, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

#include ""res://Shaders/rockies_lighting.gdshaderinc""

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.88;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.10;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform float u_alpha_scissor = 0.42;
uniform float u_has_backlight = 0.0;
uniform vec3 u_backlight = vec3(0.0);
uniform float u_fade_start = 58.0;
uniform float u_fade_end = 92.0;

uniform vec2 u_world_origin_xz = vec2(0.0, 0.0);
uniform float u_shrub_leaf_frac = 1.0;
uniform float u_shrub_autumn_frac = 0.0;
uniform float u_shrub_spring_frac = 0.0;
uniform float u_asl_datum_m = 2400.0;
uniform float u_asl_scale = 1.0;
uniform float u_asl_y_offset_m = 0.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;

varying float v_cam_dist;
varying vec3 v_local_pos;
varying vec2 v_inst_xz;
varying vec3 v_world_pos;
varying float v_snow_dust;

float hash21_ds(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float hash31_ds(vec3 p) {
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.x + p.y) * p.z);
}

float vnoise3_ds(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    float n000 = hash31_ds(i + vec3(0.0, 0.0, 0.0));
    float n100 = hash31_ds(i + vec3(1.0, 0.0, 0.0));
    float n010 = hash31_ds(i + vec3(0.0, 1.0, 0.0));
    float n110 = hash31_ds(i + vec3(1.0, 1.0, 0.0));
    float n001 = hash31_ds(i + vec3(0.0, 0.0, 1.0));
    float n101 = hash31_ds(i + vec3(1.0, 0.0, 1.0));
    float n011 = hash31_ds(i + vec3(0.0, 1.0, 1.0));
    float n111 = hash31_ds(i + vec3(1.0, 1.0, 1.0));
    return mix(mix(mix(n000, n100, u.x), mix(n010, n110, u.x), u.y),
               mix(mix(n001, n101, u.x), mix(n011, n111, u.x), u.y), u.z);
}

float bayer4x4_ds(ivec2 pos) {
    int x = pos.x & 3;
    int y = pos.y & 3;
    int idx = x + y * 4;
    if (idx == 0) return 0.5 / 16.0;
    if (idx == 1) return 8.5 / 16.0;
    if (idx == 2) return 2.5 / 16.0;
    if (idx == 3) return 10.5 / 16.0;
    if (idx == 4) return 12.5 / 16.0;
    if (idx == 5) return 4.5 / 16.0;
    if (idx == 6) return 14.5 / 16.0;
    if (idx == 7) return 6.5 / 16.0;
    if (idx == 8) return 3.5 / 16.0;
    if (idx == 9) return 11.5 / 16.0;
    if (idx == 10) return 1.5 / 16.0;
    if (idx == 11) return 9.5 / 16.0;
    if (idx == 12) return 15.5 / 16.0;
    if (idx == 13) return 7.5 / 16.0;
    if (idx == 14) return 13.5 / 16.0;
    return 5.5 / 16.0;
}

void vertex() {
    vec3 inst_world = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_cam_dist = length(inst_world - CAMERA_POSITION_WORLD);
    v_local_pos = VERTEX;
    v_inst_xz = inst_world.xz + u_world_origin_xz;
    float snow_depth_m = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float raw_asl = u_asl_datum_m + (inst_world.y - u_asl_y_offset_m) * u_asl_scale;
        float elev_asl = (u_asl_scale > 1.5) ? clamp(raw_asl, u_asl_datum_m, u_asl_datum_m + 1400.0) : raw_asl;
        float band_t = clamp((elev_asl - u_snow_lut_min_elev_m) / max(u_snow_lut_max_elev_m - u_snow_lut_min_elev_m, 1.0), 0.0, 1.0);
        float v_band = (0.5 + band_t * 7.0) / 8.0;
        float swe_flat = textureLod(u_snow_lut_tex, vec2(0.5 / 6.0, v_band), 0.0).r;
        float swe_shade = textureLod(u_snow_lut_tex, vec2(5.5 / 6.0, v_band), 0.0).r;
        const float snow_density = 310.0;
        snow_depth_m = mix(swe_flat, swe_shade, 0.35) * (1000.0 / snow_density);
    } else {
        snow_depth_m = smoothstep(0.08, 0.85, u_prop_snow_cover) * 0.28;
    }
    v_snow_dust = smoothstep(0.04, 0.24, snow_depth_m) * mix(1.0, 0.40, clamp(u_prop_snow_melt, 0.0, 1.0));
    float bury = smoothstep(0.28, 0.65, snow_depth_m);
    if (v_cam_dist > u_fade_end + 0.5 || bury >= 0.99) {
        VERTEX = vec3(0.0);
    } else if (bury > 0.001) {
        VERTEX.y *= (1.0 - bury * 0.55);
    }
}

void fragment() {
    if (v_cam_dist > u_fade_start) {
        float fade_vis = 1.0 - smoothstep(u_fade_start, u_fade_end, v_cam_dist);
        if (fade_vis <= bayer4x4_ds(ivec2(FRAGCOORD.xy))) {
            discard;
        }
    }

    vec2 uv = UV * u_uv_scale + u_uv_offset;
    vec4 alb = texture(u_albedo_tex, uv);
    float alpha = alb.a * u_albedo_color.a;
    if (u_alpha_scissor >= 0.0 && alpha < u_alpha_scissor) {
        discard;
    }

    // Separate green deciduous leaves from brown woody stems & twigs cleanly in linear RGB.
    float leaf_sig = alb.g - max(alb.r * 0.98, alb.b * 1.05);
    float leaf_mask = smoothstep(-0.003, 0.015, leaf_sig);

    float shrub_n = hash21_ds(floor(v_inst_xz * 2.0));
    float patch_n = vnoise3_ds(vec3(v_inst_xz.x * 0.045, 0.0, v_inst_xz.y * 0.045));
    float shrub_phase = (patch_n - 0.5) * 0.24 + (shrub_n - 0.5) * 0.12;
    float edge_fade = smoothstep(0.0, 0.12, u_shrub_leaf_frac) * smoothstep(1.0, 0.88, u_shrub_leaf_frac);
    float eff_leaf = clamp(u_shrub_leaf_frac + shrub_phase * edge_fade, 0.0, 1.0);

    if (leaf_mask > 0.35) {
        if (u_shrub_leaf_frac <= 0.02) {
            discard;
        }
        float cl_n = vnoise3_ds(v_local_pos * 8.5 + vec3(shrub_n * 19.0, 3.1, patch_n * 13.0));
        if (cl_n > eff_leaf) {
            discard;
        }
    }

    vec3 base_col = alb.rgb * u_albedo_color.rgb;
    float lum = dot(alb.rgb, vec3(0.299, 0.587, 0.114));
    vec3 spring_col = alb.rgb * vec3(0.76, 0.90, 0.44);
    float aut_t = clamp(u_shrub_autumn_frac + shrub_phase * smoothstep(0.0, 0.18, u_shrub_autumn_frac) * smoothstep(1.0, 0.82, u_shrub_autumn_frac), 0.0, 1.0);
    vec3 ochre = vec3(lum * 1.62, lum * 0.92, lum * 0.14);
    vec3 russet = vec3(lum * 1.44, lum * 0.56, lum * 0.12);
    float russet_mix = clamp(shrub_n * 0.78 + 0.22 * vnoise3_ds(v_local_pos * 2.6), 0.0, 1.0);
    vec3 aut_col = mix(ochre, russet, russet_mix);

    vec3 leaf_col = mix(base_col, spring_col, clamp(u_shrub_spring_frac, 0.0, 1.0) * 0.65);
    leaf_col = mix(leaf_col, aut_col, smoothstep(0.08, 0.88, aut_t));
    vec3 shrub_col = mix(base_col, leaf_col, leaf_mask);
    float twig_snow = clamp(v_snow_dust * smoothstep(0.08, 0.45, v_local_pos.y) * 0.55, 0.0, 0.55);
    ALBEDO = mix(shrub_col, vec3(0.76, 0.80, 0.86), twig_snow);

    float rgh = u_roughness;
    if (u_has_roughness > 0.5) {
        rgh *= dot(texture(u_roughness_tex, uv), u_roughness_mask);
    }
    ROUGHNESS = clamp(rgh, 0.04, 1.0);
    METALLIC = u_metallic;
    SPECULAR = u_specular;
    if (u_has_normal > 0.5) {
        NORMAL_MAP = texture(u_normal_tex, uv).rgb;
        NORMAL_MAP_DEPTH = u_normal_scale;
    }
    if (u_has_ao > 0.5) {
        AO = dot(texture(u_ao_tex, uv), u_ao_mask);
        AO_LIGHT_AFFECT = u_ao_light_affect;
    }
    if (u_has_backlight > 0.5) {
        BACKLIGHT = mix(u_backlight, vec3(0.56, 0.30, 0.06), aut_t * leaf_mask * 0.80);
    }
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_world_pos,
        ROUGHNESS, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
",
        };
        return s_deciduousShrubShader;
    }

    private static Shader GetGrassSeasonalShader()
    {
        if (s_grassSeasonalShader != null)
            return s_grassSeasonalShader;

        s_grassSeasonalShader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode cull_disabled, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

#include ""res://Shaders/rockies_lighting.gdshaderinc""

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.90;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.05;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform float u_has_backlight = 1.0;
uniform vec3 u_backlight = vec3(0.24, 0.28, 0.14);
uniform float u_fade_start = 38.0;
uniform float u_fade_end = 56.0;

uniform vec2 u_world_origin_xz = vec2(0.0, 0.0);
uniform float u_grass_curing_frac = 0.25;
uniform float u_asl_datum_m = 2400.0;
uniform float u_asl_scale = 1.0;
uniform float u_asl_y_offset_m = 0.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;

varying vec3 v_inst_data;
varying vec3 v_world_pos;

void vertex() {
    vec3 inst_world = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    float has_inst = COLOR.a < 0.5 ? 1.0 : 0.0;
    float inst_dry = has_inst > 0.5 ? COLOR.r : 0.5;
    float inst_hue = has_inst > 0.5 ? COLOR.g : 0.5;
    float inst_shade = has_inst > 0.5 ? COLOR.b : 0.0;
    v_inst_data = vec3(inst_dry, inst_hue, inst_shade);

    // The three grass meshes use one constant U per blade and V = 1 at
    // the two root vertices. Curve both sides of each ribbon together.
    float tip = 1.0 - UV.y;
    float blade = fract(UV.x * 17.31 + inst_hue);
    vec2 arch = vec2(blade - 0.5, fract(blade * 5.73) - 0.5);
    vec2 bend = arch * (0.35 * tip);
    VERTEX.xz += bend * max(VERTEX.y, 0.0);

    // Retire interleaved whole blades in the same order for shadow and
    // colour. All three vertices of each triangle share UV.x. Scaling
    // isotropically by sqrt(area) preserves the assigned projected area.
    float cam_dist = length(inst_world - MAIN_CAM_INV_VIEW_MATRIX[3].xyz);
    if (cam_dist > u_fade_start) {
        float retained = 1.0 - smoothstep(u_fade_start, u_fade_end, cam_dist);
        float group = floor(8.0 * fract(UV.x * 37.0 + inst_hue));
        VERTEX *= sqrt(clamp(8.0 * retained - group, 0.0, 1.0));
    }

    float snow_depth_m = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float raw_asl = u_asl_datum_m + (inst_world.y - u_asl_y_offset_m) * u_asl_scale;
        float elev_asl = (u_asl_scale > 1.5) ? clamp(raw_asl, u_asl_datum_m, u_asl_datum_m + 1400.0) : raw_asl;
        float band_t = clamp((elev_asl - u_snow_lut_min_elev_m) / max(u_snow_lut_max_elev_m - u_snow_lut_min_elev_m, 1.0), 0.0, 1.0);
        float v_band = (0.5 + band_t * 7.0) / 8.0;
        float swe_flat = textureLod(u_snow_lut_tex, vec2(0.5 / 6.0, v_band), 0.0).r;
        float swe_south = textureLod(u_snow_lut_tex, vec2(1.5 / 6.0, v_band), 0.0).r;
        float swe_north = textureLod(u_snow_lut_tex, vec2(2.5 / 6.0, v_band), 0.0).r;
        float swe_shade = textureLod(u_snow_lut_tex, vec2(5.5 / 6.0, v_band), 0.0).r;
        float swe_open = mix(swe_flat, mix(swe_north, swe_south, clamp(inst_dry, 0.0, 1.0)), 0.60);
        float local_swe = mix(swe_open, swe_shade, inst_shade * 0.65);
        const float snow_density = 310.0;
        snow_depth_m = local_swe * (1000.0 / snow_density);
    } else {
        snow_depth_m = smoothstep(0.08, 0.85, u_prop_snow_cover) * 0.28;
    }

    float bury = smoothstep(0.032, 0.13, snow_depth_m);
    if (bury >= 0.99) {
        VERTEX = vec3(0.0);
    } else if (bury > 0.001) {
        VERTEX.y *= (1.0 - bury * 0.72);
        VERTEX.xz *= mix(1.0, 1.15, bury);
    }
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
    vec2 uv = UV * u_uv_scale + u_uv_offset;
    vec4 alb = texture(u_albedo_tex, uv);
    vec3 base_alb = alb.rgb * u_albedo_color.rgb;
    float gl = dot(base_alb, vec3(0.299, 0.587, 0.114));

    float exposed = smoothstep(0.0, 0.92, 1.0 - UV.y);
    float blade = fract(UV.x * 17.31 + v_inst_data.g);
    float inst_bias = (v_inst_data.r - 0.5) * 0.72 + (blade - 0.5) * 0.30
                    - (1.0 - exposed) * 0.12 - v_inst_data.b * 0.14;
    float eff_cure = clamp(u_grass_curing_frac + inst_bias, 0.0, 1.0);

    vec3 lush_col = base_alb * mix(vec3(0.86, 1.04, 0.78), vec3(1.02, 1.00, 0.86), v_inst_data.g);
    vec3 straw_col = mix(
        vec3(gl * 1.25, gl * 1.04, gl * 0.60),
        vec3(gl * 0.89, gl * 0.72, gl * 0.32),
        v_inst_data.g);
    vec3 stem = mix(lush_col, straw_col, smoothstep(0.06, 0.92, eff_cure));
    ALBEDO = stem * mix(0.90, 1.12, blade);

    // Tuft vertex normals point up through the canopy. Light the visible
    // side of the actual blade after arching, burial and instance scaling.
    vec3 blade_n = cross(dFdx(VERTEX), dFdy(VERTEX));
    float blade_n2 = dot(blade_n, blade_n);
    if (blade_n2 > 0.0 && !isinf(blade_n2)) {
        NORMAL = blade_n * inversesqrt(blade_n2) * (dot(blade_n, VIEW) < 0.0 ? -1.0 : 1.0);
    }

    float rgh = u_roughness;
    if (u_has_roughness > 0.5) {
        rgh *= dot(texture(u_roughness_tex, uv), u_roughness_mask);
    }
    ROUGHNESS = clamp(rgh, 0.04, 1.0);
    METALLIC = u_metallic;
    SPECULAR = u_specular;
    if (u_has_normal > 0.5) {
        NORMAL_MAP = texture(u_normal_tex, uv).rgb;
        NORMAL_MAP_DEPTH = u_normal_scale;
    }
    float plant_ao = mix(0.83, 1.0, exposed) * (1.0 - 0.16 * v_inst_data.b);
    if (u_has_ao > 0.5) {
        plant_ao *= dot(texture(u_ao_tex, uv), u_ao_mask);
        AO_LIGHT_AFFECT = u_ao_light_affect;
    }
    AO = plant_ao;
    if (u_has_backlight > 0.5) {
        BACKLIGHT = u_backlight * mix(0.78, 1.0, exposed);
    }
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_world_pos,
        ROUGHNESS, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
",
        };
        return s_grassSeasonalShader;
    }

    private static Shader GetWildflowerSeasonalShader()
    {
        if (s_wildflowerSeasonalShader != null)
            return s_wildflowerSeasonalShader;

        s_wildflowerSeasonalShader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode cull_disabled, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

#include ""res://Shaders/rockies_lighting.gdshaderinc""

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.86;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.06;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform float u_has_backlight = 1.0;
uniform vec3 u_backlight = vec3(0.24, 0.28, 0.14);
uniform float u_fade_start = 38.0;
uniform float u_fade_end = 56.0;

uniform vec2 u_world_origin_xz = vec2(0.0, 0.0);
uniform float u_wildflower_bloom_frac = 1.0;
uniform float u_grass_curing_frac = 0.25;
uniform float u_asl_datum_m = 2400.0;
uniform float u_asl_scale = 1.0;
uniform float u_asl_y_offset_m = 0.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;

varying vec3 v_world_pos;

void vertex() {
    vec3 inst_world = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    float has_inst = COLOR.a < 0.5 ? 1.0 : 0.0;
    float inst_dry = has_inst > 0.5 ? COLOR.r : 0.5;
    float inst_shade = has_inst > 0.5 ? COLOR.b : 0.0;

    float snow_depth_m = 0.0;
    if (u_snow_lut_enabled > 0.5) {
        float raw_asl = u_asl_datum_m + (inst_world.y - u_asl_y_offset_m) * u_asl_scale;
        float elev_asl = (u_asl_scale > 1.5) ? clamp(raw_asl, u_asl_datum_m, u_asl_datum_m + 1400.0) : raw_asl;
        float band_t = clamp((elev_asl - u_snow_lut_min_elev_m) / max(u_snow_lut_max_elev_m - u_snow_lut_min_elev_m, 1.0), 0.0, 1.0);
        float v_band = (0.5 + band_t * 7.0) / 8.0;
        float swe_flat = textureLod(u_snow_lut_tex, vec2(0.5 / 6.0, v_band), 0.0).r;
        float swe_south = textureLod(u_snow_lut_tex, vec2(1.5 / 6.0, v_band), 0.0).r;
        float swe_north = textureLod(u_snow_lut_tex, vec2(2.5 / 6.0, v_band), 0.0).r;
        float swe_shade = textureLod(u_snow_lut_tex, vec2(5.5 / 6.0, v_band), 0.0).r;
        float swe_open = mix(swe_flat, mix(swe_north, swe_south, clamp(inst_dry, 0.0, 1.0)), 0.60);
        float local_swe = mix(swe_open, swe_shade, inst_shade * 0.65);
        const float snow_density = 310.0;
        snow_depth_m = local_swe * (1000.0 / snow_density);
    } else {
        snow_depth_m = smoothstep(0.08, 0.85, u_prop_snow_cover) * 0.28;
    }

    float cam_dist = length(inst_world - CAMERA_POSITION_WORLD);
    float fade_scale = cam_dist > u_fade_start ? (1.0 - smoothstep(u_fade_start, u_fade_end, cam_dist)) : 1.0;
    if (snow_depth_m > 0.035 || u_wildflower_bloom_frac <= 0.02 || fade_scale <= 0.005) {
        VERTEX = vec3(0.0);
    } else {
        float bloom_scale = mix(0.28, 1.0, clamp(u_wildflower_bloom_frac, 0.0, 1.0));
        VERTEX *= vec3(mix(0.45, 1.0, u_wildflower_bloom_frac) * fade_scale, bloom_scale * fade_scale, mix(0.45, 1.0, u_wildflower_bloom_frac) * fade_scale);
    }
}

void fragment() {
    vec2 uv = UV * u_uv_scale + u_uv_offset;
    vec4 alb = texture(u_albedo_tex, uv);
    vec3 base_col = alb.rgb * u_albedo_color.rgb;
    float lum = dot(base_col, vec3(0.299, 0.587, 0.114));
    float is_petal = smoothstep(0.22, 0.28, UV.x);
    vec3 dry_stem = vec3(lum * 1.28, lum * 0.96, lum * 0.46);
    vec3 dry_petal = vec3(lum * 0.92, lum * 0.72, lum * 0.40);
    float fade_t = 1.0 - smoothstep(0.15, 0.75, u_wildflower_bloom_frac);
    vec3 col = mix(base_col, mix(dry_stem, dry_petal, is_petal), max(fade_t, u_grass_curing_frac * 0.75));
    ALBEDO = col;

    float rgh = u_roughness;
    if (u_has_roughness > 0.5) {
        rgh *= dot(texture(u_roughness_tex, uv), u_roughness_mask);
    }
    ROUGHNESS = clamp(rgh, 0.04, 1.0);
    METALLIC = u_metallic;
    SPECULAR = u_specular;
    if (u_has_normal > 0.5) {
        NORMAL_MAP = texture(u_normal_tex, uv).rgb;
        NORMAL_MAP_DEPTH = u_normal_scale;
    }
    if (u_has_ao > 0.5) {
        AO = dot(texture(u_ao_tex, uv), u_ao_mask);
        AO_LIGHT_AFFECT = u_ao_light_affect;
    }
    if (u_has_backlight > 0.5) {
        BACKLIGHT = u_backlight * mix(0.25, 1.0, clamp(u_wildflower_bloom_frac, 0.0, 1.0));
    }
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_world_pos,
        ROUGHNESS, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
",
        };
        return s_wildflowerSeasonalShader;
    }

    private static Shader s_opaqueFoliageFadeShader;

    private static Shader GetOpaqueFoliageFadeShader()
    {
        if (s_opaqueFoliageFadeShader != null)
            return s_opaqueFoliageFadeShader;

        // Opaque 3D grass tufts & wildflowers have no alpha cutout: shrinking toward root in vertex()
        // avoids fragment discard so Godot 4 Forward+ keeps position-only Depth Pre-Pass & Early-Z.
        s_opaqueFoliageFadeShader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode cull_disabled, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

#include ""res://Shaders/rockies_lighting.gdshaderinc""

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.88;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.08;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform float u_has_backlight = 0.0;
uniform vec3 u_backlight = vec3(0.0);
uniform float u_fade_start = 38.0;
uniform float u_fade_end = 56.0;

varying vec3 v_world_pos;

void vertex() {
    vec3 inst_world = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    float cam_dist = length(inst_world - CAMERA_POSITION_WORLD);
    if (cam_dist > u_fade_start) {
        float fade_scale = 1.0 - smoothstep(u_fade_start, u_fade_end, cam_dist);
        VERTEX *= fade_scale;
    }
}

void fragment() {
    vec2 uv = UV * u_uv_scale + u_uv_offset;
    vec4 alb = texture(u_albedo_tex, uv);
    ALBEDO = alb.rgb * u_albedo_color.rgb;
    float rgh = u_roughness;
    if (u_has_roughness > 0.5) {
        rgh *= dot(texture(u_roughness_tex, uv), u_roughness_mask);
    }
    ROUGHNESS = clamp(rgh, 0.04, 1.0);
    METALLIC = u_metallic;
    SPECULAR = u_specular;
    if (u_has_normal > 0.5) {
        NORMAL_MAP = texture(u_normal_tex, uv).rgb;
        NORMAL_MAP_DEPTH = u_normal_scale;
    }
    if (u_has_ao > 0.5) {
        AO = dot(texture(u_ao_tex, uv), u_ao_mask);
        AO_LIGHT_AFFECT = u_ao_light_affect;
    }
    if (u_has_backlight > 0.5) {
        BACKLIGHT = u_backlight;
    }
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_world_pos,
        ROUGHNESS, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
",
        };
        return s_opaqueFoliageFadeShader;
    }

    private static Shader GetFoliageFadeShader()
    {
        if (s_foliageFadeShader != null)
            return s_foliageFadeShader;

        s_foliageFadeShader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode cull_disabled, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;

#include ""res://Shaders/rockies_lighting.gdshaderinc""
#include ""res://Shaders/conifer_fit.gdshaderinc""

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color : source_color = vec4(1.0);
uniform vec2 u_uv_scale = vec2(1.0, 1.0);
uniform vec2 u_uv_offset = vec2(0.0, 0.0);
uniform float u_has_normal = 0.0;
uniform float u_normal_scale = 1.0;
uniform float u_has_roughness = 0.0;
uniform vec4 u_roughness_mask = vec4(0.0, 1.0, 0.0, 0.0);
uniform float u_roughness = 0.88;
uniform float u_metallic = 0.0;
uniform float u_specular = 0.08;
uniform float u_has_ao = 0.0;
uniform vec4 u_ao_mask = vec4(1.0, 0.0, 0.0, 0.0);
uniform float u_ao_light_affect = 0.0;
uniform float u_alpha_scissor = 0.42;
uniform float u_has_backlight = 0.0;
uniform vec3 u_backlight = vec3(0.0);
uniform float u_fade_start = 38.0;
uniform float u_fade_end = 56.0;
uniform float u_is_seasonal_herb = 0.0;
uniform float u_grass_curing_frac = 0.25;
uniform float u_asl_datum_m = 2400.0;
uniform float u_asl_scale = 1.0;
uniform float u_asl_y_offset_m = 0.0;
uniform sampler2D u_snow_lut_tex : filter_linear, repeat_disable;
uniform float u_snow_lut_min_elev_m = 2400.0;
uniform float u_snow_lut_max_elev_m = 4500.0;
uniform float u_snow_lut_enabled = 0.0;
uniform float u_prop_snow_cover = 0.0;
uniform float u_prop_snow_melt = 0.5;

varying float v_cam_dist;
varying vec3 v_world_pos;

float bayer4x4(ivec2 pos) {
    int x = pos.x & 3;
    int y = pos.y & 3;
    int idx = x + y * 4;
    if (idx == 0) return 0.5 / 16.0;
    if (idx == 1) return 8.5 / 16.0;
    if (idx == 2) return 2.5 / 16.0;
    if (idx == 3) return 10.5 / 16.0;
    if (idx == 4) return 12.5 / 16.0;
    if (idx == 5) return 4.5 / 16.0;
    if (idx == 6) return 14.5 / 16.0;
    if (idx == 7) return 6.5 / 16.0;
    if (idx == 8) return 3.5 / 16.0;
    if (idx == 9) return 11.5 / 16.0;
    if (idx == 10) return 1.5 / 16.0;
    if (idx == 11) return 9.5 / 16.0;
    if (idx == 12) return 15.5 / 16.0;
    if (idx == 13) return 7.5 / 16.0;
    if (idx == 14) return 13.5 / 16.0;
    return 5.5 / 16.0;
}

void vertex() {
    if (u_conifer_fit) {
        fit_tree_radius(COLOR.a, 0.90, 3.561, VERTEX, NORMAL, TANGENT, BINORMAL);
    }
    vec3 inst_world = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_cam_dist = length(inst_world - CAMERA_POSITION_WORLD);
    if (v_cam_dist > u_fade_end + 0.5) {
        VERTEX = vec3(0.0);
    } else if (u_is_seasonal_herb > 0.5) {
        float snow_depth_m = 0.0;
        if (u_snow_lut_enabled > 0.5) {
            float raw_asl = u_asl_datum_m + (inst_world.y - u_asl_y_offset_m) * u_asl_scale;
            float elev_asl = (u_asl_scale > 1.5) ? clamp(raw_asl, u_asl_datum_m, u_asl_datum_m + 1400.0) : raw_asl;
            float band_t = clamp((elev_asl - u_snow_lut_min_elev_m) / max(u_snow_lut_max_elev_m - u_snow_lut_min_elev_m, 1.0), 0.0, 1.0);
            float v_band = (0.5 + band_t * 7.0) / 8.0;
            float swe_flat = textureLod(u_snow_lut_tex, vec2(0.5 / 6.0, v_band), 0.0).r;
            const float snow_density = 310.0;
            snow_depth_m = swe_flat * (1000.0 / snow_density);
        } else {
            snow_depth_m = smoothstep(0.08, 0.85, u_prop_snow_cover) * 0.28;
        }
        float bury = smoothstep(0.035, 0.12, snow_depth_m);
        if (bury >= 0.99) {
            VERTEX = vec3(0.0);
        } else if (bury > 0.001) {
            VERTEX.y *= (1.0 - bury * 0.72);
        }
    }
}

void fragment() {
    if (v_cam_dist > u_fade_start) {
        float fade_vis = 1.0 - smoothstep(u_fade_start, u_fade_end, v_cam_dist);
        if (fade_vis <= bayer4x4(ivec2(FRAGCOORD.xy))) {
            discard;
        }
    }

    vec2 uv = UV * u_uv_scale + u_uv_offset;
    vec4 alb = texture(u_albedo_tex, uv);
    float alpha = alb.a * u_albedo_color.a;
    if (u_alpha_scissor >= 0.0 && alpha < u_alpha_scissor) {
        discard;
    }

    vec3 final_alb = alb.rgb * u_albedo_color.rgb;
    if (u_is_seasonal_herb > 0.5) {
        float hl = dot(final_alb, vec3(0.299, 0.587, 0.114));
        vec3 dry_herb = vec3(hl * 1.24, hl * 0.86, hl * 0.40);
        final_alb = mix(final_alb, dry_herb, smoothstep(0.22, 0.90, u_grass_curing_frac) * 0.78);
    }
    ALBEDO = final_alb;
    float rgh = u_roughness;
    if (u_has_roughness > 0.5) {
        rgh *= dot(texture(u_roughness_tex, uv), u_roughness_mask);
    }
    ROUGHNESS = clamp(rgh, 0.04, 1.0);
    METALLIC = u_metallic;
    SPECULAR = u_specular;
    if (u_has_normal > 0.5) {
        NORMAL_MAP = texture(u_normal_tex, uv).rgb;
        NORMAL_MAP_DEPTH = u_normal_scale;
    }
    if (u_has_ao > 0.5) {
        AO = dot(texture(u_ao_tex, uv), u_ao_mask);
        AO_LIGHT_AFFECT = u_ao_light_affect;
    }
    if (u_has_backlight > 0.5) {
        BACKLIGHT = u_backlight;
    }
}

void light() {
    eval_rockies_pbr_light(
        NORMAL, VIEW, LIGHT, LIGHT_COLOR, ATTENUATION, LIGHT_IS_DIRECTIONAL, v_world_pos,
        ROUGHNESS, SPECULAR_AMOUNT, BACKLIGHT, DIFFUSE_LIGHT, SPECULAR_LIGHT);
}
",
        };
        return s_foliageFadeShader;
    }

    private static void PopulatePbrMaterialUniforms(
        ShaderMaterial mat,
        StandardMaterial3D sm,
        ImageTexture whiteTex,
        ImageTexture flatNormTex,
        bool includeAlphaScissor)
    {
        mat.SetShaderParameter("u_albedo_tex", sm.AlbedoTexture ?? (Texture2D)whiteTex);
        mat.SetShaderParameter("u_albedo_color", sm.AlbedoColor);
        mat.SetShaderParameter("u_uv_scale", new Vector2(sm.Uv1Scale.X, sm.Uv1Scale.Y));
        mat.SetShaderParameter("u_uv_offset", new Vector2(sm.Uv1Offset.X, sm.Uv1Offset.Y));

        bool hasNorm = sm.NormalEnabled && sm.NormalTexture != null;
        mat.SetShaderParameter("u_normal_tex", hasNorm ? sm.NormalTexture : (Texture2D)flatNormTex);
        mat.SetShaderParameter("u_has_normal", hasNorm ? 1.0f : 0.0f);
        mat.SetShaderParameter("u_normal_scale", sm.NormalScale);

        Texture2D rghTex = sm.RoughnessTexture ?? sm.OrmTexture;
        bool hasRgh = rghTex != null;
        Vector4 rghMask = sm.RoughnessTexture != null
            ? TextureChannelMask(sm.RoughnessTextureChannel)
            : new Vector4(0f, 1f, 0f, 0f);
        mat.SetShaderParameter("u_roughness_tex", hasRgh ? rghTex : (Texture2D)whiteTex);
        mat.SetShaderParameter("u_has_roughness", hasRgh ? 1.0f : 0.0f);
        mat.SetShaderParameter("u_roughness_mask", rghMask);
        mat.SetShaderParameter("u_roughness", sm.Roughness);
        mat.SetShaderParameter("u_metallic", sm.Metallic);
        mat.SetShaderParameter("u_specular", sm.MetallicSpecular);

        Texture2D aoTex = sm.AOTexture ?? sm.OrmTexture;
        bool hasAo = (sm.AOEnabled && sm.AOTexture != null) || sm.OrmTexture != null;
        Vector4 aoMask = sm.AOTexture != null
            ? TextureChannelMask(sm.AOTextureChannel)
            : new Vector4(1f, 0f, 0f, 0f);
        mat.SetShaderParameter("u_ao_tex", hasAo ? aoTex : (Texture2D)whiteTex);
        mat.SetShaderParameter("u_has_ao", hasAo ? 1.0f : 0.0f);
        mat.SetShaderParameter("u_ao_mask", aoMask);
        mat.SetShaderParameter("u_ao_light_affect", sm.AOLightAffect);

        if (includeAlphaScissor)
            mat.SetShaderParameter("u_alpha_scissor", sm.AlphaScissorThreshold);
        mat.SetShaderParameter("u_has_backlight", sm.BacklightEnabled ? 1.0f : 0.0f);
        mat.SetShaderParameter("u_backlight", new Vector3(sm.Backlight.R, sm.Backlight.G, sm.Backlight.B));
    }

    private static void InitSnowUniformDefaults(ShaderMaterial mat)
    {
        mat.SetShaderParameter("u_asl_datum_m", s_propAslDatumM);
        mat.SetShaderParameter("u_asl_scale", s_propAslScale);
        mat.SetShaderParameter("u_asl_y_offset_m", s_propAslYOffsetM);
        mat.SetShaderParameter("u_snow_lut_tex", GetSolidTex1x1(ref s_blackTex1x1, Colors.Black));
        mat.SetShaderParameter("u_snow_lut_min_elev_m", 2400.0f);
        mat.SetShaderParameter("u_snow_lut_max_elev_m", 4500.0f);
        mat.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        mat.SetShaderParameter("u_prop_snow_cover", 0.0f);
        mat.SetShaderParameter("u_prop_snow_melt", 0.5f);
    }

    private static void ApplySeasonalAspenLeafShader(MeshAsset asset)
    {
        if (asset == null) return;
        ImageTexture whiteTex = GetSolidTex1x1(ref s_whiteTex1x1, Colors.White);
        ImageTexture flatNormTex = GetSolidTex1x1(ref s_flatNormalTex1x1, new Color(0.5f, 0.5f, 1.0f));
        Shader shader = GetAspenLeafShader();
        var remapped = new Dictionary<Material, ShaderMaterial>();

        foreach ((Mesh mesh, Transform3D _) in asset.Parts)
        {
            if (mesh == null) continue;
            int surfaceCount = mesh.GetSurfaceCount();
            for (int s = 0; s < surfaceCount; s++)
            {
                Material rawMat = mesh.SurfaceGetMaterial(s);
                if (rawMat is ShaderMaterial existing && existing.Shader == shader)
                {
                    if (!s_aspenLeafMaterials.Contains(existing))
                        s_aspenLeafMaterials.Add(existing);
                    continue;
                }
                if (rawMat is not StandardMaterial3D sm)
                    continue;
                if (sm.Transparency != BaseMaterial3D.TransparencyEnum.AlphaScissor
                    && sm.Transparency != BaseMaterial3D.TransparencyEnum.Alpha)
                    continue;

                if (!remapped.TryGetValue(sm, out ShaderMaterial mat))
                {
                    mat = new ShaderMaterial { Shader = shader };
                    PopulatePbrMaterialUniforms(mat, sm, whiteTex, flatNormTex, includeAlphaScissor: true);
                    remapped[sm] = mat;
                    s_aspenLeafMaterials.Add(mat);
                }
                mesh.SurfaceSetMaterial(s, mat);
            }
        }
    }

    private static void ApplyDeciduousShrubShader(
        MeshAsset[] assets, float fadeStartM, float fadeEndM, HashSet<Material> visited = null)
    {
        if (assets == null) return;
        ImageTexture whiteTex = GetSolidTex1x1(ref s_whiteTex1x1, Colors.White);
        ImageTexture flatNormTex = GetSolidTex1x1(ref s_flatNormalTex1x1, new Color(0.5f, 0.5f, 1.0f));
        Shader shader = GetDeciduousShrubShader();
        var remapped = new Dictionary<Material, ShaderMaterial>();

        foreach (MeshAsset asset in assets)
        {
            if (asset == null) continue;
            foreach ((Mesh mesh, Transform3D _) in asset.Parts)
            {
                if (mesh == null) continue;
                int surfaceCount = mesh.GetSurfaceCount();
                for (int s = 0; s < surfaceCount; s++)
                {
                    Material rawMat = mesh.SurfaceGetMaterial(s);
                    if (rawMat is ShaderMaterial existing && existing.Shader == shader)
                    {
                        if (visited == null || visited.Add(existing))
                        {
                            existing.SetShaderParameter("u_fade_start", fadeStartM);
                            existing.SetShaderParameter("u_fade_end", fadeEndM);
                        }
                        if (!s_deciduousShrubMaterials.Contains(existing))
                            s_deciduousShrubMaterials.Add(existing);
                        continue;
                    }
                    if (rawMat is not StandardMaterial3D sm)
                        continue;

                    if (!remapped.TryGetValue(sm, out ShaderMaterial mat))
                    {
                        mat = new ShaderMaterial { Shader = shader };
                        PopulatePbrMaterialUniforms(mat, sm, whiteTex, flatNormTex, includeAlphaScissor: true);
                        mat.SetShaderParameter("u_fade_start", fadeStartM);
                        mat.SetShaderParameter("u_fade_end", fadeEndM);
                        mat.SetShaderParameter("u_prop_snow_cover", float.IsNaN(s_lastPropSnowCover) ? 0.0f : s_lastPropSnowCover);
                        mat.SetShaderParameter("u_prop_snow_melt", float.IsNaN(s_lastPropSnowMelt) ? 0.5f : s_lastPropSnowMelt);
                        mat.SetShaderParameter("u_asl_datum_m", s_propAslDatumM);
                        mat.SetShaderParameter("u_asl_scale", s_propAslScale);
                        mat.SetShaderParameter("u_asl_y_offset_m", s_propAslYOffsetM);
                        mat.SetShaderParameter("u_snow_lut_tex", GetSolidTex1x1(ref s_blackTex1x1, Colors.Black));
                        mat.SetShaderParameter("u_snow_lut_min_elev_m", 2400.0f);
                        mat.SetShaderParameter("u_snow_lut_max_elev_m", 4500.0f);
                        mat.SetShaderParameter("u_snow_lut_enabled", 0.0f);
                        remapped[sm] = mat;
                        visited?.Add(mat);
                        s_deciduousShrubMaterials.Add(mat);
                    }
                    mesh.SurfaceSetMaterial(s, mat);
                }
            }
        }
    }

    private static void ApplyGrassSeasonalShader(
        MeshAsset[] assets, float fadeStartM, float fadeEndM, HashSet<Material> visited = null)
    {
        if (assets == null) return;
        ApplyOpaqueSeasonalShader(assets, GetGrassSeasonalShader(), s_grassSeasonalMaterials, fadeStartM, fadeEndM, visited);
    }

    private static void ApplyWildflowerSeasonalShader(
        MeshAsset[] assets, float fadeStartM, float fadeEndM, HashSet<Material> visited = null)
    {
        if (assets == null) return;
        ApplyOpaqueSeasonalShader(assets, GetWildflowerSeasonalShader(), s_wildflowerSeasonalMaterials, fadeStartM, fadeEndM, visited);
    }

    private static void ApplyOpaqueSeasonalShader(
        MeshAsset[] assets, Shader shader, List<ShaderMaterial> registry,
        float fadeStartM, float fadeEndM, HashSet<Material> visited = null)
    {
        if (assets == null) return;
        ImageTexture whiteTex = GetSolidTex1x1(ref s_whiteTex1x1, Colors.White);
        ImageTexture flatNormTex = GetSolidTex1x1(ref s_flatNormalTex1x1, new Color(0.5f, 0.5f, 1.0f));
        var remapped = new Dictionary<Material, ShaderMaterial>();

        foreach (MeshAsset asset in assets)
        {
            if (asset == null) continue;
            foreach ((Mesh mesh, Transform3D _) in asset.Parts)
            {
                if (mesh == null) continue;
                int surfaceCount = mesh.GetSurfaceCount();
                for (int s = 0; s < surfaceCount; s++)
                {
                    Material rawMat = mesh.SurfaceGetMaterial(s);
                    if (rawMat is ShaderMaterial existing && existing.Shader == shader)
                    {
                        if (visited == null || visited.Add(existing))
                        {
                            existing.SetShaderParameter("u_fade_start", fadeStartM);
                            existing.SetShaderParameter("u_fade_end", fadeEndM);
                        }
                        if (!registry.Contains(existing))
                            registry.Add(existing);
                        continue;
                    }
                    if (rawMat is not StandardMaterial3D sm)
                        continue;

                    if (!remapped.TryGetValue(sm, out ShaderMaterial mat))
                    {
                        mat = new ShaderMaterial { Shader = shader };
                        PopulatePbrMaterialUniforms(mat, sm, whiteTex, flatNormTex, includeAlphaScissor: false);
                        mat.SetShaderParameter("u_fade_start", fadeStartM);
                        mat.SetShaderParameter("u_fade_end", fadeEndM);
                        InitSnowUniformDefaults(mat);
                        remapped[sm] = mat;
                        visited?.Add(mat);
                        registry.Add(mat);
                    }
                    mesh.SurfaceSetMaterial(s, mat);
                }
            }
        }
    }

    private static void ApplyFoliageDistanceFade(
        MeshAsset[] assets, float fadeStartM, float fadeEndM, HashSet<Material> visited = null, bool isSeasonalHerb = false)
    {
        if (assets == null) return;
        foreach (MeshAsset asset in assets)
            ApplyFoliageDistanceFade(asset, fadeStartM, fadeEndM, visited, isSeasonalHerb);
    }

    private static void ApplyFoliageDistanceFade(
        MeshAsset asset, float fadeStartM, float fadeEndM, HashSet<Material> visited = null, bool isSeasonalHerb = false)
    {
        if (asset == null) return;
        ImageTexture whiteTex = GetSolidTex1x1(ref s_whiteTex1x1, Colors.White);
        ImageTexture flatNormTex = GetSolidTex1x1(ref s_flatNormalTex1x1, new Color(0.5f, 0.5f, 1.0f));
        Shader shader = GetFoliageFadeShader();
        Shader opaqueShader = GetOpaqueFoliageFadeShader();
        var remapped = new Dictionary<Material, ShaderMaterial>();

        foreach ((Mesh mesh, Transform3D _) in asset.Parts)
        {
            if (mesh == null) continue;
            int surfaceCount = mesh.GetSurfaceCount();
            for (int s = 0; s < surfaceCount; s++)
            {
                Material rawMat = mesh.SurfaceGetMaterial(s);
                if (rawMat is ShaderMaterial existingSh && (existingSh.Shader == shader || existingSh.Shader == opaqueShader))
                {
                    if (visited == null || visited.Add(existingSh))
                    {
                        existingSh.SetShaderParameter("u_fade_start", fadeStartM);
                        existingSh.SetShaderParameter("u_fade_end", fadeEndM);
                    }
                    continue;
                }
                if (rawMat is not StandardMaterial3D sm)
                    continue;

                if (!remapped.TryGetValue(sm, out ShaderMaterial mat))
                {
                    bool usesAlpha = sm.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor
                        || sm.Transparency == BaseMaterial3D.TransparencyEnum.Alpha;
                    mat = new ShaderMaterial { Shader = usesAlpha ? shader : opaqueShader };
                    PopulatePbrMaterialUniforms(mat, sm, whiteTex, flatNormTex, includeAlphaScissor: usesAlpha);
                    mat.SetShaderParameter("u_fade_start", fadeStartM);
                    mat.SetShaderParameter("u_fade_end", fadeEndM);
                    if (usesAlpha && isSeasonalHerb)
                    {
                        mat.SetShaderParameter("u_is_seasonal_herb", 1.0f);
                        InitSnowUniformDefaults(mat);
                        s_foliageFadeHerbMaterials.Add(mat);
                    }

                    remapped[sm] = mat;
                    visited?.Add(mat);
                }
                mesh.SurfaceSetMaterial(s, mat);
            }
        }
    }

    // -------------------------------------------------------------------------
    // Live dev-bridge asset, shader & texture hot-swap helpers
    // -------------------------------------------------------------------------

    private Shader _skyCloudShader;
    private Shader _cloudShadowShader;
    private Shader _precipShader;
    private Shader _spindriftShader;
    private ShaderMaterial[] _precipMaterials = Array.Empty<ShaderMaterial>();
    private ShaderMaterial _spindriftMaterial;

    public void RegisterSkyCloudShaders(Shader skyShader, Shader shadowShader)
    {
        _skyCloudShader = skyShader;
        _cloudShadowShader = shadowShader;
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

    public Shader GetShaderByName(string name)
    {
        return (name ?? "").Trim().ToLowerInvariant() switch
        {
            "sky" or "clouds" => _skyCloudShader,
            "cloud_shadow" => _cloudShadowShader,
            "terrain" => TerrainMaterial?.Shader!,
            "snow_deform" => SnowDeformMaterial?.Shader!,
            "snow_clods" => SnowClodsMaterial?.Shader!,
            "dynamic_water" => DynamicWaterShader,
            "water" or "hydrology_water" or "lake" or "hydrology_stream" or "stream" => HydrologyWaterMaterial?.Shader!,
            "wet_river_rock" => WetRiverRockMaterial?.Shader!,
            "ground_seam" or "ground_seam_back" => s_groundSeamShaderCullBack,
            "ground_seam_double" => s_groundSeamShaderCullDisabled,
            "foliage_fade" => s_foliageFadeShader,
            "conifer_near" => (NearConiferImpostorMesh?.SurfaceGetMaterial(0) as ShaderMaterial)?.Shader!,
            "conifer_far" => (ConiferImpostorMesh?.SurfaceGetMaterial(0) as ShaderMaterial)?.Shader!,
            "aspen_leaf" => s_aspenLeafShader,
            "deciduous_shrub" => s_deciduousShrubShader,
            "grass_seasonal" => s_grassSeasonalShader,
            "wildflower_seasonal" => s_wildflowerSeasonalShader,
            "precipitation_3d" or "precipitation" or "precip" => _precipShader,
            "spindrift_3d" or "spindrift" => _spindriftShader,
            _ => null!,
        };
    }

    public ShaderMaterial GetMaterialByName(string name)
    {
        return (name ?? "").Trim().ToLowerInvariant() switch
        {
            "terrain" => TerrainMaterial,
            "snow_deform" => SnowDeformMaterial,
            "snow_clods" => SnowClodsMaterial,
            "water" or "hydrology_water" or "lake" or "hydrology_stream" or "stream" => HydrologyWaterMaterial,
            "wet_river_rock" => WetRiverRockMaterial,
            "precipitation_3d" or "precipitation" or "precip" => _precipMaterials.Length > 0 ? _precipMaterials[0] : null!,
            "spindrift_3d" or "spindrift" => _spindriftMaterial,
            _ => null!,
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

    public MeshAsset LoadRuntimeAsset(string path, string slot)
    {
        string key = (slot ?? "").Trim().ToLowerInvariant();
        bool isFoliage = key is "grass" or "wildflower" or "shrub" or "fast_shrub" or "understory";
        bool isRock = key is "boulder" or "outcrop" or "scree";
        bool isScree = key == "scree";
        bool isDeadwood = key == "deadwood";
        bool isRoot = key == "root";
        bool isTree = key is "conifer" or "aspen" or "deciduous" or "snag";

        List<(Mesh Mesh, Transform3D ToRoot)> raw = ExtractGltfParts(
            path,
            alphaScissor: isFoliage ? 0.42f : 0.35f,
            forceAlphaScissor: isFoliage,
            generateLods: !isFoliage);
        if (raw.Count == 0)
            return null!;
        if (key is "aspen" or "deciduous")
            StampAspenLeafClusters(raw);

        MeshAsset asset = BakeRebasedAsset(raw);
        var duffSoil = new Color(0.14f, 0.13f, 0.09f);
        var rockSoil = new Color(0.16f, 0.15f, 0.13f);
        if (isRock)
            ApplyGroundSeamBlend(asset, rockSoil, isScree ? 0.50f : 0.38f, isRock: true, isScree: isScree);
        else if (isTree)
        {
            ApplyGroundSeamBlend(asset, duffSoil, 0.38f, rootPlungeM: asset.RootPlungeM);
            BuildRootBarkMaterialFromTree(asset, duffSoil, isAspen: key is "aspen" or "deciduous", darkRootFallback: PineRoots ?? SingleRoot ?? ConiferTree);
            if (key is "aspen" or "deciduous")
                ApplySeasonalAspenLeafShader(asset);
        }
        else if (isDeadwood)
            ApplyGroundSeamBlend(asset, duffSoil, 0.22f, isDeadwood: true);
        else if (isRoot)
            ApplyGroundSeamBlend(asset, duffSoil, 0.22f, isRoot: true);
        else if (isFoliage)
        {
            if (key == "grass")
                ApplyGrassSeasonalShader(new[] { asset }, 38.0f, 56.0f);
            else if (key == "wildflower")
                ApplyWildflowerSeasonalShader(new[] { asset }, 38.0f, 56.0f);
            else if (key == "shrub")
                ApplyDeciduousShrubShader(new[] { asset }, 65.0f, 105.0f);
            else
                ApplyFoliageDistanceFade(asset, key == "fast_shrub" ? 65.0f : 38.0f, key == "fast_shrub" ? 105.0f : 56.0f, isSeasonalHerb: key == "understory");
        }
        return asset;
    }

    public string SwapSlotAssets(string slot, string[] paths, int index)
    {
        string key = (slot ?? "").Trim().ToLowerInvariant();
        if (key == "exposed_root")
        {
            var duffSoil = new Color(0.14f, 0.13f, 0.09f);
            var loadedMeshes = new List<Mesh>(paths.Length);
            foreach (string p in paths)
            {
                Mesh m = LoadGltfMesh(p);
                if (m != null)
                {
                    float plunge = MathF.Max(0.0f, -m.GetAabb().Position.Y);
                    ApplyGroundSeamBlend(m, duffSoil, 0.24f, isRock: false, rootPlungeM: plunge, isRoot: true);
                    loadedMeshes.Add(m);
                }
            }
            if (loadedMeshes.Count == 0)
                throw new InvalidOperationException("No valid meshes loaded for exposed_root.");
            if (index >= 0 && index < ExposedRootVariants.Length)
            {
                ExposedRootVariants[index] = loadedMeshes[0];
                return $"Replaced exposed_root[{index}]";
            }
            ExposedRootVariants = loadedMeshes.ToArray();
            return $"Replaced exposed_root ({loadedMeshes.Count} variants)";
        }

        var loaded = new List<MeshAsset>(paths.Length);
        foreach (string p in paths)
        {
            MeshAsset a = LoadRuntimeAsset(p, key);
            if (a != null) loaded.Add(a);
        }
        if (loaded.Count == 0)
            throw new InvalidOperationException($"No valid meshes loaded for slot '{slot}'.");

        MeshAsset[] ReplaceArr(MeshAsset[] current)
        {
            if (index >= 0 && index < current.Length)
            {
                var copy = (MeshAsset[])current.Clone();
                copy[index] = loaded[0];
                return copy;
            }
            return loaded.ToArray();
        }

        switch (key)
        {
            case "boulder": BoulderVariants = ReplaceArr(BoulderVariants); break;
            case "outcrop": GraniteOutcropVariants = ReplaceArr(GraniteOutcropVariants); break;
            case "scree": ScreeVariants = ReplaceArr(ScreeVariants); break;
            case "grass": GrassTuftVariants = ReplaceArr(GrassTuftVariants); break;
            case "wildflower": WildflowerVariants = ReplaceArr(WildflowerVariants); break;
            case "shrub": ShrubVariants = ReplaceArr(ShrubVariants); break;
            case "fast_shrub": FastShrubVariants = ReplaceArr(FastShrubVariants); break;
            case "understory": UnderstoryVariants = ReplaceArr(UnderstoryVariants); break;
            case "conifer":
                ConiferTreeVariants = ReplaceArr(ConiferTreeVariants);
                ConiferTree = ConiferTreeVariants[0];
                break;
            case "aspen":
            case "deciduous":
                DeciduousTreeVariants = ReplaceArr(DeciduousTreeVariants);
                DeciduousTree = DeciduousTreeVariants[0];
                break;
            case "snag": DeadSnag = loaded[0]; break;
            case "deadwood": DryBranchVariants = ReplaceArr(DryBranchVariants); break;
            case "root": RootVariants = ReplaceArr(RootVariants); break;
            case "stump": StumpVariants = ReplaceArr(StumpVariants); break;
            case "bark": BarkDebrisVariants = ReplaceArr(BarkDebrisVariants); break;
            default:
                throw new InvalidOperationException($"Unknown asset slot '{slot}'.");
        }
        return index >= 0
            ? $"Replaced {key}[{index}] with {paths[0]}"
            : $"Replaced {key} with {loaded.Count} variant(s)";
    }

    public int SetShaderParam(string target, string param, Variant value)
    {
        string key = (target ?? "").Trim().ToLowerInvariant();
        if (key == "terrain")
        {
            TerrainMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key == "snow_deform" && SnowDeformMaterial != null)
        {
            SnowDeformMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key == "snow_clods" && SnowClodsMaterial != null)
        {
            SnowClodsMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key is "water" or "hydrology_water" or "lake" or "hydrology_stream" or "stream")
        {
            HydrologyWaterMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key == "wet_river_rock" && WetRiverRockMaterial != null)
        {
            WetRiverRockMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key is "precipitation_3d" or "precipitation" or "precip")
        {
            int precipUpdated = 0;
            foreach (ShaderMaterial pm in _precipMaterials)
            {
                if (pm != null)
                {
                    pm.SetShaderParameter(param, value);
                    precipUpdated++;
                }
            }
            return precipUpdated;
        }
        if (key is "spindrift_3d" or "spindrift" && _spindriftMaterial != null)
        {
            _spindriftMaterial.SetShaderParameter(param, value);
            return 1;
        }

        int count = 0;
        var visited = new HashSet<Material>();
        void ApplyAsset(MeshAsset asset)
        {
            if (asset == null) return;
            foreach ((Mesh mesh, Transform3D _) in asset.Parts)
            {
                int sc = mesh.GetSurfaceCount();
                for (int s = 0; s < sc; s++)
                {
                    if (mesh.SurfaceGetMaterial(s) is ShaderMaterial sm && visited.Add(sm))
                    {
                        sm.SetShaderParameter(param, value);
                        count++;
                    }
                }
            }
            if (asset.RootBarkMaterial is ShaderMaterial rm && visited.Add(rm))
            {
                rm.SetShaderParameter(param, value);
                count++;
            }
        }

        if (key == "rock")
        {
            foreach (MeshAsset a in BoulderVariants) ApplyAsset(a);
            foreach (MeshAsset a in GraniteOutcropVariants) ApplyAsset(a);
            foreach (MeshAsset a in ScreeVariants) ApplyAsset(a);
            return count;
        }

        foreach (MeshAsset a in GetSlotAssets(key))
            ApplyAsset(a);
        return count;
    }

    public int ApplyMaterialOverrides(
        string slot,
        bool hasAlbedo, Color albedo,
        bool hasRough, float roughness,
        bool hasSpec, float specular,
        bool hasBacklight, Color backlight,
        bool hasAlphaScissor, float alphaScissor,
        Dictionary<string, Variant> shaderParams)
    {
        int count = 0;
        var visited = new HashSet<Material>();
        void TouchMesh(Mesh mesh)
        {
            int sc = mesh.GetSurfaceCount();
            for (int s = 0; s < sc; s++)
            {
                Material mat = mesh.SurfaceGetMaterial(s);
                if (mat == null || !visited.Add(mat)) continue;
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
                else if (mat is ShaderMaterial sh)
                {
                    if (hasAlbedo) sh.SetShaderParameter("u_albedo_color", albedo);
                    if (hasRough) sh.SetShaderParameter("u_roughness", roughness);
                    if (hasSpec) sh.SetShaderParameter("u_specular", specular);
                    if (sh.Shader == s_foliageFadeShader || sh.Shader == s_aspenLeafShader || sh.Shader == s_deciduousShrubShader)
                    {
                        if (hasBacklight)
                        {
                            sh.SetShaderParameter("u_has_backlight", 1.0f);
                            sh.SetShaderParameter("u_backlight", new Vector3(backlight.R, backlight.G, backlight.B));
                        }
                        if (hasAlphaScissor)
                            sh.SetShaderParameter("u_alpha_scissor", alphaScissor);
                    }
                    else if (sh.Shader == s_grassSeasonalShader || sh.Shader == s_wildflowerSeasonalShader)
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
        }

        string key = (slot ?? "").Trim().ToLowerInvariant();
        if (key == "exposed_root")
        {
            foreach (Mesh m in ExposedRootVariants) TouchMesh(m);
            return count;
        }
        if (key == "rock")
        {
            foreach (MeshAsset a in BoulderVariants) foreach ((Mesh m, Transform3D _) in a.Parts) TouchMesh(m);
            foreach (MeshAsset a in GraniteOutcropVariants) foreach ((Mesh m, Transform3D _) in a.Parts) TouchMesh(m);
            foreach (MeshAsset a in ScreeVariants) foreach ((Mesh m, Transform3D _) in a.Parts) TouchMesh(m);
            return count;
        }
        foreach (MeshAsset asset in GetSlotAssets(key))
        {
            foreach ((Mesh m, Transform3D _) in asset.Parts)
                TouchMesh(m);
        }
        return count;
    }

    public string ReloadTerrainLayer(int layer, string albedoPath, string normalPath)
    {
        const int layerSizePx = 2048;
        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(albedoPath))
        {
            string full = ProjectSettings.GlobalizePath(albedoPath);
            var img = new Image();
            Error err = img.Load(full);
            if (err != Error.Ok)
                throw new InvalidOperationException($"Failed to load albedo image '{full}': {err}");
            if (img.GetWidth() != layerSizePx || img.GetHeight() != layerSizePx)
                img.Resize(layerSizePx, layerSizePx, Image.Interpolation.Bilinear);
            if (img.GetFormat() != Image.Format.Rgba8)
                img.Convert(Image.Format.Rgba8);
            img.GenerateMipmaps();
            TerrainAlbedoArray.UpdateLayer(img, layer);
            parts.Add($"albedo[{layer}]");
        }
        if (!string.IsNullOrWhiteSpace(normalPath))
        {
            string full = ProjectSettings.GlobalizePath(normalPath);
            var img = new Image();
            Error err = img.Load(full);
            if (err != Error.Ok)
                throw new InvalidOperationException($"Failed to load normal image '{full}': {err}");
            if (img.GetWidth() != layerSizePx || img.GetHeight() != layerSizePx)
                img.Resize(layerSizePx, layerSizePx, Image.Interpolation.Bilinear);
            if (img.GetFormat() != Image.Format.Rgba8)
                img.Convert(Image.Format.Rgba8);
            img.GenerateMipmaps();
            TerrainNormalArray.UpdateLayer(img, layer);
            parts.Add($"normal[{layer}]");
        }
        return $"Updated terrain {string.Join(" + ", parts)}";
    }
}
