using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>
/// Loads and prepares 3D wilderness assets at runtime: Poly Haven and CC-BY-4.0
/// glTF/GLB 3D models, HDRI skies, and the 10-layer PBR terrain ShaderMaterial.
/// </summary>
public sealed class WildernessAssets
{
    public sealed class MeshAsset
    {
        public List<(Mesh Mesh, Transform3D LocalTransform)> Parts = new();
        public float NativeHeightM = 1.0f;
        public float NativeSpanM = 1.0f;
        public Vector3 NativeSizeM = Vector3.One;
        public float RootPlungeM;
        public Material RootBarkMaterial = null!;
    }

    private static readonly string[] GroundSurfaceNames =
    {
        "grass", "dirt", "rock", "snow", "gravel", "road", "sand", "mud", "moss", "lichen_rock", "duff",
    };

    public ShaderMaterial TerrainMaterial { get; private set; } = null!;
    public static Texture2DArray TerrainAlbedoArray { get; private set; } = null!;
    public static Texture2DArray TerrainNormalArray { get; private set; } = null!;
    public static Shader GroundSeamShaderBack => s_groundSeamShaderCullBack;
    public static Shader GroundSeamShaderDouble => s_groundSeamShaderCullDisabled;
    public static ArrayMesh ConiferImpostorMesh { get; private set; } = null!;
    public static ArrayMesh DeciduousImpostorMesh { get; private set; } = null!;
    public static ArrayMesh WaterSeepMesh { get; private set; } = null!;
    public static ShaderMaterial WaterSeepMaterial { get; private set; } = null!;
    public static ImageTexture WaterNormalMapA { get; private set; } = null!;
    public static ImageTexture WaterNormalMapB { get; private set; } = null!;
    public static ImageTexture WaterFoamCausticsMap { get; private set; } = null!;
    public static ShaderMaterial HydrologyWaterMaterial { get; private set; } = null!;
    public static ShaderMaterial HydrologyStreamMaterial { get; private set; } = null!;
    public static ShaderMaterial WetRiverRockMaterial { get; private set; } = null!;
    public static Mesh[] ExposedRootVariants { get; private set; } = Array.Empty<Mesh>();
    public static readonly float[] ExposedRootLengthsM = new float[] { 2.613f, 2.013f, 2.392f, 2.812f };

    public MeshAsset ConiferTree { get; private set; } = null!;
    public MeshAsset[] ConiferTreeVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset ConiferSapling { get; private set; } = null!;
    public MeshAsset DeciduousTree { get; private set; } = null!;
    public MeshAsset[] DeciduousTreeVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset DeadSnag { get; private set; } = null!;

