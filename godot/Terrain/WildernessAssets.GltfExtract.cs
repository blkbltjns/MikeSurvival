using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class WildernessAssets
{
    private static readonly Color AspenSummerColor = new Color(0.74f, 0.74f, 0.56f);

    private readonly record struct GltfImportOptions(
        float AlphaScissor = 0.42f,
        bool ForceAlphaScissor = false,
        string? ExcludeNameSubstr = null,
        bool GenerateLods = true,
        bool PreserveCollars = false,
        bool NormalizeConiferStem = false);

    // The authored aspen has a bark sleeve and a separate bare wood
    // surface. Carry its material values into the shared terminal ring.
    private static void BindAspenBark(MeshAsset? tree)
    {
        if (tree?.Parts == null || tree.Parts.Count == 0)
            return;
        Mesh? mesh = tree.Parts[0].Mesh;
        if (mesh == null || mesh.GetSurfaceCount() == 0)
            return;
        if (mesh.SurfaceGetMaterial(0) is not ShaderMaterial bark)
            return;
        bark.SetShaderParameter("u_aspen_bark", 1.0f);
        bark.SetShaderParameter("u_branch_collar", 1.0f);
        bark.SetShaderParameter("u_collar_sink_m", 0.24f);
        if (mesh.GetSurfaceCount() < 2 || mesh.SurfaceGetMaterial(1) is not ShaderMaterial wood)
            return;
        bark.SetShaderParameter("u_aspen_wood_color", wood.GetShaderParameter("u_albedo_color"));
        bark.SetShaderParameter("u_aspen_wood_roughness", wood.GetShaderParameter("u_roughness"));
    }

    private Mesh? LoadGltfMesh(string resPath, float alphaScissor = 0.42f)
    {
        List<(Mesh Mesh, Transform3D ToRoot)> raw = ExtractGltfParts(resPath, new GltfImportOptions(AlphaScissor: alphaScissor));
        return raw.Count > 0 ? raw[0].Mesh : null;
    }

    private MeshAsset? TryLoadOptionalGltfAsset(string resPath, bool largestOnly = false, bool generateLods = true)
    {
        string absPath = ProjectSettings.GlobalizePath(resPath);
        if (!System.IO.File.Exists(absPath))
            return null;
        return LoadGltfAsset(resPath, largestOnly, generateLods: generateLods);
    }

    private MeshAsset? TryLoadFirstExistingGltfAsset(params string[] resPaths)
    {
        foreach (string resPath in resPaths)
        {
            string absPath = ProjectSettings.GlobalizePath(resPath);
            if (System.IO.File.Exists(absPath))
                return LoadGltfAsset(resPath);
        }
        return null;
    }

    private MeshAsset[] LoadGltfVariants(string resPath)
    {
        List<(Mesh Mesh, Transform3D ToRoot)> parts = ExtractGltfParts(resPath);
        if (parts.Count == 0)
            return Array.Empty<MeshAsset>();

        var variants = new MeshAsset[parts.Count];
        for (int i = 0; i < parts.Count; i++)
            variants[i] = BakeRebasedAsset(new List<(Mesh, Transform3D)> { parts[i] });
        return variants;
    }

    private static MeshAsset FitOutcropScan(MeshAsset scan, MeshAsset envelope)
    {
        // Both assets have a centered XZ footprint and a base at Y=0. Align the
        // scan's long Z axis to the ledge's long X axis without flipping winding.
        // Keep the envelope's dimensions and clearance radius, while duplicating meshes
        // and surface materials so outcrop overrides never alias boulder assets.
        Vector3 nativeSize = scan.NativeSizeM;
        Vector3 targetSize = envelope.NativeSizeM;
        var fitTransform = new Transform3D(
            new Basis(
                new Vector3(0f, 0f, -targetSize.Z / nativeSize.X),
                new Vector3(0f, targetSize.Y / nativeSize.Y, 0f),
                new Vector3(targetSize.X / nativeSize.Z, 0f, 0f)),
            Vector3.Zero);

        var clonedParts = new List<(Mesh Mesh, Transform3D LocalTransform)>(scan.Parts.Count);
        foreach ((Mesh sourceMesh, Transform3D localTransform) in scan.Parts)
        {
            var clonedMesh = (Mesh)sourceMesh.Duplicate(false);
            int surfaceCount = clonedMesh.GetSurfaceCount();
            for (int s = 0; s < surfaceCount; s++)
            {
                Material? mat = clonedMesh.SurfaceGetMaterial(s);
                if (mat != null)
                    clonedMesh.SurfaceSetMaterial(s, (Material)mat.Duplicate(false));
            }
            clonedParts.Add((clonedMesh, fitTransform * localTransform));
        }

        return new MeshAsset
        {
            Parts = clonedParts,
            NativeHeightM = envelope.NativeHeightM,
            NativeSpanM = envelope.NativeSpanM,
            NativeMaxHorizRadiusM = envelope.NativeMaxHorizRadiusM,
            NativeTrunkBaseRadiusM = envelope.NativeTrunkBaseRadiusM,
            NativeTrunkBaseOffsetXZ = envelope.NativeTrunkBaseOffsetXZ,
            NativeSizeM = envelope.NativeSizeM,
            RootPlungeM = envelope.RootPlungeM,
        };
    }

    private MeshAsset LoadGltfAsset(string resPath, bool largestOnly = false, float alphaScissor = 0.42f, bool generateLods = true)
    {
        List<(Mesh Mesh, Transform3D ToRoot)> parts = ExtractGltfParts(
            resPath,
            new GltfImportOptions(AlphaScissor: alphaScissor, GenerateLods: generateLods));
        if (parts.Count == 0)
            throw new System.IO.FileNotFoundException($"Required glTF asset failed to load or had no meshes: {resPath}");

        if (largestOnly && parts.Count > 1)
        {
            int largestIndex = 0;
            float maxExtent = -1f;
            for (int i = 0; i < parts.Count; i++)
            {
                float extent = (parts[i].ToRoot * parts[i].Mesh.GetAabb()).Size.Length();
                if (extent > maxExtent)
                {
                    maxExtent = extent;
                    largestIndex = i;
                }
            }
            for (int i = 0; i < parts.Count; i++)
            {
                if (i != largestIndex && !ReferenceEquals(parts[i].Mesh, parts[largestIndex].Mesh))
                    parts[i].Mesh.Dispose();
            }
            return BakeRebasedAsset(new List<(Mesh, Transform3D)> { parts[largestIndex] });
        }

        return BakeRebasedAsset(parts);
    }

    private MeshAsset[] BuildTreeVariants(MeshAsset? primary, params string[] extraGlbPaths)
    {
        var variants = new List<MeshAsset>(1 + extraGlbPaths.Length);
        if (primary != null)
            variants.Add(primary);
        for (int i = 0; i < extraGlbPaths.Length; i++)
        {
            MeshAsset? extra = LoadTreeAsset(extraGlbPaths[i]);
            if (extra != null)
                variants.Add(extra);
        }
        return variants.ToArray();
    }

    private MeshAsset? LoadTreeAsset(string resPath, bool normalizeConiferStem = false)
    {
        string absPath = ProjectSettings.GlobalizePath(resPath);
        if (!System.IO.File.Exists(absPath))
            return null;

        bool isAspen = resPath.Contains("aspen", StringComparison.OrdinalIgnoreCase);
        List<(Mesh Mesh, Transform3D ToRoot)> parts = ExtractGltfParts(
            resPath,
            new GltfImportOptions(
                PreserveCollars: true,
                NormalizeConiferStem: normalizeConiferStem));
        if (parts.Count == 0)
            return null;

        foreach ((Mesh mesh, Transform3D _) in parts)
        {
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                if (mesh.SurfaceGetMaterial(s) is StandardMaterial3D stdMat
                    && IsAlphaFoliageSurfaceMaterial(stdMat))
                {
                    stdMat.Metallic = 0f;
                    stdMat.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                    stdMat.BacklightEnabled = true;
                    stdMat.Backlight = new Color(0.16f, 0.20f, 0.08f);
                    if (isAspen)
                    {
                        // Natural muted Colorado summer aspen olive-green with multi-leaf sprig macro-roughness (Bousquet et al. 2005).
                        stdMat.AlbedoColor = AspenSummerColor;
                        stdMat.Roughness = 0.68f;
                        stdMat.MetallicSpecular = 0.10f;
                    }
                    else
                    {
                        // Natural muted Colorado conifer shoot reflectance (Rautiainen & Stenberg 2005; ~0.037 linear shoot albedo).
                        stdMat.AlbedoColor = new Color(1.06f, 1.09f, 1.02f);
                        stdMat.Roughness = 0.90f;
                        stdMat.MetallicSpecular = 0.045f;
                        stdMat.Backlight = new Color(0.16f, 0.22f, 0.05f);
                    }
                }
            }
        }

        if (isAspen)
            StampAspenLeafClusters(parts);

        return BakeRebasedAsset(parts);
    }

    private MeshAsset[] LoadFlatGltfVariants(string resPath)
    {
        List<(Mesh Mesh, Transform3D ToRoot)> parts = ExtractGltfParts(resPath);
        if (parts.Count == 0)
            throw new System.IO.FileNotFoundException($"Required flat glTF asset failed to load or had no meshes: {resPath}");

        var variants = new MeshAsset[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            (Mesh mesh, Transform3D toRoot) = parts[i];
            Vector3 size = (toRoot * mesh.GetAabb()).Size;
            Basis layFlatBasis = Basis.Identity;
            if (size.X <= size.Y && size.X <= size.Z)
                layFlatBasis = Basis.FromEuler(new Vector3(0f, 0f, MathF.PI * 0.5f), EulerOrder.Yxz);
            else if (size.Z <= size.Y && size.Z <= size.X)
                layFlatBasis = Basis.FromEuler(new Vector3(-MathF.PI * 0.5f, 0f, 0f), EulerOrder.Yxz);

            Transform3D flattenedTransform = new Transform3D(layFlatBasis, Vector3.Zero) * toRoot;
            variants[i] = BakeRebasedAsset(new List<(Mesh, Transform3D)> { (mesh, flattenedTransform) });
        }
        return variants;
    }

    private MeshAsset[] LoadFoliageVariants(
        string resPath,
        float alphaScissor = 0.42f,
        bool forceAlphaScissor = false,
        string? excludeNameSubstr = null)
    {
        List<(Mesh Mesh, Transform3D ToRoot)> parts = ExtractGltfParts(
            resPath,
            new GltfImportOptions(
                AlphaScissor: alphaScissor,
                ForceAlphaScissor: forceAlphaScissor,
                ExcludeNameSubstr: excludeNameSubstr,
                GenerateLods: false));
        FilterLowPolyCards(parts, minVertices: 20);
        if (parts.Count == 0)
            return Array.Empty<MeshAsset>();

        var variants = new MeshAsset[parts.Count];
        var keptMeshes = new HashSet<Mesh>();
        var replacedSources = new HashSet<Mesh>();
        for (int i = 0; i < parts.Count; i++)
        {
            Mesh source = parts[i].Mesh;
            Mesh optimized = BuildCardPreservingLodsForHighPolyFoliage(source, lodScaleMultiplier: 1.8f);
            keptMeshes.Add(optimized);
            if (!ReferenceEquals(optimized, source))
                replacedSources.Add(source);
            variants[i] = BakeRebasedAsset(new List<(Mesh, Transform3D)> { (optimized, parts[i].ToRoot) });
        }
        foreach (Mesh source in replacedSources)
        {
            if (!keptMeshes.Contains(source) && GodotObject.IsInstanceValid(source))
                source.Dispose();
        }
        return variants;
    }

    private static void FilterLowPolyCards(List<(Mesh Mesh, Transform3D ToRoot)> parts, int minVertices)
    {
        var dropped = new HashSet<Mesh>();
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            if (parts[i].Mesh is ArrayMesh arrayMesh)
            {
                int totalVerts = 0;
                for (int s = 0; s < arrayMesh.GetSurfaceCount(); s++)
                    totalVerts += arrayMesh.SurfaceGetArrayLen(s);
                if (totalVerts < minVertices)
                {
                    dropped.Add(arrayMesh);
                    parts.RemoveAt(i);
                }
            }
        }
        if (dropped.Count == 0)
            return;
        for (int i = 0; i < parts.Count; i++)
            dropped.Remove(parts[i].Mesh);
        foreach (Mesh mesh in dropped)
        {
            if (GodotObject.IsInstanceValid(mesh))
                mesh.Dispose();
        }
    }

    private MeshAsset[] LoadGrassTuftVariants()
    {
        string[] customPaths =
        {
            "res://assets/models/colorado_grass/grass_0.glb",
            "res://assets/models/colorado_grass/grass_1.glb",
            "res://assets/models/colorado_grass/grass_2.glb",
        };
        var variants = new List<MeshAsset>(customPaths.Length);
        foreach (string path in customPaths)
            variants.Add(LoadGltfAsset(path, generateLods: false));
        return variants.ToArray();
    }

    private MeshAsset[] LoadWildflowerVariants()
    {
        string[] paths =
        {
            "res://assets/models/colorado_wildflowers/wildflower_arnica.glb",
            "res://assets/models/colorado_wildflowers/wildflower_lupine.glb",
            "res://assets/models/colorado_wildflowers/wildflower_yarrow.glb",
            "res://assets/models/colorado_wildflowers/wildflower_paintbrush.glb",
        };
        var variants = new List<MeshAsset>(paths.Length);
        foreach (string path in paths)
        {
            MeshAsset? asset = TryLoadOptionalGltfAsset(path, generateLods: false);
            if (asset != null)
                variants.Add(asset);
        }
        return variants.ToArray();
    }

    private List<(Mesh Mesh, Transform3D ToRoot)> ExtractGltfParts(string resPath, GltfImportOptions options = default)
    {
        if (options == default)
            options = new GltfImportOptions();

        var extracted = new List<(Mesh Mesh, Transform3D ToRoot)>();
        string absPath = ProjectSettings.GlobalizePath(resPath);
        if (!System.IO.File.Exists(absPath))
        {
            GD.PushWarning($"WildernessAssets: missing glTF model at '{resPath}' ({absPath}).");
            return extracted;
        }

        using var gltfDocument = new GltfDocument();
        using var state = new GltfState();
        // Per-surface quantization splits edges shared by bark and deadwood
        // and folds the narrow second UV chart on branch collars.
        uint importFlags = options.PreserveCollars
            ? (uint)GltfDocument.ImportFlags.ForceDisableMeshCompression
            : 0u;
        Error err = gltfDocument.AppendFromFile(absPath, state, importFlags);
        if (err != Error.Ok)
        {
            GD.PushWarning($"WildernessAssets: GltfDocument.AppendFromFile failed for '{resPath}' ({err}).");
            return extracted;
        }

        Node? sceneRoot = gltfDocument.GenerateScene(state);
        if (sceneRoot == null)
        {
            GD.PushWarning($"WildernessAssets: GltfDocument.GenerateScene returned null for '{resPath}'.");
            return extracted;
        }

        try
        {
            CollectMeshInstances(sceneRoot, Transform3D.Identity, isRoot: true, options.ExcludeNameSubstr, extracted);
            var processedMeshes = new Dictionary<Mesh, Mesh>(extracted.Count);
            for (int i = 0; i < extracted.Count; i++)
            {
                (Mesh srcMesh, Transform3D toRoot) = extracted[i];
                if (!processedMeshes.TryGetValue(srcMesh, out Mesh? prepared))
                {
                    NormalizeGltfMaterials(srcMesh, options.AlphaScissor, options.ForceAlphaScissor);
                    Mesh working = options.NormalizeConiferStem ? NormalizeConiferStemMesh(srcMesh) : srcMesh;
                    prepared = options.GenerateLods ? GenerateHardwareLods(working) : working;
                    if (!ReferenceEquals(working, srcMesh) && !ReferenceEquals(working, prepared))
                        working.Dispose();
                    processedMeshes[srcMesh] = prepared;
                }
                extracted[i] = (prepared, toRoot);
            }
        }
        finally
        {
            sceneRoot.Free();
        }

        if (extracted.Count == 0)
            GD.PushWarning($"WildernessAssets: no MeshInstance3D nodes found in '{resPath}'.");

        return extracted;
    }

    private static void CollectMeshInstances(
        Node node,
        Transform3D parentToRoot,
        bool isRoot,
        string? excludeNameSubstr,
        List<(Mesh Mesh, Transform3D ToRoot)> output)
    {
        Transform3D currentTransform = isRoot
            ? Transform3D.Identity
            : (node is Node3D node3D ? parentToRoot * node3D.Transform : parentToRoot);

        if (node is MeshInstance3D { Mesh: not null } meshInstance
            && (string.IsNullOrEmpty(excludeNameSubstr)
                || !meshInstance.Name.ToString().Contains(excludeNameSubstr, StringComparison.OrdinalIgnoreCase)))
        {
            output.Add((meshInstance.Mesh, currentTransform));
        }

        foreach (Node child in node.GetChildren())
            CollectMeshInstances(child, currentTransform, isRoot: false, excludeNameSubstr, output);
    }

    private static void NormalizeGltfMaterials(Mesh mesh, float alphaScissor, bool forceAlphaScissor)
    {
        int surfaceCount = mesh.GetSurfaceCount();
        for (int s = 0; s < surfaceCount; s++)
        {
            Material? material = mesh.SurfaceGetMaterial(s);
            if (material is StandardMaterial3D stdMat
                && (forceAlphaScissor
                    || stdMat.Transparency != BaseMaterial3D.TransparencyEnum.Disabled))
            {
                stdMat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                stdMat.AlphaScissorThreshold = alphaScissor;
                stdMat.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                if (stdMat.Roughness < 0.8f)
                    stdMat.Roughness = 0.85f;
            }
        }
    }

    private static void ClampMatteAsset(MeshAsset? asset, float minRoughness, float maxSpecular, bool clearRoughnessMap)
    {
        if (asset == null)
            return;
        foreach ((Mesh mesh, Transform3D _) in asset.Parts)
        {
            int surfaceCount = mesh.GetSurfaceCount();
            for (int s = 0; s < surfaceCount; s++)
            {
                if (mesh.SurfaceGetMaterial(s) is StandardMaterial3D stdMat)
                {
                    stdMat.Roughness = MathF.Max(stdMat.Roughness, minRoughness);
                    stdMat.Metallic = 0f;
                    stdMat.MetallicSpecular = MathF.Min(stdMat.MetallicSpecular, maxSpecular);
                    if (clearRoughnessMap)
                    {
                        stdMat.RoughnessTexture = null;
                        stdMat.OrmTexture = null;
                    }
                }
            }
        }
    }

    private static void TintMeshAsset(MeshAsset? asset, Color albedoMultiplier, HashSet<Material> visited)
    {
        if (asset == null)
            return;
        foreach ((Mesh mesh, Transform3D _) in asset.Parts)
        {
            int surfaceCount = mesh.GetSurfaceCount();
            for (int s = 0; s < surfaceCount; s++)
            {
                if (mesh.SurfaceGetMaterial(s) is StandardMaterial3D stdMat && visited.Add(stdMat))
                {
                    stdMat.AlbedoColor = new Color(
                        stdMat.AlbedoColor.R * albedoMultiplier.R,
                        stdMat.AlbedoColor.G * albedoMultiplier.G,
                        stdMat.AlbedoColor.B * albedoMultiplier.B,
                        stdMat.AlbedoColor.A);
                }
            }
        }
    }

    private static void HarmonizeFoliageMaterials(
        MeshAsset?[]? assets,
        Color albedoMultiplier,
        float roughness,
        float metallicSpecular,
        HashSet<Material> visited,
        bool enableBacklight = false,
        Color? backlightColor = null)
    {
        if (assets == null)
            return;
        foreach (MeshAsset? asset in assets)
        {
            if (asset == null)
                continue;
            foreach ((Mesh mesh, Transform3D _) in asset.Parts)
            {
                int surfaceCount = mesh.GetSurfaceCount();
                for (int s = 0; s < surfaceCount; s++)
                {
                    if (mesh.SurfaceGetMaterial(s) is StandardMaterial3D stdMat && visited.Add(stdMat))
                    {
                        stdMat.AlbedoColor = new Color(
                            stdMat.AlbedoColor.R * albedoMultiplier.R,
                            stdMat.AlbedoColor.G * albedoMultiplier.G,
                            stdMat.AlbedoColor.B * albedoMultiplier.B,
                            stdMat.AlbedoColor.A);
                        stdMat.Roughness = roughness;
                        stdMat.MetallicSpecular = metallicSpecular;
                        if (enableBacklight)
                        {
                            stdMat.BacklightEnabled = true;
                            stdMat.Backlight = backlightColor ?? new Color(0.24f, 0.28f, 0.14f);
                        }
                    }
                }
            }
        }
    }

    private MeshAsset BakeRebasedAsset(List<(Mesh Mesh, Transform3D ToRoot)> parts, bool preserveStemOrigin = false)
    {
        if (parts == null || parts.Count == 0)
            throw new InvalidOperationException("Cannot rebase a MeshAsset with no mesh parts.");

        float minX = float.PositiveInfinity;
        float minY = float.PositiveInfinity;
        float minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float maxY = float.NegativeInfinity;
        float maxZ = float.NegativeInfinity;

        foreach ((Mesh mesh, Transform3D toRoot) in parts)
        {
            Aabb bounds = toRoot * mesh.GetAabb();
            Vector3 lo = bounds.Position;
            Vector3 hi = bounds.Position + bounds.Size;
            minX = MathF.Min(minX, lo.X);
            minY = MathF.Min(minY, lo.Y);
            minZ = MathF.Min(minZ, lo.Z);
            maxX = MathF.Max(maxX, hi.X);
            maxY = MathF.Max(maxY, hi.Y);
            maxZ = MathF.Max(maxZ, hi.Z);
        }

        // A snag's local origin is its basal ring center. Both standing and
        // downed wood must rotate around this axis even with asymmetric limbs.
        float centerX = preserveStemOrigin ? 0f : (minX + maxX) * 0.5f;
        float centerZ = preserveStemOrigin ? 0f : (minZ + maxZ) * 0.5f;
        var rebaseShift = new Transform3D(Basis.Identity, new Vector3(-centerX, -minY, -centerZ));

        var rebasedParts = new List<(Mesh, Transform3D)>(parts.Count);
        foreach ((Mesh mesh, Transform3D toRoot) in parts)
            rebasedParts.Add((mesh, rebaseShift * toRoot));

        float sizeX = MathF.Max(0.005f, maxX - minX);
        float sizeY = MathF.Max(0.005f, maxY - minY);
        float sizeZ = MathF.Max(0.005f, maxZ - minZ);

        float trunkCutY = MathF.Min(1.25f, 0.12f * sizeY);
        bool useColumnSlice = sizeY >= 4.0f;
        float colMinY = useColumnSlice ? MathF.Min(0.85f, 0.06f * sizeY) : 0f;
        float colMaxY = useColumnSlice ? MathF.Min(1.45f, 0.14f * sizeY) : MathF.Min(1.0f, 0.12f * sizeY);

        float maxHorizRSq = 0f;
        float trunkBaseRSq = 0f;
        float trunkSumX = 0f;
        float trunkSumZ = 0f;
        int trunkVertCount = 0;
        bool sawAnyVertex = false;
        bool sawTrunkVertex = false;

        foreach ((Mesh mesh, Transform3D xform) in rebasedParts)
        {
            if (mesh == null)
                continue;
            int surfaceCount = mesh.GetSurfaceCount();
            for (int s = 0; s < surfaceCount; s++)
            {
                bool isFoliageSurface = IsAlphaFoliageSurfaceMaterial(mesh.SurfaceGetMaterial(s));
                global::Godot.Collections.Array arrays = mesh.SurfaceGetArrays(s);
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
                    if (!isFoliageSurface && p.Y <= trunkCutY && (!sawTrunkVertex || rSq > trunkBaseRSq))
                    {
                        trunkBaseRSq = rSq;
                        sawTrunkVertex = true;
                    }
                    if (!isFoliageSurface && p.Y >= colMinY && p.Y <= colMaxY)
                    {
                        trunkSumX += p.X;
                        trunkSumZ += p.Z;
                        trunkVertCount++;
                    }
                }
            }
        }

        float maxHorizRadiusMeters = sawAnyVertex
            ? MathF.Sqrt(maxHorizRSq)
            : 0.5f * MathF.Sqrt(sizeX * sizeX + sizeZ * sizeZ);
        float trunkBaseRadiusMeters = sawTrunkVertex
            ? MathF.Sqrt(trunkBaseRSq)
            : maxHorizRadiusMeters;
        Vector2 trunkBaseOffsetXZ = trunkVertCount > 0
            ? new Vector2(trunkSumX / trunkVertCount, trunkSumZ / trunkVertCount)
            : Vector2.Zero;

        return new MeshAsset
        {
            Parts = rebasedParts,
            NativeHeightM = sizeY,
            NativeSpanM = MathF.Max(sizeX, sizeZ),
            NativeMaxHorizRadiusM = maxHorizRadiusMeters,
            NativeTrunkBaseRadiusM = trunkBaseRadiusMeters,
            NativeTrunkBaseOffsetXZ = preserveStemOrigin ? Vector2.Zero : trunkBaseOffsetXZ,
            NativeSizeM = new Vector3(sizeX, sizeY, sizeZ),
        };
    }

    private static ImageTexture LoadHdriTexture(string resPath)
    {
        using Image image = LoadImageFile(resPath)
            ?? throw new System.IO.FileNotFoundException($"Missing required HDRI texture: {resPath}");
        return ImageTexture.CreateFromImage(image);
    }

    private static Image? LoadImageFile(string resPath)
    {
        string absPath = ProjectSettings.GlobalizePath(resPath);
        if (!System.IO.File.Exists(absPath))
        {
            GD.PushWarning($"WildernessAssets: missing texture '{resPath}' ({absPath}).");
            return null;
        }
        Image image = Image.LoadFromFile(absPath);
        if (image == null || image.IsEmpty())
        {
            image?.Dispose();
            GD.PushWarning($"WildernessAssets: failed to load image '{resPath}'.");
            return null;
        }
        return image;
    }
}
