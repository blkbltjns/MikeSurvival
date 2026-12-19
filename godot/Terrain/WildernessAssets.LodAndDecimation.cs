using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class WildernessAssets
{
    private static void AppendArrayMeshSurface(
        ArrayMesh target,
        int surfaceIndex,
        Mesh.PrimitiveType primType,
        global::Godot.Collections.Array arrays,
        Material? mat,
        string? surfName,
        global::Godot.Collections.Dictionary? lods = null)
    {
        target.AddSurfaceFromArrays(primType, arrays, null, lods, (Mesh.ArrayFormat)0L);
        if (mat != null)
            target.SurfaceSetMaterial(surfaceIndex, mat);
        if (!string.IsNullOrEmpty(surfName))
            target.SurfaceSetName(surfaceIndex, surfName);
    }

    private static global::Godot.Collections.Dictionary? ExtractSurfaceLodDict(ImporterMesh imp, int surfaceIndex)
    {
        int lodCount = imp.GetSurfaceLodCount(surfaceIndex);
        if (lodCount <= 0)
            return null;
        var lodDict = new global::Godot.Collections.Dictionary();
        for (int l = 0; l < lodCount; l++)
        {
            float lodSize = imp.GetSurfaceLodSize(surfaceIndex, l);
            int[] lodIndices = imp.GetSurfaceLodIndices(surfaceIndex, l);
            if (lodIndices != null && lodIndices.Length >= 3)
                lodDict[lodSize] = lodIndices;
        }
        return lodDict.Count > 0 ? lodDict : null;
    }

    private static bool TryGenerateSolidSurfaceLods(
        Mesh.PrimitiveType primType,
        global::Godot.Collections.Array surfaceArrays,
        Material? mat,
        string surfName,
        out global::Godot.Collections.Array outputArrays,
        out global::Godot.Collections.Dictionary? lodDict)
    {
        using var imp = new ImporterMesh();
        imp.AddSurface(primType, surfaceArrays, null, null, mat, surfName, 0UL);
        imp.GenerateLods(Mathf.DegToRad(25.0f), Mathf.DegToRad(60.0f), new global::Godot.Collections.Array());
        lodDict = ExtractSurfaceLodDict(imp, 0);
        if (lodDict != null)
        {
            outputArrays = imp.GetSurfaceArrays(0);
            return true;
        }
        outputArrays = surfaceArrays;
        return false;
    }

    // Needles and leaves are clipped polygons with interior vertices. Triangles
    // sharing a vertex remain in the same connected component regardless of index order.
    private static int[] ComputeVertexComponents(int vertexCount, int[] triangles, out int componentCount)
    {
        var parents = new int[vertexCount];
        Array.Fill(parents, -1);
        for (int i = 0; i < triangles.Length; i++)
            parents[triangles[i]] = triangles[i];

        int Find(int v)
        {
            while (parents[v] != v)
            {
                parents[v] = parents[parents[v]];
                v = parents[v];
            }
            return v;
        }

        for (int i = 0; i + 2 < triangles.Length; i += 3)
        {
            int root = Find(triangles[i]);
            parents[Find(triangles[i + 1])] = root;
            parents[Find(triangles[i + 2])] = root;
        }

        var componentIds = new int[vertexCount];
        var rootToId = new int[vertexCount];
        Array.Fill(rootToId, -1);
        componentCount = 0;
        for (int v = 0; v < vertexCount; v++)
        {
            if (parents[v] < 0)
            {
                componentIds[v] = -1;
                continue;
            }
            int root = Find(v);
            if (rootToId[root] < 0)
                rootToId[root] = componentCount++;
            componentIds[v] = rootToId[root];
        }
        return componentIds;
    }

    private void StampAspenLeafClusters(List<(Mesh Mesh, Transform3D ToRoot)>? parts)
    {
        if (parts == null || parts.Count == 0)
            return;

        var rebuiltCache = new Dictionary<Mesh, Mesh>();
        for (int p = 0; p < parts.Count; p++)
        {
            (Mesh srcMesh, Transform3D xform) = parts[p];
            if (srcMesh is not ArrayMesh arrayMesh)
                continue;
            if (rebuiltCache.TryGetValue(srcMesh, out Mesh? cached))
            {
                parts[p] = (cached, xform);
                continue;
            }

            int surfaceCount = arrayMesh.GetSurfaceCount();
            bool hasLeafSurface = false;
            for (int s = 0; s < surfaceCount; s++)
            {
                if (IsAlphaFoliageSurfaceMaterial(arrayMesh.SurfaceGetMaterial(s)))
                {
                    hasLeafSurface = true;
                    break;
                }
            }
            if (!hasLeafSurface)
                continue;

            using ImporterMesh? existingImp = ImporterMesh.FromMesh(arrayMesh);
            var built = new ArrayMesh();
            bool rebuiltOk = true;
            for (int s = 0; s < surfaceCount; s++)
            {
                Mesh.PrimitiveType primType = arrayMesh.SurfaceGetPrimitiveType(s);
                Material? mat = arrayMesh.SurfaceGetMaterial(s);
                string surfName = arrayMesh.SurfaceGetName(s);
                global::Godot.Collections.Array arrays = arrayMesh.SurfaceGetArrays(s);
                if (primType != Mesh.PrimitiveType.Triangles || arrays == null || arrays.Count == 0)
                {
                    rebuiltOk = false;
                    break;
                }

                bool isLeaf = IsAlphaFoliageSurfaceMaterial(mat);
                if (isLeaf)
                {
                    Vector3[] verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    int[] indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                    if (verts != null && verts.Length > 0 && indices != null && indices.Length >= 3)
                        arrays[(int)Mesh.ArrayType.Color] = BuildConnectedSprigColors(verts, indices);
                    AppendArrayMeshSurface(built, s, primType, arrays, mat, surfName);
                }
                else
                {
                    // Preserve existing hardware LODs on solid bark surfaces.
                    global::Godot.Collections.Dictionary? keepLods = existingImp != null && s < existingImp.GetSurfaceCount()
                        ? ExtractSurfaceLodDict(existingImp, s)
                        : null;
                    global::Godot.Collections.Array keepArrays = keepLods != null && existingImp != null
                        ? existingImp.GetSurfaceArrays(s)
                        : arrays;
                    AppendArrayMeshSurface(built, s, primType, keepArrays, mat, surfName, keepLods);
                }
            }

            if (!rebuiltOk || built.GetSurfaceCount() != surfaceCount)
            {
                built.Dispose();
                continue;
            }

            built.CustomAabb = arrayMesh.CustomAabb;
            if (arrayMesh.ShadowMesh != null)
                built.ShadowMesh = arrayMesh.ShadowMesh;

            rebuiltCache[srcMesh] = built;
            parts[p] = (built, xform);
        }

        if (rebuiltCache.Count > 0)
        {
            var keptMeshes = new HashSet<Mesh>(parts.Count);
            for (int p = 0; p < parts.Count; p++)
                keptMeshes.Add(parts[p].Mesh);
            foreach (Mesh srcMesh in rebuiltCache.Keys)
            {
                if (!keptMeshes.Contains(srcMesh) && GodotObject.IsInstanceValid(srcMesh))
                    srcMesh.Dispose();
            }
        }
    }

    private static Color[] BuildConnectedSprigColors(Vector3[] verts, int[] indices)
    {
        int vertCount = verts.Length;
        int[] compIds = ComputeVertexComponents(vertCount, indices, out int compCount);

        float minCrownY = float.PositiveInfinity;
        float maxCrownY = float.NegativeInfinity;
        var sumX = new float[compCount];
        var sumY = new float[compCount];
        var sumZ = new float[compCount];
        var counts = new int[compCount];

        for (int i = 0; i < vertCount; i++)
        {
            Vector3 v = verts[i];
            if (v.Y < minCrownY) minCrownY = v.Y;
            if (v.Y > maxCrownY) maxCrownY = v.Y;
            int comp = compIds[i];
            if (comp < 0)
                continue;
            sumX[comp] += v.X;
            sumY[comp] += v.Y;
            sumZ[comp] += v.Z;
            counts[comp]++;
        }

        float ySpan = MathF.Max(0.5f, maxCrownY - minCrownY);
        var compColors = new Color[compCount];
        for (int comp = 0; comp < compCount; comp++)
        {
            int count = Math.Max(1, counts[comp]);
            float cx = sumX[comp] / count;
            float cy = sumY[comp] / count;
            float cz = sumZ[comp] / count;

            uint qx = (uint)(int)MathF.Round(cx * 100.0f);
            uint qy = (uint)(int)MathF.Round(cy * 100.0f);
            uint qz = (uint)(int)MathF.Round(cz * 100.0f);
            uint h = (qx * 73856093u) ^ (qy * 19349663u) ^ (qz * 83492791u) ^ (uint)comp;
            h = (h ^ (h >> 16)) * 0x7FEB352Du;
            h = (h ^ (h >> 15)) * 0x846CA68Bu;
            h ^= h >> 16;

            float shedThresh = 0.02f + ((h & 0xFFFFu) / 65535.0f) * 0.96f;
            float yNorm = Math.Clamp((cy - minCrownY) / ySpan, 0.0f, 1.0f);
            float tintVar = ((h >> 16) & 0xFFFFu) / 65535.0f;
            compColors[comp] = new Color(shedThresh, yNorm, tintVar, 1.0f);
        }

        var result = new Color[vertCount];
        for (int i = 0; i < vertCount; i++)
        {
            int comp = compIds[i];
            result[i] = comp >= 0 ? compColors[comp] : Colors.White;
        }
        return result;
    }

    /// <summary>
    /// Builds intact-card hardware LOD index buffers for high-poly alpha-card foliage surfaces (trees &amp; large bushes)
    /// without collapsing vertices or mangling 2D quads into spiky slivers. Every kept card stays 100% intact.
    /// </summary>
    private static global::Godot.Collections.Dictionary? BuildCardPreservingLodDict(
        int[] baseIdx, Vector3[] verts, float lodScaleMultiplier = 1.0f, List<int>? treePatches = null)
    {
        if (baseIdx == null || baseIdx.Length < 1800 || verts == null || verts.Length == 0)
            return null;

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
                dst.Add(x0);
                dst.Add(x1);
                dst.Add(x2);
                if (quad)
                {
                    dst.Add(y0);
                    dst.Add(y1);
                    dst.Add(y2);
                }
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
        return lodDict.Count > 0 ? lodDict : null;
    }

    private static Mesh BuildCardPreservingLodsForHighPolyFoliage(Mesh mesh, float lodScaleMultiplier = 1.6f)
    {
        if (mesh is not ArrayMesh arrayMesh)
            return mesh;
        int surfaceCount = arrayMesh.GetSurfaceCount();
        if (surfaceCount == 0)
            return mesh;

        // Early-exit before allocating any GPU ArrayMesh if no surface reaches the 2,500-tri threshold.
        bool anyHighPolySurface = false;
        for (int s = 0; s < surfaceCount; s++)
        {
            if (arrayMesh.SurfaceGetPrimitiveType(s) == Mesh.PrimitiveType.Triangles
                && arrayMesh.SurfaceGetArrayIndexLen(s) >= 7500)
            {
                anyHighPolySurface = true;
                break;
            }
        }
        if (!anyHighPolySurface)
            return mesh;

        bool anyBuilt = false;
        var built = new ArrayMesh();
        for (int s = 0; s < surfaceCount; s++)
        {
            Mesh.PrimitiveType prim = arrayMesh.SurfaceGetPrimitiveType(s);
            Material? mat = arrayMesh.SurfaceGetMaterial(s);
            string surfName = arrayMesh.SurfaceGetName(s);
            global::Godot.Collections.Array arr = arrayMesh.SurfaceGetArrays(s);
            if (prim != Mesh.PrimitiveType.Triangles || arr == null || arr.Count == 0)
            {
                built.Dispose();
                return mesh;
            }

            global::Godot.Collections.Dictionary? lodDict = null;
            if (arr.Count > (int)Mesh.ArrayType.Index
                && arr[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil
                && arr[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.Nil)
            {
                int[] idx = arr[(int)Mesh.ArrayType.Index].AsInt32Array();
                if (idx != null && idx.Length >= 7500)
                {
                    Vector3[] verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    lodDict = BuildCardPreservingLodDict(idx, verts, lodScaleMultiplier);
                    if (lodDict != null)
                        anyBuilt = true;
                }
            }

            AppendArrayMeshSurface(built, s, prim, arr, mat, surfName, lodDict);
        }

        if (!anyBuilt || built.GetSurfaceCount() != surfaceCount)
        {
            built.Dispose();
            return mesh;
        }
        return built;
    }

    private MeshAsset[] BuildDecimatedFoliageAssetArray(MeshAsset[] sources, float keepFraction, float expandScale)
    {
        if (sources == null || sources.Length == 0)
            return Array.Empty<MeshAsset>();
        var result = new MeshAsset[sources.Length];
        for (int i = 0; i < sources.Length; i++)
            result[i] = BuildDecimatedFoliageAsset(sources[i], keepFraction, expandScale);
        return result;
    }

    private MeshAsset BuildDecimatedFoliageAsset(MeshAsset source, float keepFraction, float expandScale)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Parts == null || source.Parts.Count == 0)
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

    private Mesh DecimateFoliageCardSurfaces(Mesh mesh, float keepFraction, float expandScale)
    {
        if (mesh is not ArrayMesh arrayMesh)
            return mesh;
        int surfaceCount = arrayMesh.GetSurfaceCount();
        if (surfaceCount == 0)
            return mesh;

        bool anyFoliageSurface = false;
        for (int s = 0; s < surfaceCount; s++)
        {
            if (IsAlphaFoliageSurfaceMaterial(arrayMesh.SurfaceGetMaterial(s)))
            {
                anyFoliageSurface = true;
                break;
            }
        }
        if (!anyFoliageSurface)
            return mesh;

        uint keepCutoff = (uint)Math.Clamp((int)MathF.Round(keepFraction * 256.0f), 1, 256);
        using ImporterMesh? existingImp = ImporterMesh.FromMesh(arrayMesh);
        var directBuilt = new ArrayMesh();

        void AddBuiltSurface(
            int surfaceIndex,
            Mesh.PrimitiveType primType,
            global::Godot.Collections.Array surfArr,
            Material? mat,
            string surfName,
            bool allowSolidLod,
            List<int>? treePatches = null)
        {
            bool isAlphaFoliage = IsAlphaFoliageSurfaceMaterial(mat);
            if (allowSolidLod && primType == Mesh.PrimitiveType.Triangles && !isAlphaFoliage)
            {
                // Reuse existing hardware LODs verbatim instead of regenerating 3-4x across variants.
                if (existingImp != null && surfaceIndex < existingImp.GetSurfaceCount())
                {
                    global::Godot.Collections.Dictionary? existingLods = ExtractSurfaceLodDict(existingImp, surfaceIndex);
                    if (existingLods != null)
                    {
                        AppendArrayMeshSurface(directBuilt, surfaceIndex, primType, existingImp.GetSurfaceArrays(surfaceIndex), mat, surfName, existingLods);
                        return;
                    }
                }

                // Scope vertex-color checks per surface so stamped aspen leaf colors never strip aspen bark LODs.
                bool surfaceHasColorAttr = (arrayMesh.SurfaceGetFormat(surfaceIndex) & Mesh.ArrayFormat.FormatColor) != 0;
                Vector3[] vArr = surfArr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                if (!surfaceHasColorAttr && vArr != null && vArr.Length > 200
                    && TryGenerateSolidSurfaceLods(primType, surfArr, mat, surfName, out global::Godot.Collections.Array lodArrays, out global::Godot.Collections.Dictionary? lodDict))
                {
                    AppendArrayMeshSurface(directBuilt, surfaceIndex, primType, lodArrays, mat, surfName, lodDict);
                    return;
                }
            }

            if (primType == Mesh.PrimitiveType.Triangles
                && isAlphaFoliage
                && surfArr.Count > (int)Mesh.ArrayType.Index
                && surfArr[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil)
            {
                global::Godot.Collections.Dictionary? cards = BuildCardPreservingLodDict(
                    surfArr[(int)Mesh.ArrayType.Index].AsInt32Array(),
                    surfArr[(int)Mesh.ArrayType.Vertex].AsVector3Array(),
                    treePatches: treePatches);
                if (cards != null && cards.Count > 0)
                {
                    AppendArrayMeshSurface(directBuilt, surfaceIndex, primType, surfArr, mat, surfName, cards);
                    return;
                }
            }

            AppendArrayMeshSurface(directBuilt, surfaceIndex, primType, surfArr, mat, surfName);
        }

        for (int s = 0; s < surfaceCount; s++)
        {
            Mesh.PrimitiveType primType = arrayMesh.SurfaceGetPrimitiveType(s);
            Material? mat = arrayMesh.SurfaceGetMaterial(s);
            string surfName = arrayMesh.SurfaceGetName(s);
            global::Godot.Collections.Array srcArrays = arrayMesh.SurfaceGetArrays(s);
            if (primType != Mesh.PrimitiveType.Triangles || srcArrays == null || srcArrays.Count == 0)
            {
                directBuilt.Dispose();
                return mesh;
            }

            bool isFoliage = IsAlphaFoliageSurfaceMaterial(mat);
            if (!isFoliage)
            {
                AddBuiltSurface(s, primType, srcArrays, mat, surfName, allowSolidLod: true);
                continue;
            }

            Vector3[] srcVerts = srcArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            int[] srcIdx = srcArrays.Count > (int)Mesh.ArrayType.Index
                ? srcArrays[(int)Mesh.ArrayType.Index].AsInt32Array()
                : Array.Empty<int>();
            if (srcVerts == null || srcVerts.Length == 0 || srcIdx == null || srcIdx.Length < 6)
            {
                AddBuiltSurface(s, primType, srcArrays, mat, surfName, allowSolidLod: false);
                continue;
            }

            Vector3[]? srcNormals = srcArrays.Count > (int)Mesh.ArrayType.Normal && srcArrays[(int)Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil
                ? srcArrays[(int)Mesh.ArrayType.Normal].AsVector3Array() : null;
            float[]? srcTangents = srcArrays.Count > (int)Mesh.ArrayType.Tangent && srcArrays[(int)Mesh.ArrayType.Tangent].VariantType != Variant.Type.Nil
                ? srcArrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array() : null;
            Color[]? srcColors = srcArrays.Count > (int)Mesh.ArrayType.Color && srcArrays[(int)Mesh.ArrayType.Color].VariantType != Variant.Type.Nil
                ? srcArrays[(int)Mesh.ArrayType.Color].AsColorArray() : null;
            Vector2[]? srcUv = srcArrays.Count > (int)Mesh.ArrayType.TexUV && srcArrays[(int)Mesh.ArrayType.TexUV].VariantType != Variant.Type.Nil
                ? srcArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array() : null;
            Vector2[]? srcUv2 = srcArrays.Count > (int)Mesh.ArrayType.TexUV2 && srcArrays[(int)Mesh.ArrayType.TexUV2].VariantType != Variant.Type.Nil
                ? srcArrays[(int)Mesh.ArrayType.TexUV2].AsVector2Array() : null;

            int estVerts = (int)(srcVerts.Length * keepFraction) + 64;
            var outVerts = new List<Vector3>(estVerts);
            var outNormals = srcNormals != null ? new List<Vector3>(estVerts) : null;
            var outTangents = srcTangents != null ? new List<float>(estVerts * 4) : null;
            var outColors = srcColors != null ? new List<Color>(estVerts) : null;
            var outUv = srcUv != null ? new List<Vector2>(estVerts) : null;
            var outUv2 = srcUv2 != null ? new List<Vector2>(estVerts) : null;
            var outIdx = new List<int>((int)(srcIdx.Length * keepFraction) + 64);

            int[] patches = ComputeVertexComponents(srcVerts.Length, srcIdx, out int patchCount);
            var centers = new Vector3[patchCount];
            var counts = new int[patchCount];
            for (int v = 0; v < patches.Length; v++)
            {
                int patch = patches[v];
                if (patch < 0)
                    continue;
                centers[patch] += srcVerts[v];
                counts[patch]++;
            }

            var retained = new int[patchCount];
            int keptPatchCount = 0;
            for (int patch = 0; patch < patchCount; patch++)
            {
                centers[patch] /= Math.Max(1, counts[patch]);
                uint rank = (((uint)patch + 1u) * 2654435761u) >> 24;
                retained[patch] = rank < keepCutoff ? keptPatchCount++ : -1;
            }

            var vertexMap = new int[srcVerts.Length];
            var treePatches = new List<int>(estVerts);
            for (int v = 0; v < srcVerts.Length; v++)
            {
                int patch = patches[v];
                if (patch < 0 || retained[patch] < 0)
                    continue;
                vertexMap[v] = outVerts.Count;
                treePatches.Add(retained[patch]);
                outVerts.Add(centers[patch] + (srcVerts[v] - centers[patch]) * expandScale);
                if (outNormals != null && srcNormals != null) outNormals.Add(srcNormals[v]);
                if (outTangents != null && srcTangents != null)
                {
                    for (int j = 0; j < 4; j++)
                        outTangents.Add(srcTangents[4 * v + j]);
                }
                if (outColors != null && srcColors != null) outColors.Add(srcColors[v]);
                if (outUv != null && srcUv != null) outUv.Add(srcUv[v]);
                if (outUv2 != null && srcUv2 != null) outUv2.Add(srcUv2[v]);
            }

            foreach (int v in srcIdx)
            {
                if (retained[patches[v]] >= 0)
                    outIdx.Add(vertexMap[v]);
            }

            if (outIdx.Count == 0)
            {
                AddBuiltSurface(s, primType, srcArrays, mat, surfName, allowSolidLod: false);
                continue;
            }

            var dstArrays = new global::Godot.Collections.Array();
            dstArrays.Resize((int)Mesh.ArrayType.Max);
            dstArrays[(int)Mesh.ArrayType.Vertex] = outVerts.ToArray();
            if (outNormals != null) dstArrays[(int)Mesh.ArrayType.Normal] = outNormals.ToArray();
            if (outTangents != null) dstArrays[(int)Mesh.ArrayType.Tangent] = outTangents.ToArray();
            if (outColors != null) dstArrays[(int)Mesh.ArrayType.Color] = outColors.ToArray();
            if (outUv != null) dstArrays[(int)Mesh.ArrayType.TexUV] = outUv.ToArray();
            if (outUv2 != null) dstArrays[(int)Mesh.ArrayType.TexUV2] = outUv2.ToArray();
            dstArrays[(int)Mesh.ArrayType.Index] = outIdx.ToArray();

            AddBuiltSurface(s, primType, dstArrays, mat, surfName, allowSolidLod: false, treePatches: treePatches);
        }

        if (directBuilt.GetSurfaceCount() != surfaceCount)
        {
            directBuilt.Dispose();
            return mesh;
        }
        directBuilt.CustomAabb = arrayMesh.CustomAabb;
        return directBuilt;
    }

    // Colorado conifer stems arrive with limbs, collar charts, and normals joined.
    // Only the four complete basal rings receive the fluting shared with exposed roots.
    private static Mesh NormalizeConiferStemMesh(Mesh mesh)
    {
        if (mesh is not ArrayMesh arrayMesh || arrayMesh.GetSurfaceCount() == 0)
            return mesh;

        int surfaceCount = arrayMesh.GetSurfaceCount();
        var dst = new ArrayMesh();
        for (int s = 0; s < surfaceCount; s++)
        {
            Mesh.PrimitiveType primType = arrayMesh.SurfaceGetPrimitiveType(s);
            Material? mat = arrayMesh.SurfaceGetMaterial(s);
            string surfName = arrayMesh.SurfaceGetName(s);
            global::Godot.Collections.Array arrays = arrayMesh.SurfaceGetArrays(s);
            if (arrays == null || arrays.Count == 0)
            {
                dst.Dispose();
                return mesh;
            }

            if (s == 0 && primType == Mesh.PrimitiveType.Triangles)
                ApplyConiferStemFluting(arrays);

            AppendArrayMeshSurface(dst, s, primType, arrays, mat, surfName);
        }

        dst.CustomAabb = arrayMesh.CustomAabb;
        return dst;
    }

    private static void ApplyConiferStemFluting(global::Godot.Collections.Array arrays)
    {
        if (arrays.Count <= (int)Mesh.ArrayType.Normal)
            return;
        Vector3[] points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        Vector3[] normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        if (points == null || normals == null || points.Length != normals.Length)
            return;

        float[]? tangents = arrays.Count > (int)Mesh.ArrayType.Tangent
            && arrays[(int)Mesh.ArrayType.Tangent].VariantType == Variant.Type.PackedFloat32Array
            ? arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array()
            : null;
        bool hasTangents = tangents != null && tangents.Length == points.Length * 4;

        for (int i = 0; i < points.Length; i++)
        {
            Vector3 p = points[i];
            // Strictly below p.Y = 0.70 m in raw GLB space (y_min = -0.457 m; leaves 1.37 m DBH untouched up to h = 26.8 m).
            if (p.Y >= 0.70f)
                continue;

            float horizRadiusSq = p.X * p.X + p.Z * p.Z;
            if (horizRadiusSq <= 1e-8f)
                continue;

            // Collar-safe outward root-buttress flare with C1 envelope peaking at visible ground collar (p.Y ~ 0.12 m)
            // and returning to 0 at subterranean base (p.Y = -0.46 m), keeping rNew < CONIFER_COLLAR_RADIUS_M (0.90 m) [D].
            float horizRadius = MathF.Sqrt(horizRadiusSq);
            Vector3 radial = new Vector3(p.X / horizRadius, 0f, p.Z / horizRadius);
            float theta = MathF.Atan2(p.Z, p.X);
            float t = Math.Clamp((0.70f - p.Y) / 1.16f, 0.0f, 1.0f);
            float e = t * (1.0f - t);
            float groove = 0.20f * MathF.Cos(4f * theta) + 0.065f * MathF.Sin(7f * theta);
            float dGrooveDTheta = -0.80f * MathF.Sin(4f * theta) + 0.455f * MathF.Cos(7f * theta);
            float radialTerm = 0.14f + groove;
            float dr = radialTerm * e;
            points[i] += radial * dr;

            float rNew = MathF.Max(0.05f, horizRadius + dr);
            float drDTheta = dGrooveDTheta * e;
            float drDy = -radialTerm * (1.0f - 2.0f * t) / 1.16f;
            Vector3 around = new Vector3(-radial.Z, 0f, radial.X);
            Vector3 flutedNormal = (radial - around * (drDTheta / rNew)
                + Vector3.Up * MathF.Max(0.04f, 0.16f + 0.14f * t - drDy)).Normalized();
            normals[i] = flutedNormal;

            if (hasTangents)
            {
                int j = i * 4;
                Vector3 rawTan = new Vector3(tangents![j], tangents[j + 1], tangents[j + 2]);
                Vector3 orthoTan = rawTan - flutedNormal * flutedNormal.Dot(rawTan);
                if (orthoTan.LengthSquared() <= 1e-8f)
                    orthoTan = around - flutedNormal * flutedNormal.Dot(around);
                orthoTan = orthoTan.Normalized();
                tangents[j] = orthoTan.X;
                tangents[j + 1] = orthoTan.Y;
                tangents[j + 2] = orthoTan.Z;
            }
        }

        arrays[(int)Mesh.ArrayType.Vertex] = points;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        if (hasTangents)
            arrays[(int)Mesh.ArrayType.Tangent] = tangents!;
    }

    private Mesh GenerateHardwareLods(Mesh mesh)
    {
        if (mesh is not ArrayMesh arrayMesh)
            return mesh;
        int surfaceCount = arrayMesh.GetSurfaceCount();
        if (surfaceCount == 0)
            return mesh;

        bool anyEligibleSolid = false;
        bool allEligibleSolid = true;
        var eligible = new bool[surfaceCount];
        for (int s = 0; s < surfaceCount; s++)
        {
            Mesh.PrimitiveType primType = arrayMesh.SurfaceGetPrimitiveType(s);
            Material? mat = arrayMesh.SurfaceGetMaterial(s);
            int vertCount = arrayMesh.SurfaceGetArrayLen(s);
            bool isSolid = primType == Mesh.PrimitiveType.Triangles
                && !IsAlphaFoliageSurfaceMaterial(mat)
                && vertCount > 200;
            eligible[s] = isSolid;
            if (isSolid)
                anyEligibleSolid = true;
            else
                allEligibleSolid = false;
        }
        if (!anyEligibleSolid)
            return mesh;

        if (allEligibleSolid)
        {
            using var importerMesh = new ImporterMesh();
            for (int s = 0; s < surfaceCount; s++)
            {
                global::Godot.Collections.Array arrays = arrayMesh.SurfaceGetArrays(s);
                if (arrays == null || arrays.Count == 0)
                    return mesh;
                importerMesh.AddSurface(
                    Mesh.PrimitiveType.Triangles,
                    arrays,
                    null,
                    null,
                    arrayMesh.SurfaceGetMaterial(s),
                    arrayMesh.SurfaceGetName(s),
                    0UL);
            }
            importerMesh.GenerateLods(Mathf.DegToRad(25.0f), Mathf.DegToRad(60.0f), new global::Godot.Collections.Array());
            ArrayMesh? lodMesh = importerMesh.GetMesh();
            if (lodMesh != null && lodMesh.GetSurfaceCount() == surfaceCount)
            {
                lodMesh.CustomAabb = arrayMesh.CustomAabb;
                return lodMesh;
            }
            lodMesh?.Dispose();
            return mesh;
        }

        // Mixed mesh (solid trunk + 2D alpha leaf cards): generate 25-deg LODs ONLY on solid opaque
        // surfaces and keep 2D alpha foliage cards verbatim so leaf cards never collapse or pop.
        var dst = new ArrayMesh();
        for (int s = 0; s < surfaceCount; s++)
        {
            Mesh.PrimitiveType primType = arrayMesh.SurfaceGetPrimitiveType(s);
            Material? mat = arrayMesh.SurfaceGetMaterial(s);
            string surfName = arrayMesh.SurfaceGetName(s);
            global::Godot.Collections.Array arrays = arrayMesh.SurfaceGetArrays(s);
            if (arrays == null || arrays.Count == 0)
            {
                dst.Dispose();
                return mesh;
            }

            if (eligible[s]
                && TryGenerateSolidSurfaceLods(primType, arrays, mat, surfName, out global::Godot.Collections.Array lodArrays, out global::Godot.Collections.Dictionary? lodDict))
            {
                AppendArrayMeshSurface(dst, s, primType, lodArrays, mat, surfName, lodDict);
            }
            else
            {
                AppendArrayMeshSurface(dst, s, primType, arrays, mat, surfName);
            }
        }

        if (dst.GetSurfaceCount() != surfaceCount)
        {
            dst.Dispose();
            return mesh;
        }
        dst.CustomAabb = arrayMesh.CustomAabb;
        return dst;
    }
}