    public MeshAsset Boulder01 { get; private set; } = null!;
    public MeshAsset RockMoss01 { get; private set; } = null!;
    public MeshAsset RockMoss02 { get; private set; } = null!;
    public MeshAsset RockFace01 { get; private set; } = null!;
    public MeshAsset RockFace02 { get; private set; } = null!;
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
    public MeshAsset[] WeedVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] NettleVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] UnderstoryVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] GrassTuftVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] WildflowerVariants { get; private set; } = Array.Empty<MeshAsset>();
    public MeshAsset[] BarkDebrisVariants { get; private set; } = Array.Empty<MeshAsset>();
    public ImageTexture ClearSkyHdri { get; private set; } = null!;
    public ImageTexture OvercastSkyHdri { get; private set; } = null!;

    public void LoadAll()
    {
        TerrainMaterial = BuildTerrainMaterial();
        ClearSkyHdri = LoadHdriTexture("res://assets/hdri/clear_sky.hdr");
        OvercastSkyHdri = LoadHdriTexture("res://assets/hdri/overcast_sky.hdr");
        ConiferImpostorMesh = BuildTreeImpostorMesh("res://assets/models/impostors/conifer_impostor.png");
        DeciduousImpostorMesh = BuildTreeImpostorMesh("res://assets/models/impostors/decid_impostor.png");
        WaterSeepMaterial = BuildWaterSeepMaterial();
        WaterSeepMesh = BuildWaterSeepMesh(WaterSeepMaterial);
        BuildWaterProceduralMaps();
        HydrologyWaterMaterial = BuildHydrologyWaterMaterial(isRibbon: false);
        HydrologyStreamMaterial = BuildHydrologyWaterMaterial(isRibbon: true);

        ConiferTree = LoadPolyHavenTree("res://assets/models/colorado_conifer/conifer_1.glb", rootPlungeM: 0.0f)
            ?? LoadConiferTree();
        ConiferSapling = LoadPolyHavenTree("res://assets/models/ph_fir_sapling/fir_sapling.glb", rootPlungeM: 0.0f);
        MeshAsset conifer0 = LoadPolyHavenTree("res://assets/models/colorado_conifer/conifer_0.glb", rootPlungeM: 0.0f);
        MeshAsset conifer2 = LoadPolyHavenTree("res://assets/models/colorado_conifer/conifer_2.glb", rootPlungeM: 0.0f);
        if (conifer0 != null && conifer2 != null)
        {
            // TerrainStreamer3D weights index 1 at ~55% (smooth flared base) and indices 0/2 at ~45% (subtle peeking roots)
            ConiferTreeVariants = new[] { conifer0, ConiferTree, conifer2 };
        }
        else
        {
            ConiferTreeVariants = BuildTreeVariants(
                ConiferTree,
                ("res://assets/models/ph_fir_tree_01/fir_tree_01.glb", 0.0f),
                ("res://assets/models/ph_pine_tree_01/pine_tree_01.glb", 0.0f));
            ApplyFurrowedConiferBark(ConiferTree, ConiferTreeVariants);
        }

        DeciduousTree = LoadPolyHavenTree("res://assets/models/colorado_aspen/aspen_0.glb", rootPlungeM: 0.0f);
        DeciduousTreeVariants = BuildTreeVariants(
            DeciduousTree,
            ("res://assets/models/colorado_aspen/aspen_1.glb", 0.0f));

        DeadSnag = LoadDeadSnag();

        Boulder01 = LoadGltfAsset("res://assets/models/boulder_01/boulder_01.gltf");
        RockMoss01 = LoadGltfAsset("res://assets/models/rock_moss_set_01/rock_moss_set_01.gltf", largestOnly: true);
        RockMoss02 = TryLoadOptionalGltfAsset("res://assets/models/rock_moss_set_02/rock_moss_set_02_1k.gltf", largestOnly: true);
        RockFace01 = LoadGltfAsset("res://assets/models/rock_face_01/rock_face_01.gltf");
        RockFace02 = LoadGltfAsset("res://assets/models/rock_face_02/rock_face_02.gltf");
        DeadTreeTrunk = LoadGltfAsset("res://assets/models/dead_tree_trunk/dead_tree_trunk.gltf");
        DeadTreeTrunk02 = LoadGltfAsset("res://assets/models/dead_tree_trunk_02/dead_tree_trunk_02.gltf");
        TreeStump = LoadGltfAsset("res://assets/models/tree_stump_01/tree_stump_01.gltf");
        MeshAsset stump02 = TryLoadFirstExistingGltfAsset(
            "res://assets/models/tree_stump_02/tree_stump_02_1k.gltf",
            "res://assets/models/tree_stump_02/tree_stump_02.gltf");
        StumpVariants = stump02 != null
            ? new[] { TreeStump, stump02 }
            : new[] { TreeStump };
        DryBranches = LoadGltfAsset("res://assets/models/dry_branches_medium_01/dry_branches_medium_01.gltf");
        DryBranchVariants = LoadGltfVariants("res://assets/models/dry_branches_medium_01/dry_branches_medium_01.gltf");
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
            LoadGltfAsset("res://assets/models/granite_outcrops/outcrop_0.glb"),
            LoadGltfAsset("res://assets/models/granite_outcrops/outcrop_1.glb"),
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
            "res://assets/models/bark_debris_01/bark_debris_01.gltf",
            new Color(0.36f, 0.32f, 0.28f));
        GrassTuftVariants = LoadGrassTuftVariants();
        WildflowerVariants = LoadWildflowerVariants();

        var harmonizedMats = new HashSet<Material>();
        var deadwoodTint = new Color(0.95f, 0.94f, 0.92f);
        TintMeshAsset(DryBranches, deadwoodTint, harmonizedMats);
        foreach (MeshAsset branch in DryBranchVariants)
            TintMeshAsset(branch, deadwoodTint, harmonizedMats);
        ClampMatteAsset(DryBranches, minRoughness: 0.90f, maxSpecular: 0.10f, clearRoughnessMap: false);
        foreach (MeshAsset branch in DryBranchVariants)
            ClampMatteAsset(branch, minRoughness: 0.90f, maxSpecular: 0.10f, clearRoughnessMap: false);

        var foliageHarmonyTint = new Color(0.75f, 0.78f, 0.64f);
        var grassHarmonyTint = new Color(0.92f, 0.94f, 0.86f);
        HarmonizeFoliageMaterials(GrassTuftVariants, grassHarmonyTint, 0.90f, 0.05f, harmonizedMats, enableBacklight: true);
        HarmonizeFoliageMaterials(WildflowerVariants, new Color(0.96f, 0.96f, 0.94f), 0.86f, 0.06f, harmonizedMats, enableBacklight: true);
        HarmonizeFoliageMaterials(UnderstoryVariants, new Color(0.58f, 0.66f, 0.46f), 0.88f, 0.10f, harmonizedMats);
        HarmonizeFoliageMaterials(FastShrubVariants, foliageHarmonyTint, 0.88f, 0.10f, harmonizedMats);
        HarmonizeFoliageMaterials(shrub02, new Color(0.68f, 0.74f, 0.56f), 0.88f, 0.10f, harmonizedMats);

        var duffSoil = new Color(0.14f, 0.13f, 0.09f);
        var rockSoil = new Color(0.16f, 0.15f, 0.13f);
        foreach (MeshAsset bark in BarkDebrisVariants)
        {
            ClampMatteAsset(bark, minRoughness: 0.96f, maxSpecular: 0.04f, clearRoughnessMap: true);
            ApplyGroundSeamBlend(bark, duffSoil, 0.12f);
        }
        foreach (MeshAsset tree in ConiferTreeVariants)
        {
            ApplyGroundSeamBlend(tree, duffSoil, 0.38f, rootPlungeM: tree.RootPlungeM);
            BuildRootBarkMaterialFromTree(tree, duffSoil);
        }
        if (ConiferTree != null && ConiferTree.RootBarkMaterial == null)
        {
            ApplyGroundSeamBlend(ConiferTree, duffSoil, 0.38f, rootPlungeM: ConiferTree.RootPlungeM);
            BuildRootBarkMaterialFromTree(ConiferTree, duffSoil);
        }
        foreach (MeshAsset tree in DeciduousTreeVariants)
        {
            ApplyGroundSeamBlend(tree, duffSoil, 0.38f, rootPlungeM: tree.RootPlungeM);
            BuildRootBarkMaterialFromTree(tree, duffSoil, isAspen: true);
        }
        if (DeciduousTree != null && DeciduousTree.RootBarkMaterial == null)
        {
            ApplyGroundSeamBlend(DeciduousTree, duffSoil, 0.38f, rootPlungeM: DeciduousTree.RootPlungeM);
            BuildRootBarkMaterialFromTree(DeciduousTree, duffSoil, isAspen: true);
        }
        ApplyGroundSeamBlend(DeadSnag, duffSoil, 0.38f, rootPlungeM: DeadSnag.RootPlungeM);
        BuildRootBarkMaterialFromTree(DeadSnag, duffSoil);
        if (ConiferSapling != null)
        {
            ApplyGroundSeamBlend(ConiferSapling, duffSoil, 0.38f, rootPlungeM: ConiferSapling.RootPlungeM);
            BuildRootBarkMaterialFromTree(ConiferSapling, duffSoil);
        }

        foreach (MeshAsset root in RootVariants)
            ApplyGroundSeamBlend(root, duffSoil, 0.22f, isRoot: true);
        foreach (MeshAsset stump in StumpVariants)
            ApplyGroundSeamBlend(stump, duffSoil, 0.38f);
        ApplyGroundSeamBlend(DeadTreeTrunk, duffSoil, 0.22f, isDeadwood: true);
        ApplyGroundSeamBlend(DeadTreeTrunk02, duffSoil, 0.22f, isDeadwood: true);
        ApplyGroundSeamBlend(DryBranches, duffSoil, 0.22f, isDeadwood: true);
        foreach (MeshAsset branch in DryBranchVariants)
            ApplyGroundSeamBlend(branch, duffSoil, 0.22f, isDeadwood: true);

        ApplyGroundSeamBlend(Boulder01, rockSoil, 0.35f, isRock: true);
        ApplyGroundSeamBlend(RockMoss01, rockSoil, 0.35f, isRock: true);
        if (RockMoss02 != null)
            ApplyGroundSeamBlend(RockMoss02, rockSoil, 0.35f, isRock: true);
        foreach (MeshAsset outcrop in GraniteOutcropVariants)
            ApplyGroundSeamBlend(outcrop, rockSoil, 0.42f, isRock: true, isScree: false);
        ApplyGroundSeamBlend(ScreeRock, rockSoil, 0.50f, isRock: true, isScree: true);
        if (Rock09 != null)
            ApplyGroundSeamBlend(Rock09, rockSoil, 0.50f, isRock: true, isScree: true);
        foreach (MeshAsset stone in Stone01Variants)
            ApplyGroundSeamBlend(stone, rockSoil, 0.50f, isRock: true, isScree: true);
        ApplyGroundSeamBlend(RockFace01, rockSoil, 0.50f, isRock: true, isScree: true);
        ApplyGroundSeamBlend(RockFace02, rockSoil, 0.50f, isRock: true, isScree: true);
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

    private static ArrayMesh BuildTreeImpostorMesh(string resPath)
    {
        Image image = LoadImageFile(resPath);
        if (image == null)
        {
            image = Image.CreateEmpty(4, 4, useMipmaps: false, Image.Format.Rgba8);
            image.Fill(new Color(0.15f, 0.24f, 0.14f));
        }
        else
        {
            image.Convert(Image.Format.Rgba8);
            image.GenerateMipmaps();
        }
        ImageTexture imageTexture = ImageTexture.CreateFromImage(image);
        Shader shader = new Shader
        {
            Code = "\nshader_type spatial;\nrender_mode cull_disabled, depth_draw_opaque, diffuse_burley, specular_schlick_ggx;\n\nuniform sampler2D u_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_disable;\n\nvarying float v_cam_dist;\nvarying float v_fade_wobble;\nvarying vec3 v_inst_color;\n\nvoid vertex() {\n    vec3 rel = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz - CAMERA_POSITION_WORLD;\n    v_cam_dist = length(rel);\n    float ang = atan(rel.z, rel.x + 0.00001);\n    v_fade_wobble = 28.0 * sin(ang * 5.0 + 1.1) + 18.0 * cos(ang * 9.0 - 0.7);\n    v_inst_color = COLOR.rgb;\n    NORMAL = normalize(mix(NORMAL, vec3(0.0, 1.0, 0.0), 0.55));\n}\n\nvoid fragment() {\n    float fade_in = smoothstep(312.0 + v_fade_wobble, 385.0 + v_fade_wobble, v_cam_dist);\n    float fade_out = 1.0 - smoothstep(1320.0, 1480.0, v_cam_dist);\n    float dither = fract(sin(dot(floor(FRAGCOORD.xy), vec2(12.9898, 78.233))) * 43758.5453);\n    if (fade_in * fade_out <= dither) {\n        discard;\n    }\n    vec4 tex = texture(u_albedo, UV);\n    ALBEDO = tex.rgb * v_inst_color * 0.78;\n    ALPHA = tex.a;\n    ALPHA_SCISSOR_THRESHOLD = 0.42;\n    ROUGHNESS = 0.92;\n    SPECULAR = 0.05;\n    METALLIC = 0.0;\n    vec3 view_up = normalize((VIEW_MATRIX * vec4(0.0, 1.0, 0.0, 0.0)).xyz);\n    NORMAL = normalize(mix(NORMAL, view_up, 0.55));\n}\n"
        };
        ShaderMaterial shaderMaterial = new ShaderMaterial
        {
            Shader = shader
        };
        shaderMaterial.SetShaderParameter("u_albedo", imageTexture);
        Vector3[] array = new Vector3[12];
        Vector3[] array2 = new Vector3[12];
        Vector2[] array3 = new Vector2[12];
        int[] array4 = new int[18];
        float[] array5 = new float[3]
        {
            0f,
            (float)Math.PI / 3f,
            (float)Math.PI * 2f / 3f
        };
        for (int i = 0; i < 3; i++)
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
        return arrayMesh;
    }

    private static ShaderMaterial BuildWaterSeepMaterial()
    {
        var shader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, specular_schlick_ggx;

varying vec3 v_world_pos;

void vertex() {
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
    vec2 wp = v_world_pos.xz;
    // Calm glassy mountain snowmelt ripples (subtle low-amplitude drift, zero crinkled foil glare)
    float p1 = dot(wp, vec2(1.9, 1.4)) + TIME * 0.65;
    float p2 = dot(wp, vec2(-1.6, 2.3)) - TIME * 0.82;
    float p3 = dot(wp, vec2(3.4, -2.8)) + TIME * 1.05;
    vec2 grad = vec2(
        1.9 * cos(p1) + 1.6 * sin(p2) * 0.70 + 3.4 * cos(p3) * 0.35,
        1.4 * cos(p1) - 2.3 * sin(p2) * 0.70 - 2.8 * cos(p3) * 0.35);
    vec3 world_nrm = normalize(vec3(-grad.x * 0.0009, 1.0, -grad.y * 0.0009));
    NORMAL = normalize((VIEW_MATRIX * vec4(world_nrm, 0.0)).xyz);

    float ndv = clamp(dot(NORMAL, VIEW), 0.0, 1.0);
    float fresnel = 0.02 + 0.98 * pow(1.0 - ndv, 5.0);
    ALBEDO = vec3(0.020, 0.032, 0.022);
    ROUGHNESS = 0.04;
    SPECULAR = 0.28;
    METALLIC = 0.0;

    float depth_f = 1.0 - smoothstep(0.10, 0.90, UV2.x);
    float edge_fade = 1.0 - smoothstep(0.74, 1.0, UV2.x);
    ALPHA = edge_fade * clamp(mix(0.14, 0.64, depth_f) + fresnel * 0.52, 0.0, 0.88);
}
",
        };
        return new ShaderMaterial
        {
            Shader = shader
        };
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
            int p = 0;
            for (int y = 0; y < Size; y++)
            {
                int ym = ((y - 1) & Mask) * Size;
                int y0 = y * Size;
                int yp = ((y + 1) & Mask) * Size;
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
            }
            Image img = Image.CreateFromData(Size, Size, useMipmaps: false, Image.Format.Rgb8, rgb);
            img.GenerateMipmaps();
            return ImageTexture.CreateFromImage(img);
        }

        // 1. WaterNormalMapA: broad multi-scale periodic wave spectrum + tileable value chop
        float[] nA8 = MakeValueGrid(8, 0x9E3779B9u);
        float[] nA16 = MakeValueGrid(16, 0x85EBCA6Bu);
        float[] nA32 = MakeValueGrid(32, 0xC2B2AE35u);
        var hA = new float[Size * Size];
        for (int y = 0; y < Size; y++)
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
        }
        WaterNormalMapA = BakeNormalMapFromHeight(hA, normalGain: 14.5f);

        // 2. WaterNormalMapB: complementary irrational-angle fine capillary ripples
        float[] nB16 = MakeValueGrid(16, 0x27D4EB2Fu);
        float[] nB32 = MakeValueGrid(32, 0x165667B1u);
        float[] nB64 = MakeValueGrid(64, 0xD3A2646Cu);
        var hB = new float[Size * Size];
        for (int y = 0; y < Size; y++)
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
        }
        WaterNormalMapB = BakeNormalMapFromHeight(hB, normalGain: 16.5f);

        // 3. WaterFoamCausticsMap (RGBA8):
        //    R = crisp high-contrast lacy cellular whitewater foam web
        //    G = fine micro-bubble foam breakup / spray sparkle
        //    B = sharp Voronoi underwater sunlight caustics
        //    A = organic medium-scale cloud breakup mask
        static (float[] Px, float[] Py) MakeVoronoiPoints(int period, uint seed)
        {
            var px = new float[period * period];
            var py = new float[period * period];
            for (int y = 0; y < period; y++)
            {
                for (int x = 0; x < period; x++)
                {
                    uint h1 = (uint)(x * 374761393 + y * 668265263) ^ seed;
                    h1 = (h1 ^ (h1 >> 13)) * 1274126177u;
                    h1 ^= h1 >> 16;
                    uint h2 = h1 * 1664525u + 1013904223u;
                    px[y * period + x] = 0.12f + 0.76f * ((h1 & 0xFFFFu) * (1.0f / 65535.0f));
                    py[y * period + x] = 0.12f + 0.76f * ((h2 & 0xFFFFu) * (1.0f / 65535.0f));
                }
            }
            return (px, py);
        }

        static void SamplePeriodicVoronoi(
            float[] ptsX, float[] ptsY, int period, float fx, float fy,
            out float f1, out float edgeDist)
        {
            int pMask = period - 1;
            int cx = (int)fx;
            int cy = (int)fy;
            float d1Sq = 1e9f;
            float d2Sq = 1e9f;
            for (int dy = -1; dy <= 1; dy++)
            {
                int ny = cy + dy;
                int wy = (ny & pMask) * period;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = cx + dx;
                    int idx = wy + (nx & pMask);
                    float rx = (nx + ptsX[idx]) - fx;
                    float ry = (ny + ptsY[idx]) - fy;
                    float dSq = rx * rx + ry * ry;
                    if (dSq < d1Sq)
                    {
                        d2Sq = d1Sq;
                        d1Sq = dSq;
                    }
                    else if (dSq < d2Sq)
                    {
                        d2Sq = dSq;
                    }
                }
            }
            f1 = MathF.Sqrt(d1Sq);
            edgeDist = MathF.Sqrt(d2Sq) - f1;
        }

        static float SmoothStep01(float e0, float e1, float v)
        {
            float t = Math.Clamp((v - e0) / (e1 - e0), 0.0f, 1.0f);
            return t * t * (3.0f - 2.0f * t);
        }

        (float[] v16x, float[] v16y) = MakeVoronoiPoints(16, 0x517CC1B7u);
        (float[] v32x, float[] v32y) = MakeVoronoiPoints(32, 0xA24BAED4u);
        (float[] v64x, float[] v64y) = MakeVoronoiPoints(64, 0x7F4A7C15u);
        float[] c4 = MakeValueGrid(4, 0x6C8E9CF5u);
        float[] c8 = MakeValueGrid(8, 0x1B873593u);
        float[] c16 = MakeValueGrid(16, 0xCC9E2D51u);
        float[] c64 = MakeValueGrid(64, 0xB5297A4Du);
        float[] c128 = MakeValueGrid(128, 0x68E31DA4u);

        var rgba = new byte[Size * Size * 4];
        int o = 0;
        for (int y = 0; y < Size; y++)
        {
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

                SamplePeriodicVoronoi(v16x, v16y, 16, fx16, fy16, out float f1_16, out float edge16);
                SamplePeriodicVoronoi(v32x, v32y, 32, fx32, fy32, out float f1_32, out float edge32);
                SamplePeriodicVoronoi(v64x, v64y, 64, fx64, fy64, out float f1_64, out float _);

                // R: crisp lacy Voronoi web (bright cell rims + fine aerated filigree, hollow dark interiors)
                float rim16 = 1.0f - SmoothStep01(0.015f, 0.21f, edge16);
                float rim32 = 1.0f - SmoothStep01(0.02f, 0.26f, edge32);
                float holeBreakup = SmoothStep01(0.24f, 0.72f, cloud + (f1_16 - 0.35f) * 0.45f);
                float lacyWeb = Math.Clamp(MathF.Max(rim16 * 0.92f, rim32 * 0.78f) * (0.55f + 0.55f * holeBreakup) + rim16 * rim32 * 0.35f, 0.0f, 1.0f);

                // G: fine aerated micro-bubble foam & spray sparkle
                float fineBubble = 1.0f - SmoothStep01(0.08f, 0.42f, f1_64);
                float grain = SamplePeriodicValue(c64, 64, fx64, fy64) * 0.55f
                            + SamplePeriodicValue(c128, 128, fx128, fy128) * 0.45f;
                float microSparkle = Math.Clamp(fineBubble * 0.58f + grain * 0.52f + rim32 * 0.22f - 0.14f, 0.0f, 1.0f);

                // B: sharp Voronoi underwater sunlight caustics (bright filaments on dark ground)
                float cFilament1 = MathF.Pow(Math.Clamp(1.0f - edge16 * 2.55f, 0.0f, 1.0f), 3.1f);
                float cFilament2 = MathF.Pow(Math.Clamp(1.0f - edge32 * 2.35f, 0.0f, 1.0f), 2.8f);
                float caustics = Math.Clamp(cFilament1 * 0.85f + cFilament2 * 0.42f + (1.0f - SmoothStep01(0.0f, 0.14f, f1_32)) * 0.10f, 0.0f, 1.0f);

                rgba[o++] = (byte)Math.Clamp((int)(lacyWeb * 255.0f + 0.5f), 0, 255);
                rgba[o++] = (byte)Math.Clamp((int)(microSparkle * 255.0f + 0.5f), 0, 255);
                rgba[o++] = (byte)Math.Clamp((int)(caustics * 255.0f + 0.5f), 0, 255);
                rgba[o++] = (byte)Math.Clamp((int)(Math.Clamp(cloud, 0.0f, 1.0f) * 255.0f + 0.5f), 0, 255);
            }
        }
        Image foamImg = Image.CreateFromData(Size, Size, useMipmaps: false, Image.Format.Rgba8, rgba);
        foamImg.GenerateMipmaps();
        WaterFoamCausticsMap = ImageTexture.CreateFromImage(foamImg);
    }

    private static ShaderMaterial BuildHydrologyWaterMaterial(bool isRibbon)
    {
        var shader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, unshaded, fog_disabled;

uniform sampler2D depth_tex : hint_depth_texture, repeat_disable, filter_nearest;
uniform sampler2D screen_tex : hint_screen_texture, filter_linear_mipmap, repeat_disable;
uniform sampler2D u_water_normal_a : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_water_normal_b : filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_foam_caustics : filter_linear_mipmap_anisotropic, repeat_enable;

uniform bool u_is_ribbon = false;
uniform float u_normal_scale = 0.22;
uniform float u_refract_strength = 0.035;
uniform float u_caustic_strength = 0.88;
uniform float u_ssr_strength = 0.74;
uniform vec3 u_sun_dir = vec3(0.452, 0.723, 0.522);
uniform vec3 u_sun_color = vec3(1.15, 1.08, 0.96);
uniform vec3 u_sky_zenith = vec3(0.16, 0.36, 0.68);
uniform vec3 u_sky_horizon = vec3(0.55, 0.70, 0.84);
uniform vec3 u_fog_color = vec3(0.52, 0.66, 0.82);
uniform float u_fog_density = 0.00028;

varying vec3 v_world_pos;
varying vec4 v_water_data;
varying vec2 v_uv2;
varying vec3 v_world_nrm;
varying vec3 v_world_right;
varying vec3 v_world_fwd;

float sample_scene_dist(vec2 suv, mat4 inv_proj) {
    float raw_d = texture(depth_tex, suv).r;
    #if CURRENT_RENDERER == RENDERER_COMPATIBILITY
    float ndc_z = raw_d * 2.0 - 1.0;
    #else
    float ndc_z = raw_d;
    #endif
    vec4 scene_ndc = vec4(suv * 2.0 - 1.0, ndc_z, 1.0);
    vec4 scene_view = inv_proj * scene_ndc;
    float w_safe = abs(scene_view.w) > 1e-6 ? scene_view.w : 1e-6;
    return -(scene_view.z / w_safe);
}

void vertex() {
    vec3 wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    float depth_m = max(CUSTOM0.r, 0.0);
    float froude = max(CUSTOM0.b, 0.0);
    float edge_a = clamp(CUSTOM0.a, 0.0, 1.0);

    // Gentle wind-swell heave on open lakes and subtle rapid churn on fast streams (zero shore-edge lift).
    float open_w = smoothstep(0.10, 0.65, depth_m) * edge_a;
    float wave_amp = u_is_ribbon
        ? (0.006 + 0.014 * clamp(froude - 0.40, 0.0, 1.2))
        : 0.015;
    float heave = (sin(wpos.x * 0.82 + wpos.z * 0.56 + TIME * 1.65)
                 + cos(wpos.x * -0.64 + wpos.z * 1.08 - TIME * 1.95))
                 * wave_amp * open_w;
    VERTEX.y += heave;

    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_water_data = CUSTOM0;
    v_uv2 = UV2;
    v_world_nrm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
    if (u_is_ribbon) {
        vec3 wr = normalize((MODEL_MATRIX * vec4(TANGENT, 0.0)).xyz);
        v_world_right = wr;
        v_world_fwd = normalize(cross(wr, v_world_nrm));
    } else {
        v_world_right = vec3(1.0, 0.0, 0.0);
        v_world_fwd = vec3(0.0, 0.0, 1.0);
    }
}

void fragment() {
    float depth_m = max(v_water_data.r, 0.0);
    float speed_mps = max(v_water_data.g, 0.0);
    float froude = max(v_water_data.b, 0.0);
    float edge_alpha = clamp(v_water_data.a, 0.0, 1.0);

    vec3 geom_world_nrm = normalize(v_world_nrm);
    vec3 right_dir = normalize(v_world_right);
    vec3 fwd_dir = normalize(v_world_fwd);
    float cam_d = length(v_world_pos - CAMERA_POSITION_WORLD);
    float dist_fade = mix(1.0, 0.42, smoothstep(32.0, 160.0, cam_d));

    // Dual-layer seamless GPU normal & foam/caustics sampling (10x faster than procedural noise).
    vec2 wave_nrm_xy;
    float lace_web;
    float micro_bubbles;
    float cloud_breakup;
    float stream_u_m = 0.0;
    float stream_v_m = 0.0;
    float stream_scroll_a = 0.0;
    float stream_scroll_b = 0.0;

    if (u_is_ribbon) {
        // Native spline stream-space UVs: UV.x in [0..1] across channel, UV.y = continuous downstream meters.
        float width_m = max(v_uv2.x, 0.55);
        float center_bow = sin(clamp(UV.x, 0.0, 1.0) * 3.14159265);
        float center_boost = 1.0 + 0.18 * center_bow;
        float u_m = (UV.x - 0.5) * width_m;
        float v_m = UV.y - 0.24 * center_bow;

        // Constant base stream scroll (zero TIME * varying shear!) + variance-normalized dual-phase rapid boost.
        float base_scroll_a = TIME * 0.28;
        float base_scroll_b = TIME * 0.42;
        float extra_spd = max(speed_mps * center_boost - 0.22, 0.0);
        stream_u_m = u_m;
        stream_v_m = v_m;
        stream_scroll_a = base_scroll_a;
        stream_scroll_b = base_scroll_b;
        float cyc = 0.44;
        float p0 = fract(TIME * cyc);
        float p1 = fract(TIME * cyc + 0.5);
        float b = abs(2.0 * p0 - 1.0);
        float w0 = 1.0 - b;
        float w1 = b;
        float wnorm = inversesqrt(max(w0 * w0 + w1 * w1, 1e-4));
        float adv0 = extra_spd * (p0 / cyc);
        float adv1 = extra_spd * (p1 / cyc);

        vec2 uv_a0 = vec2(u_m * 0.24, (v_m - base_scroll_a - adv0) * 0.24);
        vec2 uv_a1 = vec2(u_m * 0.24 + 0.37, (v_m - base_scroll_a - adv1) * 0.24);
        vec2 uv_b0 = vec2(u_m * 0.56 + 0.19, (v_m - base_scroll_b - adv0 * 1.15) * 0.56);
        vec2 uv_b1 = vec2(u_m * 0.56 + 0.61, (v_m - base_scroll_b - adv1 * 1.15) * 0.56);

        vec2 na0 = texture(u_water_normal_a, uv_a0).xy * 2.0 - 1.0;
        vec2 na1 = texture(u_water_normal_a, uv_a1).xy * 2.0 - 1.0;
        vec2 nb0 = texture(u_water_normal_b, uv_b0).xy * 2.0 - 1.0;
        vec2 nb1 = texture(u_water_normal_b, uv_b1).xy * 2.0 - 1.0;
        vec2 na = (na0 * w0 + na1 * w1) * wnorm;
        vec2 nb = (nb0 * w0 + nb1 * w1) * wnorm;

        float rapid_gain = 1.0 + clamp(froude * 0.65, 0.0, 1.25);
        wave_nrm_xy = (na * 0.64 + nb * 0.48) * rapid_gain;

        // Stretch stream foam UVs along flow (v_m slower freq than u_m) so whitewater forms natural
        // elongated downstream plumes and turbulent streaks rather than an isotropic cellular carpet.
        vec2 f_uv0 = vec2(u_m * 0.62, (v_m - base_scroll_a * 1.05 - adv0) * 0.22);
        vec2 f_uv1 = vec2(u_m * 0.62 + 0.43, (v_m - base_scroll_a * 1.05 - adv1) * 0.22);
        vec4 fc0 = texture(u_foam_caustics, f_uv0);
        vec4 fc1 = texture(u_foam_caustics, f_uv1);
        vec4 fc_fine = texture(u_foam_caustics, vec2(u_m * 1.05 + 0.17, (v_m - base_scroll_b * 0.95) * 0.46));

        vec4 fc_mean = vec4(0.32, 0.46, 0.18, 0.50);
        vec4 fc = clamp(fc_mean + ((fc0 - fc_mean) * w0 + (fc1 - fc_mean) * w1) * wnorm, vec4(0.0), vec4(1.0));
        lace_web = clamp(fc.r * 0.62 + fc_fine.r * 0.38, 0.0, 1.0);
        micro_bubbles = clamp(fc.g * 0.52 + fc_fine.g * 0.48, 0.0, 1.0);
        cloud_breakup = fc.a;
    } else {
        // World-space multi-directional scrolling + wind-gust patchiness for alpine lakes & tarns.
        vec2 wp = v_world_pos.xz;
        float gust = 0.52 + 0.48 * texture(u_foam_caustics, wp * 0.022 + vec2(TIME * 0.012, -TIME * 0.009)).a;

        vec2 uv_a = wp * 0.115 + vec2(TIME * 0.036, TIME * 0.021);
        vec2 uv_b = mat2(vec2(0.819, -0.574), vec2(0.574, 0.819)) * (wp * 0.245) + vec2(-TIME * 0.048, TIME * 0.034);
        vec2 uv_c = wp * 0.48 + vec2(TIME * 0.029, -TIME * 0.052);

        vec2 na = texture(u_water_normal_a, uv_a).xy * 2.0 - 1.0;
        vec2 nb = texture(u_water_normal_b, uv_b).xy * 2.0 - 1.0;
        vec2 nc = texture(u_water_normal_b, uv_c).xy * 2.0 - 1.0;

        float shore_lap = (1.0 - smoothstep(0.02, 0.32, depth_m))
                        * sin(depth_m * 24.0 - TIME * 2.4 + texture(u_foam_caustics, wp * 0.18).a * 4.2) * 0.22;
        wave_nrm_xy = (na * 0.58 + nb * 0.44 + nc * 0.22) * gust + vec2(shore_lap, shore_lap * 0.6);

        vec4 fc = texture(u_foam_caustics, wp * 0.22 + vec2(TIME * 0.018, -TIME * 0.014));
        lace_web = fc.r;
        micro_bubbles = fc.g;
        cloud_breakup = fc.a;
    }

    float nrm_strength = u_normal_scale * mix(0.68, 1.35, clamp(froude / 1.35, 0.0, 1.0)) * dist_fade;
    vec3 nrm_perturb = (right_dir * wave_nrm_xy.x + fwd_dir * wave_nrm_xy.y) * nrm_strength;
    vec3 world_nrm = normalize(geom_world_nrm + nrm_perturb);
    vec3 view_nrm = normalize((VIEW_MATRIX * vec4(world_nrm, 0.0)).xyz);

    // Hardware scene depth thickness (Forward+ Reverse-Z & Compatibility safe).
    float water_view_z = -VERTEX.z;
    float base_scene_dist = sample_scene_dist(SCREEN_UV, INV_PROJECTION_MATRIX);
    float base_thickness = max(base_scene_dist - water_view_z, 0.0);

    // Froude-driven whitewater foam + crisp emergent-rock collar & downstream trailing wake.
    // Emergent rock collar fires ONLY where an obstacle protrudes into deeper channel water
    // (depth_m - base_thickness > 0.07 m), never across the entire shallow bed of a narrow rill.
    float obstacle_deficit = max(depth_m - base_thickness, 0.0);
    float rock_collar = (1.0 - smoothstep(0.01, 0.14, base_thickness))
                      * smoothstep(0.07, 0.22, obstacle_deficit)
                      * smoothstep(0.42, 1.15, speed_mps);
    float rock_wake = 0.0;
    if (u_is_ribbon && speed_mps > 0.50 && cam_d < 70.0 && base_thickness > 0.04) {
        vec4 up_view = VIEW_MATRIX * vec4(v_world_pos - fwd_dir * 0.42, 1.0);
        vec4 up_clip = PROJECTION_MATRIX * up_view;
        if (up_clip.w > 0.05) {
            vec2 up_uv = (up_clip.xy / up_clip.w) * 0.5 + 0.5;
            if (up_uv.x > 0.004 && up_uv.x < 0.996 && up_uv.y > 0.004 && up_uv.y < 0.996) {
                float up_thick = sample_scene_dist(up_uv, INV_PROJECTION_MATRIX) - (-up_view.z);
                rock_wake = smoothstep(-0.75, -0.18, up_thick)
                          * (1.0 - smoothstep(-0.04, 0.08, up_thick))
                          * smoothstep(0.50, 1.30, speed_mps) * 0.64;
            }
        }
    }
    float rock_foam = max(rock_collar * 0.88, rock_wake) * smoothstep(0.32, 0.78, lace_web + micro_bubbles * 0.22);

    // Selective patchy whitewater streaks so clear dark-teal water stays dominant even in steep rapids.
    float streak_pat = lace_web * 0.52 + micro_bubbles * 0.20 + cloud_breakup * 0.44;
    float riffle_foam = smoothstep(0.56, 1.02, froude)
                      * smoothstep(0.56, 0.88, streak_pat) * 0.52;
    float rapid_foam = smoothstep(0.92, 1.48, froude)
                     * smoothstep(0.46, 0.82, streak_pat + 0.06 * lace_web) * 0.76;
    float shore_lap_foam = (!u_is_ribbon)
        ? (1.0 - smoothstep(0.008, 0.085, base_thickness)) * smoothstep(0.56, 0.84, lace_web) * 0.30
        : 0.0;
    float bank_taper = u_is_ribbon
        ? smoothstep(0.04, 0.22, UV.x) * (1.0 - smoothstep(0.78, 0.96, UV.x))
        : 1.0;
    float foam_raw = max(max(riffle_foam, rapid_foam), max(rock_foam, shore_lap_foam)) * bank_taper;
    float foam_mask = clamp(foam_raw * smoothstep(0.012, 0.055, max(depth_m, base_thickness)), 0.0, 0.86);

    // True screen-space refraction with strict foreground-bleed guard.
    vec2 view_perturb = (VIEW_MATRIX * vec4(nrm_perturb, 0.0)).xy;
    vec2 refract_offset = view_perturb * clamp(base_thickness * u_refract_strength, 0.002, 0.028) * (1.0 - foam_mask * 0.85);
    vec2 refracted_uv = clamp(SCREEN_UV + refract_offset, vec2(0.001), vec2(0.999));
    float refracted_thickness = sample_scene_dist(refracted_uv, INV_PROJECTION_MATRIX) - water_view_z;
    if (refracted_thickness <= 0.002) {
        refracted_uv = SCREEN_UV;
        refracted_thickness = base_thickness;
    }
    float optical_depth = clamp(refracted_thickness, 0.0, 28.0);
    float silt_t = clamp(speed_mps * 0.16 + clamp(froude - 0.45, 0.0, 1.0) * 0.16, 0.0, 0.45);
    vec3 screen_col = textureLod(screen_tex, refracted_uv, clamp(optical_depth * 0.28 + silt_t * 1.1, 0.0, 2.0)).rgb;

    vec3 view_dir_w = normalize(v_world_pos - CAMERA_POSITION_WORLD);
    vec3 sun_dir = normalize(u_sun_dir);
    float sun_vis = smoothstep(-0.02, 0.08, sun_dir.y);

    // Projected underwater sunlight caustics anchored to refracted riverbed cobbles.
    vec3 caustic_add = vec3(0.0);
    if (optical_depth > 0.02 && optical_depth < 2.2 && foam_mask < 0.85 && sun_vis > 0.01) {
        vec3 bed_off = view_dir_w * min(optical_depth, 2.5);
        float c_env = smoothstep(0.03, 0.16, optical_depth) * (1.0 - smoothstep(0.75, 2.05, optical_depth));
        vec2 c_uv1;
        vec2 c_uv2;
        if (u_is_ribbon) {
            // Stream-space caustics using constant base scroll (eliminates TIME * fwd_dir phase-shear).
            float bu = stream_u_m + dot(bed_off, right_dir);
            float bv = stream_v_m + dot(bed_off, fwd_dir);
            c_uv1 = vec2(bu * 0.38 + TIME * 0.024, (bv - stream_scroll_a) * 0.38);
            c_uv2 = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80)) * vec2(bu * 0.54, (bv - stream_scroll_b * 0.72) * 0.54)
                  + vec2(-TIME * 0.022, TIME * 0.031);
        } else {
            vec3 bed_pos = v_world_pos + bed_off;
            vec2 c_drift = vec2(TIME * 0.055, -TIME * 0.042);
            c_uv1 = bed_pos.xz * 0.38 - c_drift + vec2(TIME * 0.032, -TIME * 0.025);
            c_uv2 = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80)) * (bed_pos.xz * 0.54) - c_drift * 1.25 + vec2(-TIME * 0.028, TIME * 0.041);
        }
        float c1 = texture(u_foam_caustics, c_uv1).b;
        float c2 = texture(u_foam_caustics, c_uv2).b;
        float c_web = clamp((c1 + c2) * 0.58 + min(c1, c2) * 1.35, 0.0, 1.35);
        vec3 caustic_tint = vec3(0.96, 1.06, 0.98) * clamp(u_sun_color, vec3(0.0), vec3(1.25)) * sun_vis;
        caustic_add = screen_col * caustic_tint * c_web * c_env * (1.0 - foam_mask) * u_caustic_strength;
    }

    // True Beer-Lambert optical depth absorption & deep alpine scatter.
    float fog_f = clamp(1.0 - exp(-cam_d * u_fog_density), 0.0, 1.0);
    vec3 extinction = mix(vec3(0.62, 0.24, 0.18), vec3(0.75, 0.42, 0.34), silt_t);
    vec3 transmittance = exp(-optical_depth * extinction);
    float day_scatter = clamp(0.18 + 0.82 * max(sun_dir.y, 0.0) * 1.35, 0.14, 1.0);
    vec3 water_scatter = mix(vec3(0.014, 0.048, 0.058), vec3(0.026, 0.062, 0.066), silt_t) * day_scatter;
    // Apply exponential atmospheric fog only to non-screen surface/volume terms (screen_col already carries scene fog).
    vec3 fogged_scatter = mix(water_scatter, u_fog_color, fog_f);
    vec3 refracted_col = (screen_col + caustic_add * (1.0 - fog_f)) * transmittance + fogged_scatter * (1.0 - transmittance);

    float ndv = clamp(dot(world_nrm, -view_dir_w), 0.0, 1.0);
    float fresnel = 0.02 + 0.98 * pow(1.0 - ndv, 5.0);

    // Lightweight screen-space reflection march for alpine lakes & calm forest streams so surrounding peaks & pines mirror cleanly.
    vec3 ssr_col = vec3(0.0);
    float ssr_hit = 0.0;
    float ssr_weight = u_ssr_strength * (1.0 - smoothstep(0.36, 0.95, froude)) * (1.0 - foam_mask);
    if (ssr_weight > 0.04 && fresnel > 0.04 && cam_d < 420.0) {
        vec3 v_dir = normalize(VERTEX);
        vec3 v_refl = reflect(v_dir, view_nrm);
        if (v_refl.z < -0.02) {
            float march_t = 0.45;
            float prev_t = 0.0;
            for (int step_i = 0; step_i < 16; step_i++) {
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
                    // Two-step midpoint refinement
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
                    float edge_fade = smoothstep(0.005, 0.08, hit_uv.x) * smoothstep(0.995, 0.92, hit_uv.x)
                                    * smoothstep(0.005, 0.08, hit_uv.y) * smoothstep(0.995, 0.92, hit_uv.y);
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

    // Physical energy-conserving reflection: live sky gradient blended cleanly with custom SSR (zero double IBL).
    vec3 refl_w = reflect(view_dir_w, world_nrm);
    vec3 sky_refl = mix(u_sky_horizon, u_sky_zenith, pow(max(refl_w.y, 0.0), 0.55));
    sky_refl *= mix(0.68, 1.0, smoothstep(-0.22, 0.06, refl_w.y));
    vec3 refl_col = mix(mix(sky_refl, ssr_col, clamp(ssr_hit, 0.0, 1.0)), u_fog_color, fog_f);
    vec3 water_col = mix(refracted_col, refl_col, fresnel);

    // Crisp analytical GGX sun specular sparkle across sunlit ripples.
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
    float spec_f = 0.02 + 0.98 * pow(1.0 - vdh, 5.0);
    float k_g = (rough + 1.0) * (rough + 1.0) * 0.125;
    float g_v = ndv / max(ndv * (1.0 - k_g) + k_g, 1e-4);
    float g_l = ndl / max(ndl * (1.0 - k_g) + k_g, 1e-4);
    float ggx_spec = (ggx_d * spec_f * g_v * g_l) / max(4.0 * ndv * ndl, 1e-4);
    water_col += u_sun_color * min(ggx_spec * ndl, 5.0) * sun_vis * (1.0 - foam_mask * 0.85) * (1.0 - fog_f);

    // Crisp aerated whitewater crests shaded with diffuse sun wrap + sky ambient + aerial fog (zero double-fog via unshaded+fog_disabled).
    vec3 aerated_tint = vec3(0.44, 0.68, 0.74);
    vec3 whitewater_col = vec3(0.94, 0.96, 0.98);
    vec3 foam_col = mix(aerated_tint, whitewater_col, smoothstep(0.16, 0.50, foam_mask));
    vec3 foam_lit = mix(foam_col * (u_sky_horizon * 0.48 + u_sun_color * (0.28 + 0.72 * ndl)), u_fog_color, fog_f);

    vec3 final_col = mix(water_col, foam_lit, foam_mask);
    ALBEDO = final_col;

    float bank_feather = u_is_ribbon
        ? (smoothstep(0.0, 0.13, UV.x) * smoothstep(1.0, 0.87, UV.x))
        : 1.0;
    float shore_soft = smoothstep(0.0, u_is_ribbon ? 0.035 : 0.055, max(base_thickness, depth_m * 0.30));
    ALPHA = clamp(edge_alpha * bank_feather * shore_soft, 0.0, 1.0);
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
        mat.SetShaderParameter("u_is_ribbon", isRibbon);
        mat.SetShaderParameter("u_normal_scale", isRibbon ? 0.24f : 0.17f);
        mat.SetShaderParameter("u_refract_strength", isRibbon ? 0.038f : 0.032f);
        mat.SetShaderParameter("u_caustic_strength", isRibbon ? 0.90f : 0.82f);
        mat.SetShaderParameter("u_ssr_strength", isRibbon ? 0.55f : 0.76f);
        mat.SetShaderParameter("u_sun_dir", new Vector3(0.45f, 0.72f, 0.52f).Normalized());
        mat.SetShaderParameter("u_sun_color", new Vector3(1.15f, 1.08f, 0.96f));
        mat.SetShaderParameter("u_sky_zenith", new Vector3(0.16f, 0.36f, 0.68f));
        mat.SetShaderParameter("u_sky_horizon", new Vector3(0.55f, 0.70f, 0.84f));
        mat.SetShaderParameter("u_fog_color", new Vector3(0.52f, 0.66f, 0.82f));
        mat.SetShaderParameter("u_fog_density", 0.00028f);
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
        wetMat.SetShaderParameter("u_albedo_color", new Color(0.50f, 0.49f, 0.47f));
        wetMat.SetShaderParameter("u_uv_scale", Vector2.One);
        wetMat.SetShaderParameter("u_uv_offset", Vector2.Zero);
        wetMat.SetShaderParameter("u_is_rock", 1.0f);
        wetMat.SetShaderParameter("u_is_scree", 0.0f);
        wetMat.SetShaderParameter("u_rock_harm", 1.0f);
        wetMat.SetShaderParameter("u_has_normal", 0.0f);
        wetMat.SetShaderParameter("u_has_roughness", 0.0f);
        wetMat.SetShaderParameter("u_has_ao", 0.0f);
        wetMat.SetShaderParameter("u_blend_height", 0.14f);
        wetMat.SetShaderParameter("u_roughness", 0.24f);
        wetMat.SetShaderParameter("u_specular", 0.58f);
        wetMat.SetShaderParameter("u_wet_rock", 1.0f);
        return wetMat;
    }

    private static ArrayMesh BuildWaterSeepMesh(ShaderMaterial material)
    {
        int num = 161;
        Vector3[] array = new Vector3[num];
        Vector3[] array2 = new Vector3[num];
        Vector2[] array3 = new Vector2[num];
        Vector2[] array4 = new Vector2[num];
        array[0] = Vector3.Zero;
        array2[0] = Vector3.Up;
        array3[0] = new Vector2(0.5f, 0.5f);
        array4[0] = new Vector2(0f, 0f);
        int num2 = 1;
        for (int i = 1; i <= 5; i++)
        {
            float num3 = (float)i / 5f;
            for (int j = 0; j < 32; j++)
            {
                float num4 = (float)j * ((float)Math.PI / 16f);
                float num5 = 0.85f + 0.15f * MathF.Sin(3f * num4) + 0.08f * MathF.Cos(5f * num4 + 1.2f);
                float num6 = num5 * num3;
                float num7 = num6 * MathF.Cos(num4);
                float num8 = num6 * MathF.Sin(num4);
                array[num2] = new Vector3(num7, 0f, num8);
                array2[num2] = Vector3.Up;
                array3[num2] = new Vector2(0.5f + num7 * 0.5f, 0.5f + num8 * 0.5f);
                array4[num2] = new Vector2(num3, num4 / ((float)Math.PI * 2f));
                num2++;
            }
        }
        int num9 = 288;
        int[] array5 = new int[num9 * 3];
        int num10 = 0;
        for (int k = 0; k < 32; k++)
        {
            int num11 = (k + 1) % 32;
            array5[num10++] = 0;
            array5[num10++] = 1 + num11;
            array5[num10++] = 1 + k;
        }
        for (int l = 1; l < 5; l++)
        {
            int num12 = 1 + (l - 1) * 32;
            int num13 = 1 + l * 32;
            for (int m = 0; m < 32; m++)
            {
                int num14 = (m + 1) % 32;
                int num15 = num12 + m;
                int num16 = num12 + num14;
                int num17 = num13 + num14;
                int num18 = num13 + m;
                array5[num10++] = num15;
                array5[num10++] = num16;
                array5[num10++] = num17;
                array5[num10++] = num15;
                array5[num10++] = num17;
                array5[num10++] = num18;
            }
        }
        global::Godot.Collections.Array array6 = new global::Godot.Collections.Array();
        array6.Resize(13);
        array6[0] = array;
        array6[1] = array2;
        array6[4] = array3;
        array6[5] = array4;
        array6[12] = array5;
        ArrayMesh arrayMesh = new ArrayMesh();
        arrayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, array6, null, null, (Mesh.ArrayFormat)0L);
        arrayMesh.SurfaceSetMaterial(0, material);
        return arrayMesh;
    }

    private static MeshAsset TryLoadOptionalGltfAsset(string resPath, bool largestOnly = false)
    {
        string path = ProjectSettings.GlobalizePath(resPath);
        if (!System.IO.File.Exists(path))
        {
            return null;
        }
        return LoadGltfAsset(resPath, largestOnly);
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

    private static MeshAsset LoadGltfAsset(string resPath, bool largestOnly = false, float alphaScissor = 0.42f)
    {
        List<(Mesh, Transform3D)> list = ExtractGltfParts(resPath, alphaScissor);
        if (list.Count == 0)
        {
            return CreateFallbackBoxAsset();
        }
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

    private static MeshAsset LoadConiferTree()
    {
        MeshAsset meshAsset = LoadGltfAsset("res://assets/models/pine_tree_1/scene.gltf");
        meshAsset.RootPlungeM = 0f;
        foreach (var part in meshAsset.Parts)
        {
            Mesh item = part.Mesh;
            for (int i = 0; i < item.GetSurfaceCount(); i++)
            {
                if (item.SurfaceGetMaterial(i) is StandardMaterial3D standardMaterial3D)
                {
                    if (standardMaterial3D.ResourceName.Contains("Tree_1", StringComparison.OrdinalIgnoreCase) || standardMaterial3D.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor)
                    {
                        standardMaterial3D.AlbedoColor = new Color(0.5f, 0.64f, 0.44f);
                        standardMaterial3D.Roughness = 0.88f;
                        standardMaterial3D.MetallicSpecular = 0.2f;
                    }
                    else if (standardMaterial3D.Transparency == BaseMaterial3D.TransparencyEnum.Disabled)
                    {
                        standardMaterial3D.AlbedoColor = new Color(0.58f, 0.54f, 0.5f);
                        standardMaterial3D.Uv1Scale = new Vector3(2.5f, 6f, 1f);
                        standardMaterial3D.Roughness = 0.94f;
                        standardMaterial3D.NormalScale = 1.6f;
                        standardMaterial3D.MetallicSpecular = 0.08f;
                    }
                }
            }
        }
        return meshAsset;
    }

    private static void ApplyFurrowedConiferBark(MeshAsset legacyPine, MeshAsset[] coniferVariants)
    {
        if (legacyPine == null || coniferVariants == null)
        {
            return;
        }
        StandardMaterial3D standardMaterial3D = null;
        for (int i = 1; i < coniferVariants.Length; i++)
        {
            if (standardMaterial3D != null)
            {
                break;
            }
            MeshAsset meshAsset = coniferVariants[i];
            if (meshAsset == null)
            {
                continue;
            }
            foreach (var part in meshAsset.Parts)
            {
                Mesh item = part.Mesh;
                for (int j = 0; j < item.GetSurfaceCount(); j++)
                {
                    if (item.SurfaceGetMaterial(j) is StandardMaterial3D { Transparency: BaseMaterial3D.TransparencyEnum.Disabled, AlbedoTexture: not null } standardMaterial3D2)
                    {
                        standardMaterial3D = standardMaterial3D2;
                        break;
                    }
                }
                if (standardMaterial3D != null)
                {
                    break;
                }
            }
        }
        if (standardMaterial3D == null)
        {
            return;
        }
        foreach (var part2 in legacyPine.Parts)
        {
            Mesh item2 = part2.Mesh;
            for (int k = 0; k < item2.GetSurfaceCount(); k++)
            {
                if (item2.SurfaceGetMaterial(k) is StandardMaterial3D { Transparency: BaseMaterial3D.TransparencyEnum.Disabled } standardMaterial3D3 && !standardMaterial3D3.ResourceName.Contains("Tree_1", StringComparison.OrdinalIgnoreCase))
                {
                    standardMaterial3D3.AlbedoTexture = standardMaterial3D.AlbedoTexture;
                    if (standardMaterial3D.NormalEnabled && standardMaterial3D.NormalTexture != null)
                    {
                        standardMaterial3D3.NormalEnabled = true;
                        standardMaterial3D3.NormalTexture = standardMaterial3D.NormalTexture;
                    }
                    standardMaterial3D3.RoughnessTexture = standardMaterial3D.RoughnessTexture;
                    standardMaterial3D3.RoughnessTextureChannel = standardMaterial3D.RoughnessTextureChannel;
                    standardMaterial3D3.OrmTexture = standardMaterial3D.OrmTexture;
                    standardMaterial3D3.AOEnabled = standardMaterial3D.AOEnabled;
                    standardMaterial3D3.AOTexture = standardMaterial3D.AOTexture;
                    standardMaterial3D3.AOTextureChannel = standardMaterial3D.AOTextureChannel;
                    standardMaterial3D3.AOLightAffect = standardMaterial3D.AOLightAffect;
                    standardMaterial3D3.AlbedoColor = new Color(0.58f, 0.54f, 0.5f);
                    standardMaterial3D3.Uv1Scale = new Vector3(2.5f, 6f, 1f);
                    standardMaterial3D3.Roughness = 0.94f;
                    standardMaterial3D3.NormalScale = 1.6f;
                    standardMaterial3D3.MetallicSpecular = 0.08f;
                }
            }
        }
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
                        // Realistic Colorado summer aspen olive-yellow-green (softens neon lime-green to blend with conifers)
                        standardMaterial3D.AlbedoColor = new Color(0.86f, 0.84f, 0.66f);
                        standardMaterial3D.Roughness = 0.88f;
                        standardMaterial3D.MetallicSpecular = 0.12f;
                        standardMaterial3D.BacklightEnabled = true;
                        standardMaterial3D.Backlight = new Color(0.36f, 0.40f, 0.18f);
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
        MeshAsset meshAsset = BakeRebasedAsset(list);
        meshAsset.RootPlungeM = rootPlungeM;
        return meshAsset;
    }

    private static MeshAsset LoadDeadSnag()
    {
        List<(Mesh, Transform3D)> list = ExtractGltfParts("res://assets/models/pine_tree_1/pine_tree_1_snag.glb", 0.42f, forceAlphaScissor: false, "Tree_1");
        if (list.Count == 0)
        {
            return CreateFallbackBoxAsset();
        }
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
                TintMeshMaterials(item, new Color(0.96f, 0.95f, 0.93f));
                list2.Add((item, item2));
            }
        }
        if (list2.Count == 0)
        {
            return CreateFallbackBoxAsset();
        }
        MeshAsset meshAsset = BakeRebasedAsset(list2);
        meshAsset.RootPlungeM = 0f;
        return meshAsset;
    }

    private static MeshAsset[] LoadFlatGltfVariants(string resPath, Color albedoMultiplier)
    {
        List<(Mesh, Transform3D)> list = ExtractGltfParts(resPath);
        if (list.Count == 0)
        {
            return new MeshAsset[1] { CreateFallbackBoxAsset() };
        }
        MeshAsset[] array = new MeshAsset[list.Count];
        HashSet<Material> visited = new HashSet<Material>();
        for (int i = 0; i < list.Count; i++)
        {
            var (mesh, transform3D) = list[i];
            TintMeshMaterials(mesh, albedoMultiplier, visited);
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

    private static MeshAsset[] LoadFoliageVariants(string resPath, float alphaScissor = 0.42f, bool forceAlphaScissor = false, string excludeNameSubstr = null, int blackThreshold = 20, int rampWidth = 18, float brighten = 1f)
    {
        List<(Mesh, Transform3D)> list = ExtractGltfParts(resPath, alphaScissor, forceAlphaScissor, excludeNameSubstr);
        FilterLowPolyCards(list, 20);
        if (list.Count == 0)
        {
            return System.Array.Empty<MeshAsset>();
        }
        ApplyDarkKeyToRawParts(list, blackThreshold, rampWidth, brighten);
        MeshAsset[] array = new MeshAsset[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            array[i] = BakeRebasedAsset(new List<(Mesh, Transform3D)> { list[i] });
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
        var customList = new List<MeshAsset>();
        foreach (string p in customPaths)
        {
            MeshAsset a = TryLoadOptionalGltfAsset(p);
            if (a != null)
                customList.Add(a);
        }
        if (customList.Count > 0)
            return customList.ToArray();

        var list = new List<MeshAsset>();
        List<(Mesh Mesh, Transform3D ToRoot)> raw = ExtractGltfParts(
            "res://assets/models/grass_medium_02/grass_medium_02.gltf",
            alphaScissor: 0.42f,
            forceAlphaScissor: true,
            excludeNameSubstr: null);
        FilterLowPolyCards(raw, minVertices: 20);
        ApplyDarkKeyToRawParts(raw, blackThreshold: 20, rampWidth: 18, brighten: 1.0f);
        for (int i = 0; i < raw.Count; i++)
            list.Add(BakeRebasedAsset(new List<(Mesh, Transform3D)> { raw[i] }));
        return list.ToArray();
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
            MeshAsset a = TryLoadOptionalGltfAsset(p);
            if (a != null)
                list.Add(a);
        }
        return list.ToArray();
    }

    private static List<(Mesh Mesh, Transform3D ToRoot)> ExtractGltfParts(string resPath, float alphaScissor = 0.42f, bool forceAlphaScissor = false, string excludeNameSubstr = null)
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
                    value = GenerateHardwareLods(mesh);
                    NormalizeGltfMaterials(value, alphaScissor, forceAlphaScissor);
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

    private static Mesh GenerateHardwareLods(Mesh mesh)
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
        int num = 0;
        for (int i = 0; i < surfaceCount; i++)
        {
            num += arrayMesh.SurfaceGetArrayLen(i);
        }
        if (num <= 200)
        {
            return mesh;
        }
        try
        {
            ImporterMesh importerMesh = new ImporterMesh();
            for (int j = 0; j < surfaceCount; j++)
            {
                Mesh.PrimitiveType primitiveType = arrayMesh.SurfaceGetPrimitiveType(j);
                if (primitiveType != Mesh.PrimitiveType.Triangles)
                {
                    return mesh;
                }
                global::Godot.Collections.Array array = arrayMesh.SurfaceGetArrays(j);
                if (array == null || array.Count == 0)
                {
                    return mesh;
                }
                importerMesh.AddSurface(primitiveType, array, null, null, arrayMesh.SurfaceGetMaterial(j), arrayMesh.SurfaceGetName(j), 0uL);
            }
            importerMesh.GenerateLods(Mathf.DegToRad(60f), Mathf.DegToRad(60f), new global::Godot.Collections.Array());
            ArrayMesh mesh2 = importerMesh.GetMesh();
            if (mesh2 != null && mesh2.GetSurfaceCount() == surfaceCount)
            {
                return mesh2;
            }
        }
        catch
        {
        }
        return mesh;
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

    private static MeshAsset BakeRebasedAsset(List<(Mesh Mesh, Transform3D ToRoot)> parts)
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
        float num7 = (num + num4) * 0.5f;
        float num8 = (num3 + num6) * 0.5f;
        Transform3D transform3D = new Transform3D(Basis.Identity, new Vector3(0f - num7, 0f - num2, 0f - num8));
        List<(Mesh, Transform3D)> list = new List<(Mesh, Transform3D)>(parts.Count);
        foreach (var (item3, transform3D2) in parts)
        {
            list.Add((item3, transform3D * transform3D2));
        }
        float x = MathF.Max(0.005f, num4 - num);
        float num9 = MathF.Max(0.005f, num5 - num2);
        float num10 = MathF.Max(0.005f, num6 - num3);
        return new MeshAsset
        {
            Parts = list,
            NativeHeightM = num9,
            NativeSpanM = MathF.Max(x, num10),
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

    private static MeshAsset CreateFallbackBoxAsset()
    {
        BoxMesh item = new BoxMesh
        {
            Size = Vector3.One
        };
        return new MeshAsset
        {
            Parts = new List<(Mesh, Transform3D)> { (item, new Transform3D(Basis.Identity, new Vector3(0f, 0.5f, 0f))) },
            NativeHeightM = 1f,
            NativeSpanM = 1f,
            NativeSizeM = Vector3.One
        };
    }

    private static ImageTexture LoadHdriTexture(string resPath)
    {
        Image image = LoadImageFile(resPath);
        if (image == null)
        {
            return null;
        }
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

    private static ShaderMaterial BuildTerrainMaterial()
    {
        Texture2DArray albedoArr = BuildGroundTextureArray("_diff.jpg", new Color(0.35f, 0.42f, 0.28f));
        Texture2DArray normalArr = BuildGroundTextureArray("_nor.jpg", new Color(0.5f, 0.5f, 1.0f));
        TerrainAlbedoArray = albedoArr;
        TerrainNormalArray = normalArr;

        var shader = new Shader
        {
            Code = @"
shader_type spatial;
render_mode cull_back, diffuse_burley, specular_schlick_ggx;

uniform sampler2DArray albedo_arr : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2DArray normal_arr : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform float u_snow_cover = 0.0;

varying vec4 v_w0;
varying vec4 v_w1;
varying vec3 v_world_norm;
varying vec3 v_world_pos;
varying vec3 v_tri_pos;
varying vec2 v_eco;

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

void pick_lichen_species(float id, out vec3 col, out float active) {
    if (id < 0.22) {
        col = vec3(0.30, 0.42, 0.045);
        active = 1.0;
    } else if (id < 0.34) {
        col = vec3(0.52, 0.13, 0.018);
        active = 1.0;
    } else if (id < 0.54) {
        col = vec3(0.34, 0.39, 0.31);
        active = 1.0;
    } else if (id < 0.64) {
        col = vec3(0.055, 0.055, 0.058);
        active = 1.0;
    } else {
        col = vec3(0.0);
        active = 0.0;
    }
}

void eval_voronoi_lichen(vec3 p, float world_ny, float keep, vec3 lichen_alb, out vec3 out_col, out float out_mask) {
    // Colorado granite weathering crust (organic, zero repeating tile pattern):
    // 1) Matte mid-value weathered stone-grey patina (muting warm pinkish-tan granite without bright white blotches).
    // 2) Fine black micro-speckling (prothallus / Umbilicaria) across exposed weathered surfaces.
    // 3) Fine lacy sulfur-chartreuse map lichen (Rhizocarpon, 1-3.5 cm) embedded inside the crust.
    // 4) Occasional localized sunny-face amber-ochre flecks (Caloplaca).
    float expose_slope = smoothstep(0.14, 0.52, world_ny);
    // Irrationally rotated secondary coordinate breaks any axis-aligned noise grid
    vec3 pr = vec3(
        p.x * 0.78 - p.z * 0.62 + p.y * 0.18,
        p.y * 0.84 + p.x * 0.37 - p.z * 0.40,
        p.z * 0.74 + p.x * 0.54 + p.y * 0.39
    );
    float macro_a = fbm4(p * 0.55 + vec3(4.2, 1.8, 7.3));
    float macro_b = fbm4(pr * 1.65 + vec3(1.5, 6.4, 2.9));
    float macro_c = fbm4(p * 4.3 + pr * 1.9 + vec3(8.1, 2.7, 5.4));
    float raw_patch = macro_a * 0.48 + macro_b * 0.34 + macro_c * 0.18;
    float crust_env = smoothstep(0.28, 0.58, raw_patch) * expose_slope * keep;
    if (crust_env <= 0.002) {
        out_col = vec3(0.0);
        out_mask = 0.0;
        return;
    }

    vec3 w_fine = vec3(
        fbm4(pr * 8.7 + vec3(1.7, 5.2, 8.3)),
        fbm4(p  * 11.3 + vec3(6.4, 2.1, 3.9)),
        fbm4(pr * 9.1 + vec3(3.8, 8.7, 1.4))
    ) - vec3(0.5);

    float gran_med = fbm4(pr * 18.0 + w_fine * 1.6);
    float gran_hi  = vnoise3(p * 52.0 + w_fine * 2.4);
    float gran_vhi = vnoise3(pr * 108.0 + vec3(3.1, 7.7, 2.3));
    float grain = gran_med * 0.42 + gran_hi * 0.36 + gran_vhi * 0.22;

    // 1. Subtle matte weathered stone-grey patina (never chalky white, zero tiled texture pattern)
    float sage_tint = smoothstep(0.42, 0.76, fbm4(pr * 1.15 + vec3(2.8, 7.9, 4.1)));
    float ash_var = smoothstep(0.22, 0.68, macro_b * 0.55 + gran_med * 0.45);
    float ash_mask = crust_env * ash_var * 0.62;
    vec3 ash_lo = mix(vec3(0.165, 0.165, 0.158), vec3(0.180, 0.195, 0.168), sage_tint);
    vec3 ash_hi = mix(vec3(0.245, 0.244, 0.228), vec3(0.260, 0.278, 0.236), sage_tint);
    vec3 ash_col = mix(ash_lo, ash_hi, grain);

    // 2. Crisp fine black salt-and-pepper micro-speckling (Umbilicaria / dark prothallus)
    float blk_field = fbm4(pr * 29.0 + w_fine * 1.9) * 0.50 + gran_hi * 0.34 + gran_vhi * 0.16;
    float blk_density = smoothstep(0.26, 0.72, fbm4(p * 1.95 + vec3(7.1, 2.3, 5.6)));
    float blk_mask = smoothstep(0.56, 0.64, blk_field + (blk_density - 0.5) * 0.18) * crust_env * 0.84;
    vec3 blk_col = mix(vec3(0.036, 0.036, 0.034), vec3(0.072, 0.071, 0.066), gran_vhi);

    // 3. Fine lacy sulfur-chartreuse map lichen (Rhizocarpon geographicum, 1-3.5 cm clusters)
    float map_colony = smoothstep(0.46, 0.68, fbm4(pr * 1.75 + vec3(9.1, 3.4, 2.2)) * 0.60
                                           + fbm4(p * 5.2 + w_fine * 0.7) * 0.40);
    float map_grain = fbm4(pr * 27.0 + w_fine * 1.7) * 0.52 + gran_hi * 0.34 + gran_vhi * 0.14;
    float map_speck = smoothstep(0.55, 0.61, map_grain + (map_colony - 0.5) * 0.22);
    float map_mask = map_speck * map_colony * smoothstep(0.22, 0.56, world_ny) * keep * 0.90;
    float map_rim = smoothstep(0.49, 0.56, map_grain + (map_colony - 0.5) * 0.22) * (1.0 - map_speck) * map_colony * keep * 0.52;
    vec3 map_col = mix(vec3(0.21, 0.245, 0.065), vec3(0.34, 0.385, 0.102), gran_hi);

    // 4. Localized sunny-face amber-orange flecks (Caloplaca / Xanthoria clusters)
    float och_zone = smoothstep(0.50, 0.68, fbm4(pr * 0.78 + vec3(13.7, 4.1, 8.9)) * 0.62
                                          + fbm4(p * 3.8 + w_fine * 0.6) * 0.38);
    float och_grain = fbm4(p * 25.0 - w_fine * 1.6) * 0.54 + gran_hi * 0.32 + gran_vhi * 0.14;
    float och_mask = smoothstep(0.53, 0.59, och_grain + (och_zone - 0.5) * 0.24)
                   * och_zone * smoothstep(0.24, 0.56, world_ny) * keep * 0.90;
    vec3 och_col = mix(vec3(0.38, 0.16, 0.032), vec3(0.54, 0.24, 0.048), gran_hi);

    // Layer order: weathered stone-grey patina -> black micro-speckle -> chartreuse map lichen -> localized ochre flecks
    float m_total = ash_mask;
    vec3 col = ash_col;

    float blk_all = clamp(blk_mask + map_rim, 0.0, 0.88);
    if (blk_all > 0.001) {
        float w_b = blk_all / max(m_total + blk_all - m_total * blk_all, 0.001);
        col = mix(col, blk_col, clamp(w_b, 0.0, 1.0));
        m_total = clamp(m_total + blk_all * (1.0 - m_total), 0.0, 0.90);
    }
    if (map_mask > 0.001) {
        float w_m = map_mask / max(m_total + map_mask - m_total * map_mask, 0.001);
        col = mix(col, map_col, clamp(w_m, 0.0, 1.0));
        m_total = clamp(m_total + map_mask * (1.0 - m_total), 0.0, 0.92);
    }
    if (och_mask > 0.001) {
        float w_o = och_mask / max(m_total + och_mask - m_total * och_mask, 0.001);
        col = mix(col, och_col, clamp(w_o, 0.0, 1.0));
        m_total = clamp(m_total + och_mask * (1.0 - m_total), 0.0, 0.92);
    }

    // Preserve underlying micro-grain without stamping tiled texture patches
    float micro_tex = 0.90 + 0.20 * dot(lichen_alb, vec3(0.3333));
    out_col = col * micro_tex;
    out_mask = clamp(m_total, 0.0, 0.88);
}

vec3 hash23(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yxz + 33.33);
    return fract((p3.xxy + p3.yzz) * p3.zyx);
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
    n1.xy = transpose(R1) * n1.xy;

    vec3 h2 = hash23(i2);
    float ang2 = h2.z * 6.2831853;
    float c2 = cos(ang2);
    float s2 = sin(ang2);
    mat2 R2 = mat2(vec2(c2, s2), vec2(-s2, c2));
    vec2 uv2 = R2 * uv_w + h2.xy;
    float jit2 = mix(0.91, 1.09, fract((h2.x * 19.31 + h2.y * 37.13) * 7.13));
    vec3 a2 = textureGrad(albedo_arr, vec3(uv2, layer), R2 * duv_dx, R2 * duv_dy).rgb * jit2;
    vec3 n2 = textureGrad(normal_arr, vec3(uv2, layer), R2 * duv_dx, R2 * duv_dy).rgb * 2.0 - 1.0;
    n2.xy = transpose(R2) * n2.xy;

    vec3 h3 = hash23(i3);
    float ang3 = h3.z * 6.2831853;
    float c3 = cos(ang3);
    float s3 = sin(ang3);
    mat2 R3 = mat2(vec2(c3, s3), vec2(-s3, c3));
    vec2 uv3 = R3 * uv_w + h3.xy;
    float jit3 = mix(0.91, 1.09, fract((h3.x * 19.31 + h3.y * 37.13) * 7.13));
    vec3 a3 = textureGrad(albedo_arr, vec3(uv3, layer), R3 * duv_dx, R3 * duv_dy).rgb * jit3;
    vec3 n3 = textureGrad(normal_arr, vec3(uv3, layer), R3 * duv_dx, R3 * duv_dy).rgb * 2.0 - 1.0;
    n3.xy = transpose(R3) * n3.xy;

    out_alb = a1 * bw.x + a2 * bw.y + a3 * bw.z;
    vec3 n_mix = normalize(n1 * bw.x + n2 * bw.y + n3 * bw.z);
    out_nrm = n_mix * 0.5 + 0.5;
}

void sample_ground_layer(
    vec2 uv, vec2 duv_dx, vec2 duv_dy,
    vec2 uv_macro, vec2 duv_m_dx, vec2 duv_m_dy,
    float macro_w, float stoch_w, float layer,
    out vec3 out_alb, out vec3 out_nrm) {
    if (stoch_w >= 0.998) {
        sample_stochastic_layer(uv, duv_dx, duv_dy, layer, out_alb, out_nrm);
        return;
    }
    vec3 a_far = mix(textureGrad(albedo_arr, vec3(uv, layer), duv_dx, duv_dy).rgb,
                     textureGrad(albedo_arr, vec3(uv_macro, layer), duv_m_dx, duv_m_dy).rgb, macro_w);
    vec3 n_far = mix(textureGrad(normal_arr, vec3(uv, layer), duv_dx, duv_dy).rgb,
                     textureGrad(normal_arr, vec3(uv_macro, layer), duv_m_dx, duv_m_dy).rgb, macro_w);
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

void sample_rock_triplanar(
    vec3 tri_pos, vec3 tri_w,
    vec2 uv_x, vec2 uv_y, vec2 uv_z,
    vec2 dx_x, vec2 dy_x,
    vec2 dx_y, vec2 dy_y,
    vec2 dx_z, vec2 dy_z,
    out vec3 out_alb, out vec3 out_nrm) {
    vec3 tw = max(tri_w - vec3(0.12), vec3(0.0));
    tw /= max(tw.x + tw.y + tw.z, 0.0001);

    mat2 macro_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
    vec3 alb_acc = vec3(0.0);
    vec3 nrm_acc = vec3(0.0);

    if (tw.x > 0.0001) {
        vec3 a_t, n_t;
        sample_stochastic_layer(uv_x, dx_x, dy_x, 2.0, a_t, n_t);
        vec2 muv = (macro_rot * uv_x) * 0.13 + vec2(0.37, 0.71);
        vec3 a_m = textureGrad(albedo_arr, vec3(muv, 2.0), (macro_rot * dx_x) * 0.13, (macro_rot * dy_x) * 0.13).rgb;
        alb_acc += mix(a_t, a_m, 0.24) * tw.x;
        nrm_acc += n_t * tw.x;
    }
    if (tw.y > 0.0001) {
        vec3 a_t, n_t;
        sample_stochastic_layer(uv_y, dx_y, dy_y, 2.0, a_t, n_t);
        vec2 muv = (macro_rot * uv_y) * 0.13 + vec2(0.53, 0.19);
        vec3 a_m = textureGrad(albedo_arr, vec3(muv, 2.0), (macro_rot * dx_y) * 0.13, (macro_rot * dy_y) * 0.13).rgb;
        alb_acc += mix(a_t, a_m, 0.24) * tw.y;
        nrm_acc += n_t * tw.y;
    }
    if (tw.z > 0.0001) {
        vec3 a_t, n_t;
        sample_stochastic_layer(uv_z, dx_z, dy_z, 2.0, a_t, n_t);
        vec2 muv = (macro_rot * uv_z) * 0.13 + vec2(0.17, 0.83);
        vec3 a_m = textureGrad(albedo_arr, vec3(muv, 2.0), (macro_rot * dx_z) * 0.13, (macro_rot * dy_z) * 0.13).rgb;
        alb_acc += mix(a_t, a_m, 0.24) * tw.z;
        nrm_acc += n_t * tw.z;
    }

    // Steeply dipping diagonal (~60 deg) granite joint/fracture planes (zero horizontal Y-strata bands)
    vec3 jp_local = vec3(
        tri_pos.x * 0.78 + tri_pos.y * 0.62,
        tri_pos.y * 0.30 - tri_pos.x * 0.45 + tri_pos.z * 0.42,
        tri_pos.z * 0.80 - tri_pos.y * 0.60
    );
    float warp_r = vnoise3(tri_pos * 0.085) * 2.2 + vnoise3(tri_pos * 0.24) * 0.75;
    float joint_ridge = 1.0 - abs(vnoise3(jp_local * 0.16 + vec3(warp_r * 0.35)) * 2.0 - 1.0);
    float frac1 = vnoise3(jp_local * 0.19 + vec3(warp_r * 0.4));
    float frac2 = vnoise3(tri_pos * 0.48 + vec3(frac1 * 1.3));
    float crack = 1.0 - smoothstep(0.0, 0.14, abs(frac1 - 0.5) * 0.65 + abs(frac2 - 0.5) * 0.35);
    float rock_mod = mix(0.86, 1.14, clamp(joint_ridge * 0.40 + frac1 * 0.38 + frac2 * 0.22, 0.0, 1.0));
    rock_mod = clamp(rock_mod * mix(1.0, 0.86, crack * 0.60), 0.84, 1.14);

    out_alb = alb_acc * rock_mod;
    out_nrm = normalize(nrm_acc * 2.0 - 1.0) * 0.5 + 0.5;
}

void vertex() {
    v_w0 = COLOR;
    v_w1 = CUSTOM0;
    v_world_norm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_tri_pos = vec3(UV.x * 8.0, VERTEX.y, UV.y * 8.0);
    v_eco = UV2;
}

void fragment() {
    vec4 w0 = max(v_w0, vec4(0.0));
    vec4 w1 = max(v_w1, vec4(0.0));
    float total = w0.x + w0.y + w0.z + w0.w + w1.x + w1.y + w1.z + w1.w;
    float inv = total > 0.0001 ? 1.0 / total : 1.0;
    w0 *= inv;
    w1 *= inv;

    // Height-based organic splat transition blending: wherever two or more terrain surfaces
    // meet (0 < w < 1), warp & sharpen the boundary using multi-scale world-space rock/tuft/scree
    // relief so transitions read as natural interlocking clumps, stones & crevices instead of
    // straight 1-meter airbrushed vertex gradients!
    float w_max_raw = max(max(max(w0.x, w0.y), max(w0.z, w0.w)), max(max(w1.x, w1.y), max(w1.z, w1.w)));
    if (w_max_raw < 0.995) {
        vec3 wp_t = v_world_pos;
        float t_macro = fbm4(wp_t * 0.28 + vec3(2.1, 0.4, 5.7));       // ~3.5m organic drift edge
        float t_mid   = fbm4(wp_t * 1.15 + vec3(8.3, 1.2, 3.1));       // ~0.9m grass-clump / boulder-apron lobes
        float t_fine  = vnoise3(wp_t * 5.5) * 0.6 + vnoise3(wp_t * 14.0) * 0.4; // ~10-20cm pebble/blade interlock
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

        // Apply multi-scale edge perturbation strictly to active layers (smoothly weighted so distant LOD stays clean)
        float trans_str = mix(0.56, 0.30, smoothstep(45.0, 180.0, length(v_world_pos - CAMERA_POSITION_WORLD)));
        vec4 act0 = smoothstep(vec4(0.0), vec4(0.06), w0);
        vec4 act1 = smoothstep(vec4(0.0), vec4(0.06), w1);
        vec4 eff0 = w0 + act0 * (h0 * trans_str);
        vec4 eff1 = w1 + act1 * (h1 * trans_str);
        float eff_max = max(max(max(eff0.x, eff0.y), max(eff0.z, eff0.w)), max(max(eff1.x, eff1.y), max(eff1.z, eff1.w)));
        // Crisp 0.20 blend window: soft enough to avoid pixel aliasing, sharp enough to eliminate muddy airbrushing!
        float win = 0.22;
        vec4 bw0 = max(eff0 - vec4(eff_max - win), vec4(0.0)) * act0;
        vec4 bw1 = max(eff1 - vec4(eff_max - win), vec4(0.0)) * act1;
        float bsum = bw0.x + bw0.y + bw0.z + bw0.w + bw1.x + bw1.y + bw1.z + bw1.w;
        if (bsum > 0.0001) {
            w0 = bw0 / bsum;
            w1 = bw1 / bsum;
        }
    }

    float v_cam_dist = length(v_world_pos - CAMERA_POSITION_WORLD);
    float macro_w = 0.24 * smoothstep(6.0, 22.0, v_cam_dist);
    float stoch_w = 1.0 - smoothstep(35.0, 50.0, v_cam_dist);

    vec2 uv_base = UV * 4.2;
    vec2 uv_duff = UV * 5.2;
    vec2 uv_micro = UV * 13.5;
    vec2 uv_macro = vec2(UV.x * 0.8 - UV.y * 0.6, UV.x * 0.6 + UV.y * 0.8) * 0.88;
    vec2 duv_b_dx = dFdx(uv_base);
    vec2 duv_b_dy = dFdy(uv_base);
    vec2 duv_d_dx = dFdx(uv_duff);
    vec2 duv_d_dy = dFdy(uv_duff);
    vec2 duv_mi_dx = dFdx(uv_micro);
    vec2 duv_mi_dy = dFdy(uv_micro);
    vec2 duv_m_dx = dFdx(uv_macro);
    vec2 duv_m_dy = dFdy(uv_macro);

    vec2 tri_uv_x = v_tri_pos.zy * 0.45;
    vec2 tri_uv_y = v_tri_pos.xz * 0.45;
    vec2 tri_uv_z = v_tri_pos.xy * 0.45;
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
    mat2 lichen_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
    vec2 lichen_uv2_x = (lichen_rot * v_tri_pos.zy) * 0.62;
    vec2 lichen_uv2_y = (lichen_rot * v_tri_pos.xz) * 0.62;
    vec2 lichen_uv2_z = (lichen_rot * v_tri_pos.xy) * 0.62;
    vec2 dl2x_dx = dFdx(lichen_uv2_x);
    vec2 dl2x_dy = dFdy(lichen_uv2_x);
    vec2 dl2y_dx = dFdx(lichen_uv2_y);
    vec2 dl2y_dy = dFdy(lichen_uv2_y);
    vec2 dl2z_dx = dFdx(lichen_uv2_z);
    vec2 dl2z_dy = dFdy(lichen_uv2_z);
    vec3 tri_w = pow(abs(v_world_norm), vec3(4.0));
    tri_w /= max(tri_w.x + tri_w.y + tri_w.z, 0.0001);
    bool use_tri = abs(v_world_norm.y) < 0.88;

    vec2 mw_p = v_tri_pos.xz * 0.014;
    float mw1 = sin(mw_p.x * 1.13 + mw_p.y * 0.71 + 0.6 * cos(mw_p.y * 1.29 - mw_p.x * 0.53));
    float mw2 = cos(mw_p.y * 1.37 - mw_p.x * 0.89 + 0.5 * sin(mw_p.x * 1.41 + mw_p.y * 0.67));
    float macro_raw = 0.92 + 0.10 * (mw1 * 0.55 + mw2 * 0.45);
    float macro = mix(macro_raw, 1.0, smoothstep(220.0, 400.0, v_cam_dist));

    vec3 alb = vec3(0.0);
    vec3 nrm = vec3(0.0);
    float rgh = 0.0;

    if (w0.x > 0.001) {
        vec3 a, n;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 0.0, a, n);
        vec3 ma, mn;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 8.0, ma, mn);
        float meadow_var = fbm4(v_tri_pos * 0.085 + vec3(3.7, 1.1, 6.2));
        vec3 meadow_tint = mix(vec3(0.30, 0.44, 0.21), vec3(0.40, 0.50, 0.24), smoothstep(0.28, 0.72, meadow_var));
        a = mix(a, ma, 0.14) * meadow_tint;
        n = normalize(mix(n, mn, 0.18) * 2.0 - 1.0) * 0.5 + 0.5;
        // Under forest canopy shade, break continuous green lawn into dry Colorado pine-floor dirt/needles + grass patches!
        float wood_shade = clamp(v_eco.y, 0.0, 1.0);
        if (wood_shade > 0.04) {
            vec3 da, dn;
            sample_ground_layer(uv_duff, duv_d_dx, duv_d_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 10.0, da, dn);
            float dl_w = dot(da, vec3(0.299, 0.587, 0.114));
            vec3 dry_litter = mix(vec3(dl_w), da, 0.30) * vec3(0.22, 0.19, 0.15);
            float patch_open = smoothstep(0.26, 0.72, fbm4(v_tri_pos * 0.48 + vec3(4.2, 1.1, 7.3)));
            float litter_mix = smoothstep(0.10, 0.65, wood_shade) * mix(0.45, 0.88, patch_open);
            a = mix(a, dry_litter, litter_mix);
            n = normalize(mix(n, dn, litter_mix * 0.75) * 2.0 - 1.0) * 0.5 + 0.5;
        }
        alb += a * w0.x;
        nrm += n * w0.x;
        rgh += 0.92 * w0.x;
    }
    if (w0.y > 0.001) {
        vec3 a, n;
        sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 1.0, a, n);
        float dl_y = dot(a, vec3(0.299, 0.587, 0.114));
        a = mix(vec3(dl_y), a, 0.24) * vec3(0.205, 0.198, 0.184);
        alb += a * w0.y;
        nrm += n * w0.y;
        rgh += 0.94 * w0.y;
    }
    float snow_warp = (fbm4(v_tri_pos * 0.0085) - 0.5) * 95.0 + (fbm4(v_tri_pos * 0.022) - 0.5) * 42.0;
    float steep_snow_ok = smoothstep(0.76, 0.86, v_world_norm.y);
    float high_elev_snow = smoothstep(175.0, 235.0, v_world_pos.y + snow_warp);
    float bowl_snow = smoothstep(0.80, 0.90, v_world_norm.y) * smoothstep(155.0, 215.0, v_world_pos.y + snow_warp * 0.75);
    float snow_w = w0.w * max(high_elev_snow * steep_snow_ok, bowl_snow);
    float exposed_rock_from_snow = max(w0.w - snow_w, 0.0);
    float alpine_gravel = smoothstep(95.0, 140.0, v_world_pos.y);

    bool need_rock = (w0.z > 0.001) || (exposed_rock_from_snow > 0.001) || (w1.x > 0.001 && (alpine_gravel > 0.002 || v_world_norm.y < 0.85));
    vec3 rock_alb_base = vec3(0.0);
    vec3 rock_nrm_base = vec3(0.5, 0.5, 1.0);
    if (need_rock) {
        sample_rock_triplanar(
            v_tri_pos, tri_w,
            tri_uv_x, tri_uv_y, tri_uv_z,
            dtx_dx, dtx_dy,
            dty_dx, dty_dy,
            dtz_dx, dtz_dy,
            rock_alb_base, rock_nrm_base);
    }

    if (w0.z > 0.001) {
        vec3 lifted_rock = pow(max(rock_alb_base, vec3(0.002)), vec3(0.55)) * vec3(0.65, 0.565, 0.515);
        float c_feld = smoothstep(0.26, 0.74, fbm4(v_tri_pos * 0.26 + vec3(4.1, 1.3, 7.9)));
        float c_mica = vnoise3(v_tri_pos * 34.0) * 0.55 + vnoise3(v_tri_pos * 78.0) * 0.45;
        vec3 base_granite = mix(vec3(0.30, 0.285, 0.272), vec3(0.40, 0.328, 0.290), c_feld);
        vec3 a = mix(base_granite, lifted_rock * mix(vec3(0.92, 0.94, 0.97), vec3(1.10, 0.96, 0.90), c_feld), 0.66);
        float close_granite = 1.0 - smoothstep(10.0, 32.0, v_cam_dist);
        a *= mix(1.0, 0.76 + 0.48 * c_mica, close_granite * 0.62);
        vec3 n = rock_nrm_base;

        float rock_rgh = 0.88;
        float lichen_elev_keep = 1.0 - smoothstep(165.0, 210.0, v_world_pos.y);
        float lichen_keep = (1.0 - smoothstep(110.0, 210.0, v_cam_dist)) * smoothstep(0.25, 0.65, w0.z) * lichen_elev_keep;
        if (lichen_keep > 0.002 && v_world_norm.y > 0.12) {
            vec3 la1 = textureGrad(albedo_arr, vec3(lichen_uv_x, 9.0), dlx_dx, dlx_dy).rgb * tri_w.x
                     + textureGrad(albedo_arr, vec3(lichen_uv_y, 9.0), dly_dx, dly_dy).rgb * tri_w.y
                     + textureGrad(albedo_arr, vec3(lichen_uv_z, 9.0), dlz_dx, dlz_dy).rgb * tri_w.z;
            vec3 la2 = textureGrad(albedo_arr, vec3(lichen_uv2_x, 9.0), dl2x_dx, dl2x_dy).rgb * tri_w.x
                     + textureGrad(albedo_arr, vec3(lichen_uv2_y, 9.0), dl2y_dx, dl2y_dy).rgb * tri_w.y
                     + textureGrad(albedo_arr, vec3(lichen_uv2_z, 9.0), dl2z_dx, dl2z_dy).rgb * tri_w.z;
            vec3 lichen_alb = mix(la1, la2, 0.42);
            vec3 ln1 = textureGrad(normal_arr, vec3(lichen_uv_x, 9.0), dlx_dx, dlx_dy).rgb * tri_w.x
                     + textureGrad(normal_arr, vec3(lichen_uv_y, 9.0), dly_dx, dly_dy).rgb * tri_w.y
                     + textureGrad(normal_arr, vec3(lichen_uv_z, 9.0), dlz_dx, dlz_dy).rgb * tri_w.z;
            vec3 ln2 = textureGrad(normal_arr, vec3(lichen_uv2_x, 9.0), dl2x_dx, dl2x_dy).rgb * tri_w.x
                     + textureGrad(normal_arr, vec3(lichen_uv2_y, 9.0), dl2y_dx, dl2y_dy).rgb * tri_w.y
                     + textureGrad(normal_arr, vec3(lichen_uv2_z, 9.0), dl2z_dx, dl2z_dy).rgb * tri_w.z;
            vec3 ln = mix(ln1, ln2, 0.42);

            vec3 lichen_col;
            float lichen_any;
            float rock_crevice_ok = smoothstep(0.045, 0.115, dot(a, vec3(0.299, 0.587, 0.114)));
            eval_voronoi_lichen(v_tri_pos, v_world_norm.y, lichen_keep * rock_crevice_ok, lichen_alb, lichen_col, lichen_any);
            a = mix(a, lichen_col, lichen_any);
            n = mix(n, ln, lichen_any * 0.72);
            rock_rgh = mix(rock_rgh, 0.94, lichen_any);
        }

        alb += a * w0.z;
        nrm += n * w0.z;
        rgh += rock_rgh * w0.z;
    }
    if (snow_w > 0.001) {
        vec3 a = mix(textureGrad(albedo_arr, vec3(uv_base, 3.0), duv_b_dx, duv_b_dy).rgb,
                     textureGrad(albedo_arr, vec3(uv_macro, 3.0), duv_m_dx, duv_m_dy).rgb, macro_w);
        vec3 n = mix(textureGrad(normal_arr, vec3(uv_base, 3.0), duv_b_dx, duv_b_dy).rgb,
                     textureGrad(normal_arr, vec3(uv_macro, 3.0), duv_m_dx, duv_m_dy).rgb, macro_w);
        alb += a * snow_w;
        nrm += n * snow_w;
        rgh += 0.55 * snow_w;
    }
    if (exposed_rock_from_snow > 0.001) {
        vec3 lifted_rock = pow(max(rock_alb_base, vec3(0.002)), vec3(0.55)) * vec3(0.65, 0.565, 0.515);
        float c_feld = smoothstep(0.26, 0.74, fbm4(v_tri_pos * 0.26 + vec3(4.1, 1.3, 7.9)));
        float c_mica = vnoise3(v_tri_pos * 34.0) * 0.55 + vnoise3(v_tri_pos * 78.0) * 0.45;
        vec3 base_granite = mix(vec3(0.30, 0.285, 0.272), vec3(0.40, 0.328, 0.290), c_feld);
        vec3 a = mix(base_granite, lifted_rock * mix(vec3(0.92, 0.94, 0.97), vec3(1.10, 0.96, 0.90), c_feld), 0.66);
        float close_granite = 1.0 - smoothstep(10.0, 32.0, v_cam_dist);
        a *= mix(1.0, 0.76 + 0.48 * c_mica, close_granite * 0.62);
        vec3 n = rock_nrm_base;
        alb += a * exposed_rock_from_snow;
        nrm += n * exposed_rock_from_snow;
        rgh += 0.89 * exposed_rock_from_snow;
    }
    if (w1.x > 0.001) {
        vec3 a = vec3(0.0);
        vec3 n = vec3(0.0);
        if (use_tri) {
            vec3 tw_g = max(tri_w - vec3(0.12), vec3(0.0));
            tw_g /= max(tw_g.x + tw_g.y + tw_g.z, 0.0001);
            if (tw_g.x > 0.0001) {
                vec3 ax, nx;
                sample_ground_layer(tri_uv_x, dtx_dx, dtx_dy, tri_uv_x * 0.21, dtx_dx * 0.21, dtx_dy * 0.21, macro_w, stoch_w, 4.0, ax, nx);
                a += ax * tw_g.x;
                n += nx * tw_g.x;
            }
            if (tw_g.y > 0.0001) {
                vec3 ay, ny;
                sample_ground_layer(tri_uv_y, dty_dx, dty_dy, tri_uv_y * 0.21, dty_dx * 0.21, dty_dy * 0.21, macro_w, stoch_w, 4.0, ay, ny);
                a += ay * tw_g.y;
                n += ny * tw_g.y;
            }
            if (tw_g.z > 0.0001) {
                vec3 az, nz;
                sample_ground_layer(tri_uv_z, dtz_dx, dtz_dy, tri_uv_z * 0.21, dtz_dx * 0.21, dtz_dy * 0.21, macro_w, stoch_w, 4.0, az, nz);
                a += az * tw_g.z;
                n += nz * tw_g.z;
            }
            n = normalize(n * 2.0 - 1.0) * 0.5 + 0.5;
        } else {
            sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 4.0, a, n);
        }
        float gl = dot(a, vec3(0.299, 0.587, 0.114));
        float gv_m = fbm4(v_tri_pos * 0.14 + vec3(2.3, 0.7, 5.1));
        float gv_s = fbm4(v_tri_pos * 0.58 + vec3(7.1, 1.9, 3.4));
        float gv_feld = smoothstep(0.26, 0.74, fbm4(v_tri_pos * 0.24 + vec3(4.1, 1.3, 7.9)));
        // Exact same Colorado pinkish-tan / silvery-grey decomposed granite as the boulders & rock faces!
        vec3 grav_granite = mix(vec3(0.205, 0.194, 0.184), vec3(0.275, 0.232, 0.206), gv_feld);
        a = mix(grav_granite, vec3(gl) * mix(vec3(0.42, 0.40, 0.38), vec3(0.50, 0.43, 0.38), gv_feld), 0.46) * mix(0.80, 1.20, gv_m * 0.60 + gv_s * 0.40);
        float steep_rock = 1.0 - smoothstep(0.72, 0.84, v_world_norm.y);
        float gravel_rock_mix = max(steep_rock * 0.82, alpine_gravel * 0.55);
        if (gravel_rock_mix > 0.002) {
            vec3 lifted_rock = pow(max(rock_alb_base, vec3(0.002)), vec3(0.55)) * vec3(0.65, 0.565, 0.515);
            vec3 unified_rock = mix(vec3(0.34, 0.30, 0.275), lifted_rock, 0.66);
            a = mix(a, unified_rock, gravel_rock_mix);
            n = mix(n, rock_nrm_base, gravel_rock_mix * 0.65);
        }
        // Crisp stone-edge micro-contrast & deep cobble-shadow relief on close gravel/scree
        float close_scree = 1.0 - smoothstep(12.0, 36.0, v_cam_dist);
        if (close_scree > 0.002) {
            vec3 sn = n * 2.0 - 1.0;
            float slope_n = length(sn.xy);
            float stone_crevice = smoothstep(0.18, 0.65, slope_n);
            a *= mix(1.0, mix(1.16, 0.64, stone_crevice * 0.80), close_scree);
            n = normalize(vec3(sn.xy * mix(1.0, 1.55, close_scree), max(sn.z, 0.14))) * 0.5 + 0.5;
        }
        alb += a * w1.x;
        nrm += n * w1.x;
        rgh += 0.92 * w1.x;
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
        // Mix dark damp stream-bed cobbles & granite gravel into the wet creek silt
        vec3 c_a, c_n;
        sample_ground_layer(uv_base * 1.15, duv_b_dx * 1.15, duv_b_dy * 1.15, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 4.0, c_a, c_n);
        float cobble_m = smoothstep(0.28, 0.72, fbm4(v_tri_pos * 0.85 + vec3(3.1, 0.4, 7.7)));
        float damp_var = fbm4(v_tri_pos * 0.36 + vec3(1.9, 0.2, 5.4));
        vec3 wet_mud = a * vec3(0.15, 0.128, 0.105);
        vec3 wet_cob = c_a * vec3(0.145, 0.132, 0.118);
        a = mix(wet_mud, wet_cob, cobble_m * 0.62) * mix(0.76, 1.16, damp_var);
        n = normalize(mix(n, c_n, cobble_m * 0.62) * 2.0 - 1.0) * 0.5 + 0.5;
        // Damp earthy satin roughness (0.52..0.72) — zero fake mirror puddles on convex hills/saddles!
        float mud_rgh = mix(0.52, 0.74, damp_var * 0.65 + cobble_m * 0.35);

        alb += a * w1.w;
        nrm += n * w1.w;
        rgh += mud_rgh * w1.w;
    }

    float wood_w = w0.x + w0.y;
    float duff_mask = 0.0;
    float moss_mask = 0.0;
    if (wood_w > 0.002) {
        float m_n1 = 0.5 + 0.5 * (sin(v_tri_pos.x * 0.18 + 0.7 * cos(v_tri_pos.z * 0.21)) * 0.5
                                + cos(v_tri_pos.z * 0.16 - 0.6 * sin(v_tri_pos.x * 0.19)) * 0.5);
        float m_n2 = 0.5 + 0.5 * (sin(v_tri_pos.x * 0.72 - v_tri_pos.z * 0.65)
                                * cos(v_tri_pos.z * 0.68 + v_tri_pos.x * 0.54));
        float m_fbm = fbm4(v_tri_pos * 0.42 + vec3(4.7, 1.2, 8.3));
        float canopy_shade = clamp(v_eco.y, 0.0, 1.0);
        float trunk_prox = clamp(1.0 - v_eco.x, 0.0, 1.0);

        float duff_patch = clamp(m_n1 * 0.35 + m_n2 * 0.25 + m_fbm * 0.40, 0.0, 1.0);
        float dirt_bias = clamp(w0.y / max(wood_w, 0.001), 0.0, 1.0);
        duff_mask = clamp(
            w0.y * smoothstep(0.12, 0.58, canopy_shade * 1.05 + trunk_prox * 0.85 + dirt_bias * 0.34 + (duff_patch - 0.24) * 0.62),
            0.0, 0.92);

        float moss_patch = clamp(m_n1 * 0.40 + m_n2 * 0.20 + m_fbm * 0.40, 0.0, 1.0);
        float needle_suppress = 1.0 - smoothstep(0.32, 0.74, duff_mask);
        float damp_zone = smoothstep(0.12, 0.55, canopy_shade) * (1.0 - smoothstep(0.35, 0.78, trunk_prox));
        // Colorado semi-arid mountain forest floors do not grow wet green moss carpets;
        // keep moss minimal (~6% max) so conifer floors read as dry pine needles, dirt, rocks, and patchy grass.
        moss_mask = clamp(
            wood_w * smoothstep(0.68, 0.88, moss_patch) * damp_zone * needle_suppress,
            0.0, 0.06);
        if (moss_mask > 0.002) {
            vec3 moss_alb, moss_nrm;
            sample_ground_layer(uv_base, duv_b_dx, duv_b_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 8.0, moss_alb, moss_nrm);
            moss_alb *= vec3(0.54, 0.66, 0.42);
            alb = mix(alb, moss_alb, moss_mask);
            nrm = mix(nrm, moss_nrm, moss_mask);
            rgh = mix(rgh, 0.94, moss_mask);
        }

        if (duff_mask > 0.002) {
            vec3 duff_alb, duff_nrm;
            sample_ground_layer(uv_duff, duv_d_dx, duv_d_dy, uv_macro, duv_m_dx, duv_m_dy, macro_w, stoch_w, 10.0, duff_alb, duff_nrm);
            // Layered pine needle decomposition: dark humus -> weathered grey-tan needles -> fresh cinnamon needles
            float dfl = dot(duff_alb, vec3(0.299, 0.587, 0.114));
            float decomp_n = fbm4(v_tri_pos * 1.85 + vec3(6.2, 1.7, 3.9));
            float needle_fleck = vnoise3(v_tri_pos * 34.0) * 0.55 + vnoise3(v_tri_pos * 74.0) * 0.45;
            vec3 old_humus = vec3(0.11, 0.095, 0.078) * (0.75 + 0.50 * dfl);
            vec3 weathered_tan = mix(vec3(dfl), duff_alb, 0.28) * vec3(0.28, 0.255, 0.215);
            vec3 fresh_needle = vec3(0.195, 0.150, 0.105) * (0.76 + 0.48 * needle_fleck);
            vec3 layered_duff = mix(old_humus, weathered_tan, smoothstep(0.25, 0.62, decomp_n));
            layered_duff = mix(layered_duff, fresh_needle, smoothstep(0.56, 0.80, needle_fleck * 0.60 + decomp_n * 0.40) * 0.58);
            alb = mix(alb, layered_duff, duff_mask);
            nrm = mix(nrm, duff_nrm, duff_mask);
            rgh = mix(rgh, 0.96, duff_mask);
        }

        float far_forest_mask = smoothstep(250.0, 320.0, v_cam_dist)
                              * clamp(wood_w, 0.0, 1.0)
                              * (1.0 - smoothstep(138.0, 152.0, v_world_pos.y));
        alb = mix(alb, alb * vec3(0.28, 0.34, 0.26), far_forest_mask * 0.78);

        float far_forest = smoothstep(250.0, 360.0, v_cam_dist)
                         * clamp(wood_w, 0.0, 1.0)
                         * (1.0 - smoothstep(138.0, 154.0, v_world_pos.y));
        if (far_forest > 0.002) {
            // Non-axis-aligned domain-warped conifer-canopy mottling (eliminates 64m vertex grid)
            vec2 fp = v_tri_pos.xz * 0.022;
            vec2 fw = vec2(
                sin(fp.x * 0.83 + fp.y * 1.19),
                cos(fp.y * 0.91 - fp.x * 1.07)
            ) * 0.65;
            vec2 fc = fp + fw;
            float fn1 = 0.5 + 0.5 * sin(fc.x * 1.37 + fc.y * 0.89 + 0.6 * cos(fc.y * 1.43 - fc.x * 0.71));
            float fn2 = 0.5 + 0.5 * cos(fc.x * 2.91 - fc.y * 2.33 + 0.5 * sin(fc.x * 3.17 + fc.y * 2.61));
            float fn3 = 0.5 + 0.5 * sin(v_tri_pos.x * 0.23 - v_tri_pos.z * 0.19 + 0.8 * cos(v_tri_pos.z * 0.27 + v_tri_pos.x * 0.14));
            float canopy_mottle = fn1 * 0.45 + fn2 * 0.35 + fn3 * 0.20;
            vec3 canopy_col = vec3(0.032, 0.054, 0.028) * (0.68 + 0.58 * canopy_mottle);
            canopy_col = mix(canopy_col, vec3(0.018, 0.032, 0.016), smoothstep(0.55, 0.85, fn1) * 0.42);
            alb = mix(alb, canopy_col, far_forest * 0.88);
            nrm = mix(nrm, vec3(0.5, 0.5, 1.0), far_forest * 0.68);
            rgh = mix(rgh, 0.97, far_forest);
        }
    }

    // Break up smooth green turf carpet on meadow grass (w0.x) with thatched litter & blade-scale micro-relief
    float close_grass = (1.0 - smoothstep(7.0, 24.0, v_cam_dist)) * clamp(w0.x, 0.0, 1.0);
    if (close_grass > 0.002) {
        float tg1 = fbm4(v_tri_pos * 3.8 + vec3(2.1, 0.5, 6.4));
        float tg2 = vnoise3(v_tri_pos * 19.0 + vec3(5.3, 1.2, 8.7));
        float tg3 = vnoise3(v_tri_pos * 46.0);
        float thatch = tg1 * 0.40 + tg2 * 0.35 + tg3 * 0.25;
        // Dry straw/thatch flecks + dark blade-crown micro-shadows so grass tufts root naturally into uneven turf
        vec3 dry_thatch = vec3(0.24, 0.21, 0.12);
        vec3 crown_dark = alb * vec3(0.56, 0.62, 0.50);
        float dry_m = smoothstep(0.60, 0.78, tg1 * 0.55 + tg2 * 0.45) * close_grass * 0.42;
        float shadow_m = smoothstep(0.42, 0.16, thatch) * close_grass * 0.58;
        alb = mix(alb, dry_thatch, dry_m);
        alb = mix(alb, crown_dark, shadow_m);
        alb *= mix(1.0, 0.76 + 0.48 * tg3, close_grass * 0.55);
        vec3 g_det_n = textureGrad(normal_arr, vec3(uv_micro * 1.1, 8.0), duv_mi_dx * 1.1, duv_mi_dy * 1.1).rgb * 2.0 - 1.0;
        vec3 n_gb = nrm * 2.0 - 1.0;
        nrm = normalize(vec3(n_gb.xy + g_det_n.xy * (close_grass * 0.72), max(n_gb.z, 0.10))) * 0.5 + 0.5;
    }

    float close_floor = (1.0 - smoothstep(8.0, 26.0, v_cam_dist)) * clamp(w0.y + duff_mask + moss_mask, 0.0, 1.0);
    if (close_floor > 0.002) {
        float mg1 = vnoise3(v_tri_pos * 14.0);
        float mg2 = vnoise3(v_tri_pos * 38.0);
        float micro_grain = mg1 * 0.55 + mg2 * 0.45;
        vec3 micro_nrm = mix(
            textureGrad(normal_arr, vec3(uv_micro, 10.0), duv_mi_dx, duv_mi_dy).rgb,
            textureGrad(normal_arr, vec3(uv_micro, 1.0), duv_mi_dx, duv_mi_dy).rgb,
            clamp(w0.y, 0.0, 1.0) * 0.5);
        vec3 n_base = nrm * 2.0 - 1.0;
        vec3 n_det = micro_nrm * 2.0 - 1.0;
        n_base = normalize(vec3(n_base.xy + n_det.xy * (close_floor * 0.62), max(n_base.z, 0.08)));
        nrm = n_base * 0.5 + 0.5;
        alb *= mix(1.0, 0.74 + 0.50 * micro_grain, close_floor * 0.76);
    }

    // Mid-far mountain & bare hillside detail: covers rock (w0.z), snow-rock (w0.w),
    // gravel/talus (w1.x), AND bare dirt/scree slopes (w0.y) on hillsides so NO mountain
    // face ever mipmaps into smooth flat beige clay or puffy golf-ball dimples!
    // Cover ALL mid-far mountain faces using world-space coordinates (v_world_pos)
    // so FarRing & distant LOD chunks have crisp fractured granite matching 3D boulders!
    float steep_hill_w = (w0.y + w0.x) * (1.0 - smoothstep(0.84, 0.97, v_world_norm.y)) * smoothstep(16.0, 48.0, v_world_pos.y);
    float alpine_w = clamp(w0.z + w0.w + w1.x + steep_hill_w, 0.0, 1.0);
    float mid_far_alpine = smoothstep(38.0, 115.0, v_cam_dist)
                         * smoothstep(10.0, 32.0, v_world_pos.y + snow_warp * 0.06)
                         * smoothstep(0.05, 0.28, alpine_w);
    if (mid_far_alpine > 0.002) {
        vec3 wp = v_world_pos;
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

        vec3 alb1 = vec3(0.0); vec3 nrm1 = vec3(0.0);
        vec3 alb2 = vec3(0.0); vec3 nrm2 = vec3(0.0);
        vec3 alb3 = vec3(0.0); vec3 nrm3 = vec3(0.0);
        if (tw_m.x > 0.001) {
            alb1 += textureGrad(albedo_arr, vec3(ux1, 2.0), dFdx(ux1), dFdy(ux1)).rgb * tw_m.x;
            nrm1 += (textureGrad(normal_arr, vec3(ux1, 2.0), dFdx(ux1), dFdy(ux1)).rgb * 2.0 - 1.0) * tw_m.x;
            alb2 += textureGrad(albedo_arr, vec3(ux2, 2.0), dFdx(ux2), dFdy(ux2)).rgb * tw_m.x;
            vec3 nx2 = textureGrad(normal_arr, vec3(ux2, 2.0), dFdx(ux2), dFdy(ux2)).rgb * 2.0 - 1.0;
            nx2.xy = transpose(rot1) * nx2.xy; nrm2 += nx2 * tw_m.x;
            alb3 += textureGrad(albedo_arr, vec3(ux3, 2.0), dFdx(ux3), dFdy(ux3)).rgb * tw_m.x;
            vec3 nx3 = textureGrad(normal_arr, vec3(ux3, 2.0), dFdx(ux3), dFdy(ux3)).rgb * 2.0 - 1.0;
            nx3.xy = transpose(rot2) * nx3.xy; nrm3 += nx3 * tw_m.x;
        }
        if (tw_m.y > 0.001) {
            alb1 += textureGrad(albedo_arr, vec3(uy1, 2.0), dFdx(uy1), dFdy(uy1)).rgb * tw_m.y;
            nrm1 += (textureGrad(normal_arr, vec3(uy1, 2.0), dFdx(uy1), dFdy(uy1)).rgb * 2.0 - 1.0) * tw_m.y;
            alb2 += textureGrad(albedo_arr, vec3(uy2, 2.0), dFdx(uy2), dFdy(uy2)).rgb * tw_m.y;
            vec3 ny2 = textureGrad(normal_arr, vec3(uy2, 2.0), dFdx(uy2), dFdy(uy2)).rgb * 2.0 - 1.0;
            ny2.xy = transpose(rot1) * ny2.xy; nrm2 += ny2 * tw_m.y;
            alb3 += textureGrad(albedo_arr, vec3(uy3, 2.0), dFdx(uy3), dFdy(uy3)).rgb * tw_m.y;
            vec3 ny3 = textureGrad(normal_arr, vec3(uy3, 2.0), dFdx(uy3), dFdy(uy3)).rgb * 2.0 - 1.0;
            ny3.xy = transpose(rot2) * ny3.xy; nrm3 += ny3 * tw_m.y;
        }
        if (tw_m.z > 0.001) {
            alb1 += textureGrad(albedo_arr, vec3(uz1, 2.0), dFdx(uz1), dFdy(uz1)).rgb * tw_m.z;
            nrm1 += (textureGrad(normal_arr, vec3(uz1, 2.0), dFdx(uz1), dFdy(uz1)).rgb * 2.0 - 1.0) * tw_m.z;
            alb2 += textureGrad(albedo_arr, vec3(uz2, 2.0), dFdx(uz2), dFdy(uz2)).rgb * tw_m.z;
            vec3 nz2 = textureGrad(normal_arr, vec3(uz2, 2.0), dFdx(uz2), dFdy(uz2)).rgb * 2.0 - 1.0;
            nz2.xy = transpose(rot1) * nz2.xy; nrm2 += nz2 * tw_m.z;
            alb3 += textureGrad(albedo_arr, vec3(uz3, 2.0), dFdx(uz3), dFdy(uz3)).rgb * tw_m.z;
            vec3 nz3 = textureGrad(normal_arr, vec3(uz3, 2.0), dFdx(uz3), dFdy(uz3)).rgb * 2.0 - 1.0;
            nz3.xy = transpose(rot2) * nz3.xy; nrm3 += nz3 * tw_m.z;
        }

        float d_mid = smoothstep(95.0, 260.0, v_cam_dist);
        float d_far = smoothstep(220.0, 720.0, v_cam_dist);
        vec3 photo_rock = mix(mix(alb1, alb2, mix(0.32, 0.72, d_mid)), alb3, d_far * 0.68);
        vec3 photo_n_raw = mix(mix(nrm1, nrm2, mix(0.32, 0.70, d_mid)), nrm3, d_far * 0.62);

        // True angular fractured granite slabs & shadow crevices (Voronoi edge distance d2 - d1!)
        vec3 p_m = wp * 0.009;
        vec3 w_m = vec3(fbm4(p_m + vec3(3.1, 7.2, 1.8)), fbm4(p_m + vec3(9.4, 2.5, 6.3)), fbm4(p_m + vec3(5.2, 8.9, 4.1))) - vec3(0.5);
        vec3 crag_p1 = vec3(wp.x * 0.042 + wp.y * 0.025, wp.y * 0.055, wp.z * 0.042 - wp.y * 0.022) + w_m * 0.55;
        vec3 crag_p2 = vec3(wp.x * 0.115 - wp.y * 0.045, wp.y * 0.13,  wp.z * 0.115 + wp.y * 0.040) + w_m * 0.35;
        vec2 vor1 = voronoi3_edge(crag_p1); // .x = true angular rock joint edge!
        vec2 vor2 = voronoi3_edge(crag_p2);
        float slab_crack = (1.0 - smoothstep(0.015, 0.12, vor1.x)) * 0.58 + (1.0 - smoothstep(0.015, 0.10, vor2.x)) * 0.42;
        float slab_tone  = vor1.y * 0.58 + vor2.y * 0.42;

        float talus_streak = fbm4(vec3(wp.x * 0.034, wp.y * 0.0085, wp.z * 0.034) + w_m * 0.55);
        float fine_scree   = fbm4(wp * 0.22);
        float rock_l = dot(photo_rock, vec3(0.299, 0.587, 0.114));
        float steep_cliff = 1.0 - smoothstep(0.54, 0.84, v_world_norm.y);
        float feldspar = smoothstep(0.28, 0.72, fbm4(p_m * 1.6 + vec3(8.2, 1.4, 11.7)));

        // Match mountain granite palette DIRECTLY to the 3D boulders sitting on it!
        vec3 cool_granite = vec3(0.22, 0.215, 0.212);
        vec3 rose_granite = vec3(0.305, 0.252, 0.222);
        vec3 slab_base = mix(cool_granite, rose_granite, feldspar * 0.80);
        vec3 photo_lit = pow(max(photo_rock, vec3(0.004)), vec3(0.72)) * vec3(0.42, 0.375, 0.340)
                       * mix(vec3(0.92, 0.94, 0.97), vec3(1.10, 0.96, 0.88), feldspar);
        vec3 mountain_rock = mix(slab_base, photo_lit, 0.56);
        // Real sunlit-vs-shadowed rock facet contrast so the mountain reads as craggy bedrock, not flat clay!
        mountain_rock *= mix(0.66, 1.28, slab_tone) * mix(0.82, 1.18, talus_streak);
        mountain_rock = mix(mountain_rock, mountain_rock * vec3(0.28, 0.30, 0.34), clamp(slab_crack * (0.58 + 0.42 * steep_cliff), 0.0, 0.76));

        // Colorado sunlit mountain benches: dry olive-buff alpine grass & scattered dark evergreen pine clusters
        float veg_elev = smoothstep(14.0, 32.0, wp.y) * (1.0 - smoothstep(145.0, 200.0, wp.y));
        float veg_slope = smoothstep(0.58, 0.84, v_world_norm.y);
        float grass_patch = fbm4(wp * 0.022 + w_m * 0.85) * 0.58 + fbm4(wp * 0.09) * 0.42;
        float grass_mask = veg_elev * veg_slope * smoothstep(0.38, 0.66, grass_patch) * (1.0 - steep_cliff * 0.78);
        vec3 dry_buff_grass = mix(vec3(0.115, 0.132, 0.068), vec3(0.175, 0.165, 0.095), fine_scree * 0.5 + talus_streak * 0.5);
        mountain_rock = mix(mountain_rock, dry_buff_grass, grass_mask * 0.72);

        float far_pine_zone = smoothstep(145.0, 260.0, v_cam_dist) * (1.0 - smoothstep(115.0, 165.0, wp.y)) * smoothstep(0.48, 0.76, v_world_norm.y);
        if (far_pine_zone > 0.002) {
            float stand_n = fbm4(wp * 0.018 + vec3(5.3, 1.1, 2.7));
            float crown_d = vnoise3(wp * 0.22 + w_m * 1.4) * 0.62 + vnoise3(wp * 0.46) * 0.38;
            float pine_dot = far_pine_zone * smoothstep(0.48, 0.64, crown_d + (stand_n - 0.46) * 0.55);
            vec3 pine_col = vec3(0.032, 0.056, 0.030) * (0.70 + 0.60 * vnoise3(wp * 0.65));
            mountain_rock = mix(mountain_rock, pine_col, pine_dot * 0.88);
        }

        // Diagonal couloir snow chutes strictly at high elevation
        vec3 chute_coord = vec3(wp.x * 0.018 + wp.z * 0.014, wp.y * 0.0055, wp.z * 0.018 - wp.x * 0.014);
        float chute_n = 1.0 - abs(fbm4(chute_coord + w_m * 0.65) * 2.0 - 1.0);
        float couloir_ribbon = smoothstep(0.62, 0.86, chute_n) * smoothstep(0.45, 0.82, v_world_norm.y);
        float high_summit_cap = smoothstep(0.78, 0.90, v_world_norm.y) * smoothstep(185.0, 245.0, wp.y + snow_warp * 0.45);
        float high_chute_elev = smoothstep(145.0, 210.0, wp.y + snow_warp * 0.35);
        float snow_gully = clamp(max(couloir_ribbon * high_chute_elev * smoothstep(0.08, 0.45, w0.w + 0.25 * high_chute_elev), high_summit_cap * w0.w), 0.0, 1.0);
        vec3 snow_gully_col = mix(vec3(0.76, 0.80, 0.86), vec3(0.88, 0.90, 0.94), smoothstep(0.25, 0.72, rock_l));
        vec3 far_alpine_col = mix(mountain_rock, snow_gully_col, smoothstep(0.28, 0.58, snow_gully));

        // Crisp rock facet normal perturbation from real photographed stone + subtle crack bevel
        vec3 photo_nrm = normalize(vec3(photo_n_raw.xy * (1.20 + 0.55 * steep_cliff), max(photo_n_raw.z, 0.22)));
        float blend_amt = mid_far_alpine * mix(0.74, 0.96, smoothstep(75.0, 220.0, v_cam_dist));
        alb = mix(alb, far_alpine_col, blend_amt);
        nrm = mix(nrm, photo_nrm * 0.5 + 0.5, blend_amt * 0.92);
        rgh = mix(rgh, mix(0.93, 0.56, snow_gully), blend_amt * 0.88);
    }
    alb *= macro;

    if (u_snow_cover > 0.01) {
        float snow_mask = smoothstep(0.58, 0.90, v_world_norm.y) * u_snow_cover;
        if (snow_mask > 0.001) {
            vec3 snow_alb = mix(
                textureGrad(albedo_arr, vec3(uv_base, 3.0), duv_b_dx, duv_b_dy).rgb,
                textureGrad(albedo_arr, vec3(uv_macro, 3.0), duv_m_dx, duv_m_dy).rgb, macro_w);
            vec3 snow_nrm = mix(
                textureGrad(normal_arr, vec3(uv_base, 3.0), duv_b_dx, duv_b_dy).rgb,
                textureGrad(normal_arr, vec3(uv_macro, 3.0), duv_m_dx, duv_m_dy).rgb, macro_w);
            alb = mix(alb, snow_alb, snow_mask);
            nrm = mix(nrm, snow_nrm, snow_mask);
            rgh = mix(rgh, 0.55, snow_mask);
        }
    }

    // Grassy aspen meadows stay bright and airy under dappled canopy; dense conifer duff stays deeply shaded
    float airy_meadow = smoothstep(0.25, 0.75, w0.x) * (1.0 - duff_mask * 0.85);
    float eco_ao_str = mix(0.88, 0.42, airy_meadow);
    float eco_shade_str = mix(0.72, 0.24, airy_meadow);
    alb *= mix(1.0, clamp(v_eco.x, mix(0.32, 0.65, airy_meadow), 1.0), eco_ao_str);
    alb *= mix(vec3(1.0), mix(vec3(0.52, 0.57, 0.50), vec3(0.76, 0.82, 0.70), airy_meadow), clamp(v_eco.y, 0.0, 1.0) * eco_shade_str);

    float aerial = smoothstep(460.0, 2600.0, v_cam_dist) * smoothstep(65.0, 175.0, v_world_pos.y);
    vec3 slate_haze = vec3(0.24, 0.31, 0.44);
    alb = mix(alb, mix(alb * vec3(0.78, 0.86, 1.04), slate_haze, 0.58), aerial * 0.72);

    ALBEDO = alb;
    NORMAL_MAP = nrm;
    NORMAL_MAP_DEPTH = mix(1.65, 2.35, close_floor);
    ROUGHNESS = rgh;
    SPECULAR = mix(0.10, 0.20, w1.w);
}
",
        };

        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("albedo_arr", albedoArr);
        mat.SetShaderParameter("normal_arr", normalArr);
        mat.SetShaderParameter("u_snow_cover", 0.0f);
        return mat;
    }

    private static Texture2DArray BuildGroundTextureArray(string suffix, Color fallbackColor)
    {
        const int layerSizePx = 2048;
        var images = new global::Godot.Collections.Array<Image>();

        foreach (string surf in GroundSurfaceNames)
        {
            string resPath = $"res://assets/textures/ground/{surf}{suffix}";
            Image img = LoadImageFile(resPath);
            if (img == null)
            {
                img = Image.CreateEmpty(layerSizePx, layerSizePx, useMipmaps: false, Image.Format.Rgb8);
                img.Fill(fallbackColor);
            }
            else
            {
                img.Convert(Image.Format.Rgb8);
                if (img.GetWidth() != layerSizePx || img.GetHeight() != layerSizePx)
                    img.Resize(layerSizePx, layerSizePx, Image.Interpolation.Bilinear);
            }
            img.GenerateMipmaps();
            images.Add(img);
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
    private static ImageTexture s_whiteTex1x1 = null!;
    private static ImageTexture s_flatNormalTex1x1 = null!;
    private static ImageTexture s_lichenAlbedoTex = null!;
    private static ImageTexture s_lichenNormalTex = null!;
    private static ImageTexture s_groundDirtTex = null!;
    private static ImageTexture s_groundMossTex = null!;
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

uniform sampler2D u_albedo_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_roughness_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ao_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_lichen_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_lichen_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ground_dirt : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_ground_moss : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_gravel_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_rock_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_detail_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D u_detail_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;

uniform vec4 u_albedo_color = vec4(1.0);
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
uniform float u_is_scree = 0.0;
uniform float u_is_deadwood = 0.0;
uniform float u_is_root = 0.0;
uniform float u_wet_rock = 0.0;

varying float v_height_m;
varying vec3 v_world_pos;
varying vec3 v_world_norm;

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

void pick_lichen_species(float id, out vec3 col, out float active) {{
    if (id < 0.22) {{
        col = vec3(0.30, 0.42, 0.045);
        active = 1.0;
    }} else if (id < 0.34) {{
        col = vec3(0.52, 0.13, 0.018);
        active = 1.0;
    }} else if (id < 0.54) {{
        col = vec3(0.34, 0.39, 0.31);
        active = 1.0;
    }} else if (id < 0.64) {{
        col = vec3(0.055, 0.055, 0.058);
        active = 1.0;
    }} else {{
        col = vec3(0.0);
        active = 0.0;
    }}
}}

void eval_voronoi_lichen(vec3 p, float world_ny, float keep, vec3 lichen_alb, out vec3 out_col, out float out_mask) {{
    // Colorado granite weathering crust (organic, zero repeating tile pattern):
    // 1) Matte mid-value weathered stone-grey patina (muting warm pinkish-tan granite without bright white blotches).
    // 2) Fine black micro-speckling (prothallus / Umbilicaria) across exposed weathered surfaces.
    // 3) Fine lacy sulfur-chartreuse map lichen (Rhizocarpon, 1-3.5 cm) embedded inside the crust.
    // 4) Occasional localized sunny-face amber-ochre flecks (Caloplaca).
    float expose_slope = smoothstep(0.14, 0.52, world_ny);
    // Irrationally rotated secondary coordinate breaks any axis-aligned noise grid
    vec3 pr = vec3(
        p.x * 0.78 - p.z * 0.62 + p.y * 0.18,
        p.y * 0.84 + p.x * 0.37 - p.z * 0.40,
        p.z * 0.74 + p.x * 0.54 + p.y * 0.39
    );
    float macro_a = fbm4(p * 0.55 + vec3(4.2, 1.8, 7.3));
    float macro_b = fbm4(pr * 1.65 + vec3(1.5, 6.4, 2.9));
    float macro_c = fbm4(p * 4.3 + pr * 1.9 + vec3(8.1, 2.7, 5.4));
    float raw_patch = macro_a * 0.48 + macro_b * 0.34 + macro_c * 0.18;
    float crust_env = smoothstep(0.28, 0.58, raw_patch) * expose_slope * keep;
    if (crust_env <= 0.002) {{
        out_col = vec3(0.0);
        out_mask = 0.0;
        return;
    }}

    vec3 w_fine = vec3(
        fbm4(pr * 8.7 + vec3(1.7, 5.2, 8.3)),
        fbm4(p  * 11.3 + vec3(6.4, 2.1, 3.9)),
        fbm4(pr * 9.1 + vec3(3.8, 8.7, 1.4))
    ) - vec3(0.5);

    float gran_med = fbm4(pr * 18.0 + w_fine * 1.6);
    float gran_hi  = vnoise3(p * 52.0 + w_fine * 2.4);
    float gran_vhi = vnoise3(pr * 108.0 + vec3(3.1, 7.7, 2.3));
    float grain = gran_med * 0.42 + gran_hi * 0.36 + gran_vhi * 0.22;

    // 1. Subtle matte weathered stone-grey patina (never chalky white, zero tiled texture pattern)
    float sage_tint = smoothstep(0.42, 0.76, fbm4(pr * 1.15 + vec3(2.8, 7.9, 4.1)));
    float ash_var = smoothstep(0.22, 0.68, macro_b * 0.55 + gran_med * 0.45);
    float ash_mask = crust_env * ash_var * 0.62;
    vec3 ash_lo = mix(vec3(0.165, 0.165, 0.158), vec3(0.180, 0.195, 0.168), sage_tint);
    vec3 ash_hi = mix(vec3(0.245, 0.244, 0.228), vec3(0.260, 0.278, 0.236), sage_tint);
    vec3 ash_col = mix(ash_lo, ash_hi, grain);

    // 2. Crisp fine black salt-and-pepper micro-speckling (Umbilicaria / dark prothallus)
    float blk_field = fbm4(pr * 29.0 + w_fine * 1.9) * 0.50 + gran_hi * 0.34 + gran_vhi * 0.16;
    float blk_density = smoothstep(0.26, 0.72, fbm4(p * 1.95 + vec3(7.1, 2.3, 5.6)));
    float blk_mask = smoothstep(0.56, 0.64, blk_field + (blk_density - 0.5) * 0.18) * crust_env * 0.84;
    vec3 blk_col = mix(vec3(0.036, 0.036, 0.034), vec3(0.072, 0.071, 0.066), gran_vhi);

    // 3. Fine lacy sulfur-chartreuse map lichen (Rhizocarpon geographicum, 1-3.5 cm clusters)
    float map_colony = smoothstep(0.46, 0.68, fbm4(pr * 1.75 + vec3(9.1, 3.4, 2.2)) * 0.60
                                           + fbm4(p * 5.2 + w_fine * 0.7) * 0.40);
    float map_grain = fbm4(pr * 27.0 + w_fine * 1.7) * 0.52 + gran_hi * 0.34 + gran_vhi * 0.14;
    float map_speck = smoothstep(0.55, 0.61, map_grain + (map_colony - 0.5) * 0.22);
    float map_mask = map_speck * map_colony * smoothstep(0.22, 0.56, world_ny) * keep * 0.90;
    float map_rim = smoothstep(0.49, 0.56, map_grain + (map_colony - 0.5) * 0.22) * (1.0 - map_speck) * map_colony * keep * 0.52;
    vec3 map_col = mix(vec3(0.21, 0.245, 0.065), vec3(0.34, 0.385, 0.102), gran_hi);

    // 4. Localized sunny-face amber-orange flecks (Caloplaca / Xanthoria clusters)
    float och_zone = smoothstep(0.50, 0.68, fbm4(pr * 0.78 + vec3(13.7, 4.1, 8.9)) * 0.62
                                          + fbm4(p * 3.8 + w_fine * 0.6) * 0.38);
    float och_grain = fbm4(p * 25.0 - w_fine * 1.6) * 0.54 + gran_hi * 0.32 + gran_vhi * 0.14;
    float och_mask = smoothstep(0.53, 0.59, och_grain + (och_zone - 0.5) * 0.24)
                   * och_zone * smoothstep(0.24, 0.56, world_ny) * keep * 0.90;
    vec3 och_col = mix(vec3(0.38, 0.16, 0.032), vec3(0.54, 0.24, 0.048), gran_hi);

    // Layer order: weathered stone-grey patina -> black micro-speckle -> chartreuse map lichen -> localized ochre flecks
    float m_total = ash_mask;
    vec3 col = ash_col;

    float blk_all = clamp(blk_mask + map_rim, 0.0, 0.88);
    if (blk_all > 0.001) {{
        float w_b = blk_all / max(m_total + blk_all - m_total * blk_all, 0.001);
        col = mix(col, blk_col, clamp(w_b, 0.0, 1.0));
        m_total = clamp(m_total + blk_all * (1.0 - m_total), 0.0, 0.90);
    }}
    if (map_mask > 0.001) {{
        float w_m = map_mask / max(m_total + map_mask - m_total * map_mask, 0.001);
        col = mix(col, map_col, clamp(w_m, 0.0, 1.0));
        m_total = clamp(m_total + map_mask * (1.0 - m_total), 0.0, 0.92);
    }}
    if (och_mask > 0.001) {{
        float w_o = och_mask / max(m_total + och_mask - m_total * och_mask, 0.001);
        col = mix(col, och_col, clamp(w_o, 0.0, 1.0));
        m_total = clamp(m_total + och_mask * (1.0 - m_total), 0.0, 0.92);
    }}

    // Preserve underlying micro-grain without stamping tiled texture patches
    float micro_tex = 0.90 + 0.20 * dot(lichen_alb, vec3(0.3333));
    out_col = col * micro_tex;
    out_mask = clamp(m_total, 0.0, 0.88);
}}

void vertex() {{
    float rebased_y = dot(u_rebase_row1.xyz, VERTEX) + u_rebase_row1.w;
    float up_scale = length((MODEL_MATRIX * vec4(u_mesh_up, 0.0)).xyz);
    v_height_m = (rebased_y - u_root_plunge) * up_scale;
    v_world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
    v_world_norm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}}

void fragment() {{
    vec2 uv = UV * u_uv_scale + u_uv_offset;
    // Detect pale Colorado aspen bark via upper trunk sample; continuously remap V into [0, 0.78]
    // so clean aspen bark runs uniformly top-to-ground with zero basal seam or UV stretch.
    float is_aspen_bark = 0.0;
    if (u_is_rock < 0.5 && u_is_root < 0.5 && u_is_deadwood < 0.5) {{
        float upper_bark_luma = dot(texture(u_albedo_tex, vec2(uv.x, 0.35)).rgb * u_albedo_color.rgb, vec3(0.299, 0.587, 0.114));
        is_aspen_bark = smoothstep(0.35, 0.55, upper_bark_luma);
        if (is_aspen_bark > 0.5) {{
            // Seamless 1:1 aspen bark texture already excludes dark lower sleeve
        }}
    }}
    vec3 alb = texture(u_albedo_tex, uv).rgb * u_albedo_color.rgb;
    float rgh = u_has_roughness > 0.5
        ? dot(texture(u_roughness_tex, uv), u_roughness_mask) * u_roughness
        : u_roughness;
    vec3 nrm = u_has_normal > 0.5
        ? texture(u_normal_tex, uv).rgb
        : vec3(0.5, 0.5, 1.0);
    float nrm_depth = u_has_normal > 0.5 ? u_normal_scale : 1.0;

    vec3 tri_w = pow(abs(v_world_norm), vec3(4.0));
    tri_w /= max(tri_w.x + tri_w.y + tri_w.z, 0.0001);

    float detail_w = (1.0 - smoothstep(8.0, 28.0, length(v_world_pos - CAMERA_POSITION_WORLD))) * (1.0 - is_aspen_bark);
    if (detail_w > 0.002) {{
        mat2 d_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
        vec2 det_uv_x = v_world_pos.zy * 1.65;
        vec2 det_uv_y = v_world_pos.xz * 1.65;
        vec2 det_uv_z = v_world_pos.xy * 1.65;
        vec2 det2_uv_x = (d_rot * v_world_pos.zy) * 0.58 + vec2(0.37, 0.71);
        vec2 det2_uv_y = (d_rot * v_world_pos.xz) * 0.58 + vec2(0.53, 0.19);
        vec2 det2_uv_z = (d_rot * v_world_pos.xy) * 0.58 + vec2(0.17, 0.83);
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
        float det_alb_strength = u_is_rock > 0.5 ? 0.36 : (u_is_root > 0.5 ? 0.52 : 0.42);
        float det_nrm_strength = u_is_root > 0.5 ? 0.80 : (u_is_rock > 0.5 ? 0.88 : 0.65);
        float det_l = dot(det_alb, vec3(0.3333));
        alb *= mix(1.0, 0.72 + 0.56 * det_l, detail_w * det_alb_strength);
        if (u_is_root > 0.5) {{
            float crevice = smoothstep(0.55, 0.24, det_l);
            alb *= 1.0 - crevice * detail_w * 0.22;
        }}
        vec3 n_tan = nrm * 2.0 - 1.0;
        n_tan = normalize(vec3(n_tan.xy + (det_nrm.xy * 2.0 - 1.0) * (detail_w * det_nrm_strength), max(n_tan.z, 0.05)));
        nrm = n_tan * 0.5 + 0.5;
    }}

    float h_above = max(v_height_m, 0.0);
    vec2 ground_uv = v_world_pos.xz * 0.52;
    vec3 raw_dirt = texture(u_ground_dirt, ground_uv).rgb;
    float drl = dot(raw_dirt, vec3(0.299, 0.587, 0.114));
    vec3 dirt_col = mix(vec3(drl), raw_dirt, 0.38) * vec3(0.56, 0.52, 0.46);
    vec3 moss_col = texture(u_ground_moss, ground_uv).rgb * vec3(0.54, 0.60, 0.46);
    float ground_moss_n = fbm4(v_world_pos * 1.15 + vec3(2.4, 0.7, 5.1));
    float ground_moss_mix = smoothstep(0.36, 0.68, ground_moss_n + smoothstep(0.1, 0.7, v_world_norm.y) * 0.22);
    vec3 ground_col = mix(dirt_col, moss_col, ground_moss_mix);
    float ao_noise = (fbm4(v_world_pos * 4.5 + vec3(1.9, 0.4, 3.7)) - 0.5) * 0.08;
    float h_ao = max(h_above + ao_noise, 0.0);
    float contact_ao = u_is_rock > 0.5
        ? mix(0.66, 1.0, smoothstep(0.0, 0.24, h_ao))
        : (u_is_deadwood > 0.5
            ? mix(0.54, 1.0, smoothstep(0.0, 0.18, h_ao))
            : (u_is_root > 0.5
                ? mix(0.58, 1.0, smoothstep(0.0, 0.16, h_ao))
                : mix(0.62, 1.0, smoothstep(0.0, 0.24, h_ao))));

    if (u_is_rock > 0.5) {{
        // 1. Complete bedrock color harmonization against medium weathered granite
        float alpine_f = smoothstep(75.0, 125.0, v_world_pos.y);
        float harm = u_is_scree > 0.5
            ? clamp(max(u_rock_harm, mix(0.92, 0.95, alpine_f)), 0.0, 0.95)
            : clamp(max(u_rock_harm, mix(0.86, 0.94, alpine_f)), 0.0, 0.94);
        mat2 r_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
        vec3 raw_rt1 = texture(u_rock_tex, v_world_pos.zy * 0.17).rgb * tri_w.x
                     + texture(u_rock_tex, v_world_pos.xz * 0.17).rgb * tri_w.y
                     + texture(u_rock_tex, v_world_pos.xy * 0.17).rgb * tri_w.z;
        vec3 raw_rt2 = texture(u_rock_tex, (r_rot * v_world_pos.zy) * 0.072 + vec2(0.41, 0.73)).rgb * tri_w.x
                     + texture(u_rock_tex, (r_rot * v_world_pos.xz) * 0.072 + vec2(0.29, 0.61)).rgb * tri_w.y
                     + texture(u_rock_tex, (r_rot * v_world_pos.xy) * 0.072 + vec2(0.67, 0.19)).rgb * tri_w.z;
        vec3 raw_rock_tex = mix(raw_rt1, raw_rt2, 0.46);
        vec3 lifted_bed = pow(max(raw_rock_tex, vec3(0.002)), vec3(0.58)) * vec3(0.72, 0.58, 0.49);
        float g_feld = smoothstep(0.26, 0.74, fbm4(v_world_pos * 0.30 + vec3(2.7, 5.1, 8.3)));
        float g_mica = vnoise3(v_world_pos * 36.0) * 0.55 + vnoise3(v_world_pos * 84.0) * 0.45;
        vec3 sun_granite = mix(vec3(0.275, 0.262, 0.252), vec3(0.360, 0.302, 0.270), g_feld);
        vec3 bedrock_base = mix(sun_granite, lifted_bed * vec3(0.92, 0.87, 0.84), 0.52) * mix(0.84, 1.16, g_mica);
        float rl = dot(alb, vec3(0.299, 0.587, 0.114));
        vec3 matched_rock = bedrock_base * clamp(0.92 + sqrt(max(rl, 0.01)) * 0.36, 0.90, 1.32);
        alb = mix(alb, matched_rock, harm);

        // 2. Triplanar photographed crustose lichen (1.4 + rotated 0.62) modulated by 4-octave fBm
        vec2 l_uv_x = v_world_pos.zy * 1.4;
        vec2 l_uv_y = v_world_pos.xz * 1.4;
        vec2 l_uv_z = v_world_pos.xy * 1.4;
        mat2 l_rot = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80));
        vec2 l_uv2_x = (l_rot * v_world_pos.zy) * 0.62;
        vec2 l_uv2_y = (l_rot * v_world_pos.xz) * 0.62;
        vec2 l_uv2_z = (l_rot * v_world_pos.xy) * 0.62;

        vec3 lichen_alb1 = texture(u_lichen_albedo, l_uv_x).rgb * tri_w.x
                         + texture(u_lichen_albedo, l_uv_y).rgb * tri_w.y
                         + texture(u_lichen_albedo, l_uv_z).rgb * tri_w.z;
        vec3 lichen_alb2 = texture(u_lichen_albedo, l_uv2_x).rgb * tri_w.x
                         + texture(u_lichen_albedo, l_uv2_y).rgb * tri_w.y
                         + texture(u_lichen_albedo, l_uv2_z).rgb * tri_w.z;
        vec3 lichen_alb = mix(lichen_alb1, lichen_alb2, 0.42);

        vec3 lichen_nrm1 = texture(u_lichen_normal, l_uv_x).rgb * tri_w.x
                         + texture(u_lichen_normal, l_uv_y).rgb * tri_w.y
                         + texture(u_lichen_normal, l_uv_z).rgb * tri_w.z;
        vec3 lichen_nrm2 = texture(u_lichen_normal, l_uv2_x).rgb * tri_w.x
                         + texture(u_lichen_normal, l_uv2_y).rgb * tri_w.y
                         + texture(u_lichen_normal, l_uv2_z).rgb * tri_w.z;
        vec3 lichen_nrm = mix(lichen_nrm1, lichen_nrm2, 0.42);

        // 3. Crustose lichen across rocky hills, talus slopes, boulders, and crags below 210 m elev
        float bio_elev_fade = (1.0 - smoothstep(95.0, 125.0, v_world_pos.y)) * (1.0 - alpine_f);
        float cam_dist_fade = 1.0 - smoothstep(100.0, 190.0, length(v_world_pos - CAMERA_POSITION_WORLD));
        float lichen_keep = (1.0 - smoothstep(165.0, 210.0, v_world_pos.y)) * cam_dist_fade * (u_is_scree > 0.5 ? 0.60 : 1.0);
        float lichen_any = 0.0;
        if (lichen_keep > 0.002 && v_world_norm.y > 0.12) {{
            float scale_f = u_is_scree > 0.5 ? 1.55 : 1.0;
            vec3 wp = v_world_pos * scale_f;
            vec3 lichen_col;
            float rock_crevice_ok = smoothstep(0.050, 0.120, dot(alb, vec3(0.299, 0.587, 0.114)));
            eval_voronoi_lichen(wp, v_world_norm.y, lichen_keep * rock_crevice_ok, lichen_alb, lichen_col, lichen_any);
            alb = mix(alb, lichen_col, lichen_any);
            nrm = mix(nrm, lichen_nrm, lichen_any * 0.75);
            rgh = mix(rgh, 0.94, lichen_any);
        }}

        // 4. Photographed forest moss on lower-elevation (< 95-125 m) non-scree boulders
        if (bio_elev_fade > 0.002 && u_is_scree < 0.5) {{
            float moss_noise = fbm4(v_world_pos * 2.2 + vec3(3.1, 8.4, 1.7));
            float lower_shade = 1.0 - smoothstep(0.04, 0.42, h_above);
            float moss_cap = bio_elev_fade * smoothstep(0.62, 0.78, v_world_norm.y) * smoothstep(0.54, 0.74, moss_noise) * 0.55;
            float moss_crevice = bio_elev_fade * lower_shade * smoothstep(0.15, 0.65, v_world_norm.y) * smoothstep(0.46, 0.72, moss_noise) * 0.68;
            float moss_mask = clamp(max(moss_cap, moss_crevice), 0.0, 0.72);
            alb = mix(alb, moss_col, moss_mask);
            rgh = mix(rgh, 0.95, moss_mask);
        }}

        // 5. Weathered medium-grey/taupe granite grit across tops/scree + subtle bottom 0.15 m collar on non-scree woodland boulders
        vec3 raw_gravel_col = texture(u_gravel_tex, v_world_pos.xz * 0.55).rgb;
        float t_gl = dot(raw_gravel_col, vec3(0.299, 0.587, 0.114));
        vec3 talus_grit = mix(vec3(0.148, 0.134, 0.114), vec3(t_gl) * vec3(0.34, 0.31, 0.265), 0.35);
        vec3 dusty_col = talus_grit;
        float rock_h_warp = max(h_above + (ground_moss_n - 0.5) * 0.34, 0.0);
        float dust_seam = 1.0 - smoothstep(0.0, max(u_blend_height, 0.78), rock_h_warp);
        float collar_humus = (1.0 - smoothstep(0.02, 0.68, rock_h_warp)) * (1.0 - u_is_scree) * bio_elev_fade * 0.78;
        float top_pocket = clamp(v_world_norm.y, 0.0, 1.0)
                         * mix(0.14, 0.24, max(u_is_scree, alpine_f))
                         * (0.65 + 0.35 * fbm4(v_world_pos * 2.4))
                         * (1.0 - lichen_any * 0.60);
        vec3 base_seam_col = mix(talus_grit, mix(ground_col, moss_col * 0.78, 0.42), collar_humus);
        alb = mix(alb, base_seam_col, dust_seam * (u_is_scree > 0.5 ? 0.70 : 0.76));
        alb = mix(alb, dusty_col, top_pocket);
        alb *= contact_ao;
        rgh = clamp(max(mix(rgh, 0.95, max(dust_seam * 0.78, top_pocket)), 0.90), 0.90, 0.97);
        if (u_wet_rock > 0.01) {{
            float wet_var = clamp(0.84 + 0.30 * fbm4(v_world_pos * 2.8 + vec3(1.3, 4.1, 2.7)), 0.72, 1.0);
            float wet_m = clamp(u_wet_rock * wet_var, 0.0, 1.0);
            alb *= mix(1.0, 0.56, wet_m);
            rgh = mix(rgh, 0.24, wet_m);
        }}
    }} else {{
        if (u_is_deadwood > 0.5) {{
            float dl = dot(alb, vec3(0.299, 0.587, 0.114));
            vec3 weathered = vec3(dl * 1.12, dl * 1.09, dl * 1.04) + vec3(0.08, 0.08, 0.075);
            alb = mix(alb, weathered, 0.62);
            float dw_crevice = smoothstep(0.46, 0.18, dl);
            alb *= 1.0 - dw_crevice * 0.20;

            float dw_moss_n = fbm4(v_world_pos * 2.1 + vec3(7.3, 2.1, 4.9));
            float up_dw = smoothstep(0.48, 0.78, v_world_norm.y);
            float dw_moss = up_dw * smoothstep(0.38, 0.66, dw_moss_n) * 0.88;
            float dw_tex_v = clamp(dot(texture(u_ground_moss, ground_uv).rgb, vec3(0.333)) * 1.45, 0.55, 1.35);
            vec3 dw_moss_col = mix(vec3(0.12, 0.25, 0.04), vec3(0.22, 0.36, 0.08), fbm4(v_world_pos * 3.7)) * dw_tex_v;
            alb = mix(alb, dw_moss_col, dw_moss);
            rgh = mix(rgh, 0.94, dw_moss);
        }}

        if (u_is_root > 0.5) {{
            float root_moss = smoothstep(0.46, 0.76, v_world_norm.y)
                            * smoothstep(0.40, 0.68, fbm4(v_world_pos * 2.6));
            vec3 root_moss_col = mix(moss_col * vec3(0.85, 1.15, 0.55), vec3(0.14, 0.28, 0.05), 0.45);
            alb = mix(alb, root_moss_col, root_moss * 0.85);
            rgh = mix(rgh, 0.94, root_moss * 0.85);
        }}

        if (u_is_root < 0.5 && u_is_deadwood < 0.5) {{
            if (is_aspen_bark > 0.01) {{
                // Powdery warm parchment-grey / chalky buff Colorado aspen bark (muted from stark white, zero mint cast)
                float tint_var = fbm4(v_world_pos * 0.32 + vec3(2.1, 0.4, 5.7));
                vec3 aspen_hue = mix(vec3(0.84, 0.81, 0.75), vec3(0.76, 0.74, 0.68), smoothstep(0.28, 0.74, tint_var));
                alb = mix(alb, alb * aspen_hue, is_aspen_bark * 0.92);
                rgh = mix(rgh, max(rgh, 0.88), is_aspen_bark);
            }} else {{
                // Keep real conifer bark textures natural and matte; gently lift only overly crushed near-black shadows
                float c_luma = dot(alb, vec3(0.299, 0.587, 0.114));
                float too_dark = 1.0 - smoothstep(0.03, 0.11, c_luma);
                if (too_dark > 0.002) {{
                    vec3 lifted = pow(max(alb, vec3(0.004)), vec3(0.70)) * vec3(0.40, 0.36, 0.32);
                    alb = mix(alb, max(alb, lifted), too_dark * 0.65);
                }}
                rgh = max(rgh, 0.90);
            }}
            float seam_scale = mix(0.78, 0.36, is_aspen_bark);
            float tree_h_warp = max(h_above + (ground_moss_n - 0.5) * 0.10, 0.0);
            float seam = 1.0 - smoothstep(0.0, u_blend_height * mix(0.88, 0.52, is_aspen_bark), tree_h_warp);
            float up_root = smoothstep(0.05, 0.65, v_world_norm.y);
            float moss_reach = u_blend_height * mix(1.15, 0.42, is_aspen_bark);
            float bark_moss = (1.0 - smoothstep(0.04, moss_reach, h_above))
                * clamp(0.30 + 0.70 * up_root, 0.0, 1.0)
                * smoothstep(0.42, 0.74, ground_moss_n + seam * 0.25)
                * mix(0.46, 0.18, is_aspen_bark);
            vec3 seam_col = mix(ground_col, moss_col, clamp(bark_moss + up_root * 0.35 * seam, 0.0, 1.0));
            alb = mix(alb, seam_col, clamp(max(seam * mix(0.42, 0.22, is_aspen_bark), bark_moss), 0.0, 0.50));
            rgh = mix(rgh, 0.94, clamp(max(seam, bark_moss) * 0.72, 0.0, 1.0));
        }} else if (u_is_deadwood > 0.5) {{
            float dw_edge = max(h_above + (ground_moss_n - 0.5) * 0.09, 0.0);
            float dw_seam = (1.0 - smoothstep(0.0, 0.20, dw_edge)) * (1.0 - smoothstep(0.40, 0.78, v_world_norm.y));
            vec3 dw_bed = mix(ground_col, moss_col, smoothstep(0.35, 0.72, ground_moss_n) * 0.65);
            alb = mix(alb, dw_bed, dw_seam * 0.72);
            rgh = mix(rgh, 0.96, dw_seam * 0.75);
        }}
        alb *= contact_ao;
    }}

    // Match distant boulders to terrain atmospheric perspective so mountain boulders
    // sit naturally inside the rock slope instead of popping out with dark close-up shadows!
    if (u_is_rock > 0.5) {{
        float b_cam_dist = length(v_world_pos - CAMERA_POSITION_WORLD);
        float b_far = smoothstep(140.0, 480.0, b_cam_dist);
        // Lift harsh underside crevice darkness slightly at distance & apply matching alpine aerial haze
        vec3 far_rock_match = mix(vec3(0.22, 0.215, 0.212), vec3(0.30, 0.255, 0.228), 0.55);
        alb = mix(alb, mix(alb, far_rock_match, 0.34), b_far);
        float b_aerial = smoothstep(460.0, 2600.0, b_cam_dist) * smoothstep(65.0, 175.0, v_world_pos.y);
        vec3 slate_haze = vec3(0.24, 0.31, 0.44);
        alb = mix(alb, mix(alb * vec3(0.78, 0.86, 1.04), slate_haze, 0.58), b_aerial * 0.72);
    }}
    ALBEDO = alb;
    ROUGHNESS = clamp(rgh, 0.04, 1.0);
    SPECULAR = u_is_rock > 0.5 ? mix(0.10, 0.58, clamp(u_wet_rock, 0.0, 1.0)) : u_specular;
    METALLIC = u_metallic;
    NORMAL_MAP = nrm;
    NORMAL_MAP_DEPTH = nrm_depth;
    if (u_has_ao > 0.5) {{
        AO = dot(texture(u_ao_tex, uv), u_ao_mask);
        AO_LIGHT_AFFECT = u_ao_light_affect;
    }}
}}
",
        };

        if (doubleSided) s_groundSeamShaderCullDisabled = shader;
        else s_groundSeamShaderCullBack = shader;
        return shader;
    }

    private static ImageTexture GetLichenTexture(ref ImageTexture slot, string resPath, Color fallback)
    {
        if (slot != null) return slot;
        Image img = LoadImageFile(resPath);
        if (img == null)
            return GetSolidTex1x1(ref slot, fallback);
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
        MeshAsset asset, Color soilColor, float blendHeightM = 0.45f, bool isRock = false, float rootPlungeM = 0.0f, bool isScree = false, bool isDeadwood = false, bool isRoot = false)
    {
        if (asset == null) return;
        foreach ((Mesh mesh, Transform3D local) in asset.Parts)
            ApplyGroundSeamBlend(mesh, local, soilColor, blendHeightM, isRock, rootPlungeM, isScree, isDeadwood, isRoot);
    }

    public static void ApplyGroundSeamBlend(
        Mesh mesh, Color soilColor, float blendHeightM = 0.45f, bool isRock = false, float rootPlungeM = 0.0f, bool isScree = false, bool isDeadwood = false, bool isRoot = false)
        => ApplyGroundSeamBlend(mesh, Transform3D.Identity, soilColor, blendHeightM, isRock, rootPlungeM, isScree, isDeadwood, isRoot);

    private static void ApplyGroundSeamBlend(
        Mesh mesh, Transform3D local, Color soilColor, float blendHeightM, bool isRock, float rootPlungeM, bool isScree, bool isDeadwood, bool isRoot)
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
            mat.SetShaderParameter("u_roughness", sm.Roughness);
            mat.SetShaderParameter("u_metallic", sm.Metallic);
            mat.SetShaderParameter("u_specular", isRock ? 0.06f : sm.MetallicSpecular);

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
            mat.SetShaderParameter("u_is_root", isRoot ? 1.0f : 0.0f);

            mesh.SurfaceSetMaterial(s, mat);
        }
    }

    private static void BuildRootBarkMaterialFromTree(MeshAsset treeAsset, Color soilColor, bool isAspen = false)
    {
        if (treeAsset == null) return;

        ShaderMaterial srcMat = null!;
        foreach ((Mesh mesh, Transform3D _) in treeAsset.Parts)
        {
            int surfaceCount = mesh.GetSurfaceCount();
            for (int s = 0; s < surfaceCount; s++)
            {
                if (mesh.SurfaceGetMaterial(s) is ShaderMaterial sm)
                {
                    srcMat = sm;
                    break;
                }
            }
            if (srcMat != null)
                break;
        }
        if (srcMat == null)
            return;

        var rootMat = (ShaderMaterial)srcMat.Duplicate();
        if (isAspen)
            rootMat.SetShaderParameter("u_albedo_color", new Color(0.24f, 0.22f, 0.20f));
        rootMat.SetShaderParameter("u_uv_scale", new Vector2(1.0f, 1.0f));
        rootMat.SetShaderParameter("u_uv_offset", Vector2.Zero);
        rootMat.SetShaderParameter("u_blend_height", 0.24f);
        rootMat.SetShaderParameter("u_root_plunge", 0.08f);
        rootMat.SetShaderParameter("u_rebase_row1", new Vector4(0f, 1f, 0f, 0.08f));
        rootMat.SetShaderParameter("u_mesh_up", Vector3.Up);
        rootMat.SetShaderParameter("u_is_rock", 0.0f);
        rootMat.SetShaderParameter("u_is_deadwood", 0.0f);
        rootMat.SetShaderParameter("u_is_root", 1.0f);
        rootMat.SetShaderParameter("u_soil_color", new Vector3(soilColor.R, soilColor.G, soilColor.B));
        treeAsset.RootBarkMaterial = rootMat;
    }

    // -------------------------------------------------------------------------
    // Live dev-bridge asset, shader & texture hot-swap helpers
    // -------------------------------------------------------------------------

    public Shader GetShaderByName(string name)
    {
        return (name ?? "").Trim().ToLowerInvariant() switch
        {
            "terrain" => TerrainMaterial?.Shader!,
            "water" or "water_seep" => WaterSeepMaterial?.Shader!,
            "hydrology_water" or "lake" => HydrologyWaterMaterial?.Shader!,
            "hydrology_stream" or "stream" => HydrologyStreamMaterial?.Shader!,
            "wet_river_rock" => WetRiverRockMaterial?.Shader!,
            "ground_seam" or "ground_seam_back" => s_groundSeamShaderCullBack,
            "ground_seam_double" => s_groundSeamShaderCullDisabled,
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
            forceAlphaScissor: isFoliage);
        if (raw.Count == 0)
            return null!;

        MeshAsset asset = BakeRebasedAsset(raw);
        var duffSoil = new Color(0.14f, 0.13f, 0.09f);
        var rockSoil = new Color(0.16f, 0.15f, 0.13f);
        if (isRock)
            ApplyGroundSeamBlend(asset, rockSoil, isScree ? 0.50f : 0.38f, isRock: true, isScree: isScree);
        else if (isTree)
        {
            ApplyGroundSeamBlend(asset, duffSoil, 0.38f, rootPlungeM: asset.RootPlungeM);
            BuildRootBarkMaterialFromTree(asset, duffSoil, isAspen: key is "aspen" or "deciduous");
        }
        else if (isDeadwood)
            ApplyGroundSeamBlend(asset, duffSoil, 0.22f, isDeadwood: true);
        else if (isRoot)
            ApplyGroundSeamBlend(asset, duffSoil, 0.22f, isRoot: true);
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
        if (key is "water" or "water_seep")
        {
            WaterSeepMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key is "hydrology_water" or "lake")
        {
            HydrologyWaterMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key is "hydrology_stream" or "stream")
        {
            HydrologyStreamMaterial.SetShaderParameter(param, value);
            return 1;
        }
        if (key == "wet_river_rock" && WetRiverRockMaterial != null)
        {
            WetRiverRockMaterial.SetShaderParameter(param, value);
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
