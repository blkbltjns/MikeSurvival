using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class WildernessAssets
{
    private void EnsureFarRockProxies()
    {
        // Idempotent: warm play_assets startups load pre-baked far-rock proxies directly.
        if (FarBoulderProxyMesh != null && FarOutcropProxyMesh != null)
            return;

        if (Boulder01 == null || Boulder01.Parts.Count == 0)
            throw new InvalidOperationException("Boulder01 must be loaded before building FarBoulderProxyMesh.");
        if (GraniteOutcropVariants == null || GraniteOutcropVariants.Length == 0 || GraniteOutcropVariants[0].Parts.Count == 0)
            throw new InvalidOperationException("GraniteOutcropVariants[0] must be loaded before building FarOutcropProxyMesh.");

        // Linear granite reflectance matching terrain/prop silver+buff granite parity (~0.150-0.172 base, 0.074-0.085 shade). [D]
        FarBoulderProxyMesh ??= BuildFarRockProxyMesh(
            Boulder01,
            baseAlbedo: new Color(0.150f, 0.144f, 0.138f),
            shadeTint: new Color(0.074f, 0.072f, 0.070f));
        FarOutcropProxyMesh ??= BuildFarRockProxyMesh(
            GraniteOutcropVariants[0],
            baseAlbedo: new Color(0.172f, 0.165f, 0.158f),
            shadeTint: new Color(0.085f, 0.082f, 0.079f));
    }

    /// <summary>
    /// Builds a single-sided 80-triangle geodesic rock proxy fitted directly to the real vertex hull
    /// of <paramref name="sourceAsset"/> and shaded with a lightweight lit + snow-cap spatial shader.
    /// </summary>
    private ArrayMesh BuildFarRockProxyMesh(MeshAsset sourceAsset, Color baseAlbedo, Color shadeTint)
    {
        // Build level-1 subdivided icosahedron (42 vertices, 80 triangles); indices are emitted in Godot CW front-face winding.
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
            if (partMesh == null)
                continue;
            Aabb pAabb = localXform * partMesh.GetAabb();
            totalAabb = hasAabb ? totalAabb.Merge(pAabb) : pAabb;
            hasAabb = true;
            for (int s = 0; s < partMesh.GetSurfaceCount(); s++)
            {
                global::Godot.Collections.Array arr = partMesh.SurfaceGetArrays(s);
                if (arr == null || arr.Count == 0)
                    continue;
                Vector3[] pVerts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                int step = Math.Max(1, pVerts.Length / 4096);
                for (int i = 0; i < pVerts.Length; i += step)
                    srcPts.Add(localXform * pVerts[i]);
            }
        }

        Vector3 preFitCenter = hasAabb ? (totalAabb.Position + totalAabb.Size * 0.5f) : new Vector3(0f, 0.5f, 0f);
        Vector3 preFitHalfExtent = hasAabb ? (totalAabb.Size * 0.5f) : Vector3.One * 0.5f;
        var radii = new float[dirs.Count];
        for (int i = 0; i < dirs.Count; i++)
        {
            Vector3 d = dirs[i];
            float fallbackR = MathF.Sqrt(
                (d.X * preFitHalfExtent.X) * (d.X * preFitHalfExtent.X)
                + (d.Y * preFitHalfExtent.Y) * (d.Y * preFitHalfExtent.Y)
                + (d.Z * preFitHalfExtent.Z) * (d.Z * preFitHalfExtent.Z));
            float maxProj = 0f;
            for (int p = 0; p < srcPts.Count; p++)
            {
                Vector3 rel = srcPts[p] - preFitCenter;
                float len = rel.Length();
                if (len < 1e-4f)
                    continue;
                float cosA = rel.Dot(d) / len;
                if (cosA >= 0.80f)
                {
                    float proj = rel.Dot(d);
                    if (proj > maxProj)
                        maxProj = proj;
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
            rawVerts[i] = preFitCenter + d * (radii[i] * faceting);
        }

        // RockScale uses the dimensions and ground pivot of the source asset.
        // Fit the hull to exact NativeSizeM centered in XZ with base at Y=0 before computing normals.
        var hull = new Aabb(rawVerts[0], Vector3.Zero);
        for (int i = 1; i < rawVerts.Length; i++)
            hull = hull.Expand(rawVerts[i]);

        Vector3 fit = new Vector3(
            hull.Size.X > 1e-6f ? sourceAsset.NativeSizeM.X / hull.Size.X : 1.0f,
            hull.Size.Y > 1e-6f ? sourceAsset.NativeSizeM.Y / hull.Size.Y : 1.0f,
            hull.Size.Z > 1e-6f ? sourceAsset.NativeSizeM.Z / hull.Size.Z : 1.0f);
        Vector3 postFitHalfExtent = sourceAsset.NativeSizeM * 0.5f;
        Vector3 pivot = new Vector3(-postFitHalfExtent.X, 0f, -postFitHalfExtent.Z);
        for (int i = 0; i < rawVerts.Length; i++)
            rawVerts[i] = pivot + (rawVerts[i] - hull.Position) * fit;

        // Verify outward winding against the post-fit hull center and accumulate smooth vertex normals.
        Vector3 postFitCenter = new Vector3(0f, postFitHalfExtent.Y, 0f);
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
            Vector3 centroidOut = ((v0 + v1 + v2) / 3.0f) - postFitCenter;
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

        Shader shader = LoadRequiredShader("res://Shaders/far_rock_proxy.gdshader");
        var mat = new ShaderMaterial { Shader = shader };
        mat.SetShaderParameter("u_base_albedo", new Vector3(baseAlbedo.R, baseAlbedo.G, baseAlbedo.B));
        mat.SetShaderParameter("u_shade_tint", new Vector3(shadeTint.R, shadeTint.G, shadeTint.B));
        mat.SetShaderParameter("u_world_origin_xz", _lastWorldOriginXZ);
        InitSnowUniformDefaults(mat, includeSnowDensity: false, includeMelt: false);
        if (!_farRockProxyMaterials.Contains(mat))
            _farRockProxyMaterials.Add(mat);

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
}
