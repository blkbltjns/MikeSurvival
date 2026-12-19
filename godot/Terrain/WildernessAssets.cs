using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Loads and prepares 3D wilderness assets at runtime: Poly Haven and CC-BY-4.0
/// glTF/GLB 3D models, HDRI skies, and the 11-layer PBR terrain ShaderMaterial.
/// </summary>
public sealed partial class WildernessAssets : IDisposable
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
        public Material? RootBarkMaterial;

        // Populated on the main thread after loading the raw or baked surfaces.
        // Cell workers only read these per-source bindings.
        internal Dictionary<TreeSpecies, MeshAsset>? BarkVariants { get; private set; }

        internal MeshAsset ForSpecies(TreeSpecies species)
            => BarkVariants != null && BarkVariants.TryGetValue(species, out MeshAsset? variant) ? variant : this;

        [MemberNotNull(nameof(BarkVariants))]
        internal void BindBark(TreeSpecies species, int surface, Material bark)
        {
            if (species == TreeSpecies.Unspecified || !Enum.IsDefined(species))
                throw new ArgumentOutOfRangeException(nameof(species));
            ArgumentNullException.ThrowIfNull(bark);
            MeshAsset? existing = null;
            MeshAsset baseAsset = BarkVariants != null && BarkVariants.TryGetValue(species, out existing) ? existing : this;
            (Mesh source, Transform3D placement) = baseAsset.Parts[0];
            if ((uint)surface >= (uint)source.GetSurfaceCount())
                throw new ArgumentOutOfRangeException(nameof(surface));
            var mesh = (Mesh)source.Duplicate(false);
            mesh.SurfaceSetMaterial(surface, bark);
            var variant = (MeshAsset)MemberwiseClone();
            variant.BarkVariants = null;
            variant.Parts = new List<(Mesh, Transform3D)>(baseAsset.Parts) { [0] = (mesh, placement) };
            (BarkVariants ??= new())[species] = variant;
            if (existing != null
                && !ReferenceEquals(existing, this)
                && !BarkVariants.ContainsValue(existing)
                && GodotObject.IsInstanceValid(existing.Parts[0].Mesh))
            {
                existing.Parts[0].Mesh.Dispose();
            }
        }

        internal void ShareBarkVariant(TreeSpecies target, TreeSpecies source)
        {
            if (BarkVariants != null && BarkVariants.TryGetValue(source, out MeshAsset? existing))
                BarkVariants[target] = existing;
        }
    }

    public sealed class DisposableMeshAssetHandle : IDisposable
    {
        private readonly WildernessAssets _owner;
        private bool _disposed;

        public MeshAsset Asset { get; }

        internal DisposableMeshAssetHandle(WildernessAssets owner, MeshAsset asset)
        {
            _owner = owner;
            Asset = asset;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _owner.Dispose();
        }
    }

    private readonly record struct WoodScanDescriptor(
        Texture2D? AlbedoTex,
        Texture2D? NormalTex,
        Texture2D? RoughnessTex);

    public const float ConiferCollarSinkM = 0.22f;
    public static readonly float[] ExposedRootLengthsM = new float[] { 2.613f, 2.013f, 2.392f, 2.812f };
    private const float NearFoliageKeepFraction = 0.85f;
    private const float NearFoliageExpandScale = 1.05f;

    private static readonly string[] GroundSurfaceNames =
    {
        "grass", "dirt", "rock", "snow", "gravel", "road", "sand", "mud", "moss", "lichen_rock", "duff",
    };

    private static float SnowDensityKgPerM3Float
        => (float)UnifiedWatershedConstants.SnowDensityKgPerM3.KgPerM3().ToDisplayDouble();

    private Shader _rockSeamShader = null!;
    private Shader _treeBarkSeamShader = null!;
    private Shader _deadwoodSeamShader = null!;
    private Shader _deadwoodSeamDoubleShader = null!;
    private Shader _foliageFadeShader = null!;
    private Shader _aspenLeafShader = null!;
    private Shader _deciduousShrubShader = null!;
    private Shader _grassSeasonalShader = null!;
    private Shader _wildflowerSeasonalShader = null!;

    internal Shader? GrassSeasonalShader => _grassSeasonalShader;
    internal Shader? WildflowerSeasonalShader => _wildflowerSeasonalShader;

    private readonly List<ShaderMaterial> _groundSeamMaterials = new();
    private readonly List<ShaderMaterial> _farRockProxyMaterials = new();
    private readonly List<ShaderMaterial> _aspenLeafMaterials = new();
    private readonly List<ShaderMaterial> _deciduousShrubMaterials = new();
    private readonly List<ShaderMaterial> _grassSeasonalMaterials = new();
    private readonly List<ShaderMaterial> _wildflowerSeasonalMaterials = new();
    private readonly List<ShaderMaterial> _foliageFadeHerbMaterials = new();
    private readonly List<ShaderMaterial> _foliageFadeSnowMaterials = new();
    private readonly List<ShaderMaterial> _deciduousImpostorMaterials = new();
    private readonly List<ShaderMaterial> _treeImpostorMaterials = new();
    private readonly List<ImageTexture> _optionalWoodOverrideTextures = new();
    private readonly List<ImageTexture> _ownedPlaceholderTextures = new();

    private float _lastPropSnowCover = float.NaN;
    private float _lastPropSnowMelt = float.NaN;
    private float _lastSeasonAspenLeaf = float.NaN;
    private float _lastSeasonAspenAutumn = float.NaN;
    private float _lastSeasonAspenSpring = float.NaN;
    private float _lastSeasonShrubLeaf = float.NaN;
    private float _lastSeasonShrubAutumn = float.NaN;
    private float _lastSeasonShrubSpring = float.NaN;
    private float _lastSeasonGrassCure = float.NaN;
    private float _lastSeasonWildflowerBloom = float.NaN;
    private float _propAslDatumM = 2400.0f;
    private Texture2D? _lastSnowLutTex;
    private float _lastSnowLutMinElevM = 2400.0f;
    private float _lastSnowLutMaxElevM = 4500.0f;
    private bool _lastSnowLutEnabled;
    private Vector2 _lastWorldOriginXZ = Vector2.Zero;
    private float _impostorFadeInMeters = 276.0f;
    private float _impostorFadeOutMeters = 1320.0f;

    private ImageTexture? _whiteTex1x1;
    private ImageTexture? _blackTex1x1;
    private ImageTexture? _flatNormalTex1x1;
    private ImageTexture? _blankSurfHydroTex;
    private ImageTexture? _lichenAlbedoTex;
    private ImageTexture? _lichenNormalTex;
    private ImageTexture? _groundDirtTex;
    private ImageTexture? _groundMossTex;
    private ImageTexture? _groundSnowTex;
    private ImageTexture? _groundGravelTex;
    private ImageTexture? _detailRockAlbedoTex;
    private ImageTexture? _detailRockNormalTex;
    private ImageTexture? _detailDirtNormalTex;

    private bool _disposed;

    public ShaderMaterial TerrainMaterial { get; private set; } = null!;
    public ShaderMaterial SnowDeformMaterial { get; private set; } = null!;
    public ShaderMaterial SnowClodsMaterial { get; private set; } = null!;
    public Texture2DArray TerrainAlbedoArray { get; private set; } = null!;
    public Texture2DArray TerrainNormalArray { get; private set; } = null!;
    public ArrayMesh ConiferImpostorMesh { get; private set; } = null!;
    public ArrayMesh DeciduousImpostorMesh { get; private set; } = null!;
    public ArrayMesh NearConiferImpostorMesh { get; private set; } = null!;
    public ArrayMesh NearDeciduousImpostorMesh { get; private set; } = null!;
    public ArrayMesh FarBoulderProxyMesh { get; private set; } = null!;
    public ArrayMesh FarOutcropProxyMesh { get; private set; } = null!;
    public ImageTexture WaterNormalMapA { get; private set; } = null!;
    public ImageTexture WaterNormalMapB { get; private set; } = null!;
    public ImageTexture WaterFoamTexture { get; private set; } = null!;
    public ShaderMaterial HydrologyWaterMaterial { get; private set; } = null!;
    public ShaderMaterial WetRiverRockMaterial { get; private set; } = null!;
    public Mesh[] ExposedRootVariants { get; private set; } = Array.Empty<Mesh>();

    public MeshAsset ConiferTree { get; private set; } = null!;
    public MeshAsset[] ConiferTreeVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] ConiferTreeLod2Variants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset? ConiferSapling { get; private set; }
    public MeshAsset? DeciduousTree { get; private set; }
    public MeshAsset[] DeciduousTreeVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] DeciduousTreeLod2Variants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset DeadSnag { get; private set; } = null!;
    public MeshAsset FallenDeadSnag { get; private set; } = null!;

    public MeshAsset Boulder01 { get; private set; } = null!;
    public MeshAsset DeadTreeTrunk { get; private set; } = null!;
    public MeshAsset TreeStump { get; private set; } = null!;
    public MeshAsset[] StumpVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset? DryBranches { get; private set; }
    public MeshAsset[] DryBranchVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset PineRoots { get; private set; } = null!;
    public MeshAsset SingleRoot { get; private set; } = null!;
    public MeshAsset[] RootVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] Stone01Variants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] BoulderVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] GraniteOutcropVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] ScreeVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] FastShrubVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] ShrubVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] RiparianShrubVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] NettleVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] UnderstoryVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] GrassTuftVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] WildflowerVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] BarkDebrisVariants { get; private set; } = Array.Empty<MeshAsset>();
    public ImageTexture ClearSkyHdri { get; private set; } = null!;

    public bool DisablePlayAssets { get; set; }
    public double LastLoadMs { get; private set; }
    public bool LoadedFromPlayAssets { get; private set; }

    public static WildernessAssets LoadAll(bool disablePlayAssets = false)
    {
        var assets = new WildernessAssets { DisablePlayAssets = disablePlayAssets };
        assets.LoadAllInstance();
        return assets;
    }

    public static WildernessAssets LoadSnowBenchOnly()
    {
        var assets = new WildernessAssets();
        assets.LoadSnowBenchOnlyInstance();
        return assets;
    }

    public static DisposableMeshAssetHandle LoadFallenSnagForVerification()
    {
        var owner = new WildernessAssets();
        try
        {
            owner.DeadSnag = owner.LoadStandingSnag();
            owner.FallenDeadSnag = BuildFallenDeadSnag(owner.DeadSnag);
            return new DisposableMeshAssetHandle(owner, owner.FallenDeadSnag);
        }
        catch
        {
            owner.Dispose();
            throw;
        }
    }

    public void RegisterSnowDeformMaterial(ShaderMaterial mat)
    {
        SnowDeformMaterial = mat;
        if (TerrainMaterial != null && GodotObject.IsInstanceValid(TerrainMaterial))
        {
            mat.SetShaderParameter("albedo_arr", TerrainMaterial.GetShaderParameter("albedo_arr"));
            mat.SetShaderParameter("normal_arr", TerrainMaterial.GetShaderParameter("normal_arr"));
        }
        mat.SetShaderParameter("u_asl_datum_m", _propAslDatumM);
    }

    public void ClearSnowDeformMaterialIfMatch(ShaderMaterial? mat)
    {
        if (mat != null && ReferenceEquals(SnowDeformMaterial, mat))
            SnowDeformMaterial = null!;
    }

    public void RegisterSnowClodsMaterial(ShaderMaterial mat)
    {
        SnowClodsMaterial = mat;
        if (TerrainMaterial != null && GodotObject.IsInstanceValid(TerrainMaterial))
        {
            mat.SetShaderParameter("albedo_arr", TerrainMaterial.GetShaderParameter("albedo_arr"));
            mat.SetShaderParameter("normal_arr", TerrainMaterial.GetShaderParameter("normal_arr"));
        }
        mat.SetShaderParameter("u_asl_datum_m", _propAslDatumM);
        mat.SetShaderParameter("u_world_origin_xz", _lastWorldOriginXZ);
    }

    public void ResetGlobalShaderUniforms()
    {
        if (TerrainMaterial != null && GodotObject.IsInstanceValid(TerrainMaterial))
        {
            TerrainMaterial.SetShaderParameter("u_snow_track_tex", default(Variant));
            TerrainMaterial.SetShaderParameter("u_snow_track_far_tex", default(Variant));
            TerrainMaterial.SetShaderParameter("u_snow_track_enabled", 0.0f);
            TerrainMaterial.SetShaderParameter("u_clod_shadow_tex", default(Variant));
            TerrainMaterial.SetShaderParameter("u_clod_shadow_enabled", 0.0f);
            TerrainMaterial.SetShaderParameter("u_surf_hydro_tex", default(Variant));
            TerrainMaterial.SetShaderParameter("u_surf_hydro_origin_span", new Vector4(0f, 0f, 1.0f / 512.0f, 0.0f));
            TerrainMaterial.SetShaderParameter("u_dyn_surface_tex", default(Variant));
            TerrainMaterial.SetShaderParameter("u_snow_lut_tex", default(Variant));
            TerrainMaterial.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        }

        if (SnowDeformMaterial != null && GodotObject.IsInstanceValid(SnowDeformMaterial))
        {
            SnowDeformMaterial.SetShaderParameter("u_clod_shadow_tex", default(Variant));
            SnowDeformMaterial.SetShaderParameter("u_clod_shadow_enabled", 0.0f);
        }

        if (HydrologyWaterMaterial != null && GodotObject.IsInstanceValid(HydrologyWaterMaterial))
        {
            HydrologyWaterMaterial.SetShaderParameter("u_dyn_mask_tex", default(Variant));
            HydrologyWaterMaterial.SetShaderParameter("u_surface_ice_tex", default(Variant));
            HydrologyWaterMaterial.SetShaderParameter("u_surface_ice_enabled", 0.0f);
            HydrologyWaterMaterial.SetShaderParameter("u_snow_lut_tex", default(Variant));
            HydrologyWaterMaterial.SetShaderParameter("u_snow_lut_enabled", 0.0f);
        }

        Vector4 disabledHydroOriginSpan = new Vector4(0f, 0f, 1.0f / 512.0f, 0.0f);
        ForEachValid(_groundSeamMaterials, sm =>
        {
            if (IsRockSeamMaterial(sm))
            {
                sm.SetShaderParameter("u_surf_hydro_tex", default(Variant));
                sm.SetShaderParameter("u_surf_hydro_origin_span", disabledHydroOriginSpan);
            }
        });
        if (WetRiverRockMaterial != null && GodotObject.IsInstanceValid(WetRiverRockMaterial))
        {
            WetRiverRockMaterial.SetShaderParameter("u_surf_hydro_tex", default(Variant));
            WetRiverRockMaterial.SetShaderParameter("u_surf_hydro_origin_span", disabledHydroOriginSpan);
        }

        ClearPropSnowLut();
    }

    private void ResetRegistriesAndCaches()
    {
        _groundSeamMaterials.Clear();
        _farRockProxyMaterials.Clear();
        _aspenLeafMaterials.Clear();
        _deciduousShrubMaterials.Clear();
        _grassSeasonalMaterials.Clear();
        _wildflowerSeasonalMaterials.Clear();
        _foliageFadeHerbMaterials.Clear();
        _foliageFadeSnowMaterials.Clear();
        _deciduousImpostorMaterials.Clear();
        _treeImpostorMaterials.Clear();
        _lastPropSnowCover = float.NaN;
        _lastPropSnowMelt = float.NaN;
        _lastSeasonAspenLeaf = float.NaN;
        _lastSeasonAspenAutumn = float.NaN;
        _lastSeasonAspenSpring = float.NaN;
        _lastSeasonShrubLeaf = float.NaN;
        _lastSeasonShrubAutumn = float.NaN;
        _lastSeasonShrubSpring = float.NaN;
        _lastSeasonGrassCure = float.NaN;
        _lastSeasonWildflowerBloom = float.NaN;
        _lastSnowLutTex = null;
        _lastSnowLutMinElevM = 2400.0f;
        _lastSnowLutMaxElevM = 4500.0f;
        _lastSnowLutEnabled = false;
        _lastWorldOriginXZ = Vector2.Zero;
    }

    private void LoadAllInstance()
    {
        var sw = Stopwatch.StartNew();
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

        LoadAllRawInstance();
        EnsureFarImpostorUniforms();
        EnsureFarRockProxies();
        sw.Stop();
        LastLoadMs = sw.Elapsed.TotalMilliseconds;
        LoadedFromPlayAssets = false;
        GD.Print($"[WildernessAssets] LoadAll (raw) in {LastLoadMs:F0} ms");
    }

    private void LoadAllRawInstance()
    {
        ResetRegistriesAndCaches();
        LoadGroundAndWaterTextures();
        BuildImpostors();
        LoadTreesAndSnags(out MeshAsset[] rawConifers, out MeshAsset[] rawDeciduous);
        LoadRocksAndOutcrops(out MeshAsset rockMoss01, out MeshAsset screeRock, out MeshAsset? rock09);
        LoadUnderstoryAndGroundCover();
        ApplyMaterialsAndFades(rawConifers, rawDeciduous, rockMoss01, screeRock, rock09);
        EnsureFarRockProxies();
    }

    private void LoadGroundAndWaterTextures()
    {
        TerrainMaterial = BuildTerrainMaterial();
        ClearSkyHdri = LoadHdriTexture("res://assets/hdri/clear_sky.hdr");
        BuildWaterProceduralMaps();
        HydrologyWaterMaterial = BuildHydrologyWaterMaterial();
    }

    private void BuildImpostors()
    {
        ImageTexture coniferProj = LoadTreeImpostorTexture("res://assets/models/impostors/conifer_projection.png");
        ImageTexture coniferGeom = LoadTreeImpostorTexture("res://assets/models/impostors/conifer_geometry.png");
        ImageTexture coniferShadow = LoadTreeImpostorTexture("res://assets/models/impostors/conifer_shadow.png");
        ImageTexture aspenProj = LoadTreeImpostorTexture("res://assets/models/impostors/aspen_projection.png");
        ImageTexture aspenGeom = LoadTreeImpostorTexture("res://assets/models/impostors/aspen_geometry.png");

        ConiferImpostorMesh = BuildTreeImpostorMesh(coniferProj, isFarRing: true, coniferGeom);
        NearConiferImpostorMesh = BuildTreeImpostorMesh(coniferProj, isFarRing: false, coniferGeom, coniferShadow);
        DeciduousImpostorMesh = BuildTreeImpostorMesh(aspenProj, isFarRing: true, aspenGeom, isDeciduous: true);
        NearDeciduousImpostorMesh = BuildTreeImpostorMesh(aspenProj, isFarRing: false, aspenGeom, isDeciduous: true);
    }

    private void LoadTreesAndSnags(out MeshAsset[] rawConifers, out MeshAsset[] rawDeciduous)
    {
        MeshAsset conifer0 = LoadTreeAsset("res://assets/models/colorado_conifer/conifer_0.glb", normalizeConiferStem: true)
            ?? throw new System.IO.FileNotFoundException("Missing required conifer asset: res://assets/models/colorado_conifer/conifer_0.glb");
        MeshAsset conifer1 = LoadTreeAsset("res://assets/models/colorado_conifer/conifer_1.glb", normalizeConiferStem: true)
            ?? throw new System.IO.FileNotFoundException("Missing required conifer asset: res://assets/models/colorado_conifer/conifer_1.glb");
        MeshAsset conifer2 = LoadTreeAsset("res://assets/models/colorado_conifer/conifer_2.glb", normalizeConiferStem: true)
            ?? throw new System.IO.FileNotFoundException("Missing required conifer asset: res://assets/models/colorado_conifer/conifer_2.glb");
        rawConifers = new[] { conifer0, conifer1, conifer2 };

        ConiferSapling = LoadTreeAsset("res://assets/models/ph_fir_sapling/fir_sapling.glb");

        MeshAsset? aspen0 = LoadTreeAsset("res://assets/models/colorado_aspen/aspen_0.glb");
        rawDeciduous = BuildTreeVariants(aspen0, "res://assets/models/colorado_aspen/aspen_1.glb");

        DeadSnag = LoadStandingSnag();
        FallenDeadSnag = BuildFallenDeadSnag(DeadSnag);
    }

    private void LoadRocksAndOutcrops(out MeshAsset rockMoss01, out MeshAsset screeRock, out MeshAsset? rock09)
    {
        Boulder01 = LoadGltfAsset("res://assets/models/boulder_01/boulder_01.gltf");
        rockMoss01 = LoadGltfAsset("res://assets/models/rock_moss_set_01/rock_moss_set_01.gltf", largestOnly: true);
        DeadTreeTrunk = LoadGltfAsset("res://assets/models/dead_tree_trunk/dead_tree_trunk.gltf");
        TreeStump = LoadGltfAsset("res://assets/models/tree_stump_01/tree_stump_01.gltf");
        MeshAsset? stump02 = TryLoadFirstExistingGltfAsset(
            "res://assets/models/tree_stump_02/tree_stump_02_1k.gltf",
            "res://assets/models/tree_stump_02/tree_stump_02.gltf");
        StumpVariants = stump02 != null ? new[] { TreeStump, stump02 } : new[] { TreeStump };

        DryBranchVariants = LoadGltfVariants("res://assets/models/dry_branches_medium_01/dry_branches_medium_01.gltf");
        DryBranches = DryBranchVariants.Length > 0 ? DryBranchVariants[0] : null;

        PineRoots = LoadGltfAsset("res://assets/models/pine_roots/pine_roots.gltf");
        SingleRoot = LoadGltfAsset("res://assets/models/single_root/single_root_1k.gltf");
        RootVariants = new[] { PineRoots, SingleRoot };

        screeRock = LoadGltfAsset("res://assets/models/rock_07/rock_07.gltf");
        rock09 = TryLoadOptionalGltfAsset("res://assets/models/rock_09/rock_09_1k.gltf");
        Stone01Variants = System.IO.File.Exists(ProjectSettings.GlobalizePath("res://assets/models/stone_01/stone_01_1k.gltf"))
            ? LoadGltfVariants("res://assets/models/stone_01/stone_01_1k.gltf")
            : Array.Empty<MeshAsset>();

        BoulderVariants = new[] { Boulder01, rockMoss01 };

        var screeList = new List<MeshAsset> { screeRock };
        screeList.AddRange(Stone01Variants);
        if (rock09 != null)
            screeList.Add(rock09);
        ScreeVariants = screeList.ToArray();

        // Load outcrop envelopes without hardware LOD generation; FitOutcropScan clones independent scan parts.
        MeshAsset outcrop0Env = LoadGltfAsset("res://assets/models/granite_outcrops/outcrop_0.glb", generateLods: false);
        MeshAsset outcrop1Env = LoadGltfAsset("res://assets/models/granite_outcrops/outcrop_1.glb", generateLods: false);
        GraniteOutcropVariants = new[]
        {
            FitOutcropScan(rockMoss01, outcrop0Env),
            FitOutcropScan(Boulder01, outcrop1Env),
        };
        DisposeMeshAssetImmediate(outcrop0Env);
        DisposeMeshAssetImmediate(outcrop1Env);
    }

    private void LoadUnderstoryAndGroundCover()
    {
        FastShrubVariants = LoadFoliageVariants(
            "res://assets/models/wild_rooibos_bush/wild_rooibos_bush_1k.gltf",
            alphaScissor: 0.42f,
            forceAlphaScissor: true,
            excludeNameSubstr: "wild_rooibos_bush_a");
        RiparianShrubVariants = LoadFoliageVariants(
            "res://assets/models/shrub_02/shrub_02.gltf",
            alphaScissor: 0.42f,
            forceAlphaScissor: true);

        var shrubList = new List<MeshAsset>(FastShrubVariants.Length + RiparianShrubVariants.Length);
        shrubList.AddRange(FastShrubVariants);
        shrubList.AddRange(RiparianShrubVariants);
        ShrubVariants = shrubList.ToArray();

        UnderstoryVariants = LoadFoliageVariants(
            "res://assets/models/shrub_sorrel_01/shrub_sorrel_01_1k.gltf",
            alphaScissor: 0.42f,
            forceAlphaScissor: true);
        NettleVariants = UnderstoryVariants;
        BarkDebrisVariants = LoadFlatGltfVariants("res://assets/models/bark_debris_01/bark_debris_01.gltf");
        GrassTuftVariants = LoadGrassTuftVariants();
        WildflowerVariants = LoadWildflowerVariants();
    }

    private void ApplyMaterialsAndFades(
        MeshAsset[] rawConifers,
        MeshAsset[] rawDeciduous,
        MeshAsset rockMoss01,
        MeshAsset screeRock,
        MeshAsset? rock09)
    {
        var harmonizedMats = new HashSet<Material>();
        var deadwoodTint = new Color(0.86f, 0.82f, 0.76f);
        foreach (MeshAsset branch in DryBranchVariants)
        {
            TintMeshAsset(branch, deadwoodTint, harmonizedMats);
            ClampMatteAsset(branch, minRoughness: 0.94f, maxSpecular: 0.06f, clearRoughnessMap: false);
        }

        HarmonizeFoliageMaterials(GrassTuftVariants, new Color(0.92f, 0.94f, 0.86f), 0.68f, 0.38f, harmonizedMats, enableBacklight: true);
        HarmonizeFoliageMaterials(WildflowerVariants, new Color(0.96f, 0.96f, 0.94f), 0.64f, 0.40f, harmonizedMats, enableBacklight: true);
        HarmonizeFoliageMaterials(UnderstoryVariants, new Color(0.58f, 0.66f, 0.46f), 0.52f, 0.42f, harmonizedMats, enableBacklight: true);
        HarmonizeFoliageMaterials(FastShrubVariants, new Color(0.75f, 0.78f, 0.64f), 0.54f, 0.42f, harmonizedMats, enableBacklight: true);
        HarmonizeFoliageMaterials(RiparianShrubVariants, new Color(0.68f, 0.74f, 0.56f), 0.50f, 0.44f, harmonizedMats, enableBacklight: true);

        var foliageFadeMats = new HashSet<Material>();
        ApplyGrassSeasonalShader(GrassTuftVariants, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters, foliageFadeMats);
        ApplyWildflowerSeasonalShader(WildflowerVariants, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters, foliageFadeMats);
        ApplyFoliageDistanceFade(UnderstoryVariants, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters, foliageFadeMats, isSeasonalHerb: true);
        ApplyFoliageDistanceFade(FastShrubVariants, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters, foliageFadeMats, isShrub: true);
        ApplyDeciduousShrubShader(RiparianShrubVariants, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters, foliageFadeMats);

        foreach (MeshAsset bark in BarkDebrisVariants)
        {
            ClampMatteAsset(bark, minRoughness: 0.96f, maxSpecular: 0.04f, clearRoughnessMap: true);
            ApplyGroundSeamBlend(bark, 0.12f, domainOverride: SeamShaderDomain.Deadwood);
        }
        foreach (MeshAsset root in RootVariants)
            ApplyGroundSeamBlend(root, 0.22f, isRoot: true);

        ImageTexture pineColor = LoadPineMap("diff");
        ImageTexture pineNormal = LoadPineMap("nor_gl");
        ImageTexture pineOrm = LoadPineMap("arm");
        ImageTexture pineDisp = LoadPineDispMap();
        foreach (MeshAsset tree in rawConifers)
            ConfigureConiferBarkAsset(tree, pineColor, pineNormal, pineOrm, pineDisp);

        ConiferTreeLod2Variants = BuildDecimatedFoliageAssetArray(rawConifers, keepFraction: 0.50f, expandScale: 1.28f);
        ConiferTreeVariants = BuildDecimatedFoliageAssetArray(rawConifers, NearFoliageKeepFraction, NearFoliageExpandScale);
        ConiferTree = ConiferTreeVariants[1];
        DisposeReplacedPreDecimationMeshes(rawConifers, ConiferTreeVariants, ConiferTreeLod2Variants);

        foreach (MeshAsset tree in rawDeciduous)
        {
            ApplyGroundSeamBlend(tree, 0.38f, rootPlungeMeters: tree.RootPlungeM);
            BindAspenBark(tree);
            BuildRootBarkMaterialFromTree(tree, isAspen: true, darkRootFallback: PineRoots ?? SingleRoot ?? ConiferTree);
        }
        DeciduousTreeLod2Variants = BuildDecimatedFoliageAssetArray(rawDeciduous, keepFraction: 0.52f, expandScale: 1.24f);
        DeciduousTreeVariants = BuildDecimatedFoliageAssetArray(rawDeciduous, NearFoliageKeepFraction, NearFoliageExpandScale);
        DeciduousTree = DeciduousTreeVariants.Length > 0 ? DeciduousTreeVariants[0] : null;
        DisposeReplacedPreDecimationMeshes(rawDeciduous, DeciduousTreeVariants, DeciduousTreeLod2Variants);

        foreach (MeshAsset tree in DeciduousTreeVariants)
            ApplySeasonalAspenLeafShader(tree);
        foreach (MeshAsset tree in DeciduousTreeLod2Variants)
            ApplySeasonalAspenLeafShader(tree);

        // Extract explicit deadwood scan textures before converting DeadTreeTrunk to a ShaderMaterial.
        WoodScanDescriptor deadWoodScan = ExtractWoodScanTextures(DeadTreeTrunk);
        WoodScanDescriptor aspenBarkScan = DeciduousTreeVariants.Length > 0
            ? ExtractWoodScanTextures(DeciduousTreeVariants[0])
            : default;

        ClampMatteAsset(DeadSnag, minRoughness: 0.92f, maxSpecular: 0.06f, clearRoughnessMap: false);
        ApplyGroundSeamBlend(DeadSnag, 0.48f, rootPlungeMeters: DeadSnag.RootPlungeM, domainOverride: SeamShaderDomain.Deadwood);
        if (ConiferTree?.RootBarkMaterial is Material rootBark)
            DeadSnag.RootBarkMaterial = rootBark;
        else
            BuildRootBarkMaterialFromTree(DeadSnag);

        int cutSurface = -1;
        int endCapSurface = -1;
        if (FallenDeadSnag != null)
        {
            Mesh cutMesh = FallenDeadSnag.Parts[0].Mesh;
            for (int surface = 0; surface < cutMesh.GetSurfaceCount(); surface++)
            {
                string? matName = cutMesh.SurfaceGetMaterial(surface)?.ResourceName;
                if (matName == FallenSnagBranchCutsMetaKey)
                    cutSurface = surface;
                else if (matName == "FallenSnagEndCapHeartwood")
                    endCapSurface = surface;
            }
            ClampMatteAsset(FallenDeadSnag, minRoughness: 0.93f, maxSpecular: 0.05f, clearRoughnessMap: false);
            ApplyGroundSeamBlend(FallenDeadSnag, 0.28f, isDeadwood: true, domainOverride: SeamShaderDomain.Deadwood);
        }

        BindSnagMaterials(DeadSnag, fallen: false, cutSurface: -1, endCapSurface: -1, deadWoodScan, pineColor, pineNormal, pineOrm, pineDisp, aspenBarkScan);
        BindSnagMaterials(FallenDeadSnag, fallen: true, cutSurface, endCapSurface, deadWoodScan, pineColor, pineNormal, pineOrm, pineDisp, aspenBarkScan);

        if (ConiferSapling != null)
        {
            MeshAsset rawSapling = ConiferSapling;
            ApplyGroundSeamBlend(rawSapling, 0.38f, rootPlungeMeters: rawSapling.RootPlungeM);
            if (rawSapling.Parts[0].Mesh.GetSurfaceCount() > 1
                && rawSapling.Parts[0].Mesh.SurfaceGetMaterial(1) is ShaderMaterial collarBark)
            {
                collarBark.SetShaderParameter("u_branch_collar", 1.0f);
                collarBark.SetShaderParameter("u_collar_sink_m", 0.08f);
            }
            BuildRootBarkMaterialFromTree(rawSapling);
            // Keep 100% of foreground sapling needle cards to avoid spiky silhouettes at close range.
            ConiferSapling = BuildDecimatedFoliageAsset(rawSapling, keepFraction: 1.0f, expandScale: 1.0f);
            DisposeReplacedPreDecimationMeshes(new[] { rawSapling }, new[] { ConiferSapling }, Array.Empty<MeshAsset>());
            foreach ((Mesh sapMesh, Transform3D _) in ConiferSapling.Parts)
            {
                if (sapMesh == null)
                    continue;
                for (int s = 0; s < sapMesh.GetSurfaceCount(); s++)
                {
                    if (sapMesh.SurfaceGetMaterial(s) is StandardMaterial3D sapStd && IsAlphaFoliageSurfaceMaterial(sapStd))
                        sapStd.AlphaScissorThreshold = 0.32f;
                }
            }
        }

        // Harmonize remaining conifer needle surfaces with realistic 3D cylindrical shoot optics (Rautiainen & Stenberg 2005)
        // before converting to foliage_fade; grade dark fir_sapling_twigs scan into muted cooler subalpine fir.
        var coniferBacklight = new Color(0.55f, 0.72f, 0.14f);
        var saplingNeedleTint = new Color(1.20f, 1.58f, 1.48f);
        var saplingBacklight = new Color(0.36f, 0.48f, 0.10f);
        HarmonizeFoliageMaterials(ConiferTreeVariants, Colors.White, 0.90f, 0.045f, harmonizedMats, enableBacklight: true, backlightColor: coniferBacklight);
        HarmonizeFoliageMaterials(ConiferTreeLod2Variants, Colors.White, 0.90f, 0.045f, harmonizedMats, enableBacklight: true, backlightColor: coniferBacklight);
        HarmonizeFoliageMaterials(new[] { ConiferSapling }, saplingNeedleTint, 0.90f, 0.045f, harmonizedMats, enableBacklight: true, backlightColor: saplingBacklight);

        // Convert the remaining needle cards only after card-preserving LOD generation.
        ApplyFoliageDistanceFade(ConiferTreeVariants, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters, foliageFadeMats);
        ApplyFoliageDistanceFade(ConiferTreeLod2Variants, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters, foliageFadeMats);
        ApplyFoliageDistanceFade(ConiferSapling, GroundCoverShaderFadeStartMeters, GroundCoverShaderFadeEndMeters, foliageFadeMats);

        foreach (MeshAsset[] tier in new[] { ConiferTreeVariants, ConiferTreeLod2Variants })
        {
            foreach (MeshAsset tree in tier)
                EnableConiferFit(tree);
        }

        foreach (MeshAsset stump in StumpVariants)
            ApplyGroundSeamBlend(stump, 0.38f);
        ApplyGroundSeamBlend(DeadTreeTrunk, 0.22f, isDeadwood: true, domainOverride: SeamShaderDomain.Deadwood);
        foreach (MeshAsset branch in DryBranchVariants)
            ApplyGroundSeamBlend(branch, 0.22f, isDeadwood: true, isStick: true, domainOverride: SeamShaderDomain.Deadwood);

        ApplyGroundSeamBlend(Boulder01, 0.35f, isRock: true);
        ApplyGroundSeamBlend(rockMoss01, 0.35f, isRock: true);
        foreach (MeshAsset outcrop in GraniteOutcropVariants)
            ApplyGroundSeamBlend(outcrop, 0.35f, isRock: true);
        ApplyGroundSeamBlend(screeRock, 0.50f, isRock: true, isScree: true);
        if (rock09 != null)
            ApplyGroundSeamBlend(rock09, 0.50f, isRock: true, isScree: true);
        foreach (MeshAsset stone in Stone01Variants)
            ApplyGroundSeamBlend(stone, 0.50f, isRock: true, isScree: true);
        WetRiverRockMaterial = BuildWetRiverRockMaterial();

        var exposedRoots = new List<Mesh>(4);
        for (int i = 0; i < 4; i++)
        {
            Mesh? rootMesh = LoadGltfMesh($"res://assets/models/exposed_roots/root_runner_{i}.glb");
            if (rootMesh != null)
            {
                float rootPlungeM = MathF.Max(0.0f, -rootMesh.GetAabb().Position.Y);
                ApplyGroundSeamBlend(rootMesh, 0.24f, isRock: false, rootPlungeMeters: rootPlungeM, isRoot: true);
                exposedRoots.Add(rootMesh);
            }
        }
        ExposedRootVariants = exposedRoots.ToArray();
    }

    private void ConfigureConiferBarkAsset(
        MeshAsset tree,
        ImageTexture pineColor,
        ImageTexture pineNormal,
        ImageTexture pineOrm,
        ImageTexture pineDisp)
    {
        ApplyGroundSeamBlend(tree, 0.38f, rootPlungeMeters: tree.RootPlungeM);
        if (tree.Parts.Count > 0)
        {
            Mesh mesh = tree.Parts[0].Mesh;
            int surfaceCount = mesh.GetSurfaceCount();
            void ApplyPineBarkMaps(ShaderMaterial mat, bool isTrunk)
            {
                if (isTrunk)
                {
                    mat.SetShaderParameter("u_conifer_bark", 1.0f);
                    mat.SetShaderParameter("u_branch_collar", 1.0f);
                }
                mat.SetShaderParameter("u_collar_sink_m", ConiferCollarSinkM);
                mat.SetShaderParameter("u_albedo_tex", pineColor);
                mat.SetShaderParameter("u_normal_tex", pineNormal);
                mat.SetShaderParameter("u_normal_scale", 1.0f);
                mat.SetShaderParameter("u_disp_tex", pineDisp);
                mat.SetShaderParameter("u_has_disp", 1.0f);
                mat.SetShaderParameter("u_ao_tex", pineOrm);
                mat.SetShaderParameter("u_has_ao", 1.0f);
                mat.SetShaderParameter("u_ao_mask", new Vector4(1f, 0f, 0f, 0f));
                mat.SetShaderParameter("u_roughness_tex", pineOrm);
                mat.SetShaderParameter("u_has_roughness", 1.0f);
                mat.SetShaderParameter("u_roughness_mask", new Vector4(0f, 1f, 0f, 0f));
                mat.SetShaderParameter("u_roughness", 1.0f);
            }

            // Surface 0 includes the trunk and joined bark collars; surface 1 holds crown branches/twigs.
            if (surfaceCount > 0 && mesh.SurfaceGetMaterial(0) is ShaderMaterial bark)
                ApplyPineBarkMaps(bark, isTrunk: true);
            if (surfaceCount > 1
                && mesh.SurfaceGetMaterial(1) is ShaderMaterial branchBark
                && ReferenceEquals(branchBark.Shader, _treeBarkSeamShader))
            {
                ApplyPineBarkMaps(branchBark, isTrunk: false);
            }
        }
        BuildRootBarkMaterialFromTree(tree);
    }

    private static void EnableConiferFit(MeshAsset? tree)
    {
        if (tree?.Parts == null)
            return;
        foreach ((Mesh mesh, Transform3D _) in tree.Parts)
        {
            if (mesh == null)
                continue;
            int surfaceCount = mesh.GetSurfaceCount();
            for (int surface = 0; surface < surfaceCount; surface++)
            {
                if (mesh.SurfaceGetMaterial(surface) is ShaderMaterial mat)
                    mat.SetShaderParameter("u_conifer_fit", true);
            }
        }
    }

    private static WoodScanDescriptor ExtractWoodScanTextures(MeshAsset? asset)
    {
        if (asset?.Parts == null || asset.Parts.Count == 0)
            return default;
        Mesh? mesh = asset.Parts[0].Mesh;
        if (mesh == null || mesh.GetSurfaceCount() == 0)
            return default;

        Material? mat = mesh.SurfaceGetMaterial(0);
        if (mat is StandardMaterial3D std)
            return new WoodScanDescriptor(std.AlbedoTexture, std.NormalTexture, std.RoughnessTexture ?? std.OrmTexture);
        if (mat is ShaderMaterial sm)
        {
            static Texture2D? ReadTex(ShaderMaterial s, string param)
            {
                Variant v = s.GetShaderParameter(param);
                return v.VariantType == Variant.Type.Object ? v.AsGodotObject() as Texture2D : null;
            }
            return new WoodScanDescriptor(
                ReadTex(sm, "u_albedo_tex"),
                ReadTex(sm, "u_normal_tex"),
                ReadTex(sm, "u_roughness_tex"));
        }
        return default;
    }

    private static void BindSnagMaterials(
        MeshAsset? asset,
        bool fallen,
        int cutSurface,
        int endCapSurface,
        WoodScanDescriptor deadWoodScan,
        ImageTexture pineColor,
        ImageTexture pineNormal,
        ImageTexture pineOrm,
        ImageTexture pineDisp,
        WoodScanDescriptor aspenBarkScan)
    {
        if (asset?.Parts == null || asset.Parts.Count == 0)
            return;
        if (deadWoodScan.AlbedoTex == null || aspenBarkScan.AlbedoTex == null)
            return;

        Mesh mesh = asset.Parts[0].Mesh;
        for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
        {
            if (mesh.SurfaceGetMaterial(surface) is not ShaderMaterial mat)
                continue;
            bool isCut = fallen && surface == cutSurface;
            bool isEndCap = fallen && surface == endCapSurface;
            if (fallen)
                mat.SetShaderParameter("u_fallen_stem", isEndCap ? 3.0f : (isCut ? 2.0f : 1.0f));
            else
                mat.SetShaderParameter("u_collar_sink_m", 0.32f);
            // Keep procedural radial growth-ring end-cap textures intact (do not overwrite with bole bark/wood scan).
            if (isEndCap || (surface != 0 && !isCut))
                continue;

            mat.SetShaderParameter("u_albedo_tex", deadWoodScan.AlbedoTex);
            if (deadWoodScan.NormalTex != null)
                mat.SetShaderParameter("u_normal_tex", deadWoodScan.NormalTex);
            mat.SetShaderParameter("u_has_normal", deadWoodScan.NormalTex != null ? 1.0f : 0.0f);
            if (deadWoodScan.RoughnessTex != null)
                mat.SetShaderParameter("u_roughness_tex", deadWoodScan.RoughnessTex);
            // The chart shader samples the scan's roughness directly.
            mat.SetShaderParameter("u_has_roughness", 0.0f);
            mat.SetShaderParameter("u_has_ao", 0.0f);
            if (isCut)
                continue;

            mat.SetShaderParameter("u_snag_grain", 1.0f);
            mat.SetShaderParameter("u_log_pine_albedo", pineColor);
            mat.SetShaderParameter("u_log_pine_normal", pineNormal);
            mat.SetShaderParameter("u_log_pine_orm_tex", pineOrm);
            mat.SetShaderParameter("u_log_pine_disp", pineDisp);
            mat.SetShaderParameter("u_has_log_pine_disp", 1.0f);
            mat.SetShaderParameter("u_log_aspen_albedo", aspenBarkScan.AlbedoTex);
            if (aspenBarkScan.NormalTex != null)
                mat.SetShaderParameter("u_log_aspen_normal", aspenBarkScan.NormalTex);
            if (aspenBarkScan.RoughnessTex != null)
                mat.SetShaderParameter("u_log_aspen_orm_tex", aspenBarkScan.RoughnessTex);
        }
    }

    private static void DisposeMeshAssetImmediate(MeshAsset? asset)
    {
        if (asset?.Parts == null)
            return;
        var seen = new HashSet<Mesh>();
        foreach ((Mesh mesh, Transform3D _) in asset.Parts)
        {
            if (mesh != null && GodotObject.IsInstanceValid(mesh) && seen.Add(mesh))
                mesh.Dispose();
        }
        asset.Parts.Clear();
    }

    private static void DisposeReplacedPreDecimationMeshes(
        MeshAsset[] rawSources,
        MeshAsset[] keptTierA,
        MeshAsset[] keptTierB)
    {
        var liveMeshes = new HashSet<Mesh>();
        void CollectLive(MeshAsset[] assets)
        {
            foreach (MeshAsset asset in assets)
            {
                if (asset?.Parts == null)
                    continue;
                foreach ((Mesh mesh, Transform3D _) in asset.Parts)
                {
                    if (mesh != null)
                        liveMeshes.Add(mesh);
                }
            }
        }
        CollectLive(keptTierA);
        CollectLive(keptTierB);

        var disposed = new HashSet<Mesh>();
        foreach (MeshAsset raw in rawSources)
        {
            if (raw?.Parts == null)
                continue;
            foreach ((Mesh mesh, Transform3D _) in raw.Parts)
            {
                if (mesh != null && !liveMeshes.Contains(mesh) && GodotObject.IsInstanceValid(mesh) && disposed.Add(mesh))
                    mesh.Dispose();
            }
        }
    }

    private void LoadSnowBenchOnlyInstance()
    {
        ResetRegistriesAndCaches();
        TerrainMaterial = BuildTerrainMaterial(snowBenchOnly: true);
        TerrainMaterial?.SetShaderParameter("u_snow_density", SnowDensityKgPerM3Float);
        ClearSkyHdri = LoadHdriTexture("res://assets/hdri/clear_sky.hdr");
    }

    private void ResetPartiallyLoadedState()
    {
        var disposed = new HashSet<GodotObject>();
        void DisposeOwned(GodotObject? obj)
        {
            if (obj == null || !GodotObject.IsInstanceValid(obj))
                return;
            if (disposed.Add(obj))
                obj.Dispose();
        }

        void DisposeMatList(List<ShaderMaterial> list)
        {
            for (int i = 0; i < list.Count; i++)
                DisposeOwned(list[i]);
            list.Clear();
        }

        void DisposeMeshAsset(MeshAsset? asset)
        {
            if (asset == null)
                return;
            if (asset.Parts != null)
            {
                for (int i = 0; i < asset.Parts.Count; i++)
                    DisposeOwned(asset.Parts[i].Mesh);
                asset.Parts.Clear();
            }
            DisposeOwned(asset.RootBarkMaterial);
            asset.RootBarkMaterial = null;
            if (asset.BarkVariants != null)
            {
                foreach (MeshAsset variant in asset.BarkVariants.Values)
                    DisposeMeshAsset(variant);
                asset.BarkVariants.Clear();
            }
        }

        void DisposeMeshAssetArray(MeshAsset?[]? assets)
        {
            if (assets == null)
                return;
            for (int i = 0; i < assets.Length; i++)
                DisposeMeshAsset(assets[i]);
        }

        DisposeMatList(_groundSeamMaterials);
        DisposeMatList(_farRockProxyMaterials);
        DisposeMatList(_aspenLeafMaterials);
        DisposeMatList(_deciduousShrubMaterials);
        DisposeMatList(_grassSeasonalMaterials);
        DisposeMatList(_wildflowerSeasonalMaterials);
        DisposeMatList(_foliageFadeHerbMaterials);
        DisposeMatList(_foliageFadeSnowMaterials);
        DisposeMatList(_deciduousImpostorMaterials);
        DisposeMatList(_treeImpostorMaterials);

        DisposeOwned(TerrainMaterial);
        DisposeOwned(HydrologyWaterMaterial);
        DisposeOwned(WetRiverRockMaterial);
        DisposeOwned(TerrainAlbedoArray);
        DisposeOwned(TerrainNormalArray);
        DisposeOwned(ConiferImpostorMesh);
        DisposeOwned(DeciduousImpostorMesh);
        DisposeOwned(NearConiferImpostorMesh);
        DisposeOwned(NearDeciduousImpostorMesh);
        DisposeOwned(FarBoulderProxyMesh);
        DisposeOwned(FarOutcropProxyMesh);
        DisposeOwned(WaterNormalMapA);
        DisposeOwned(WaterNormalMapB);
        DisposeOwned(WaterFoamTexture);
        DisposeOwned(ClearSkyHdri);

        DisposeOwned(_whiteTex1x1); _whiteTex1x1 = null;
        DisposeOwned(_blackTex1x1); _blackTex1x1 = null;
        DisposeOwned(_flatNormalTex1x1); _flatNormalTex1x1 = null;
        DisposeOwned(_lichenAlbedoTex); _lichenAlbedoTex = null;
        DisposeOwned(_lichenNormalTex); _lichenNormalTex = null;
        DisposeOwned(_groundDirtTex); _groundDirtTex = null;
        DisposeOwned(_groundMossTex); _groundMossTex = null;
        DisposeOwned(_groundSnowTex); _groundSnowTex = null;
        DisposeOwned(_groundGravelTex); _groundGravelTex = null;
        DisposeOwned(_detailRockAlbedoTex); _detailRockAlbedoTex = null;
        DisposeOwned(_detailRockNormalTex); _detailRockNormalTex = null;
        DisposeOwned(_detailDirtNormalTex); _detailDirtNormalTex = null;

        for (int i = 0; i < _optionalWoodOverrideTextures.Count; i++)
            DisposeOwned(_optionalWoodOverrideTextures[i]);
        _optionalWoodOverrideTextures.Clear();

        for (int i = 0; i < _ownedPlaceholderTextures.Count; i++)
            DisposeOwned(_ownedPlaceholderTextures[i]);
        _ownedPlaceholderTextures.Clear();
        _blankSurfHydroTex = null;

        if (ExposedRootVariants != null)
        {
            for (int i = 0; i < ExposedRootVariants.Length; i++)
                DisposeOwned(ExposedRootVariants[i]);
        }

        DisposeMeshAsset(ConiferTree);
        DisposeMeshAssetArray(ConiferTreeVariants);
        DisposeMeshAssetArray(ConiferTreeLod2Variants);
        DisposeMeshAsset(ConiferSapling);
        DisposeMeshAsset(DeciduousTree);
        DisposeMeshAssetArray(DeciduousTreeVariants);
        DisposeMeshAssetArray(DeciduousTreeLod2Variants);
        DisposeMeshAsset(DeadSnag);
        DisposeMeshAsset(FallenDeadSnag);
        DisposeMeshAsset(Boulder01);
        DisposeMeshAsset(DeadTreeTrunk);
        DisposeMeshAsset(TreeStump);
        DisposeMeshAssetArray(StumpVariants);
        DisposeMeshAsset(DryBranches);
        DisposeMeshAssetArray(DryBranchVariants);
        DisposeMeshAsset(PineRoots);
        DisposeMeshAsset(SingleRoot);
        DisposeMeshAssetArray(RootVariants);
        DisposeMeshAssetArray(Stone01Variants);
        DisposeMeshAssetArray(BoulderVariants);
        DisposeMeshAssetArray(GraniteOutcropVariants);
        DisposeMeshAssetArray(ScreeVariants);
        DisposeMeshAssetArray(FastShrubVariants);
        DisposeMeshAssetArray(ShrubVariants);
        DisposeMeshAssetArray(RiparianShrubVariants);
        DisposeMeshAssetArray(NettleVariants);
        DisposeMeshAssetArray(UnderstoryVariants);
        DisposeMeshAssetArray(GrassTuftVariants);
        DisposeMeshAssetArray(WildflowerVariants);
        DisposeMeshAssetArray(BarkDebrisVariants);

        // Shared GD.Load Shader resources are never disposed here; clear references only.
        _rockSeamShader = null!;
        _treeBarkSeamShader = null!;
        _deadwoodSeamShader = null!;
        _deadwoodSeamDoubleShader = null!;
        _foliageFadeShader = null!;
        _aspenLeafShader = null!;
        _deciduousShrubShader = null!;
        _grassSeasonalShader = null!;
        _wildflowerSeasonalShader = null!;
        _skyCloudShader = null!;
        _skyCloudMaterial = null!;
        _cloudShadowShader = null!;
        _cloudShadowMaterial = null!;
        _pineNeedleSprayMaterial = null!;
        _precipShader = null!;
        _spindriftShader = null!;
        DynamicWaterShader = null!;
        _dynamicWaterSetParam = null;

        TerrainMaterial = null!;
        SnowDeformMaterial = null!;
        SnowClodsMaterial = null!;
        TerrainAlbedoArray = null!;
        TerrainNormalArray = null!;
        ConiferImpostorMesh = null!;
        DeciduousImpostorMesh = null!;
        NearConiferImpostorMesh = null!;
        NearDeciduousImpostorMesh = null!;
        FarBoulderProxyMesh = null!;
        FarOutcropProxyMesh = null!;
        WaterNormalMapA = null!;
        WaterNormalMapB = null!;
        WaterFoamTexture = null!;
        HydrologyWaterMaterial = null!;
        WetRiverRockMaterial = null!;
        ClearSkyHdri = null!;
        ExposedRootVariants = Array.Empty<Mesh>();
        ConiferTree = null!;
        ConiferTreeVariants = Array.Empty<MeshAsset>();
        ConiferTreeLod2Variants = Array.Empty<MeshAsset>();
        ConiferSapling = null;
        DeciduousTree = null;
        DeciduousTreeVariants = Array.Empty<MeshAsset>();
        DeciduousTreeLod2Variants = Array.Empty<MeshAsset>();
        DeadSnag = null!;
        FallenDeadSnag = null!;
        Boulder01 = null!;
        DeadTreeTrunk = null!;
        TreeStump = null!;
        StumpVariants = Array.Empty<MeshAsset>();
        DryBranches = null;
        DryBranchVariants = Array.Empty<MeshAsset>();
        PineRoots = null!;
        SingleRoot = null!;
        RootVariants = Array.Empty<MeshAsset>();
        Stone01Variants = Array.Empty<MeshAsset>();
        BoulderVariants = Array.Empty<MeshAsset>();
        GraniteOutcropVariants = Array.Empty<MeshAsset>();
        ScreeVariants = Array.Empty<MeshAsset>();
        FastShrubVariants = Array.Empty<MeshAsset>();
        ShrubVariants = Array.Empty<MeshAsset>();
        RiparianShrubVariants = Array.Empty<MeshAsset>();
        NettleVariants = Array.Empty<MeshAsset>();
        UnderstoryVariants = Array.Empty<MeshAsset>();
        GrassTuftVariants = Array.Empty<MeshAsset>();
        WildflowerVariants = Array.Empty<MeshAsset>();
        BarkDebrisVariants = Array.Empty<MeshAsset>();
        _precipMaterials = Array.Empty<ShaderMaterial>();
        _spindriftMaterial = null!;

        ResetRegistriesAndCaches();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ResetPartiallyLoadedState();
    }
}
