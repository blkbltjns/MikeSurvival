using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class WildernessAssets
{
    public const int PlayAssetsFormatVersion = 35;
    public const string DefaultPlayAssetsDir = "res://.play_assets";

    private enum TextureBakeUsage
    {
        KeepRaw = 0,
        AlbedoSrgb = 1,
        NormalRgb = 2,
        GenericData = 3,
        NormalRgbaHeight = 4,
    }

    private readonly record struct SingleSlotDescriptor(
        string Name,
        bool Required,
        Func<WildernessAssets, MeshAsset?> Get,
        Action<WildernessAssets, MeshAsset?> Set);

    private readonly record struct ArraySlotDescriptor(
        string Name,
        bool AllowLod,
        Func<WildernessAssets, MeshAsset[]> Get,
        Action<WildernessAssets, MeshAsset[]> Set);

    private static readonly SingleSlotDescriptor[] SingleSlotTable =
    {
        new("ConiferTree", true, a => a.ConiferTree, (a, v) => a.ConiferTree = v!),
        new("ConiferSapling", false, a => a.ConiferSapling, (a, v) => a.ConiferSapling = v),
        new("DeciduousTree", false, a => a.DeciduousTree, (a, v) => a.DeciduousTree = v),
        new("DeadSnag", true, a => a.DeadSnag, (a, v) => a.DeadSnag = v!),
        new("FallenDeadSnag", true, a => a.FallenDeadSnag, (a, v) => a.FallenDeadSnag = v!),
        new("Boulder01", true, a => a.Boulder01, (a, v) => a.Boulder01 = v!),
        new("DeadTreeTrunk", true, a => a.DeadTreeTrunk, (a, v) => a.DeadTreeTrunk = v!),
        new("TreeStump", true, a => a.TreeStump, (a, v) => a.TreeStump = v!),
        new("DryBranches", false, a => a.DryBranches, (a, v) => a.DryBranches = v),
        new("PineRoots", true, a => a.PineRoots, (a, v) => a.PineRoots = v!),
        new("SingleRoot", true, a => a.SingleRoot, (a, v) => a.SingleRoot = v!),
    };

    private static readonly ArraySlotDescriptor[] ArraySlotTable =
    {
        new("ConiferTreeVariants", true, a => a.ConiferTreeVariants, (a, v) => a.ConiferTreeVariants = v),
        new("ConiferTreeLod2Variants", true, a => a.ConiferTreeLod2Variants, (a, v) => a.ConiferTreeLod2Variants = v),
        new("DeciduousTreeVariants", true, a => a.DeciduousTreeVariants, (a, v) => a.DeciduousTreeVariants = v),
        new("DeciduousTreeLod2Variants", true, a => a.DeciduousTreeLod2Variants, (a, v) => a.DeciduousTreeLod2Variants = v),
        new("StumpVariants", true, a => a.StumpVariants, (a, v) => a.StumpVariants = v),
        new("DryBranchVariants", true, a => a.DryBranchVariants, (a, v) => a.DryBranchVariants = v),
        new("RootVariants", true, a => a.RootVariants, (a, v) => a.RootVariants = v),
        new("Stone01Variants", true, a => a.Stone01Variants, (a, v) => a.Stone01Variants = v),
        new("BoulderVariants", true, a => a.BoulderVariants, (a, v) => a.BoulderVariants = v),
        new("GraniteOutcropVariants", true, a => a.GraniteOutcropVariants, (a, v) => a.GraniteOutcropVariants = v),
        new("ScreeVariants", true, a => a.ScreeVariants, (a, v) => a.ScreeVariants = v),
        new("FastShrubVariants", false, a => a.FastShrubVariants, (a, v) => a.FastShrubVariants = v),
        new("ShrubVariants", false, a => a.ShrubVariants, (a, v) => a.ShrubVariants = v),
        new("RiparianShrubVariants", false, a => a.RiparianShrubVariants, (a, v) => a.RiparianShrubVariants = v),
        new("NettleVariants", false, a => a.NettleVariants, (a, v) => a.NettleVariants = v),
        new("UnderstoryVariants", false, a => a.UnderstoryVariants, (a, v) => a.UnderstoryVariants = v),
        new("GrassTuftVariants", false, a => a.GrassTuftVariants, (a, v) => a.GrassTuftVariants = v),
        new("WildflowerVariants", false, a => a.WildflowerVariants, (a, v) => a.WildflowerVariants = v),
        new("BarkDebrisVariants", true, a => a.BarkDebrisVariants, (a, v) => a.BarkDebrisVariants = v),
    };

    private sealed class PlayAssetManifest
    {
        public int FormatVersion { get; set; }
        public int TextureCount { get; set; }
        public int ShaderCount { get; set; }
        public int MaterialCount { get; set; }
        public int MeshCount { get; set; }

        public string[] ShaderPaths { get; set; } = Array.Empty<string>();

        public int ShaderRockSeam { get; set; } = -1;
        public int ShaderTreeBarkSeam { get; set; } = -1;
        public int ShaderDeadwoodSeam { get; set; } = -1;
        public int ShaderDeadwoodSeamDouble { get; set; } = -1;
        public int ShaderFoliageFade { get; set; } = -1;
        public int ShaderAspenLeaf { get; set; } = -1;
        public int ShaderDeciduousShrub { get; set; } = -1;
        public int ShaderGrassSeasonal { get; set; } = -1;
        public int ShaderWildflowerSeasonal { get; set; } = -1;

        public int TexTerrainAlbedoArray { get; set; } = -1;
        public int TexTerrainNormalArray { get; set; } = -1;
        public int TexClearSkyHdri { get; set; } = -1;
        public int TexWaterNormalMapA { get; set; } = -1;
        public int TexWaterNormalMapB { get; set; } = -1;
        public int TexWaterFoamTexture { get; set; } = -1;
        public int TexWhite1x1 { get; set; } = -1;
        public int TexBlack1x1 { get; set; } = -1;
        public int TexFlatNormal1x1 { get; set; } = -1;

        public int MatTerrain { get; set; } = -1;
        public int MatHydrologyWater { get; set; } = -1;
        public int MatWetRiverRock { get; set; } = -1;

        public int MeshConiferImpostor { get; set; } = -1;
        public int MeshDeciduousImpostor { get; set; } = -1;
        public int MeshNearConiferImpostor { get; set; } = -1;
        public int MeshNearDeciduousImpostor { get; set; } = -1;
        public int MeshFarBoulderProxy { get; set; } = -1;
        public int MeshFarOutcropProxy { get; set; } = -1;
        public int[] ExposedRootMeshIds { get; set; } = Array.Empty<int>();

        public int[] GroundSeamMaterialIds { get; set; } = Array.Empty<int>();
        public int[] FarRockProxyMaterialIds { get; set; } = Array.Empty<int>();
        public int[] AspenLeafMaterialIds { get; set; } = Array.Empty<int>();
        public int[] DeciduousShrubMaterialIds { get; set; } = Array.Empty<int>();
        public int[] GrassSeasonalMaterialIds { get; set; } = Array.Empty<int>();
        public int[] WildflowerSeasonalMaterialIds { get; set; } = Array.Empty<int>();
        public int[] FoliageFadeHerbMaterialIds { get; set; } = Array.Empty<int>();
        public int[] FoliageFadeSnowMaterialIds { get; set; } = Array.Empty<int>();
        public int[] DeciduousImpostorMaterialIds { get; set; } = Array.Empty<int>();

        public List<PlayMeshAssetRecord> Assets { get; set; } = new();
        public Dictionary<string, int> SingleSlots { get; set; } = new();
        public Dictionary<string, int[]> ArraySlots { get; set; } = new();
    }

    private sealed class PlayMeshAssetRecord
    {
        public float NativeHeightM { get; set; }
        public float NativeSpanM { get; set; }
        public float NativeMaxHorizRadiusM { get; set; }
        public float NativeTrunkBaseRadiusM { get; set; }
        public float[] NativeTrunkBaseOffsetXZ { get; set; } = Array.Empty<float>();
        public float[] NativeSizeM { get; set; } = Array.Empty<float>();
        public float RootPlungeM { get; set; }
        public int RootBarkMaterialId { get; set; } = -1;
        public List<PlayMeshPartRecord> Parts { get; set; } = new();
    }

    private sealed class PlayMeshPartRecord
    {
        public int MeshId { get; set; } = -1;
        // Stored column-major: [Column0.XYZ, Column1.XYZ, Column2.XYZ].
        public float[] Basis { get; set; } = Array.Empty<float>();
        public float[] Origin { get; set; } = Array.Empty<float>();
    }

    private sealed class PlayBakeState
    {
        public readonly Dictionary<MeshAsset, int> AssetToId = new();
        public readonly List<MeshAsset> AssetList = new();
        public readonly Dictionary<Mesh, int> MeshToId = new();
        public readonly List<Mesh> MeshList = new();
        public readonly Dictionary<Material, int> MatToId = new();
        public readonly List<Material> MatList = new();
        public readonly Dictionary<Shader, int> ShaderToId = new();
        public readonly List<Shader> ShaderList = new();
        public readonly Dictionary<Texture, int> TexToId = new();
        public readonly List<Texture> TexList = new();
        public readonly Dictionary<Texture, TextureBakeUsage> TexUsage = new();
        public readonly HashSet<Mesh> NonLodMeshes = new();
        public readonly Dictionary<string, int> SingleSlots = new();
        public readonly Dictionary<string, int[]> ArraySlots = new();
        public int[] ExposedRootIds = Array.Empty<int>();

        public int RegisterShader(Shader? shd)
        {
            if (shd == null) return -1;
            if (ShaderToId.TryGetValue(shd, out int id)) return id;
            id = ShaderList.Count;
            ShaderList.Add(shd);
            ShaderToId[shd] = id;
            return id;
        }

        public void RegisterTexture(Texture? tex, TextureBakeUsage usage)
        {
            if (tex == null) return;
            if (!TexToId.ContainsKey(tex))
            {
                TexToId[tex] = TexList.Count;
                TexList.Add(tex);
                TexUsage[tex] = usage;
                return;
            }

            TextureBakeUsage existing = TexUsage[tex];
            if (existing == TextureBakeUsage.KeepRaw || usage == TextureBakeUsage.KeepRaw)
            {
                TexUsage[tex] = TextureBakeUsage.KeepRaw;
            }
            else if (existing != usage)
            {
                if (usage == TextureBakeUsage.NormalRgbaHeight || existing == TextureBakeUsage.NormalRgbaHeight)
                    TexUsage[tex] = TextureBakeUsage.NormalRgbaHeight;
                else if (usage == TextureBakeUsage.NormalRgb)
                    TexUsage[tex] = TextureBakeUsage.NormalRgb;
                else if (usage == TextureBakeUsage.AlbedoSrgb && existing == TextureBakeUsage.GenericData)
                    TexUsage[tex] = TextureBakeUsage.AlbedoSrgb;
            }
        }

        public int RegisterMaterial(Material? mat)
        {
            if (mat == null) return -1;
            if (MatToId.TryGetValue(mat, out int id)) return id;
            id = MatList.Count;
            MatList.Add(mat);
            MatToId[mat] = id;

            if (mat is ShaderMaterial sm && sm.Shader != null)
            {
                RegisterShader(sm.Shader);
                foreach (Variant item in sm.Shader.GetShaderUniformList())
                {
                    if (item.VariantType != Variant.Type.Dictionary) continue;
                    var dict = item.AsGodotDictionary();
                    if (!dict.TryGetValue("name", out Variant nameVar)) continue;
                    string uName = nameVar.AsString();
                    if (string.IsNullOrEmpty(uName)) continue;
                    Variant paramVal = sm.GetShaderParameter(uName);
                    if (paramVal.VariantType != Variant.Type.Object) continue;
                    if (paramVal.AsGodotObject() is Texture tex)
                        RegisterTexture(tex, ClassifyShaderUniformUsage(uName));
                }
            }
            else if (mat is StandardMaterial3D std)
            {
                RegisterTexture(std.AlbedoTexture, TextureBakeUsage.AlbedoSrgb);
                RegisterTexture(std.NormalTexture, TextureBakeUsage.NormalRgb);
                RegisterTexture(std.RoughnessTexture, TextureBakeUsage.GenericData);
                RegisterTexture(std.MetallicTexture, TextureBakeUsage.GenericData);
                RegisterTexture(std.AOTexture, TextureBakeUsage.GenericData);
                RegisterTexture(std.OrmTexture, TextureBakeUsage.GenericData);
                RegisterTexture(std.DetailAlbedo, TextureBakeUsage.AlbedoSrgb);
                RegisterTexture(std.DetailNormal, TextureBakeUsage.NormalRgb);
                RegisterTexture(std.EmissionTexture, TextureBakeUsage.AlbedoSrgb);
                RegisterTexture(std.HeightmapTexture, TextureBakeUsage.GenericData);
            }
            return id;
        }

        public int RegisterMesh(Mesh? mesh, bool allowLod = true)
        {
            if (mesh == null) return -1;
            if (!allowLod)
                NonLodMeshes.Add(mesh);
            if (MeshToId.TryGetValue(mesh, out int id)) return id;
            id = MeshList.Count;
            MeshList.Add(mesh);
            MeshToId[mesh] = id;

            int surfCount = mesh.GetSurfaceCount();
            for (int s = 0; s < surfCount; s++)
            {
                Material? sm = mesh.SurfaceGetMaterial(s);
                if (sm != null)
                    RegisterMaterial(sm);
            }
            return id;
        }

        public int RegisterAsset(MeshAsset? asset, bool allowLod = true)
        {
            if (asset == null) return -1;
            if (AssetToId.TryGetValue(asset, out int id))
            {
                if (!allowLod && asset.Parts != null)
                {
                    for (int i = 0; i < asset.Parts.Count; i++)
                    {
                        if (asset.Parts[i].Mesh != null)
                            NonLodMeshes.Add(asset.Parts[i].Mesh);
                    }
                }
                return id;
            }
            id = AssetList.Count;
            AssetList.Add(asset);
            AssetToId[asset] = id;

            if (asset.Parts != null)
            {
                for (int i = 0; i < asset.Parts.Count; i++)
                    RegisterMesh(asset.Parts[i].Mesh, allowLod: allowLod);
            }
            if (asset.RootBarkMaterial != null)
                RegisterMaterial(asset.RootBarkMaterial);
            return id;
        }

        public int[] RegisterAssetArray(MeshAsset?[]? arr, bool allowLod = true)
        {
            if (arr == null || arr.Length == 0)
                return Array.Empty<int>();
            var ids = new int[arr.Length];
            for (int i = 0; i < arr.Length; i++)
                ids[i] = RegisterAsset(arr[i], allowLod: allowLod);
            return ids;
        }

        public int GetTexId(Texture? t) => t != null && TexToId.TryGetValue(t, out int id) ? id : -1;
        public int GetShdId(Shader? s) => s != null && ShaderToId.TryGetValue(s, out int id) ? id : -1;
        public int GetMatId(Material? m) => m != null && MatToId.TryGetValue(m, out int id) ? id : -1;
        public int GetMeshId(Mesh? m) => m != null && MeshToId.TryGetValue(m, out int id) ? id : -1;

        public int[] GetMatListIds(List<ShaderMaterial> list)
        {
            var ids = new List<int>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                int id = GetMatId(list[i]);
                if (id >= 0)
                    ids.Add(id);
            }
            return ids.ToArray();
        }
    }

    public static int BakePlayAssets(string outDirRes = DefaultPlayAssetsDir)
    {
        if (string.Equals(DisplayServer.GetName(), "headless", StringComparison.OrdinalIgnoreCase)
            || RenderingServer.GetRenderingDevice() == null)
        {
            GD.PushError("[PlayAssetBaker] --bake-play-assets requires a Vulkan RenderingDevice (run with --windowed --resolution 64x64 --audio-driver Dummy, not --headless).");
            return 1;
        }
        var totalSw = Stopwatch.StartNew();
        try
        {
            string normalizedRes = (outDirRes ?? DefaultPlayAssetsDir).TrimEnd('/');
            string absOutDir = ProjectSettings.GlobalizePath(normalizedRes)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string absBakDir = $"{absOutDir}.bak.{System.Environment.ProcessId}";
            if (Directory.Exists(absBakDir))
                Directory.Delete(absBakDir, recursive: true);

            // IMPORTANT: Godot ResourceSaver embeds canonical "res://.play_assets/..." ExtResource paths
            // inside saved .res headers. We MUST write directly into canonical outDirRes (backing up any
            // previous directory to .bak.<pid> for atomic rollback) rather than baking to a temp folder
            // and renaming, or every cross-resource ExtResource reference breaks on load.
            bool movedToBak = false;
            if (Directory.Exists(absOutDir))
            {
                Directory.Move(absOutDir, absBakDir);
                movedToBak = true;
            }

            try
            {
                Directory.CreateDirectory(absOutDir);

                GD.Print($"[PlayAssetBaker] Loading raw assets for offline bake -> '{absOutDir}'...");
                var rawSw = Stopwatch.StartNew();
                using var assets = new WildernessAssets();
                assets.LoadAllRawInstance();
                rawSw.Stop();
                GD.Print($"[PlayAssetBaker] Raw load finished in {rawSw.Elapsed.TotalMilliseconds:F0} ms.");

                PlayBakeState bake = CollectResourcesForBake(assets);

                var texSw = Stopwatch.StartNew();
                (int compressedTexCount, long rawTexBytes, long bakedTexBytes) = BakeTextures(bake, normalizedRes);
                texSw.Stop();

                string[] shaderPaths = BakeShadersAndMaterials(bake, normalizedRes);

                var lodSw = Stopwatch.StartNew();
                (int existingLodMeshes, int lodMeshesBuilt, int lodSurfacesBuilt, int totalLodLevels) =
                    BakeMeshes(bake, assets, normalizedRes);
                lodSw.Stop();

                // Bake deterministic 3D volumetric cloud noise and J2000 star catalog caches for fast startup.
                RockiesSkyClouds3D.BakeCloudNoiseCache(absOutDir);
                BrightStarCatalog.BakeStarCatalogCache(absOutDir);

                WritePlayManifest(bake, assets, shaderPaths, absOutDir);

                if (movedToBak && Directory.Exists(absBakDir))
                    Directory.Delete(absBakDir, recursive: true);

                long diskBytes = 0;
                foreach (string f in Directory.EnumerateFiles(absOutDir))
                    diskBytes += new FileInfo(f).Length;

                totalSw.Stop();
                double rawGpuMb = rawTexBytes / (1024.0 * 1024.0);
                double bakedGpuMb = bakedTexBytes / (1024.0 * 1024.0);
                double diskMb = diskBytes / (1024.0 * 1024.0);
                GD.Print(
                    $"[PlayAssetBaker] DONE in {totalSw.Elapsed.TotalSeconds:F2}s " +
                    $"(tex={texSw.Elapsed.TotalSeconds:F2}s, lod={lodSw.Elapsed.TotalSeconds:F2}s): " +
                    $"textures={bake.TexList.Count} (BC7 compressed={compressedTexCount}, GPU memory {rawGpuMb:F0}MB -> {bakedGpuMb:F0}MB), " +
                    $"shaders={bake.ShaderList.Count}, materials={bake.MatList.Count}, meshes={bake.MeshList.Count} " +
                    $"(existingHardwareLods={existingLodMeshes}, generatedHardwareLods={lodMeshesBuilt}, surfaces={lodSurfacesBuilt}, levels={totalLodLevels}), " +
                    $"disk={diskMb:F1}MB -> '{normalizedRes}'");
                return 0;
            }
            catch
            {
                try
                {
                    if (Directory.Exists(absOutDir))
                        Directory.Delete(absOutDir, recursive: true);
                }
                catch (Exception cleanupEx)
                {
                    GD.PushError($"[PlayAssetBaker] Rollback cleanup failed for '{absOutDir}': {cleanupEx.Message}");
                }

                if (movedToBak && Directory.Exists(absBakDir))
                {
                    try
                    {
                        Directory.Move(absBakDir, absOutDir);
                    }
                    catch (Exception restoreEx)
                    {
                        GD.PushError($"[PlayAssetBaker] Rollback restore failed ('{absBakDir}' -> '{absOutDir}'): {restoreEx.Message}");
                    }
                }
                throw;
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PlayAssetBaker] FAILED: {ex}");
            return 1;
        }
    }

    private static PlayBakeState CollectResourcesForBake(WildernessAssets assets)
    {
        var bake = new PlayBakeState();

        // Protect small/procedural/HDR textures from lossy BC7 compression.
        bake.RegisterTexture(assets.TerrainAlbedoArray, TextureBakeUsage.AlbedoSrgb);
        bake.RegisterTexture(assets.TerrainNormalArray, TextureBakeUsage.NormalRgbaHeight);
        bake.RegisterTexture(assets.ClearSkyHdri, TextureBakeUsage.KeepRaw);
        bake.RegisterTexture(assets.WaterNormalMapA, TextureBakeUsage.KeepRaw);
        bake.RegisterTexture(assets.WaterNormalMapB, TextureBakeUsage.KeepRaw);
        bake.RegisterTexture(assets.WaterFoamTexture, TextureBakeUsage.KeepRaw);
        bake.RegisterTexture(assets._whiteTex1x1, TextureBakeUsage.KeepRaw);
        bake.RegisterTexture(assets._blackTex1x1, TextureBakeUsage.KeepRaw);
        bake.RegisterTexture(assets._flatNormalTex1x1, TextureBakeUsage.KeepRaw);

        // Register tracked shaders (all 4 split seam shaders + foliage/seasonal shaders).
        bake.RegisterShader(assets._rockSeamShader);
        bake.RegisterShader(assets._treeBarkSeamShader);
        bake.RegisterShader(assets._deadwoodSeamShader);
        bake.RegisterShader(assets._deadwoodSeamDoubleShader);
        bake.RegisterShader(assets._foliageFadeShader);
        bake.RegisterShader(assets._aspenLeafShader);
        bake.RegisterShader(assets._deciduousShrubShader);
        bake.RegisterShader(assets._grassSeasonalShader);
        bake.RegisterShader(assets._wildflowerSeasonalShader);

        // Register materials & meshes.
        bake.RegisterMaterial(assets.TerrainMaterial);
        bake.RegisterMaterial(assets.HydrologyWaterMaterial);
        bake.RegisterMaterial(assets.WetRiverRockMaterial);
        foreach (ShaderMaterial sm in assets._groundSeamMaterials) bake.RegisterMaterial(sm);
        foreach (ShaderMaterial sm in assets._farRockProxyMaterials) bake.RegisterMaterial(sm);
        foreach (ShaderMaterial sm in assets._aspenLeafMaterials) bake.RegisterMaterial(sm);
        foreach (ShaderMaterial sm in assets._deciduousShrubMaterials) bake.RegisterMaterial(sm);
        foreach (ShaderMaterial sm in assets._grassSeasonalMaterials) bake.RegisterMaterial(sm);
        foreach (ShaderMaterial sm in assets._wildflowerSeasonalMaterials) bake.RegisterMaterial(sm);
        foreach (ShaderMaterial sm in assets._foliageFadeHerbMaterials) bake.RegisterMaterial(sm);
        foreach (ShaderMaterial sm in assets._foliageFadeSnowMaterials) bake.RegisterMaterial(sm);
        foreach (ShaderMaterial sm in assets._deciduousImpostorMaterials) bake.RegisterMaterial(sm);

        bake.RegisterMesh(assets.ConiferImpostorMesh, allowLod: false);
        bake.RegisterMesh(assets.DeciduousImpostorMesh, allowLod: false);
        bake.RegisterMesh(assets.NearConiferImpostorMesh, allowLod: false);
        bake.RegisterMesh(assets.NearDeciduousImpostorMesh, allowLod: false);
        bake.RegisterMesh(assets.FarBoulderProxyMesh, allowLod: false);
        bake.RegisterMesh(assets.FarOutcropProxyMesh, allowLod: false);

        bake.ExposedRootIds = new int[assets.ExposedRootVariants.Length];
        for (int i = 0; i < assets.ExposedRootVariants.Length; i++)
            bake.ExposedRootIds[i] = bake.RegisterMesh(assets.ExposedRootVariants[i], allowLod: true);

        foreach (SingleSlotDescriptor slot in SingleSlotTable)
            bake.SingleSlots[slot.Name] = bake.RegisterAsset(slot.Get(assets));
        foreach (ArraySlotDescriptor slot in ArraySlotTable)
            bake.ArraySlots[slot.Name] = bake.RegisterAssetArray(slot.Get(assets), allowLod: slot.AllowLod);

        return bake;
    }

    private static (int CompressedCount, long RawBytes, long BakedBytes) BakeTextures(PlayBakeState bake, string normalizedRes)
    {
        WarmUpBptcEncoder();

        var replacedTextures = new Dictionary<Texture, Texture>(bake.TexList.Count);
        int compressedTexCount = 0;
        long rawTexBytes = 0;
        long bakedTexBytes = 0;

        var arrayTargets = new List<(int Id, Texture2DArray Arr, TextureBakeUsage Usage)>();
        var imageJobs = new List<(int Id, Texture OrigTex, Image WorkImg, TextureBakeUsage Usage)>();

        try
        {
            for (int i = 0; i < bake.TexList.Count; i++)
            {
                Texture tex = bake.TexList[i];
                TextureBakeUsage usage = bake.TexUsage[tex];
                if (tex is Texture2DArray arr && usage != TextureBakeUsage.KeepRaw)
                {
                    arrayTargets.Add((i, arr, usage));
                }
                else if (tex is Texture2D tex2d && usage != TextureBakeUsage.KeepRaw)
                {
                    // GetImage() returns a fresh CPU copy owned by the caller — no redundant Duplicate().
                    Image? img = tex2d.GetImage();
                    if (IsImageEligibleForBptc(img))
                    {
                        rawTexBytes += EstimateImageBytes(img);
                        imageJobs.Add((i, tex, img!, usage));
                    }
                    else
                    {
                        img?.Dispose();
                    }
                }
            }

            // Compress Texture2DArray layers in parallel per array.
            foreach ((int id, Texture2DArray arr, TextureBakeUsage usage) in arrayTargets)
            {
                int layerCount = arr.GetLayers();
                if (layerCount <= 0)
                    throw new InvalidOperationException($"Texture2DArray tex_{id:D3} has no layers ({layerCount}).");
                var layerImgs = new Image?[layerCount];
                try
                {
                    bool allEligible = true;
                    for (int l = 0; l < layerCount; l++)
                    {
                        Image? layerImg = arr.GetLayerData(l);
                        if (layerImg == null || layerImg.IsEmpty())
                        {
                            layerImg?.Dispose();
                            throw new InvalidOperationException(
                                $"Texture2DArray tex_{id:D3} layer {l} returned null/empty image data (a Vulkan RenderingDevice is required to bake Texture2DArray).");
                        }
                        if (!IsImageEligibleForBptc(layerImg))
                        {
                            layerImg.Dispose();
                            allEligible = false;
                            break;
                        }
                        rawTexBytes += EstimateImageBytes(layerImg);
                        layerImgs[l] = layerImg;
                    }
                    if (!allEligible)
                        continue;

                    var okFlags = new bool[layerCount];
                    Parallel.For(0, layerCount, l =>
                    {
                        okFlags[l] = TryCompressImageBptc(layerImgs[l], usage, $"tex_{id:D3}[layer {l}]");
                    });

                    bool allOk = true;
                    Image.Format firstFmt = layerImgs[0]!.GetFormat();
                    for (int l = 0; l < layerCount; l++)
                    {
                        if (!okFlags[l] || layerImgs[l]!.GetFormat() != firstFmt)
                        {
                            allOk = false;
                            break;
                        }
                    }

                    if (allOk)
                    {
                        var godotArr = new global::Godot.Collections.Array<Image>();
                        for (int l = 0; l < layerCount; l++)
                        {
                            bakedTexBytes += EstimateImageBytes(layerImgs[l]);
                            godotArr.Add(layerImgs[l]!);
                        }
                        var newArr = new Texture2DArray();
                        Error err = newArr.CreateFromImages(godotArr);
                        if (err != Error.Ok || newArr.GetLayers() != layerCount)
                        {
                            int createdLayers = newArr.GetLayers();
                            newArr.Dispose();
                            throw new InvalidOperationException(
                                $"Compressed Texture2DArray tex_{id:D3} create failed (err={err}, layers={createdLayers}/{layerCount}).");
                        }
                        replacedTextures[arr] = newArr;
                        bake.TexList[id] = newArr;
                        compressedTexCount += layerCount;
                    }
                }
                finally
                {
                    for (int l = 0; l < layerCount; l++)
                        layerImgs[l]?.Dispose();
                }
            }

            // Compress standalone 2D textures in parallel.
            if (imageJobs.Count > 0)
            {
                var okFlags = new bool[imageJobs.Count];
                Parallel.For(0, imageJobs.Count, idx =>
                {
                    okFlags[idx] = TryCompressImageBptc(imageJobs[idx].WorkImg, imageJobs[idx].Usage, $"tex_{imageJobs[idx].Id:D3}");
                });

                for (int idx = 0; idx < imageJobs.Count; idx++)
                {
                    if (!okFlags[idx])
                        continue;
                    (int id, Texture origTex, Image workImg, TextureBakeUsage _) = imageJobs[idx];
                    ImageTexture bakedTex = ImageTexture.CreateFromImage(workImg);
                    if (bakedTex != null)
                    {
                        bakedTexBytes += EstimateImageBytes(workImg);
                        replacedTextures[origTex] = bakedTex;
                        bake.TexList[id] = bakedTex;
                        compressedTexCount++;
                    }
                }
            }
        }
        finally
        {
            for (int idx = 0; idx < imageJobs.Count; idx++)
                imageJobs[idx].WorkImg.Dispose();
        }

        // Re-bind replaced textures onto all materials BEFORE saving textures/materials.
        if (replacedTextures.Count > 0)
        {
            foreach (Material mat in bake.MatList)
                ReplaceTexturesOnMaterial(mat, replacedTextures);
        }

        for (int i = 0; i < bake.TexList.Count; i++)
            SaveResourceExternal(bake.TexList[i], $"{normalizedRes}/tex_{i:D3}.res");

        return (compressedTexCount, rawTexBytes, bakedTexBytes);
    }

    private static string[] BakeShadersAndMaterials(PlayBakeState bake, string normalizedRes)
    {
        // Keep external res://Shaders/*.gdshader paths unbaked so mat_XXX.res retains its
        // external shader reference for live disk reloads; bake any procedural shaders to shd_XXX.res.
        var shaderPaths = new string[bake.ShaderList.Count];
        for (int i = 0; i < bake.ShaderList.Count; i++)
        {
            Shader shd = bake.ShaderList[i];
            string rp = shd.ResourcePath ?? "";
            if (rp.StartsWith("res://Shaders/", StringComparison.Ordinal)
                && rp.EndsWith(".gdshader", StringComparison.OrdinalIgnoreCase))
            {
                shaderPaths[i] = rp;
            }
            else
            {
                SaveResourceExternal(shd, $"{normalizedRes}/shd_{i:D3}.res");
                shaderPaths[i] = "";
            }
        }

        for (int i = 0; i < bake.MatList.Count; i++)
            SaveResourceExternal(bake.MatList[i], $"{normalizedRes}/mat_{i:D3}.res");

        return shaderPaths;
    }

    private static (int ExistingLodMeshes, int LodMeshesBuilt, int LodSurfacesBuilt, int TotalLodLevels) BakeMeshes(
        PlayBakeState bake, WildernessAssets assets, string normalizedRes)
    {
        int existingLodMeshes = 0;
        int lodMeshesBuilt = 0;
        int lodSurfacesBuilt = 0;
        int totalLodLevels = 0;

        for (int i = 0; i < bake.MeshList.Count; i++)
        {
            Mesh origMesh = bake.MeshList[i];
            Mesh finalMesh = origMesh;
            if (!bake.NonLodMeshes.Contains(origMesh) && origMesh is ArrayMesh arrMesh)
            {
                ArrayMesh? lodMesh = TryBuildHardwareLodMesh(
                    arrMesh,
                    assets,
                    out bool hadExistingLods,
                    out int surfsWithLod,
                    out int levelsBuilt);
                if (hadExistingLods)
                    existingLodMeshes++;
                if (lodMesh != null)
                {
                    finalMesh = lodMesh;
                    bake.MeshList[i] = lodMesh;
                    lodMeshesBuilt++;
                    lodSurfacesBuilt += surfsWithLod;
                    totalLodLevels += levelsBuilt;
                }
            }

            SaveResourceExternal(finalMesh, $"{normalizedRes}/mesh_{i:D3}.res");
        }

        return (existingLodMeshes, lodMeshesBuilt, lodSurfacesBuilt, totalLodLevels);
    }

    private static void WritePlayManifest(PlayBakeState bake, WildernessAssets assets, string[] shaderPaths, string absOutDir)
    {
        var manifest = new PlayAssetManifest
        {
            FormatVersion = PlayAssetsFormatVersion,
            TextureCount = bake.TexList.Count,
            ShaderCount = bake.ShaderList.Count,
            MaterialCount = bake.MatList.Count,
            MeshCount = bake.MeshList.Count,
            ShaderPaths = shaderPaths,

            ShaderRockSeam = bake.GetShdId(assets._rockSeamShader),
            ShaderTreeBarkSeam = bake.GetShdId(assets._treeBarkSeamShader),
            ShaderDeadwoodSeam = bake.GetShdId(assets._deadwoodSeamShader),
            ShaderDeadwoodSeamDouble = bake.GetShdId(assets._deadwoodSeamDoubleShader),
            ShaderFoliageFade = bake.GetShdId(assets._foliageFadeShader),
            ShaderAspenLeaf = bake.GetShdId(assets._aspenLeafShader),
            ShaderDeciduousShrub = bake.GetShdId(assets._deciduousShrubShader),
            ShaderGrassSeasonal = bake.GetShdId(assets._grassSeasonalShader),
            ShaderWildflowerSeasonal = bake.GetShdId(assets._wildflowerSeasonalShader),

            TexTerrainAlbedoArray = bake.GetTexId(assets.TerrainAlbedoArray),
            TexTerrainNormalArray = bake.GetTexId(assets.TerrainNormalArray),
            TexClearSkyHdri = bake.GetTexId(assets.ClearSkyHdri),
            TexWaterNormalMapA = bake.GetTexId(assets.WaterNormalMapA),
            TexWaterNormalMapB = bake.GetTexId(assets.WaterNormalMapB),
            TexWaterFoamTexture = bake.GetTexId(assets.WaterFoamTexture),
            TexWhite1x1 = bake.GetTexId(assets._whiteTex1x1),
            TexBlack1x1 = bake.GetTexId(assets._blackTex1x1),
            TexFlatNormal1x1 = bake.GetTexId(assets._flatNormalTex1x1),

            MatTerrain = bake.GetMatId(assets.TerrainMaterial),
            MatHydrologyWater = bake.GetMatId(assets.HydrologyWaterMaterial),
            MatWetRiverRock = bake.GetMatId(assets.WetRiverRockMaterial),

            MeshConiferImpostor = bake.GetMeshId(assets.ConiferImpostorMesh),
            MeshDeciduousImpostor = bake.GetMeshId(assets.DeciduousImpostorMesh),
            MeshNearConiferImpostor = bake.GetMeshId(assets.NearConiferImpostorMesh),
            MeshNearDeciduousImpostor = bake.GetMeshId(assets.NearDeciduousImpostorMesh),
            MeshFarBoulderProxy = bake.GetMeshId(assets.FarBoulderProxyMesh),
            MeshFarOutcropProxy = bake.GetMeshId(assets.FarOutcropProxyMesh),
            ExposedRootMeshIds = bake.ExposedRootIds,

            GroundSeamMaterialIds = bake.GetMatListIds(assets._groundSeamMaterials),
            FarRockProxyMaterialIds = bake.GetMatListIds(assets._farRockProxyMaterials),
            AspenLeafMaterialIds = bake.GetMatListIds(assets._aspenLeafMaterials),
            DeciduousShrubMaterialIds = bake.GetMatListIds(assets._deciduousShrubMaterials),
            GrassSeasonalMaterialIds = bake.GetMatListIds(assets._grassSeasonalMaterials),
            WildflowerSeasonalMaterialIds = bake.GetMatListIds(assets._wildflowerSeasonalMaterials),
            FoliageFadeHerbMaterialIds = bake.GetMatListIds(assets._foliageFadeHerbMaterials),
            FoliageFadeSnowMaterialIds = bake.GetMatListIds(assets._foliageFadeSnowMaterials),
            DeciduousImpostorMaterialIds = bake.GetMatListIds(assets._deciduousImpostorMaterials),

            SingleSlots = bake.SingleSlots,
            ArraySlots = bake.ArraySlots,
        };

        for (int i = 0; i < bake.AssetList.Count; i++)
        {
            MeshAsset a = bake.AssetList[i];
            var rec = new PlayMeshAssetRecord
            {
                NativeHeightM = a.NativeHeightM,
                NativeSpanM = a.NativeSpanM,
                NativeMaxHorizRadiusM = a.NativeMaxHorizRadiusM,
                NativeTrunkBaseRadiusM = a.NativeTrunkBaseRadiusM,
                NativeTrunkBaseOffsetXZ = new[] { a.NativeTrunkBaseOffsetXZ.X, a.NativeTrunkBaseOffsetXZ.Y },
                NativeSizeM = new[] { a.NativeSizeM.X, a.NativeSizeM.Y, a.NativeSizeM.Z },
                RootPlungeM = a.RootPlungeM,
                RootBarkMaterialId = bake.GetMatId(a.RootBarkMaterial),
            };
            if (a.Parts != null)
            {
                for (int p = 0; p < a.Parts.Count; p++)
                {
                    (Mesh pm, Transform3D xform) = a.Parts[p];
                    Basis b = xform.Basis;
                    Vector3 o = xform.Origin;
                    rec.Parts.Add(new PlayMeshPartRecord
                    {
                        MeshId = bake.GetMeshId(pm),
                        Basis = new[]
                        {
                            b.Column0.X, b.Column0.Y, b.Column0.Z,
                            b.Column1.X, b.Column1.Y, b.Column1.Z,
                            b.Column2.X, b.Column2.Y, b.Column2.Z,
                        },
                        Origin = new[] { o.X, o.Y, o.Z },
                    });
                }
            }
            manifest.Assets.Add(rec);
        }

        string manifestPath = Path.Combine(absOutDir, "manifest.json");
        string tmpManifestPath = $"{manifestPath}.{System.Environment.ProcessId}.tmp";
        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(tmpManifestPath, JsonSerializer.Serialize(manifest, jsonOpts));
        File.Move(tmpManifestPath, manifestPath, overwrite: true);
    }

    private bool TryLoadFromPlayAssets(string dirRes)
    {
        string normalizedRes = (dirRes ?? DefaultPlayAssetsDir).TrimEnd('/');
        string absDir = ProjectSettings.GlobalizePath(normalizedRes);
        string manifestPath = Path.Combine(absDir, "manifest.json");
        if (!File.Exists(manifestPath))
            return false;

        try
        {
            PlayAssetManifest? manifest = JsonSerializer.Deserialize<PlayAssetManifest>(File.ReadAllText(manifestPath));
            if (manifest == null || manifest.FormatVersion != PlayAssetsFormatVersion)
            {
                GD.PushWarning($"[WildernessAssets] Ignoring play_assets manifest with version {manifest?.FormatVersion} (expected {PlayAssetsFormatVersion}).");
                return false;
            }

            ResetRegistriesAndCaches();

            var shaders = new Shader[manifest.ShaderCount];
            for (int i = 0; i < manifest.ShaderCount; i++)
            {
                string extPath = (manifest.ShaderPaths != null && i < manifest.ShaderPaths.Length)
                    ? manifest.ShaderPaths[i]
                    : "";
                if (!string.IsNullOrEmpty(extPath))
                {
                    shaders[i] = GD.Load<Shader>(extPath)
                        ?? throw new InvalidOperationException($"Failed to load external shader '{extPath}'");
                }
                else
                {
                    shaders[i] = ResourceLoader.Load<Shader>($"{normalizedRes}/shd_{i:D3}.res", cacheMode: ResourceLoader.CacheMode.Reuse)
                        ?? throw new InvalidOperationException($"Failed to load shader shd_{i:D3}.res");
                }
            }

            var textures = new Texture[manifest.TextureCount];
            for (int i = 0; i < manifest.TextureCount; i++)
            {
                textures[i] = ResourceLoader.Load<Texture>($"{normalizedRes}/tex_{i:D3}.res", cacheMode: ResourceLoader.CacheMode.Reuse)
                    ?? throw new InvalidOperationException($"Failed to load texture tex_{i:D3}.res");
            }

            var materials = new Material[manifest.MaterialCount];
            for (int i = 0; i < manifest.MaterialCount; i++)
            {
                materials[i] = ResourceLoader.Load<Material>($"{normalizedRes}/mat_{i:D3}.res", cacheMode: ResourceLoader.CacheMode.Reuse)
                    ?? throw new InvalidOperationException($"Failed to load material mat_{i:D3}.res");
            }

            var meshes = new Mesh[manifest.MeshCount];
            for (int i = 0; i < manifest.MeshCount; i++)
            {
                meshes[i] = ResourceLoader.Load<Mesh>($"{normalizedRes}/mesh_{i:D3}.res", cacheMode: ResourceLoader.CacheMode.Reuse)
                    ?? throw new InvalidOperationException($"Failed to load mesh mesh_{i:D3}.res");
            }

            Shader GetShd(int id) => id >= 0 && id < shaders.Length ? shaders[id] : null!;
            Texture? GetTex(int id) => id >= 0 && id < textures.Length ? textures[id] : null;
            Material? GetMat(int id) => id >= 0 && id < materials.Length ? materials[id] : null;
            Mesh? GetMesh(int id) => id >= 0 && id < meshes.Length ? meshes[id] : null;

            _rockSeamShader = GetShd(manifest.ShaderRockSeam);
            _treeBarkSeamShader = GetShd(manifest.ShaderTreeBarkSeam);
            _deadwoodSeamShader = GetShd(manifest.ShaderDeadwoodSeam);
            _deadwoodSeamDoubleShader = GetShd(manifest.ShaderDeadwoodSeamDouble);
            _foliageFadeShader = GetShd(manifest.ShaderFoliageFade);
            _aspenLeafShader = GetShd(manifest.ShaderAspenLeaf);
            _deciduousShrubShader = GetShd(manifest.ShaderDeciduousShrub);
            _grassSeasonalShader = GetShd(manifest.ShaderGrassSeasonal);
            _wildflowerSeasonalShader = GetShd(manifest.ShaderWildflowerSeasonal);

            TerrainAlbedoArray = GetTex(manifest.TexTerrainAlbedoArray) as Texture2DArray
                ?? throw new InvalidOperationException("TerrainAlbedoArray missing from play_assets.");
            TerrainNormalArray = GetTex(manifest.TexTerrainNormalArray) as Texture2DArray
                ?? throw new InvalidOperationException("TerrainNormalArray missing from play_assets.");
            if (TerrainAlbedoArray.GetLayers() <= 0 || TerrainAlbedoArray.GetWidth() <= 0 || TerrainAlbedoArray.GetHeight() <= 0
                || TerrainNormalArray.GetLayers() <= 0 || TerrainNormalArray.GetWidth() <= 0 || TerrainNormalArray.GetHeight() <= 0
                || TerrainAlbedoArray.GetLayers() != TerrainNormalArray.GetLayers())
            {
                throw new InvalidOperationException(
                    $"Terrain texture arrays invalid in play_assets (albedo={TerrainAlbedoArray.GetWidth()}x{TerrainAlbedoArray.GetHeight()}x{TerrainAlbedoArray.GetLayers()}, normal={TerrainNormalArray.GetWidth()}x{TerrainNormalArray.GetHeight()}x{TerrainNormalArray.GetLayers()}).");
            }
            ClearSkyHdri = GetTex(manifest.TexClearSkyHdri) as ImageTexture
                ?? throw new InvalidOperationException("ClearSkyHdri missing from play_assets.");
            WaterNormalMapA = GetTex(manifest.TexWaterNormalMapA) as ImageTexture
                ?? throw new InvalidOperationException("WaterNormalMapA missing from play_assets.");
            WaterNormalMapB = GetTex(manifest.TexWaterNormalMapB) as ImageTexture
                ?? throw new InvalidOperationException("WaterNormalMapB missing from play_assets.");
            WaterFoamTexture = GetTex(manifest.TexWaterFoamTexture) as ImageTexture
                ?? throw new InvalidOperationException("WaterFoamTexture missing from play_assets.");
            _whiteTex1x1 = GetTex(manifest.TexWhite1x1) as ImageTexture;
            _blackTex1x1 = GetTex(manifest.TexBlack1x1) as ImageTexture;
            _flatNormalTex1x1 = GetTex(manifest.TexFlatNormal1x1) as ImageTexture;

            TerrainMaterial = GetMat(manifest.MatTerrain) as ShaderMaterial
                ?? throw new InvalidOperationException("Terrain material missing from play_assets.");
            HydrologyWaterMaterial = GetMat(manifest.MatHydrologyWater) as ShaderMaterial
                ?? throw new InvalidOperationException("HydrologyWaterMaterial missing from play_assets.");
            WetRiverRockMaterial = GetMat(manifest.MatWetRiverRock) as ShaderMaterial
                ?? throw new InvalidOperationException("WetRiverRockMaterial missing from play_assets.");

            ConiferImpostorMesh = GetMesh(manifest.MeshConiferImpostor) as ArrayMesh
                ?? throw new InvalidOperationException("ConiferImpostorMesh missing from play_assets.");
            DeciduousImpostorMesh = GetMesh(manifest.MeshDeciduousImpostor) as ArrayMesh
                ?? throw new InvalidOperationException("DeciduousImpostorMesh missing from play_assets.");
            NearConiferImpostorMesh = GetMesh(manifest.MeshNearConiferImpostor) as ArrayMesh
                ?? throw new InvalidOperationException("NearConiferImpostorMesh missing from play_assets.");
            NearDeciduousImpostorMesh = GetMesh(manifest.MeshNearDeciduousImpostor) as ArrayMesh
                ?? throw new InvalidOperationException("NearDeciduousImpostorMesh missing from play_assets.");
            FarBoulderProxyMesh = (GetMesh(manifest.MeshFarBoulderProxy) as ArrayMesh)!;
            FarOutcropProxyMesh = (GetMesh(manifest.MeshFarOutcropProxy) as ArrayMesh)!;

            int rootCount = manifest.ExposedRootMeshIds != null ? manifest.ExposedRootMeshIds.Length : 0;
            var roots = new List<Mesh>(rootCount);
            for (int i = 0; i < rootCount; i++)
            {
                Mesh? rootMesh = GetMesh(manifest.ExposedRootMeshIds![i]);
                if (rootMesh != null)
                    roots.Add(rootMesh);
            }
            ExposedRootVariants = roots.ToArray();

            void PopulateMatList(List<ShaderMaterial> target, int[]? ids)
            {
                if (ids == null) return;
                for (int i = 0; i < ids.Length; i++)
                {
                    if (GetMat(ids[i]) is ShaderMaterial sm && !target.Contains(sm))
                        target.Add(sm);
                }
            }
            PopulateMatList(_groundSeamMaterials, manifest.GroundSeamMaterialIds);
            PopulateMatList(_farRockProxyMaterials, manifest.FarRockProxyMaterialIds);
            PopulateMatList(_aspenLeafMaterials, manifest.AspenLeafMaterialIds);
            PopulateMatList(_deciduousShrubMaterials, manifest.DeciduousShrubMaterialIds);
            PopulateMatList(_grassSeasonalMaterials, manifest.GrassSeasonalMaterialIds);
            PopulateMatList(_wildflowerSeasonalMaterials, manifest.WildflowerSeasonalMaterialIds);
            PopulateMatList(_foliageFadeHerbMaterials, manifest.FoliageFadeHerbMaterialIds);
            PopulateMatList(_foliageFadeSnowMaterials, manifest.FoliageFadeSnowMaterialIds);
            PopulateMatList(_deciduousImpostorMaterials, manifest.DeciduousImpostorMaterialIds);

            _treeImpostorMaterials.Clear();
            void RegisterImpostorMat(ArrayMesh? impMesh)
            {
                if (impMesh != null && impMesh.GetSurfaceCount() > 0
                    && impMesh.SurfaceGetMaterial(0) is ShaderMaterial sm
                    && !_treeImpostorMaterials.Contains(sm))
                {
                    _treeImpostorMaterials.Add(sm);
                }
            }
            RegisterImpostorMat(ConiferImpostorMesh);
            RegisterImpostorMat(DeciduousImpostorMesh);
            RegisterImpostorMat(NearConiferImpostorMesh);
            RegisterImpostorMat(NearDeciduousImpostorMesh);

            float snowDensity = SnowDensityKgPerM3Float;
            TerrainMaterial.SetShaderParameter("u_snow_density", snowDensity);
            void PushSnowDensity(ShaderMaterial sm) => sm.SetShaderParameter("u_snow_density", snowDensity);
            ForEachValid(_groundSeamMaterials, PushSnowDensity);
            ForEachValid(_deciduousShrubMaterials, PushSnowDensity);
            ForEachValid(_grassSeasonalMaterials, PushSnowDensity);
            ForEachValid(_wildflowerSeasonalMaterials, PushSnowDensity);
            ForEachValid(_foliageFadeHerbMaterials, PushSnowDensity);
            ForEachValid(_foliageFadeSnowMaterials, PushSnowDensity);

            var loadedAssets = new MeshAsset[manifest.Assets.Count];
            for (int i = 0; i < manifest.Assets.Count; i++)
            {
                PlayMeshAssetRecord rec = manifest.Assets[i];
                var a = new MeshAsset
                {
                    NativeHeightM = rec.NativeHeightM,
                    NativeSpanM = rec.NativeSpanM,
                    NativeMaxHorizRadiusM = rec.NativeMaxHorizRadiusM,
                    NativeTrunkBaseRadiusM = rec.NativeTrunkBaseRadiusM,
                    NativeTrunkBaseOffsetXZ = rec.NativeTrunkBaseOffsetXZ != null && rec.NativeTrunkBaseOffsetXZ.Length == 2
                        ? new Vector2(rec.NativeTrunkBaseOffsetXZ[0], rec.NativeTrunkBaseOffsetXZ[1])
                        : Vector2.Zero,
                    NativeSizeM = rec.NativeSizeM != null && rec.NativeSizeM.Length == 3
                        ? new Vector3(rec.NativeSizeM[0], rec.NativeSizeM[1], rec.NativeSizeM[2])
                        : Vector3.One,
                    RootPlungeM = rec.RootPlungeM,
                    RootBarkMaterial = GetMat(rec.RootBarkMaterialId),
                };
                if (rec.Parts != null)
                {
                    for (int p = 0; p < rec.Parts.Count; p++)
                    {
                        PlayMeshPartRecord pr = rec.Parts[p];
                        Mesh? pm = GetMesh(pr.MeshId);
                        if (pm == null) continue;
                        Basis b = pr.Basis != null && pr.Basis.Length == 9
                            ? new Basis(
                                new Vector3(pr.Basis[0], pr.Basis[1], pr.Basis[2]),
                                new Vector3(pr.Basis[3], pr.Basis[4], pr.Basis[5]),
                                new Vector3(pr.Basis[6], pr.Basis[7], pr.Basis[8]))
                            : Basis.Identity;
                        Vector3 o = pr.Origin != null && pr.Origin.Length == 3
                            ? new Vector3(pr.Origin[0], pr.Origin[1], pr.Origin[2])
                            : Vector3.Zero;
                        a.Parts.Add((pm, new Transform3D(b, o)));
                    }
                }
                loadedAssets[i] = a;
            }

            MeshAsset? GetSingle(string name)
            {
                if (manifest.SingleSlots != null
                    && manifest.SingleSlots.TryGetValue(name, out int id)
                    && id >= 0 && id < loadedAssets.Length)
                    return loadedAssets[id];
                return null;
            }

            MeshAsset[] GetArray(string name)
            {
                if (manifest.ArraySlots == null
                    || !manifest.ArraySlots.TryGetValue(name, out int[]? ids)
                    || ids == null || ids.Length == 0)
                    return Array.Empty<MeshAsset>();
                var list = new List<MeshAsset>(ids.Length);
                for (int i = 0; i < ids.Length; i++)
                {
                    int id = ids[i];
                    if (id >= 0 && id < loadedAssets.Length)
                        list.Add(loadedAssets[id]);
                }
                return list.ToArray();
            }

            foreach (SingleSlotDescriptor slot in SingleSlotTable)
            {
                MeshAsset? resolved = GetSingle(slot.Name);
                if (slot.Required && resolved == null)
                    throw new InvalidOperationException($"Required single asset '{slot.Name}' missing from play_assets.");
                slot.Set(this, resolved);
            }
            foreach (ArraySlotDescriptor slot in ArraySlotTable)
                slot.Set(this, GetArray(slot.Name));

            return true;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[WildernessAssets] Failed to load play_assets from '{normalizedRes}', falling back to raw load: {ex.Message}");
            ResetPartiallyLoadedState();
            return false;
        }
    }

    private static TextureBakeUsage ClassifyShaderUniformUsage(string? uniformName)
    {
        string n = (uniformName ?? "").ToLowerInvariant();
        if (n.Contains("lut") || n.Contains("mask") || n.Contains("dyn_surface") || n.Contains("surf_hydro")
            || n.Contains("water_normal") || n.Contains("water_foam") || n.Contains("surface_ice"))
            return TextureBakeUsage.KeepRaw;
        if (n == "normal_arr")
            return TextureBakeUsage.NormalRgbaHeight;
        if (n.Contains("normal") || n.EndsWith("_nor"))
            return TextureBakeUsage.NormalRgb;
        if (n.Contains("albedo") || n.Contains("diff")
            || n.Contains("ground_dirt") || n.Contains("ground_moss")
            || n.Contains("snow_tex") || n.Contains("gravel_tex") || n.Contains("rock_tex"))
            return TextureBakeUsage.AlbedoSrgb;
        if (n.Contains("rough") || n.Contains("ao") || n.Contains("orm") || n.Contains("metal")
            || n.Contains("disp") || n.EndsWith("_arm") || n.Contains("_arm_"))
            return TextureBakeUsage.GenericData;
        return TextureBakeUsage.KeepRaw;
    }

    private static bool IsImageEligibleForBptc(Image? img)
    {
        if (img == null || img.IsEmpty()) return false;
        int w = img.GetWidth();
        int h = img.GetHeight();
        if (w < 32 || h < 32) return false;
        if ((w & 3) != 0 || (h & 3) != 0) return false;

        Image.Format fmt = img.GetFormat();
        if (fmt == Image.Format.BptcRgba) return false;
        return fmt == Image.Format.Rgb8 || fmt == Image.Format.Rgba8;
    }

    private static void WarmUpBptcEncoder()
    {
        using Image dummy = Image.CreateEmpty(4, 4, useMipmaps: false, Image.Format.Rgba8);
        dummy.Fill(new Color(0.5f, 0.5f, 1.0f, 1.0f));
        dummy.GenerateMipmaps(false);
        dummy.Compress(Image.CompressMode.Bptc, Image.CompressSource.Generic);
    }

    private static bool TryCompressImageBptc(Image? img, TextureBakeUsage usage, string label = "")
    {
        if (img == null || img.IsEmpty()) return false;
        try
        {
            if (img.IsCompressed() && img.Decompress() != Error.Ok)
                return false;

            // Convert to Rgba8 for uniform BC7 block compression across all 3/4-channel inputs.
            if (img.GetFormat() != Image.Format.Rgba8)
                img.Convert(Image.Format.Rgba8);

            // Preserve pre-generated normal RGB + un-renormalized height A mipmaps for NormalRgbaHeight.
            bool renormalize = usage == TextureBakeUsage.NormalRgb;
            if (!img.HasMipmaps() || renormalize)
            {
                if (img.GenerateMipmaps(renormalize) != Error.Ok)
                    return false;
            }

            // Use CompressSource.Generic (BC7 RGBA) for normal maps instead of CompressSource.Normal (BC5 RG)
            // because terrain and seam shaders sample normal maps as full 3-channel .rgb.
            Image.CompressSource src = usage == TextureBakeUsage.AlbedoSrgb
                ? Image.CompressSource.Srgb
                : Image.CompressSource.Generic;

            Error err = img.Compress(Image.CompressMode.Bptc, src);
            return err == Error.Ok && img.GetFormat() == Image.Format.BptcRgba;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[PlayAssetBaker] BC7 compression failed for '{label}' ({img.GetWidth()}x{img.GetHeight()}): {ex.Message}");
            return false;
        }
    }

    private static long EstimateImageBytes(Image? img)
        => img == null || img.IsEmpty() ? 0L : img.GetDataSize();

    private static void ReplaceTexturesOnMaterial(Material mat, Dictionary<Texture, Texture> map)
    {
        if (mat is ShaderMaterial sm && sm.Shader != null)
        {
            foreach (Variant item in sm.Shader.GetShaderUniformList())
            {
                if (item.VariantType != Variant.Type.Dictionary) continue;
                var dict = item.AsGodotDictionary();
                if (!dict.TryGetValue("name", out Variant nameVar)) continue;
                string uName = nameVar.AsString();
                if (string.IsNullOrEmpty(uName)) continue;
                Variant val = sm.GetShaderParameter(uName);
                if (val.VariantType != Variant.Type.Object) continue;
                if (val.AsGodotObject() is Texture tex && map.TryGetValue(tex, out Texture? replacement))
                    sm.SetShaderParameter(uName, replacement);
            }
        }
        else if (mat is StandardMaterial3D std)
        {
            if (std.AlbedoTexture != null && map.TryGetValue(std.AlbedoTexture, out Texture? tAlb) && tAlb is Texture2D a2d)
                std.AlbedoTexture = a2d;
            if (std.NormalTexture != null && map.TryGetValue(std.NormalTexture, out Texture? tNor) && tNor is Texture2D n2d)
                std.NormalTexture = n2d;
            if (std.RoughnessTexture != null && map.TryGetValue(std.RoughnessTexture, out Texture? tRgh) && tRgh is Texture2D r2d)
                std.RoughnessTexture = r2d;
            if (std.MetallicTexture != null && map.TryGetValue(std.MetallicTexture, out Texture? tMet) && tMet is Texture2D m2d)
                std.MetallicTexture = m2d;
            if (std.AOTexture != null && map.TryGetValue(std.AOTexture, out Texture? tAo) && tAo is Texture2D ao2d)
                std.AOTexture = ao2d;
            if (std.OrmTexture != null && map.TryGetValue(std.OrmTexture, out Texture? tOrm) && tOrm is Texture2D orm2d)
                std.OrmTexture = orm2d;
            if (std.DetailAlbedo != null && map.TryGetValue(std.DetailAlbedo, out Texture? tDa) && tDa is Texture2D da2d)
                std.DetailAlbedo = da2d;
            if (std.DetailNormal != null && map.TryGetValue(std.DetailNormal, out Texture? tDn) && tDn is Texture2D dn2d)
                std.DetailNormal = dn2d;
            if (std.EmissionTexture != null && map.TryGetValue(std.EmissionTexture, out Texture? tEm) && tEm is Texture2D em2d)
                std.EmissionTexture = em2d;
            if (std.HeightmapTexture != null && map.TryGetValue(std.HeightmapTexture, out Texture? tHt) && tHt is Texture2D ht2d)
                std.HeightmapTexture = ht2d;
        }
    }

    private static void SaveResourceExternal(Resource res, string resPath)
    {
        Error err = ResourceSaver.Save(
            res,
            resPath,
            ResourceSaver.SaverFlags.Compress | ResourceSaver.SaverFlags.ChangePath);
        if (err != Error.Ok)
            throw new InvalidOperationException($"ResourceSaver.Save failed for '{resPath}' ({err}).");
        if (res.ResourcePath != resPath)
            res.TakeOverPath(resPath);
    }

    private static bool IsSurfaceEligibleForHardwareLod(ArrayMesh mesh, int surfIdx, WildernessAssets assets)
    {
        if (mesh.SurfaceGetPrimitiveType(surfIdx) != Mesh.PrimitiveType.Triangles)
            return false;

        int indexLen = mesh.SurfaceGetArrayIndexLen(surfIdx);
        int vertLen = mesh.SurfaceGetArrayLen(surfIdx);
        int triCount = indexLen > 0 ? indexLen / 3 : vertLen / 3;
        if (triCount < 250)
            return false;

        Material? mat = mesh.SurfaceGetMaterial(surfIdx);
        if (mat != null)
        {
            if (ReferenceEquals(mat, assets.HydrologyWaterMaterial))
                return false;
            // Treats foliage_fade.gdshader with u_alpha_scissor < 0 as opaque so solid stems remain LOD-eligible.
            if (assets.IsAlphaFoliageSurfaceMaterial(mat))
                return false;
        }
        return true;
    }

    private static ArrayMesh? TryBuildHardwareLodMesh(
        ArrayMesh src,
        WildernessAssets assets,
        out bool hadExistingLods,
        out int surfsWithLod,
        out int totalLevels)
    {
        hadExistingLods = false;
        surfsWithLod = 0;
        totalLevels = 0;
        int surfCount = src.GetSurfaceCount();
        if (surfCount <= 0)
            return null;

        // Inspect existing LODs first via ImporterMesh.FromMesh(src) so existing hardware LODs are preserved.
        using ImporterMesh? existingImp = ImporterMesh.FromMesh(src);
        var existingLodCounts = new int[surfCount];
        bool anyNeedNewLod = false;
        var needNewLod = new bool[surfCount];
        for (int s = 0; s < surfCount; s++)
        {
            int existCount = (existingImp != null && s < existingImp.GetSurfaceCount())
                ? existingImp.GetSurfaceLodCount(s)
                : 0;
            existingLodCounts[s] = existCount;
            if (existCount > 0)
                hadExistingLods = true;

            if (existCount == 0 && IsSurfaceEligibleForHardwareLod(src, s, assets))
            {
                needNewLod[s] = true;
                anyNeedNewLod = true;
            }
        }
        if (!anyNeedNewLod)
            return null;

        var dst = new ArrayMesh();
        for (int s = 0; s < surfCount; s++)
        {
            Mesh.PrimitiveType prim = src.SurfaceGetPrimitiveType(s);
            string surfName = src.SurfaceGetName(s);
            Material? mat = src.SurfaceGetMaterial(s);

            if (!needNewLod[s])
            {
                if (existingLodCounts[s] > 0 && existingImp != null && s < existingImp.GetSurfaceCount())
                {
                    global::Godot.Collections.Dictionary? keepLodDict = ExtractSurfaceLodDict(existingImp, s);
                    global::Godot.Collections.Array keepArrays = existingImp.GetSurfaceArrays(s);
                    AppendArrayMeshSurface(dst, s, prim, keepArrays, mat, surfName, keepLodDict);
                }
                else
                {
                    global::Godot.Collections.Array keepArrays = src.SurfaceGetArrays(s);
                    if (keepArrays == null || keepArrays.Count == 0)
                    {
                        dst.Dispose();
                        return null;
                    }
                    AppendArrayMeshSurface(dst, s, prim, keepArrays, mat, surfName);
                }
                continue;
            }

            global::Godot.Collections.Array arrays = src.SurfaceGetArrays(s);
            if (arrays == null || arrays.Count == 0)
            {
                dst.Dispose();
                return null;
            }

            global::Godot.Collections.Array workArrays = arrays;
            bool hasIndices = workArrays.Count > (int)Mesh.ArrayType.Index
                && workArrays[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil;
            if (!hasIndices)
            {
                using var st = new SurfaceTool();
                st.CreateFrom(src, s);
                st.Index();
                workArrays = st.CommitToArrays();
            }

            if (TryGenerateSolidSurfaceLods(prim, workArrays, mat, surfName, out global::Godot.Collections.Array impArrays, out global::Godot.Collections.Dictionary? lodDict)
                && lodDict != null)
            {
                AppendArrayMeshSurface(dst, s, prim, impArrays, mat, surfName, lodDict);
                surfsWithLod++;
                totalLevels += lodDict.Count;
            }
            else
            {
                AppendArrayMeshSurface(dst, s, prim, arrays, mat, surfName);
            }
        }

        if (surfsWithLod == 0)
        {
            dst.Dispose();
            return null;
        }

        dst.CustomAabb = src.CustomAabb;
        if (src.ShadowMesh != null)
            dst.ShadowMesh = src.ShadowMesh;
        return dst;
    }
}
