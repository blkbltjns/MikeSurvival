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
    public const int PlayAssetsFormatVersion = 10;
    public const string DefaultPlayAssetsDir = "res://.play_assets";

    private enum TextureBakeUsage
    {
        KeepRaw = 0,
        AlbedoSrgb = 1,
        NormalRgb = 2,
        GenericData = 3,
    }

    private sealed class PlayAssetManifest
    {
        public int FormatVersion { get; set; }
        public int TextureCount { get; set; }
        public int ShaderCount { get; set; }
        public int MaterialCount { get; set; }
        public int MeshCount { get; set; }

        public int ShaderGroundSeamBack { get; set; } = -1;
        public int ShaderGroundSeamDouble { get; set; } = -1;
        public int ShaderFoliageFade { get; set; } = -1;
        public int ShaderOpaqueFoliageFade { get; set; } = -1;
        public int ShaderAspenLeaf { get; set; } = -1;
        public int ShaderDeciduousShrub { get; set; } = -1;
        public int ShaderGrassSeasonal { get; set; } = -1;
        public int ShaderWildflowerSeasonal { get; set; } = -1;

        public int TexTerrainAlbedoArray { get; set; } = -1;
        public int TexTerrainNormalArray { get; set; } = -1;
        public int TexClearSkyHdri { get; set; } = -1;
        public int TexWaterNormalMapA { get; set; } = -1;
        public int TexWaterNormalMapB { get; set; } = -1;
        public int TexWaterFoamCausticsMap { get; set; } = -1;
        public int TexWhite1x1 { get; set; } = -1;
        public int TexBlack1x1 { get; set; } = -1;
        public int TexFlatNormal1x1 { get; set; } = -1;

        public int MatTerrain { get; set; } = -1;
        public int MatWaterSeep { get; set; } = -1;
        public int MatHydrologyWater { get; set; } = -1;
        public int MatWetRiverRock { get; set; } = -1;

        public int MeshConiferImpostor { get; set; } = -1;
        public int MeshDeciduousImpostor { get; set; } = -1;
        public int MeshNearConiferImpostor { get; set; } = -1;
        public int MeshNearDeciduousImpostor { get; set; } = -1;
        public int MeshWaterSeep { get; set; } = -1;
        public int[] ExposedRootMeshIds { get; set; } = Array.Empty<int>();

        public int[] GroundSeamMaterialIds { get; set; } = Array.Empty<int>();
        public int[] AspenLeafMaterialIds { get; set; } = Array.Empty<int>();
        public int[] DeciduousShrubMaterialIds { get; set; } = Array.Empty<int>();
        public int[] GrassSeasonalMaterialIds { get; set; } = Array.Empty<int>();
        public int[] WildflowerSeasonalMaterialIds { get; set; } = Array.Empty<int>();
        public int[] FoliageFadeHerbMaterialIds { get; set; } = Array.Empty<int>();
        public int[] DecidImpostorMaterialIds { get; set; } = Array.Empty<int>();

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
        public float[] NativeSizeM { get; set; } = Array.Empty<float>();
        public float RootPlungeM { get; set; }
        public int RootBarkMaterialId { get; set; } = -1;
        public List<PlayMeshPartRecord> Parts { get; set; } = new();
    }

    private sealed class PlayMeshPartRecord
    {
        public int MeshId { get; set; } = -1;
        public float[] Basis { get; set; } = Array.Empty<float>();
        public float[] Origin { get; set; } = Array.Empty<float>();
    }

    public static int BakePlayAssets(string outDirRes = DefaultPlayAssetsDir)
    {
        var totalSw = Stopwatch.StartNew();
        try
        {
            string normalizedRes = (outDirRes ?? DefaultPlayAssetsDir).TrimEnd('/');
            string absOutDir = ProjectSettings.GlobalizePath(normalizedRes);
            if (Directory.Exists(absOutDir))
                Directory.Delete(absOutDir, recursive: true);
            Directory.CreateDirectory(absOutDir);

            GD.Print($"[PlayAssetBaker] Loading raw assets for offline bake -> '{absOutDir}'...");
            var rawSw = Stopwatch.StartNew();
            var assets = new WildernessAssets();
            assets.LoadAllRaw();
            rawSw.Stop();
            GD.Print($"[PlayAssetBaker] Raw load finished in {rawSw.Elapsed.TotalMilliseconds:F0} ms.");

            // 1. Collect unique MeshAssets, Meshes, Materials, Shaders, Textures.
            var assetToId = new Dictionary<MeshAsset, int>();
            var assetList = new List<MeshAsset>();
            var meshToId = new Dictionary<Mesh, int>();
            var meshList = new List<Mesh>();
            var matToId = new Dictionary<Material, int>();
            var matList = new List<Material>();
            var shaderToId = new Dictionary<Shader, int>();
            var shaderList = new List<Shader>();
            var texToId = new Dictionary<Texture, int>();
            var texList = new List<Texture>();
            var texUsage = new Dictionary<Texture, TextureBakeUsage>();
            var nonLodMeshes = new HashSet<Mesh>();
            var foliageMaterials = new HashSet<Material>();

            int RegisterShader(Shader shd)
            {
                if (shd == null) return -1;
                if (shaderToId.TryGetValue(shd, out int id)) return id;
                id = shaderList.Count;
                shaderList.Add(shd);
                shaderToId[shd] = id;
                return id;
            }

            void RegisterTexture(Texture tex, TextureBakeUsage usage)
            {
                if (tex == null) return;
                if (!texToId.ContainsKey(tex))
                {
                    texToId[tex] = texList.Count;
                    texList.Add(tex);
                    texUsage[tex] = usage;
                    return;
                }
                TextureBakeUsage existing = texUsage[tex];
                if (existing == TextureBakeUsage.KeepRaw || usage == TextureBakeUsage.KeepRaw)
                {
                    texUsage[tex] = TextureBakeUsage.KeepRaw;
                }
                else if (existing != usage)
                {
                    // Prefer NormalRgb > AlbedoSrgb > GenericData when the same texture is referenced twice.
                    if (usage == TextureBakeUsage.NormalRgb)
                        texUsage[tex] = TextureBakeUsage.NormalRgb;
                    else if (usage == TextureBakeUsage.AlbedoSrgb && existing == TextureBakeUsage.GenericData)
                        texUsage[tex] = TextureBakeUsage.AlbedoSrgb;
                }
            }

            int RegisterMaterial(Material mat)
            {
                if (mat == null) return -1;
                if (matToId.TryGetValue(mat, out int id)) return id;
                id = matList.Count;
                matList.Add(mat);
                matToId[mat] = id;

                if (mat is ShaderMaterial sm)
                {
                    if (sm.Shader != null)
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
                            GodotObject obj = paramVal.AsGodotObject();
                            if (obj is Texture tex)
                                RegisterTexture(tex, ClassifyShaderUniformUsage(uName));
                        }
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

            int RegisterMesh(Mesh mesh, bool allowLod = true)
            {
                if (mesh == null) return -1;
                if (!allowLod)
                    nonLodMeshes.Add(mesh);
                if (meshToId.TryGetValue(mesh, out int id)) return id;
                id = meshList.Count;
                meshList.Add(mesh);
                meshToId[mesh] = id;

                int surfCount = mesh.GetSurfaceCount();
                for (int s = 0; s < surfCount; s++)
                {
                    Material sm = mesh.SurfaceGetMaterial(s);
                    if (sm != null)
                        RegisterMaterial(sm);
                }
                return id;
            }

            int RegisterAsset(MeshAsset asset, bool allowLod = true)
            {
                if (asset == null) return -1;
                if (assetToId.TryGetValue(asset, out int id))
                {
                    if (!allowLod && asset.Parts != null)
                    {
                        for (int i = 0; i < asset.Parts.Count; i++)
                        {
                            if (asset.Parts[i].Mesh != null)
                                nonLodMeshes.Add(asset.Parts[i].Mesh);
                        }
                    }
                    return id;
                }
                id = assetList.Count;
                assetList.Add(asset);
                assetToId[asset] = id;

                if (asset.Parts != null)
                {
                    for (int i = 0; i < asset.Parts.Count; i++)
                        RegisterMesh(asset.Parts[i].Mesh, allowLod: allowLod);
                }
                if (asset.RootBarkMaterial != null)
                    RegisterMaterial(asset.RootBarkMaterial);
                return id;
            }

            int[] RegisterAssetArray(MeshAsset[] arr, bool allowLod = true)
            {
                if (arr == null || arr.Length == 0) return Array.Empty<int>();
                var ids = new int[arr.Length];
                for (int i = 0; i < arr.Length; i++)
                    ids[i] = RegisterAsset(arr[i], allowLod: allowLod);
                return ids;
            }

            // Mark foliage/impostor/water materials so offline hardware LOD never collapses foliage cards.
            foreach (ShaderMaterial sm in s_aspenLeafMaterials) foliageMaterials.Add(sm);
            foreach (ShaderMaterial sm in s_deciduousShrubMaterials) foliageMaterials.Add(sm);
            foreach (ShaderMaterial sm in s_grassSeasonalMaterials) foliageMaterials.Add(sm);
            foreach (ShaderMaterial sm in s_wildflowerSeasonalMaterials) foliageMaterials.Add(sm);
            foreach (ShaderMaterial sm in s_foliageFadeHerbMaterials) foliageMaterials.Add(sm);
            foreach (ShaderMaterial sm in s_decidImpostorMaterials) foliageMaterials.Add(sm);
            if (WaterSeepMaterial != null) foliageMaterials.Add(WaterSeepMaterial);
            if (HydrologyWaterMaterial != null) foliageMaterials.Add(HydrologyWaterMaterial);

            // Protect small/procedural/HDR textures from lossy compression.
            RegisterTexture(TerrainAlbedoArray, TextureBakeUsage.AlbedoSrgb);
            RegisterTexture(TerrainNormalArray, TextureBakeUsage.NormalRgb);
            RegisterTexture(assets.ClearSkyHdri, TextureBakeUsage.KeepRaw);
            RegisterTexture(WaterNormalMapA, TextureBakeUsage.KeepRaw);
            RegisterTexture(WaterNormalMapB, TextureBakeUsage.KeepRaw);
            RegisterTexture(WaterFoamCausticsMap, TextureBakeUsage.KeepRaw);
            RegisterTexture(s_whiteTex1x1, TextureBakeUsage.KeepRaw);
            RegisterTexture(s_blackTex1x1, TextureBakeUsage.KeepRaw);
            RegisterTexture(s_flatNormalTex1x1, TextureBakeUsage.KeepRaw);

            // Register static shaders.
            RegisterShader(s_groundSeamShaderCullBack);
            RegisterShader(s_groundSeamShaderCullDisabled);
            RegisterShader(s_foliageFadeShader);
            RegisterShader(s_opaqueFoliageFadeShader);
            RegisterShader(s_aspenLeafShader);
            RegisterShader(s_deciduousShrubShader);
            RegisterShader(s_grassSeasonalShader);
            RegisterShader(s_wildflowerSeasonalShader);

            // Register static materials & meshes.
            RegisterMaterial(assets.TerrainMaterial);
            RegisterMaterial(WaterSeepMaterial);
            RegisterMaterial(HydrologyWaterMaterial);
            RegisterMaterial(WetRiverRockMaterial);
            foreach (ShaderMaterial sm in s_groundSeamMaterials) RegisterMaterial(sm);
            foreach (ShaderMaterial sm in s_aspenLeafMaterials) RegisterMaterial(sm);
            foreach (ShaderMaterial sm in s_deciduousShrubMaterials) RegisterMaterial(sm);
            foreach (ShaderMaterial sm in s_grassSeasonalMaterials) RegisterMaterial(sm);
            foreach (ShaderMaterial sm in s_wildflowerSeasonalMaterials) RegisterMaterial(sm);
            foreach (ShaderMaterial sm in s_foliageFadeHerbMaterials) RegisterMaterial(sm);
            foreach (ShaderMaterial sm in s_decidImpostorMaterials) RegisterMaterial(sm);

            RegisterMesh(ConiferImpostorMesh, allowLod: false);
            RegisterMesh(DeciduousImpostorMesh, allowLod: false);
            RegisterMesh(NearConiferImpostorMesh, allowLod: false);
            RegisterMesh(NearDeciduousImpostorMesh, allowLod: false);
            RegisterMesh(WaterSeepMesh, allowLod: false);
            var exposedRootIds = new int[ExposedRootVariants.Length];
            for (int i = 0; i < ExposedRootVariants.Length; i++)
                exposedRootIds[i] = RegisterMesh(ExposedRootVariants[i], allowLod: true);

            // Register all single & array MeshAsset properties.
            var singleSlots = new Dictionary<string, int>
            {
                ["ConiferTree"] = RegisterAsset(assets.ConiferTree),
                ["ConiferSapling"] = RegisterAsset(assets.ConiferSapling),
                ["DeciduousTree"] = RegisterAsset(assets.DeciduousTree),
                ["DeadSnag"] = RegisterAsset(assets.DeadSnag),
                ["FallenDeadSnag"] = RegisterAsset(assets.FallenDeadSnag),
                ["Boulder01"] = RegisterAsset(assets.Boulder01),
                ["RockMoss01"] = RegisterAsset(assets.RockMoss01),
                ["DeadTreeTrunk"] = RegisterAsset(assets.DeadTreeTrunk),
                ["DeadTreeTrunk02"] = RegisterAsset(assets.DeadTreeTrunk02),
                ["TreeStump"] = RegisterAsset(assets.TreeStump),
                ["DryBranches"] = RegisterAsset(assets.DryBranches),
                ["PineRoots"] = RegisterAsset(assets.PineRoots),
                ["SingleRoot"] = RegisterAsset(assets.SingleRoot),
                ["ScreeRock"] = RegisterAsset(assets.ScreeRock),
                ["Rock09"] = RegisterAsset(assets.Rock09),
                ["Stone01"] = RegisterAsset(assets.Stone01),
            };
            var arraySlots = new Dictionary<string, int[]>
            {
                ["ConiferTreeVariants"] = RegisterAssetArray(assets.ConiferTreeVariants),
                ["ConiferTreeLod2Variants"] = RegisterAssetArray(assets.ConiferTreeLod2Variants),
                ["DeciduousTreeVariants"] = RegisterAssetArray(assets.DeciduousTreeVariants),
                ["DeciduousTreeLod2Variants"] = RegisterAssetArray(assets.DeciduousTreeLod2Variants),
                ["StumpVariants"] = RegisterAssetArray(assets.StumpVariants),
                ["DryBranchVariants"] = RegisterAssetArray(assets.DryBranchVariants),
                ["RootVariants"] = RegisterAssetArray(assets.RootVariants),
                ["Stone01Variants"] = RegisterAssetArray(assets.Stone01Variants),
                ["BoulderVariants"] = RegisterAssetArray(assets.BoulderVariants),
                ["GraniteOutcropVariants"] = RegisterAssetArray(assets.GraniteOutcropVariants),
                ["ScreeVariants"] = RegisterAssetArray(assets.ScreeVariants),
                ["FastShrubVariants"] = RegisterAssetArray(assets.FastShrubVariants, allowLod: false),
                ["ShrubVariants"] = RegisterAssetArray(assets.ShrubVariants, allowLod: false),
                ["RiparianShrubVariants"] = RegisterAssetArray(assets.RiparianShrubVariants, allowLod: false),
                ["WeedVariants"] = RegisterAssetArray(assets.WeedVariants, allowLod: false),
                ["NettleVariants"] = RegisterAssetArray(assets.NettleVariants, allowLod: false),
                ["UnderstoryVariants"] = RegisterAssetArray(assets.UnderstoryVariants, allowLod: false),
                ["GrassTuftVariants"] = RegisterAssetArray(assets.GrassTuftVariants, allowLod: false),
                ["WildflowerVariants"] = RegisterAssetArray(assets.WildflowerVariants, allowLod: false),
                ["BarkDebrisVariants"] = RegisterAssetArray(assets.BarkDebrisVariants),
            };

            // 2. Pass A: Parallel BC7/BPTC texture compression + mipmap generation.
            var texSw = Stopwatch.StartNew();
            WarmUpBptcEncoder();

            var replacedTextures = new Dictionary<Texture, Texture>(texList.Count);
            int compressedTexCount = 0;
            long rawTexBytes = 0;
            long bakedTexBytes = 0;

            // Optimize Texture2DArray layers (terrain albedo + terrain normal arrays).
            var arrayTargets = new List<(int Id, Texture2DArray Arr, TextureBakeUsage Usage)>();
            var imageJobs = new List<(int Id, Texture OrigTex, Image WorkImg, TextureBakeUsage Usage)>();

            for (int i = 0; i < texList.Count; i++)
            {
                Texture tex = texList[i];
                TextureBakeUsage usage = texUsage[tex];
                if (tex is Texture2DArray arr && usage != TextureBakeUsage.KeepRaw)
                {
                    arrayTargets.Add((i, arr, usage));
                }
                else if (tex is Texture2D tex2d && usage != TextureBakeUsage.KeepRaw)
                {
                    Image img = tex2d.GetImage();
                    if (IsImageEligibleForBptc(img))
                    {
                        rawTexBytes += EstimateImageBytes(img);
                        imageJobs.Add((i, tex, (Image)img.Duplicate(), usage));
                    }
                }
            }

            // Compress Texture2DArray layers in parallel per array.
            foreach ((int id, Texture2DArray arr, TextureBakeUsage usage) in arrayTargets)
            {
                int layerCount = arr.GetLayers();
                if (layerCount <= 0) continue;
                var layerImgs = new Image[layerCount];
                bool allEligible = true;
                for (int l = 0; l < layerCount; l++)
                {
                    Image layerImg = arr.GetLayerData(l);
                    if (!IsImageEligibleForBptc(layerImg))
                    {
                        allEligible = false;
                        break;
                    }
                    rawTexBytes += EstimateImageBytes(layerImg);
                    layerImgs[l] = (Image)layerImg.Duplicate();
                }
                if (!allEligible) continue;

                var okFlags = new bool[layerCount];
                Parallel.For(0, layerCount, l =>
                {
                    okFlags[l] = TryCompressImageBptc(layerImgs[l], usage);
                });

                bool allOk = true;
                Image.Format firstFmt = layerImgs[0].GetFormat();
                for (int l = 0; l < layerCount; l++)
                {
                    if (!okFlags[l] || layerImgs[l].GetFormat() != firstFmt)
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
                        godotArr.Add(layerImgs[l]);
                    }
                    var newArr = new Texture2DArray();
                    Error err = newArr.CreateFromImages(godotArr);
                    if (err == Error.Ok)
                    {
                        replacedTextures[arr] = newArr;
                        texList[id] = newArr;
                        compressedTexCount += layerCount;
                    }
                    else
                    {
                        GD.PushWarning($"[PlayAssetBaker] Compressed Texture2DArray create failed ({err}); keeping raw array.");
                    }
                }
            }

            // Compress standalone 2D textures in parallel.
            if (imageJobs.Count > 0)
            {
                var okFlags = new bool[imageJobs.Count];
                Parallel.For(0, imageJobs.Count, idx =>
                {
                    okFlags[idx] = TryCompressImageBptc(imageJobs[idx].WorkImg, imageJobs[idx].Usage);
                });

                for (int idx = 0; idx < imageJobs.Count; idx++)
                {
                    if (!okFlags[idx]) continue;
                    (int id, Texture origTex, Image workImg, TextureBakeUsage _) = imageJobs[idx];
                    ImageTexture bakedTex = ImageTexture.CreateFromImage(workImg);
                    if (bakedTex != null)
                    {
                        bakedTexBytes += EstimateImageBytes(workImg);
                        replacedTextures[origTex] = bakedTex;
                        texList[id] = bakedTex;
                        compressedTexCount++;
                    }
                }
            }

            // Re-bind replaced textures onto all materials BEFORE saving textures/materials.
            if (replacedTextures.Count > 0)
            {
                foreach (Material mat in matList)
                    ReplaceTexturesOnMaterial(mat, replacedTextures);
            }

            // Save every unique texture to res://.play_assets/tex_XXX.res with ChangePath + TakeOverPath.
            for (int i = 0; i < texList.Count; i++)
            {
                string path = $"{normalizedRes}/tex_{i:D3}.res";
                SaveResourceExternal(texList[i], path);
            }
            texSw.Stop();

            // 3. Pass B: Save every unique shader.
            for (int i = 0; i < shaderList.Count; i++)
            {
                string path = $"{normalizedRes}/shd_{i:D3}.res";
                SaveResourceExternal(shaderList[i], path);
            }

            // 4. Pass C: Save every unique material (referencing external shd_XXX.res & tex_XXX.res).
            for (int i = 0; i < matList.Count; i++)
            {
                string path = $"{normalizedRes}/mat_{i:D3}.res";
                SaveResourceExternal(matList[i], path);
            }

            // 5. Pass D: Offline hardware LOD generation on eligible opaque solid surfaces that lack LODs
            //    (preserving 100% of existing GltfDocument hardware LODs & shadow meshes!) + save meshes.
            var lodSw = Stopwatch.StartNew();
            int existingLodMeshes = 0;
            int lodMeshesBuilt = 0;
            int lodSurfacesBuilt = 0;
            int totalLodLevels = 0;

            for (int i = 0; i < meshList.Count; i++)
            {
                Mesh origMesh = meshList[i];
                Mesh finalMesh = origMesh;
                if (!nonLodMeshes.Contains(origMesh) && origMesh is ArrayMesh arrMesh)
                {
                    ArrayMesh lodMesh = TryBuildHardwareLodMesh(
                        arrMesh,
                        foliageMaterials,
                        out bool hadExistingLods,
                        out int surfsWithLod,
                        out int levelsBuilt);
                    if (hadExistingLods)
                        existingLodMeshes++;
                    if (lodMesh != null)
                    {
                        finalMesh = lodMesh;
                        meshList[i] = lodMesh;
                        lodMeshesBuilt++;
                        lodSurfacesBuilt += surfsWithLod;
                        totalLodLevels += levelsBuilt;
                    }
                }

                string path = $"{normalizedRes}/mesh_{i:D3}.res";
                SaveResourceExternal(finalMesh, path);
            }
            lodSw.Stop();

            // 5b. Bake deterministic 3D volumetric cloud noise, blue-noise, and J2000 star catalog caches for zero-cost Play startup.
            RockiesSkyClouds3D.BakeCloudNoiseCache(absOutDir);
            BrightStarCatalog.BakeStarCatalogCache(absOutDir);

            // 6. Pass E: Build and write manifest.json.
            int GetTexId(Texture t) => t != null && texToId.TryGetValue(t, out int id) ? id : -1;
            int GetShdId(Shader s) => s != null && shaderToId.TryGetValue(s, out int id) ? id : -1;
            int GetMatId(Material m) => m != null && matToId.TryGetValue(m, out int id) ? id : -1;
            int GetMeshId(Mesh m) => m != null && meshToId.TryGetValue(m, out int id) ? id : -1;
            int[] GetMatListIds(List<ShaderMaterial> list)
            {
                var ids = new List<int>(list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    int id = GetMatId(list[i]);
                    if (id >= 0) ids.Add(id);
                }
                return ids.ToArray();
            }

            var manifest = new PlayAssetManifest
            {
                FormatVersion = PlayAssetsFormatVersion,
                TextureCount = texList.Count,
                ShaderCount = shaderList.Count,
                MaterialCount = matList.Count,
                MeshCount = meshList.Count,

                ShaderGroundSeamBack = GetShdId(s_groundSeamShaderCullBack),
                ShaderGroundSeamDouble = GetShdId(s_groundSeamShaderCullDisabled),
                ShaderFoliageFade = GetShdId(s_foliageFadeShader),
                ShaderOpaqueFoliageFade = GetShdId(s_opaqueFoliageFadeShader),
                ShaderAspenLeaf = GetShdId(s_aspenLeafShader),
                ShaderDeciduousShrub = GetShdId(s_deciduousShrubShader),
                ShaderGrassSeasonal = GetShdId(s_grassSeasonalShader),
                ShaderWildflowerSeasonal = GetShdId(s_wildflowerSeasonalShader),

                TexTerrainAlbedoArray = GetTexId(TerrainAlbedoArray),
                TexTerrainNormalArray = GetTexId(TerrainNormalArray),
                TexClearSkyHdri = GetTexId(assets.ClearSkyHdri),
                TexWaterNormalMapA = GetTexId(WaterNormalMapA),
                TexWaterNormalMapB = GetTexId(WaterNormalMapB),
                TexWaterFoamCausticsMap = GetTexId(WaterFoamCausticsMap),
                TexWhite1x1 = GetTexId(s_whiteTex1x1),
                TexBlack1x1 = GetTexId(s_blackTex1x1),
                TexFlatNormal1x1 = GetTexId(s_flatNormalTex1x1),

                MatTerrain = GetMatId(assets.TerrainMaterial),
                MatWaterSeep = GetMatId(WaterSeepMaterial),
                MatHydrologyWater = GetMatId(HydrologyWaterMaterial),
                MatWetRiverRock = GetMatId(WetRiverRockMaterial),

                MeshConiferImpostor = GetMeshId(ConiferImpostorMesh),
                MeshDeciduousImpostor = GetMeshId(DeciduousImpostorMesh),
                MeshNearConiferImpostor = GetMeshId(NearConiferImpostorMesh),
                MeshNearDeciduousImpostor = GetMeshId(NearDeciduousImpostorMesh),
                MeshWaterSeep = GetMeshId(WaterSeepMesh),
                ExposedRootMeshIds = exposedRootIds,

                GroundSeamMaterialIds = GetMatListIds(s_groundSeamMaterials),
                AspenLeafMaterialIds = GetMatListIds(s_aspenLeafMaterials),
                DeciduousShrubMaterialIds = GetMatListIds(s_deciduousShrubMaterials),
                GrassSeasonalMaterialIds = GetMatListIds(s_grassSeasonalMaterials),
                WildflowerSeasonalMaterialIds = GetMatListIds(s_wildflowerSeasonalMaterials),
                FoliageFadeHerbMaterialIds = GetMatListIds(s_foliageFadeHerbMaterials),
                DecidImpostorMaterialIds = GetMatListIds(s_decidImpostorMaterials),

                SingleSlots = singleSlots,
                ArraySlots = arraySlots,
            };

            for (int i = 0; i < assetList.Count; i++)
            {
                MeshAsset a = assetList[i];
                var rec = new PlayMeshAssetRecord
                {
                    NativeHeightM = a.NativeHeightM,
                    NativeSpanM = a.NativeSpanM,
                    NativeMaxHorizRadiusM = a.NativeMaxHorizRadiusM,
                    NativeTrunkBaseRadiusM = a.NativeTrunkBaseRadiusM,
                    NativeSizeM = new[] { a.NativeSizeM.X, a.NativeSizeM.Y, a.NativeSizeM.Z },
                    RootPlungeM = a.RootPlungeM,
                    RootBarkMaterialId = GetMatId(a.RootBarkMaterial),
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
                            MeshId = GetMeshId(pm),
                            Basis = new[]
                            {
                                b.Row0.X, b.Row0.Y, b.Row0.Z,
                                b.Row1.X, b.Row1.Y, b.Row1.Z,
                                b.Row2.X, b.Row2.Y, b.Row2.Z,
                            },
                            Origin = new[] { o.X, o.Y, o.Z },
                        });
                    }
                }
                manifest.Assets.Add(rec);
            }

            string manifestPath = Path.Combine(absOutDir, "manifest.json");
            var jsonOpts = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, jsonOpts));

            long diskBytes = 0;
            foreach (string f in Directory.EnumerateFiles(absOutDir))
                diskBytes += new FileInfo(f).Length;

            totalSw.Stop();
            double rawVramMb = rawTexBytes / (1024.0 * 1024.0);
            double bakedVramMb = bakedTexBytes / (1024.0 * 1024.0);
            double diskMb = diskBytes / (1024.0 * 1024.0);
            GD.Print(
                $"[PlayAssetBaker] DONE in {totalSw.Elapsed.TotalSeconds:F2}s " +
                $"(tex={texSw.Elapsed.TotalSeconds:F2}s, lod={lodSw.Elapsed.TotalSeconds:F2}s): " +
                $"textures={texList.Count} (BC7 compressed={compressedTexCount}, VRAM {rawVramMb:F0}MB -> {bakedVramMb:F0}MB), " +
                $"shaders={shaderList.Count}, materials={matList.Count}, meshes={meshList.Count} " +
                $"(existingLOD={existingLodMeshes}, newHwLOD meshes={lodMeshesBuilt}, surfaces={lodSurfacesBuilt}, levels={totalLodLevels}), " +
                $"disk={diskMb:F1}MB -> '{normalizedRes}'");
            return 0;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PlayAssetBaker] FAILED: {ex}");
            return 1;
        }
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
            PlayAssetManifest manifest = JsonSerializer.Deserialize<PlayAssetManifest>(File.ReadAllText(manifestPath));
            if (manifest == null || manifest.FormatVersion != PlayAssetsFormatVersion)
            {
                GD.PushWarning($"[WildernessAssets] Ignoring play_assets manifest with version {manifest?.FormatVersion} (expected {PlayAssetsFormatVersion}).");
                return false;
            }

            s_groundSeamMaterials.Clear();
            s_aspenLeafMaterials.Clear();
            s_deciduousShrubMaterials.Clear();
            s_grassSeasonalMaterials.Clear();
            s_wildflowerSeasonalMaterials.Clear();
            s_foliageFadeHerbMaterials.Clear();
            s_decidImpostorMaterials.Clear();
            s_lastPropSnowCover = float.NaN;
            s_lastPropSnowMelt = float.NaN;
            s_lastSeasonAspenLeaf = float.NaN;

            var shaders = new Shader[manifest.ShaderCount];
            for (int i = 0; i < manifest.ShaderCount; i++)
            {
                shaders[i] = ResourceLoader.Load<Shader>($"{normalizedRes}/shd_{i:D3}.res", cacheMode: ResourceLoader.CacheMode.Reuse);
                if (shaders[i] == null)
                    throw new InvalidOperationException($"Failed to load shader shd_{i:D3}.res");
            }

            var textures = new Texture[manifest.TextureCount];
            for (int i = 0; i < manifest.TextureCount; i++)
            {
                textures[i] = ResourceLoader.Load<Texture>($"{normalizedRes}/tex_{i:D3}.res", cacheMode: ResourceLoader.CacheMode.Reuse);
                if (textures[i] == null)
                    throw new InvalidOperationException($"Failed to load texture tex_{i:D3}.res");
            }

            var materials = new Material[manifest.MaterialCount];
            for (int i = 0; i < manifest.MaterialCount; i++)
            {
                materials[i] = ResourceLoader.Load<Material>($"{normalizedRes}/mat_{i:D3}.res", cacheMode: ResourceLoader.CacheMode.Reuse);
                if (materials[i] == null)
                    throw new InvalidOperationException($"Failed to load material mat_{i:D3}.res");
            }

            var meshes = new Mesh[manifest.MeshCount];
            for (int i = 0; i < manifest.MeshCount; i++)
            {
                meshes[i] = ResourceLoader.Load<Mesh>($"{normalizedRes}/mesh_{i:D3}.res", cacheMode: ResourceLoader.CacheMode.Reuse);
                if (meshes[i] == null)
                    throw new InvalidOperationException($"Failed to load mesh mesh_{i:D3}.res");
            }

            Shader GetShd(int id) => id >= 0 && id < shaders.Length ? shaders[id] : null!;
            Texture GetTex(int id) => id >= 0 && id < textures.Length ? textures[id] : null!;
            Material GetMat(int id) => id >= 0 && id < materials.Length ? materials[id] : null!;
            Mesh GetMesh(int id) => id >= 0 && id < meshes.Length ? meshes[id] : null!;

            // Restore static shaders.
            s_groundSeamShaderCullBack = GetShd(manifest.ShaderGroundSeamBack);
            s_groundSeamShaderCullDisabled = GetShd(manifest.ShaderGroundSeamDouble);
            s_foliageFadeShader = GetShd(manifest.ShaderFoliageFade);
            s_opaqueFoliageFadeShader = GetShd(manifest.ShaderOpaqueFoliageFade);
            s_aspenLeafShader = GetShd(manifest.ShaderAspenLeaf);
            s_deciduousShrubShader = GetShd(manifest.ShaderDeciduousShrub);
            s_grassSeasonalShader = GetShd(manifest.ShaderGrassSeasonal);
            s_wildflowerSeasonalShader = GetShd(manifest.ShaderWildflowerSeasonal);

            // Restore static textures & materials.
            TerrainAlbedoArray = GetTex(manifest.TexTerrainAlbedoArray) as Texture2DArray;
            TerrainNormalArray = GetTex(manifest.TexTerrainNormalArray) as Texture2DArray;
            ClearSkyHdri = GetTex(manifest.TexClearSkyHdri) as ImageTexture;
            WaterNormalMapA = GetTex(manifest.TexWaterNormalMapA) as ImageTexture;
            WaterNormalMapB = GetTex(manifest.TexWaterNormalMapB) as ImageTexture;
            WaterFoamCausticsMap = GetTex(manifest.TexWaterFoamCausticsMap) as ImageTexture;
            s_whiteTex1x1 = GetTex(manifest.TexWhite1x1) as ImageTexture;
            s_blackTex1x1 = GetTex(manifest.TexBlack1x1) as ImageTexture;
            s_flatNormalTex1x1 = GetTex(manifest.TexFlatNormal1x1) as ImageTexture;

            TerrainMaterial = GetMat(manifest.MatTerrain) as ShaderMaterial;
            s_activeTerrainMaterial = TerrainMaterial;
            WaterSeepMaterial = GetMat(manifest.MatWaterSeep) as ShaderMaterial;
            HydrologyWaterMaterial = GetMat(manifest.MatHydrologyWater) as ShaderMaterial;
            WetRiverRockMaterial = GetMat(manifest.MatWetRiverRock) as ShaderMaterial;

            if (TerrainMaterial == null || TerrainAlbedoArray == null || TerrainNormalArray == null)
                throw new InvalidOperationException("Terrain material or texture arrays missing from play_assets.");

            // Restore static meshes.
            ConiferImpostorMesh = GetMesh(manifest.MeshConiferImpostor) as ArrayMesh;
            DeciduousImpostorMesh = GetMesh(manifest.MeshDeciduousImpostor) as ArrayMesh;
            NearConiferImpostorMesh = GetMesh(manifest.MeshNearConiferImpostor) as ArrayMesh;
            NearDeciduousImpostorMesh = GetMesh(manifest.MeshNearDeciduousImpostor) as ArrayMesh;
            WaterSeepMesh = GetMesh(manifest.MeshWaterSeep) as ArrayMesh;

            int rootCount = manifest.ExposedRootMeshIds != null ? manifest.ExposedRootMeshIds.Length : 0;
            var roots = new Mesh[rootCount];
            for (int i = 0; i < rootCount; i++)
                roots[i] = GetMesh(manifest.ExposedRootMeshIds[i]);
            ExposedRootVariants = roots;

            // Re-register all static seasonal/snow/ground-seam material tracking lists cleanly.
            void PopulateMatList(List<ShaderMaterial> target, int[] ids)
            {
                if (ids == null) return;
                for (int i = 0; i < ids.Length; i++)
                {
                    if (GetMat(ids[i]) is ShaderMaterial sm && !target.Contains(sm))
                        target.Add(sm);
                }
            }
            PopulateMatList(s_groundSeamMaterials, manifest.GroundSeamMaterialIds);
            PopulateMatList(s_aspenLeafMaterials, manifest.AspenLeafMaterialIds);
            PopulateMatList(s_deciduousShrubMaterials, manifest.DeciduousShrubMaterialIds);
            PopulateMatList(s_grassSeasonalMaterials, manifest.GrassSeasonalMaterialIds);
            PopulateMatList(s_wildflowerSeasonalMaterials, manifest.WildflowerSeasonalMaterialIds);
            PopulateMatList(s_foliageFadeHerbMaterials, manifest.FoliageFadeHerbMaterialIds);
            PopulateMatList(s_decidImpostorMaterials, manifest.DecidImpostorMaterialIds);
            s_treeImpostorMaterials.Clear();
            void RegisterImpostorMat(ArrayMesh impMesh)
            {
                if (impMesh != null && impMesh.GetSurfaceCount() > 0
                    && impMesh.SurfaceGetMaterial(0) is ShaderMaterial sm
                    && !s_treeImpostorMaterials.Contains(sm))
                {
                    s_treeImpostorMaterials.Add(sm);
                }
            }
            RegisterImpostorMat(ConiferImpostorMesh);
            RegisterImpostorMat(DeciduousImpostorMesh);
            RegisterImpostorMat(NearConiferImpostorMesh);
            RegisterImpostorMat(NearDeciduousImpostorMesh);

            // Reconstruct deduplicated MeshAssets.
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
                        Mesh pm = GetMesh(pr.MeshId);
                        if (pm == null) continue;
                        Basis b = pr.Basis != null && pr.Basis.Length == 9
                            ? new Basis(
                                new Vector3(pr.Basis[0], pr.Basis[3], pr.Basis[6]),
                                new Vector3(pr.Basis[1], pr.Basis[4], pr.Basis[7]),
                                new Vector3(pr.Basis[2], pr.Basis[5], pr.Basis[8]))
                            : Basis.Identity;
                        Vector3 o = pr.Origin != null && pr.Origin.Length == 3
                            ? new Vector3(pr.Origin[0], pr.Origin[1], pr.Origin[2])
                            : Vector3.Zero;
                        a.Parts.Add((pm, new Transform3D(b, o)));
                    }
                }
                loadedAssets[i] = a;
            }

            MeshAsset GetSingle(string name)
            {
                if (manifest.SingleSlots != null
                    && manifest.SingleSlots.TryGetValue(name, out int id)
                    && id >= 0 && id < loadedAssets.Length)
                    return loadedAssets[id];
                return null!;
            }

            MeshAsset[] GetArray(string name)
            {
                if (manifest.ArraySlots == null
                    || !manifest.ArraySlots.TryGetValue(name, out int[] ids)
                    || ids == null || ids.Length == 0)
                    return Array.Empty<MeshAsset>();
                var arr = new MeshAsset[ids.Length];
                for (int i = 0; i < ids.Length; i++)
                {
                    int id = ids[i];
                    arr[i] = id >= 0 && id < loadedAssets.Length ? loadedAssets[id] : null!;
                }
                return arr;
            }

            ConiferTree = GetSingle("ConiferTree");
            ConiferSapling = GetSingle("ConiferSapling");
            DeciduousTree = GetSingle("DeciduousTree");
            DeadSnag = GetSingle("DeadSnag");
            FallenDeadSnag = GetSingle("FallenDeadSnag");
            Boulder01 = GetSingle("Boulder01");
            RockMoss01 = GetSingle("RockMoss01");
            DeadTreeTrunk = GetSingle("DeadTreeTrunk");
            DeadTreeTrunk02 = GetSingle("DeadTreeTrunk02");
            TreeStump = GetSingle("TreeStump");
            DryBranches = GetSingle("DryBranches");
            PineRoots = GetSingle("PineRoots");
            SingleRoot = GetSingle("SingleRoot");
            ScreeRock = GetSingle("ScreeRock");
            Rock09 = GetSingle("Rock09");
            Stone01 = GetSingle("Stone01");

            ConiferTreeVariants = GetArray("ConiferTreeVariants");
            ConiferTreeLod2Variants = GetArray("ConiferTreeLod2Variants");
            DeciduousTreeVariants = GetArray("DeciduousTreeVariants");
            DeciduousTreeLod2Variants = GetArray("DeciduousTreeLod2Variants");
            StumpVariants = GetArray("StumpVariants");
            DryBranchVariants = GetArray("DryBranchVariants");
            RootVariants = GetArray("RootVariants");
            Stone01Variants = GetArray("Stone01Variants");
            BoulderVariants = GetArray("BoulderVariants");
            GraniteOutcropVariants = GetArray("GraniteOutcropVariants");
            ScreeVariants = GetArray("ScreeVariants");
            FastShrubVariants = GetArray("FastShrubVariants");
            ShrubVariants = GetArray("ShrubVariants");
            RiparianShrubVariants = GetArray("RiparianShrubVariants");
            WeedVariants = GetArray("WeedVariants");
            NettleVariants = GetArray("NettleVariants");
            UnderstoryVariants = GetArray("UnderstoryVariants");
            GrassTuftVariants = GetArray("GrassTuftVariants");
            WildflowerVariants = GetArray("WildflowerVariants");
            BarkDebrisVariants = GetArray("BarkDebrisVariants");

            return true;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[WildernessAssets] Failed to load play_assets from '{normalizedRes}', falling back to raw load: {ex.Message}");
            s_groundSeamMaterials.Clear();
            s_aspenLeafMaterials.Clear();
            s_deciduousShrubMaterials.Clear();
            s_grassSeasonalMaterials.Clear();
            s_wildflowerSeasonalMaterials.Clear();
            s_foliageFadeHerbMaterials.Clear();
            s_decidImpostorMaterials.Clear();
            return false;
        }
    }

    private static TextureBakeUsage ClassifyShaderUniformUsage(string uniformName)
    {
        string n = (uniformName ?? "").ToLowerInvariant();
        if (n.Contains("lut") || n.Contains("mask") || n.Contains("dyn_surface")
            || n.Contains("water_normal") || n.Contains("foam_caustics"))
            return TextureBakeUsage.KeepRaw;
        if (n.Contains("normal") || n.EndsWith("_nor"))
            return TextureBakeUsage.NormalRgb;
        if (n.Contains("albedo") || n.Contains("diff")
            || n.Contains("ground_dirt") || n.Contains("ground_moss")
            || n.Contains("snow_tex") || n.Contains("gravel_tex") || n.Contains("rock_tex"))
            return TextureBakeUsage.AlbedoSrgb;
        if (n.Contains("rough") || n.Contains("ao") || n.Contains("orm") || n.Contains("metal"))
            return TextureBakeUsage.GenericData;
        return TextureBakeUsage.KeepRaw;
    }

    private static bool IsImageEligibleForBptc(Image img)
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
        Image dummy = Image.CreateEmpty(4, 4, useMipmaps: false, Image.Format.Rgba8);
        dummy.Fill(new Color(0.5f, 0.5f, 1.0f, 1.0f));
        dummy.GenerateMipmaps(false);
        dummy.Compress(Image.CompressMode.Bptc, Image.CompressSource.Generic);
    }

    private static bool TryCompressImageBptc(Image img, TextureBakeUsage usage)
    {
        if (img == null || img.IsEmpty()) return false;
        try
        {
            if (img.IsCompressed())
            {
                if (img.Decompress() != Error.Ok)
                    return false;
            }
            // Convert to Rgba8 for uniform BC7 block compression across all 3/4-channel inputs.
            if (img.GetFormat() != Image.Format.Rgba8)
                img.Convert(Image.Format.Rgba8);

            bool renormalize = usage == TextureBakeUsage.NormalRgb;
            if (!img.HasMipmaps() || renormalize)
            {
                if (img.GenerateMipmaps(renormalize) != Error.Ok)
                    return false;
            }

            // IMPORTANT: Use CompressSource.Generic (BC7_RGBA) for normal maps instead of
            // CompressSource.Normal (BC5/RGTC_RG) because our terrain/ground-seam shaders sample
            // normal_arr / u_detail_normal / u_lichen_normal as full 3-channel .rgb!
            Image.CompressSource src = usage == TextureBakeUsage.AlbedoSrgb
                ? Image.CompressSource.Srgb
                : Image.CompressSource.Generic;

            Error err = img.Compress(Image.CompressMode.Bptc, src);
            return err == Error.Ok && img.GetFormat() == Image.Format.BptcRgba;
        }
        catch
        {
            return false;
        }
    }

    private static long EstimateImageBytes(Image img)
    {
        if (img == null || img.IsEmpty()) return 0;
        byte[] data = img.GetData();
        return data != null ? data.Length : 0;
    }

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
                if (val.AsGodotObject() is Texture tex && map.TryGetValue(tex, out Texture replacement))
                    sm.SetShaderParameter(uName, replacement);
            }
        }
        else if (mat is StandardMaterial3D std)
        {
            if (std.AlbedoTexture != null && map.TryGetValue(std.AlbedoTexture, out Texture tAlb) && tAlb is Texture2D a2d)
                std.AlbedoTexture = a2d;
            if (std.NormalTexture != null && map.TryGetValue(std.NormalTexture, out Texture tNor) && tNor is Texture2D n2d)
                std.NormalTexture = n2d;
            if (std.RoughnessTexture != null && map.TryGetValue(std.RoughnessTexture, out Texture tRgh) && tRgh is Texture2D r2d)
                std.RoughnessTexture = r2d;
            if (std.MetallicTexture != null && map.TryGetValue(std.MetallicTexture, out Texture tMet) && tMet is Texture2D m2d)
                std.MetallicTexture = m2d;
            if (std.AOTexture != null && map.TryGetValue(std.AOTexture, out Texture tAo) && tAo is Texture2D ao2d)
                std.AOTexture = ao2d;
            if (std.OrmTexture != null && map.TryGetValue(std.OrmTexture, out Texture tOrm) && tOrm is Texture2D orm2d)
                std.OrmTexture = orm2d;
            if (std.DetailAlbedo != null && map.TryGetValue(std.DetailAlbedo, out Texture tDa) && tDa is Texture2D da2d)
                std.DetailAlbedo = da2d;
            if (std.DetailNormal != null && map.TryGetValue(std.DetailNormal, out Texture tDn) && tDn is Texture2D dn2d)
                std.DetailNormal = dn2d;
            if (std.EmissionTexture != null && map.TryGetValue(std.EmissionTexture, out Texture tEm) && tEm is Texture2D em2d)
                std.EmissionTexture = em2d;
            if (std.HeightmapTexture != null && map.TryGetValue(std.HeightmapTexture, out Texture tHt) && tHt is Texture2D ht2d)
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

    private static bool IsSurfaceEligibleForHardwareLod(ArrayMesh mesh, int surfIdx, HashSet<Material> foliageMaterials)
    {
        if (mesh.SurfaceGetPrimitiveType(surfIdx) != Mesh.PrimitiveType.Triangles)
            return false;

        int indexLen = mesh.SurfaceGetArrayIndexLen(surfIdx);
        int vertLen = mesh.SurfaceGetArrayLen(surfIdx);
        int triCount = indexLen > 0 ? indexLen / 3 : vertLen / 3;
        if (triCount < 250)
            return false;

        Material mat = mesh.SurfaceGetMaterial(surfIdx);
        if (mat != null)
        {
            if (foliageMaterials.Contains(mat))
                return false;
            if (mat is StandardMaterial3D std && std.Transparency != BaseMaterial3D.TransparencyEnum.Disabled)
                return false;
            if (mat is ShaderMaterial sm && sm.Shader != null)
            {
                string code = sm.Shader.Code ?? "";
                if (code.Contains("ALPHA_SCISSOR_THRESHOLD", StringComparison.Ordinal)
                    || code.Contains("u_alpha_scissor", StringComparison.Ordinal))
                    return false;
            }
        }
        return true;
    }

    private static ArrayMesh TryBuildHardwareLodMesh(
        ArrayMesh src,
        HashSet<Material> foliageMaterials,
        out bool hadExistingLods,
        out int surfsWithLod,
        out int totalLevels)
    {
        hadExistingLods = false;
        surfsWithLod = 0;
        totalLevels = 0;
        int surfCount = src.GetSurfaceCount();
        if (surfCount <= 0)
            return null!;

        // Inspect existing LODs first via ImporterMesh.FromMesh(src) so we NEVER strip existing
        // GltfDocument hardware LODs from foliage or opaque surfaces!
        ImporterMesh existingImp = ImporterMesh.FromMesh(src);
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

            if (existCount == 0 && IsSurfaceEligibleForHardwareLod(src, s, foliageMaterials))
            {
                needNewLod[s] = true;
                anyNeedNewLod = true;
            }
        }
        if (!anyNeedNewLod)
            return null!;

        var dst = new ArrayMesh();
        for (int s = 0; s < surfCount; s++)
        {
            Mesh.PrimitiveType prim = src.SurfaceGetPrimitiveType(s);
            string surfName = src.SurfaceGetName(s);
            Material mat = src.SurfaceGetMaterial(s);

            if (!needNewLod[s])
            {
                // Preserve existing arrays AND any existing hardware LODs verbatim.
                if (existingLodCounts[s] > 0 && existingImp != null && s < existingImp.GetSurfaceCount())
                {
                    var keepLodDict = new global::Godot.Collections.Dictionary();
                    for (int l = 0; l < existingLodCounts[s]; l++)
                    {
                        float lodSize = existingImp.GetSurfaceLodSize(s, l);
                        int[] lodIndices = existingImp.GetSurfaceLodIndices(s, l);
                        if (lodIndices != null && lodIndices.Length >= 3)
                            keepLodDict[lodSize] = lodIndices;
                    }
                    global::Godot.Collections.Array keepArrays = existingImp.GetSurfaceArrays(s);
                    dst.AddSurfaceFromArrays(prim, keepArrays, null, keepLodDict.Count > 0 ? keepLodDict : null, (Mesh.ArrayFormat)0L);
                }
                else
                {
                    dst.AddSurfaceFromArrays(prim, src.SurfaceGetArrays(s), null, null, (Mesh.ArrayFormat)0L);
                }
                dst.SurfaceSetName(s, surfName);
                if (mat != null) dst.SurfaceSetMaterial(s, mat);
                continue;
            }

            global::Godot.Collections.Array arrays = src.SurfaceGetArrays(s);
            // Build an indexed surface if needed so ImporterMesh.GenerateLods can decimate cleanly.
            global::Godot.Collections.Array workArrays = arrays;
            bool hasIndices = workArrays.Count > (int)Mesh.ArrayType.Index
                && workArrays[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil;
            if (!hasIndices)
            {
                var st = new SurfaceTool();
                st.CreateFrom(src, s);
                st.Index();
                workArrays = st.CommitToArrays();
            }

            var imp = new ImporterMesh();
            imp.AddSurface(prim, workArrays, null, null, mat, surfName, 0UL);
            imp.GenerateLods(Mathf.DegToRad(25.0f), Mathf.DegToRad(60.0f), new global::Godot.Collections.Array());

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
                    global::Godot.Collections.Array impArrays = imp.GetSurfaceArrays(0);
                    dst.AddSurfaceFromArrays(prim, impArrays, null, lodDict, (Mesh.ArrayFormat)0L);
                    dst.SurfaceSetName(s, surfName);
                    if (mat != null) dst.SurfaceSetMaterial(s, mat);
                    surfsWithLod++;
                    totalLevels += lodDict.Count;
                    continue;
                }
            }

            // Fallback: keep original surface unchanged.
            dst.AddSurfaceFromArrays(prim, arrays, null, null, (Mesh.ArrayFormat)0L);
            dst.SurfaceSetName(s, surfName);
            if (mat != null) dst.SurfaceSetMaterial(s, mat);
        }

        return surfsWithLod > 0 ? dst : null!;
    }
}
