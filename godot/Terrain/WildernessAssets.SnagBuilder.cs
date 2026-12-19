using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class WildernessAssets
{
    internal const float FallenBasalPlaneZ = -0.31203073f;
    internal const float FallenBasalPlaneSlope = 0.023072207f;

    internal static Vector3 ClampAboveFallenSupportPlane(Vector3 p)
    {
        float minZ = FallenBasalPlaneZ + FallenBasalPlaneSlope * p.Y + 0.002f;
        if (p.Z < minZ)
            p.Z = minZ;
        return p;
    }

    internal MeshAsset LoadStandingSnag()
    {
        const string path = "res://assets/models/pine_tree_1/pine_tree_1_snag_standing.glb";
        List<(Mesh Mesh, Transform3D ToRoot)> parts = ExtractGltfParts(path, new GltfImportOptions(PreserveCollars: true));
        if (parts.Count != 1 || parts[0].Mesh.GetSurfaceCount() != 1)
            throw new InvalidOperationException($"Expected a single standing snag surface in {path}.");

        // Supply a clean baseline StandardMaterial3D before ClampMatteAsset / ApplyGroundSeamBlend / BindSnag.
        parts[0].Mesh.SurfaceSetMaterial(0, new StandardMaterial3D
        {
            ResourceName = "StandingSnagWood",
            Roughness = 0.92f,
            Metallic = 0.0f,
            MetallicSpecular = 0.06f,
        });
        return BakeRebasedAsset(parts, preserveStemOrigin: true);
    }

    /// <summary>
    /// Keep the standing snag, except for limbs crossing its resting plane and severed fragments.
    /// Close the broken branch cuts and the open butt and top of the trunk.
    /// </summary>
    private static MeshAsset BuildFallenDeadSnag(MeshAsset standingSnag)
    {
        ArgumentNullException.ThrowIfNull(standingSnag);
        if (standingSnag.Parts == null || standingSnag.Parts.Count == 0)
            return standingSnag;

        float nativeHeightMeters = MathF.Max(0.5f, standingSnag.NativeHeightM);
        var outMesh = new ArrayMesh();
        var cuts = new SnagBranchCuts(nativeHeightMeters);
        var bottomRingPoints = new List<Vector3>(64);
        var topRingPoints = new List<Vector3>(64);
        float minY = float.PositiveInfinity;
        float maxY = float.NegativeInfinity;
        float minX = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float minZ = float.PositiveInfinity;
        float maxZ = float.NegativeInfinity;

        foreach ((Mesh partMesh, Transform3D xform) in standingSnag.Parts)
        {
            if (partMesh == null)
                continue;
            Basis normalBasis = xform.Basis.Inverse().Transposed();
            int surfaceCount = partMesh.GetSurfaceCount();
            for (int s = 0; s < surfaceCount; s++)
            {
                global::Godot.Collections.Array arrays = partMesh.SurfaceGetArrays(s);
                if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.Vertex)
                    continue;
                Vector3[] srcVerts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                if (srcVerts == null || srcVerts.Length == 0)
                    continue;

                Vector3[]? srcNormals = arrays.Count > (int)Mesh.ArrayType.Normal
                    && arrays[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.PackedVector3Array
                    ? arrays[(int)Mesh.ArrayType.Normal].AsVector3Array()
                    : null;
                Vector2[]? srcUvs = arrays.Count > (int)Mesh.ArrayType.TexUV
                    && arrays[(int)Mesh.ArrayType.TexUV].VariantType == Variant.Type.PackedVector2Array
                    ? arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array()
                    : null;
                Vector2[]? srcUv2s = arrays.Count > (int)Mesh.ArrayType.TexUV2
                    && arrays[(int)Mesh.ArrayType.TexUV2].VariantType == Variant.Type.PackedVector2Array
                    ? arrays[(int)Mesh.ArrayType.TexUV2].AsVector2Array()
                    : null;
                int[]? srcIndices = arrays.Count > (int)Mesh.ArrayType.Index
                    && arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.PackedInt32Array
                    ? arrays[(int)Mesh.ArrayType.Index].AsInt32Array()
                    : null;
                float[]? srcTangents = arrays.Count > (int)Mesh.ArrayType.Tangent
                    && arrays[(int)Mesh.ArrayType.Tangent].VariantType == Variant.Type.PackedFloat32Array
                    ? arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array()
                    : null;
                bool hasTangents = srcTangents != null && srcTangents.Length == srcVerts.Length * 4;

                var dstVerts = new Vector3[srcVerts.Length];
                var dstNormals = new Vector3[srcVerts.Length];
                float[]? dstTangents = hasTangents ? new float[srcTangents!.Length] : null;
                var isTrimmed = new bool[srcVerts.Length];

                // In the native +Y trunk, -Z faces the ground. The supporting tangent
                // touches the basal ring and the shaft splinter at y=9.689212 m.
                // Remove only faces crossing more than 1 um below it [D].
                for (int i = 0; i < srcVerts.Length; i++)
                {
                    Vector3 p = xform * srcVerts[i];
                    Vector3 n = (srcNormals != null && i < srcNormals.Length)
                        ? (normalBasis * srcNormals[i]).Normalized()
                        : Vector3.Up;

                    isTrimmed[i] = p.Z < FallenBasalPlaneZ + FallenBasalPlaneSlope * p.Y - 1e-6f;
                    dstVerts[i] = p;
                    dstNormals[i] = n;

                    if (dstTangents != null)
                    {
                        int j = i * 4;
                        Vector3 tan = xform.Basis * new Vector3(srcTangents![j], srcTangents[j + 1], srcTangents[j + 2]);
                        tan = (tan - n * n.Dot(tan)).Normalized();
                        dstTangents[j] = tan.X;
                        dstTangents[j + 1] = tan.Y;
                        dstTangents[j + 2] = tan.Z;
                        dstTangents[j + 3] = srcTangents[j + 3];
                    }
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
                if (srcIndices != null && srcIndices.Length > keptIndices.Count)
                    cuts.Collect(srcVerts, dstVerts, srcIndices, keptIndices);
                if (keptIndices.Count < 3)
                    continue;

                // Compact buffers to surviving vertices only, eliminating trimmed underside
                // vertices and preventing AABB inflation.
                var vertexRemap = new int[srcVerts.Length];
                Array.Fill(vertexRemap, -1);
                var compactOrder = new List<int>(keptIndices.Count / 2);
                var compactIndices = new int[keptIndices.Count];
                for (int i = 0; i < keptIndices.Count; i++)
                {
                    int origVert = keptIndices[i];
                    int mapped = vertexRemap[origVert];
                    if (mapped < 0)
                    {
                        mapped = compactOrder.Count;
                        vertexRemap[origVert] = mapped;
                        compactOrder.Add(origVert);
                    }
                    compactIndices[i] = mapped;
                }

                int compactCount = compactOrder.Count;
                var compactVerts = new Vector3[compactCount];
                var compactNormals = new Vector3[compactCount];
                float[]? compactTangents = dstTangents != null ? new float[compactCount * 4] : null;
                Vector2[]? compactUvs = srcUvs != null && srcUvs.Length == srcVerts.Length ? new Vector2[compactCount] : null;
                Vector2[]? compactUv2s = srcUv2s != null && srcUv2s.Length == srcVerts.Length ? new Vector2[compactCount] : null;

                for (int ci = 0; ci < compactCount; ci++)
                {
                    int orig = compactOrder[ci];
                    Vector3 p = dstVerts[orig];
                    compactVerts[ci] = p;
                    compactNormals[ci] = dstNormals[orig];

                    if (compactTangents != null && dstTangents != null)
                    {
                        int srcJ = orig * 4;
                        int dstJ = ci * 4;
                        compactTangents[dstJ + 0] = dstTangents[srcJ + 0];
                        compactTangents[dstJ + 1] = dstTangents[srcJ + 1];
                        compactTangents[dstJ + 2] = dstTangents[srcJ + 2];
                        compactTangents[dstJ + 3] = dstTangents[srcJ + 3];
                    }
                    if (compactUvs != null && srcUvs != null)
                        compactUvs[ci] = srcUvs[orig];
                    if (compactUv2s != null && srcUv2s != null)
                        compactUv2s[ci] = srcUv2s[orig];

                    if (p.Y < minY) minY = p.Y;
                    if (p.Y > maxY) maxY = p.Y;
                    if (p.X < minX) minX = p.X;
                    if (p.X > maxX) maxX = p.X;
                    if (p.Z < minZ) minZ = p.Z;
                    if (p.Z > maxZ) maxZ = p.Z;

                    if (p.Y <= 0.12f)
                        bottomRingPoints.Add(p);
                    if (p.Y >= nativeHeightMeters - 0.14f)
                        topRingPoints.Add(p);
                }

                var newArrays = new global::Godot.Collections.Array();
                newArrays.Resize((int)Mesh.ArrayType.Max);
                newArrays[(int)Mesh.ArrayType.Vertex] = compactVerts;
                newArrays[(int)Mesh.ArrayType.Normal] = compactNormals;
                if (compactTangents != null)
                    newArrays[(int)Mesh.ArrayType.Tangent] = compactTangents;
                if (compactUvs != null)
                    newArrays[(int)Mesh.ArrayType.TexUV] = compactUvs;
                if (compactUv2s != null)
                    newArrays[(int)Mesh.ArrayType.TexUV2] = compactUv2s;
                newArrays[(int)Mesh.ArrayType.Index] = compactIndices;

                int dstSurfIdx = outMesh.GetSurfaceCount();
                outMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, newArrays);
                Material? origMat = partMesh.SurfaceGetMaterial(s);
                if (origMat != null)
                    outMesh.SurfaceSetMaterial(dstSurfIdx, (Material)origMat.Duplicate());
            }
        }

        if (outMesh.GetSurfaceCount() == 0)
        {
            outMesh.Dispose();
            return standingSnag;
        }

        // Build solid snapped-heartwood end-caps closing both bottom and top hollow cylinder rings.
        var capVerts = new List<Vector3>(128);
        var capNormals = new List<Vector3>(128);
        var capTangents = new List<float>(512);
        var capUvs = new List<Vector2>(128);
        var capIndices = new List<int>(256);

        float bottomMeanRadiusMeters = AppendSnagEndCap(
            bottomRingPoints,
            isBottom: true,
            defaultY: MathF.Min(0.02f, minY + 0.015f),
            defaultRadiusMeters: 0.28f,
            nativeHeightMeters,
            capVerts,
            capNormals,
            capTangents,
            capUvs,
            capIndices);
        AppendSnagEndCap(
            topRingPoints,
            isBottom: false,
            defaultY: MathF.Max(nativeHeightMeters - 0.04f, maxY - 0.015f),
            defaultRadiusMeters: 0.14f,
            nativeHeightMeters,
            capVerts,
            capNormals,
            capTangents,
            capUvs,
            capIndices);

        if (capIndices.Count >= 3)
        {
            var capArrays = new global::Godot.Collections.Array();
            capArrays.Resize((int)Mesh.ArrayType.Max);
            capArrays[(int)Mesh.ArrayType.Vertex] = capVerts.ToArray();
            capArrays[(int)Mesh.ArrayType.Normal] = capNormals.ToArray();
            capArrays[(int)Mesh.ArrayType.Tangent] = capTangents.ToArray();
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

        cuts.AppendTo(outMesh);
        float sizeX = MathF.Max(0.10f, maxX - minX);
        float sizeY = MathF.Max(0.25f, maxY - minY);
        float sizeZ = MathF.Max(0.10f, maxZ - minZ);
        return new MeshAsset
        {
            Parts = new List<(Mesh, Transform3D)> { (outMesh, Transform3D.Identity) },
            NativeHeightM = sizeY,
            NativeSpanM = MathF.Max(sizeX, sizeZ),
            NativeMaxHorizRadiusM = 0.5f * MathF.Sqrt(sizeX * sizeX + sizeZ * sizeZ),
            NativeTrunkBaseRadiusM = Math.Clamp(bottomMeanRadiusMeters, 0.16f, 0.42f),
            NativeSizeM = new Vector3(sizeX, sizeY, sizeZ),
            RootPlungeM = 0f,
        };
    }

    private static float AppendSnagEndCap(
        List<Vector3> ringPoints,
        bool isBottom,
        float defaultY,
        float defaultRadiusMeters,
        float nativeHeightMeters,
        List<Vector3> verts,
        List<Vector3> normals,
        List<float> tangents,
        List<Vector2> uvs,
        List<int> indices)
    {
        const int Sectors = 24;
        float centerX = 0f;
        float centerZ = 0f;
        float capY = defaultY;
        float[] sectorRadii = new float[Sectors];
        float sumRadius = 0f;
        int radiusSamples = 0;

        if (ringPoints.Count >= 6)
        {
            float sumX = 0f;
            float sumY = 0f;
            float sumZ = 0f;
            for (int i = 0; i < ringPoints.Count; i++)
            {
                sumX += ringPoints[i].X;
                sumY += ringPoints[i].Y;
                sumZ += ringPoints[i].Z;
            }
            centerX = sumX / ringPoints.Count;
            capY = isBottom ? (sumY / ringPoints.Count) + 0.015f : (sumY / ringPoints.Count) - 0.015f;
            centerZ = sumZ / ringPoints.Count;

            for (int i = 0; i < ringPoints.Count; i++)
            {
                float dx = ringPoints[i].X - centerX;
                float dz = ringPoints[i].Z - centerZ;
                float radius = MathF.Sqrt(dx * dx + dz * dz);
                if (radius < 0.03f)
                    continue;
                float angle = MathF.Atan2(dz, dx);
                if (angle < 0f)
                    angle += MathF.Tau;
                int bin = Math.Clamp((int)(angle / MathF.Tau * Sectors), 0, Sectors - 1);
                if (radius > sectorRadii[bin])
                    sectorRadii[bin] = radius;
                sumRadius += radius;
                radiusSamples++;
            }
        }

        float meanRadiusMeters = radiusSamples > 0 ? (sumRadius / radiusSamples) : defaultRadiusMeters;
        for (int s = 0; s < Sectors; s++)
        {
            if (sectorRadii[s] < 0.04f)
            {
                float prev = sectorRadii[(s + Sectors - 1) % Sectors];
                float next = sectorRadii[(s + 1) % Sectors];
                sectorRadii[s] = (prev > 0.04f && next > 0.04f) ? 0.5f * (prev + next) : meanRadiusMeters;
            }
            // Tuck 4% inside the outer bark shell so the heartwood disk sits cleanly inside the cylinder lip.
            sectorRadii[s] *= 0.96f;
        }

        // Build jagged splintered heartwood fracture shards protruding asymmetrically 0.06-0.24 m along trunk Y
        // strictly inside [0.002 m, nativeHeightMeters - 0.002 m] and clamped above the support plane.
        float maxYBound = MathF.Max(0.25f, nativeHeightMeters - 0.002f);
        float baseRimY = isBottom
            ? Math.Clamp(capY, 0.002f, maxYBound - 0.25f)
            : Math.Clamp(capY - 0.14f, 0.002f, maxYBound - 0.25f);

        Vector3 ClampEndCapPos(Vector3 p)
        {
            p.Y = Math.Clamp(p.Y, 0.002f, maxYBound);
            return ClampAboveFallenSupportPlane(p);
        }

        var localVerts = new List<Vector3>(Sectors * 3 + 1);
        var localUvs = new List<Vector2>(Sectors * 3 + 1);
        var localTris = new List<(int A, int B, int C)>(Sectors * 4);

        float HashAngleUnit(int index, int salt)
        {
            uint h = (uint)(index * 374761393 + salt * 668265263) ^ (isBottom ? 0x9E3779B9u : 0x7F4A7C15u);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFFu) / 65535.0f;
        }

        float PeriodicAngleNoise(float angle, int freq, int salt)
        {
            float t = (angle / MathF.Tau) * freq;
            t -= MathF.Floor(t / freq) * freq;
            int i0 = (int)MathF.Floor(t) % freq;
            int i1 = (i0 + 1) % freq;
            float f = t - MathF.Floor(t);
            f = f * f * (3.0f - 2.0f * f);
            return Mathf.Lerp(HashAngleUnit(i0, salt), HashAngleUnit(i1, salt), f);
        }

        // Inner pith center: deeply recessed/splintered heartwood core.
        float centerShard = 0.06f + 0.09f * HashAngleUnit(0, 19);
        localVerts.Add(ClampEndCapPos(new Vector3(centerX, baseRimY + centerShard, centerZ)));
        localUvs.Add(new Vector2(0.5f, 0.5f));

        const int midRingStart = 1;
        for (int s = 0; s < Sectors; s++)
        {
            float angle = (s / (float)Sectors) * MathF.Tau;
            float radJitter = PeriodicAngleNoise(angle, 5, 11) * 0.65f + PeriodicAngleNoise(angle, 11, 23) * 0.35f;
            float r = sectorRadii[s] * (0.38f + 0.24f * radJitter);
            float asymBias = 0.5f + 0.5f * MathF.Sin(angle + (isBottom ? 0.6f : 2.3f));
            float breakJitter = HashAngleUnit(s, 31) * 0.65f + PeriodicAngleNoise(angle, 9, 37) * 0.35f;
            float shardOffset = 0.06f + 0.18f * (0.42f * asymBias + 0.58f * breakJitter);
            float px = centerX + MathF.Cos(angle) * r;
            float pz = centerZ + MathF.Sin(angle) * r;
            localVerts.Add(ClampEndCapPos(new Vector3(px, baseRimY + shardOffset, pz)));
            localUvs.Add(new Vector2(0.5f + 0.24f * MathF.Cos(angle), 0.5f + 0.24f * MathF.Sin(angle)));
        }

        const int outerRingStart = 1 + Sectors;
        for (int s = 0; s < Sectors; s++)
        {
            float angle = (s / (float)Sectors) * MathF.Tau;
            float r = sectorRadii[s];
            float rimBreak = HashAngleUnit(s, 47) * 0.60f + PeriodicAngleNoise(angle, 13, 53) * 0.40f;
            float rimSaw = 0.015f + 0.045f * rimBreak;
            float px = centerX + MathF.Cos(angle) * r;
            float pz = centerZ + MathF.Sin(angle) * r;
            localVerts.Add(ClampEndCapPos(new Vector3(px, baseRimY + rimSaw, pz)));
            localUvs.Add(new Vector2(0.5f + 0.47f * MathF.Cos(angle), 0.5f + 0.47f * MathF.Sin(angle)));
        }

        const int shardTipStart = 1 + Sectors * 2;
        for (int s = 0; s < Sectors; s++)
        {
            float angle = ((s + 0.5f) / Sectors) * MathF.Tau;
            float tipRadJitter = PeriodicAngleNoise(angle, 6, 61) * 0.55f + HashAngleUnit(s, 67) * 0.45f;
            float r = sectorRadii[s] * (0.50f + 0.30f * tipRadJitter);
            float hinge = 0.5f + 0.5f * MathF.Cos(angle - (isBottom ? 0.9f : 3.4f));
            float tooth = HashAngleUnit(s, 79);
            float shardH = 0.06f + 0.18f * (0.38f * hinge + 0.62f * tooth);
            float px = centerX + MathF.Cos(angle) * r;
            float pz = centerZ + MathF.Sin(angle) * r;
            localVerts.Add(ClampEndCapPos(new Vector3(px, baseRimY + shardH, pz)));
            localUvs.Add(new Vector2(0.5f + 0.34f * MathF.Cos(angle), 0.5f + 0.34f * MathF.Sin(angle)));
        }

        // Godot front-face winding is clockwise viewed from outside.
        for (int s = 0; s < Sectors; s++)
        {
            int nextS = (s + 1) % Sectors;
            int midA = midRingStart + s;
            int midB = midRingStart + nextS;
            int rimA = outerRingStart + s;
            int rimB = outerRingStart + nextS;
            int tip = shardTipStart + s;
            if (isBottom)
            {
                localTris.Add((0, midB, midA));
                localTris.Add((midA, tip, rimA));
                localTris.Add((midA, midB, tip));
                localTris.Add((midB, rimB, tip));
                localTris.Add((rimA, tip, rimB));
            }
            else
            {
                localTris.Add((0, midA, midB));
                localTris.Add((midA, rimA, tip));
                localTris.Add((midA, tip, midB));
                localTris.Add((midB, tip, rimB));
                localTris.Add((rimA, rimB, tip));
            }
        }

        // Emit unshared faceted shard triangles with true per-face normals and orthonormal tangents.
        Vector3 fallbackAxis = Vector3.Right;
        float tangentSign = isBottom ? 1.0f : -1.0f;
        for (int t = 0; t < localTris.Count; t++)
        {
            (int a, int b, int c) = localTris[t];
            Vector3 cross = (localVerts[b] - localVerts[a]).Cross(localVerts[c] - localVerts[a]);
            Vector3 faceNorm = cross.LengthSquared() > 1e-10f ? -cross.Normalized() : (isBottom ? Vector3.Down : Vector3.Up);
            Vector3 tan = fallbackAxis - faceNorm * faceNorm.Dot(fallbackAxis);
            if (tan.LengthSquared() < 1e-6f)
                tan = Vector3.Forward - faceNorm * faceNorm.Dot(Vector3.Forward);
            tan = tan.Normalized();

            int triBase = verts.Count;
            int[] cornerIdx = { a, b, c };
            for (int k = 0; k < 3; k++)
            {
                int vi = cornerIdx[k];
                verts.Add(localVerts[vi]);
                normals.Add(faceNorm);
                tangents.Add(tan.X);
                tangents.Add(tan.Y);
                tangents.Add(tan.Z);
                tangents.Add(tangentSign);
                uvs.Add(localUvs[vi]);
                indices.Add(triBase + k);
            }
        }

        return meanRadiusMeters;
    }

    private static void BuildSnagEndCapTextures(out ImageTexture albedoTex, out ImageTexture normalTex)
    {
        // 512x512 organic weathered wind-snapped conifer heartwood (BPTC-valid) [D].
        const int Size = 512;
        byte[] albedoBytes = new byte[Size * Size * 4];
        float[] heightField = new float[Size * Size];

        static float Hash2(int ix, int iy, uint salt)
        {
            uint h = (uint)(ix * 374761393 + iy * 668265263) ^ salt;
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFFu) / 65535.0f;
        }

        static float ValueNoise2(float x, float y, uint salt)
        {
            int ix = (int)MathF.Floor(x);
            int iy = (int)MathF.Floor(y);
            float fx = x - ix;
            float fy = y - iy;
            fx = fx * fx * (3.0f - 2.0f * fx);
            fy = fy * fy * (3.0f - 2.0f * fy);
            float a = Hash2(ix, iy, salt);
            float b = Hash2(ix + 1, iy, salt);
            float c = Hash2(ix, iy + 1, salt);
            float d = Hash2(ix + 1, iy + 1, salt);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }

        static float Fbm3(float x, float y, uint salt)
        {
            float v = 0.50f * ValueNoise2(x, y, salt);
            v += 0.30f * ValueNoise2(x * 2.07f + 7.3f, y * 2.03f + 3.1f, salt + 17u);
            v += 0.20f * ValueNoise2(x * 4.19f + 2.9f, y * 4.13f + 11.7f, salt + 43u);
            return v;
        }

        static float LinearToSrgb(float c)
        {
            c = Math.Clamp(c, 0.0f, 1.0f);
            return c <= 0.0031308f ? 12.92f * c : 1.055f * MathF.Pow(c, 1.0f / 2.4f) - 0.055f;
        }

        // Eccentric compression-wood pith keeps growth rings asymmetric rather than a centered bullseye.
        const float PithX = 0.065f;
        const float PithY = -0.045f;

        for (int y = 0; y < Size; y++)
        {
            float vy = (y + 0.5f) / Size * 2.0f - 1.0f;
            for (int x = 0; x < Size; x++)
            {
                float vx = (x + 0.5f) / Size * 2.0f - 1.0f;
                float outerR = MathF.Sqrt(vx * vx + vy * vy);
                float dxP = vx - PithX;
                float dyP = vy - PithY;
                float pithR = MathF.Sqrt(dxP * dxP + dyP * dyP);

                // Multi-octave domain warp perturbs both ring radius and fracture fiber tearing.
                float warpX = (Fbm3(vx * 2.8f + 1.3f, vy * 2.8f + 4.7f, 101u) - 0.5f) * 0.14f;
                float warpY = (Fbm3(vx * 2.8f + 9.2f, vy * 2.8f - 2.4f, 211u) - 0.5f) * 0.14f;
                float wx = dxP + warpX;
                float wy = dyP + warpY;
                float warpedR = MathF.Sqrt(wx * wx + wy * wy);
                float ringAngle = MathF.Atan2(wy, wx);

                // Variable-width annual rings (wet/dry climate spacing fluctuation, subtle low-contrast weathered relief).
                float widthWarp = 0.72f + 0.55f * Fbm3(warpedR * 3.8f + 0.5f, MathF.Cos(ringAngle) * 1.1f + 3.0f, 307u);
                float ringPhase = warpedR * (18.5f + 4.5f * widthWarp) + 0.85f * Fbm3(vx * 5.2f, vy * 5.2f, 389u);
                float ringFract = ringPhase - MathF.Floor(ringPhase);
                float latewood = GodotMath.SmoothStep01(0.62f, 0.88f, ringFract)
                    * (1.0f - GodotMath.SmoothStep01(0.88f, 1.0f, ringFract));

                // Splintered fiber grain aligned obliquely across the fracture face (zero star-spoke wheel).
                float fiberFine = ValueNoise2(vx * 36.0f + wy * 6.0f, vy * 14.0f - wx * 4.0f, 443u);
                float fiberMicro = Hash2(x, y, 509u);
                float rayFleck = Fbm3(wx * 18.0f + 5.1f, wy * 18.0f - 3.7f, 601u);

                // Irregular eccentric heartwood rot pocket (never a centered flat circle).
                float rotNoise = Fbm3(vx * 4.1f + 2.7f, vy * 4.1f - 1.9f, 653u);
                float rotMask = 1.0f - GodotMath.SmoothStep01(0.05f, 0.30f, pithR + (rotNoise - 0.48f) * 0.28f);
                float rotDepth = rotMask * (0.45f + 0.55f * rotNoise);

                // Short, discontinuous, crooked drying/fracture checks distributed organically without pith spokes.
                float c1Coord = wx * MathF.Cos(ringAngle * 0.5f + 0.8f) + wy * MathF.Sin(ringAngle * 0.5f + 0.8f);
                float c1Noise = Fbm3(c1Coord * 9.5f + 3.4f, ringAngle * 2.2f + warpedR * 5.0f, 709u);
                float c1Gate = GodotMath.SmoothStep01(0.18f, 0.34f, pithR)
                    * (1.0f - GodotMath.SmoothStep01(0.76f, 0.94f, outerR))
                    * GodotMath.SmoothStep01(0.46f, 0.64f, Fbm3(vx * 3.9f - 4.2f, vy * 3.9f + 6.1f, 757u));
                float checkLineA = (1.0f - GodotMath.SmoothStep01(0.015f, 0.048f, MathF.Abs(c1Noise - 0.50f))) * c1Gate;

                float tangNoise = Fbm3(warpedR * 12.5f + 1.9f, MathF.Sin(ringAngle) * 3.0f + MathF.Cos(ringAngle) * 2.4f, 821u);
                float tangGate = GodotMath.SmoothStep01(0.28f, 0.48f, pithR)
                    * (1.0f - GodotMath.SmoothStep01(0.84f, 0.96f, outerR))
                    * GodotMath.SmoothStep01(0.50f, 0.68f, Fbm3(vx * 4.8f + 11.3f, vy * 4.8f - 8.2f, 881u));
                float checkLineB = (1.0f - GodotMath.SmoothStep01(0.014f, 0.045f, MathF.Abs(tangNoise - 0.52f))) * tangGate;
                float checkMask = MathF.Max(checkLineA, checkLineB * 0.85f);

                // Linear weathered conifer heartwood/sapwood palette (0.18-0.28 linear [D]), encoded via IEC 61966-2-1 sRGB.
                float sapwoodMask = GodotMath.SmoothStep01(0.56f, 0.84f, outerR + (rotNoise - 0.5f) * 0.14f);
                float barkRim = GodotMath.SmoothStep01(0.86f, 0.96f, outerR + (fiberFine - 0.5f) * 0.05f);

                float linR = Mathf.Lerp(0.265f, 0.155f, latewood);
                float linG = Mathf.Lerp(0.214f, 0.124f, latewood);
                float linB = Mathf.Lerp(0.160f, 0.092f, latewood);

                // Outer sapwood oxidizes cooler pale silver-taupe.
                linR = Mathf.Lerp(linR, Mathf.Lerp(0.220f, 0.150f, latewood), sapwoodMask * 0.72f);
                linG = Mathf.Lerp(linG, Mathf.Lerp(0.205f, 0.140f, latewood), sapwoodMask * 0.72f);
                linB = Mathf.Lerp(linB, Mathf.Lerp(0.184f, 0.126f, latewood), sapwoodMask * 0.72f);

                // Organic mottling, decay pocket, and outer cambium/bark collar.
                float mottling = 0.84f + 0.18f * fiberFine + 0.10f * rayFleck + 0.06f * (fiberMicro - 0.5f);
                linR *= mottling;
                linG *= mottling;
                linB *= mottling;

                linR = Mathf.Lerp(linR, 0.088f, rotDepth * 0.65f);
                linG = Mathf.Lerp(linG, 0.068f, rotDepth * 0.65f);
                linB = Mathf.Lerp(linB, 0.050f, rotDepth * 0.65f);

                linR = Mathf.Lerp(linR, 0.075f, barkRim * 0.80f);
                linG = Mathf.Lerp(linG, 0.061f, barkRim * 0.80f);
                linB = Mathf.Lerp(linB, 0.049f, barkRim * 0.80f);

                linR = Mathf.Lerp(linR, 0.040f, checkMask * 0.82f);
                linG = Mathf.Lerp(linG, 0.032f, checkMask * 0.82f);
                linB = Mathf.Lerp(linB, 0.025f, checkMask * 0.82f);

                int idx = (y * Size + x) * 4;
                albedoBytes[idx + 0] = GodotMath.UnitFloatToByte(LinearToSrgb(linR));
                albedoBytes[idx + 1] = GodotMath.UnitFloatToByte(LinearToSrgb(linG));
                albedoBytes[idx + 2] = GodotMath.UnitFloatToByte(LinearToSrgb(linB));
                albedoBytes[idx + 3] = 255;

                heightField[y * Size + x] = (1.0f - latewood * 0.18f)
                    * (1.0f - rotDepth * 0.35f)
                    * (1.0f - checkMask * 0.78f)
                    + fiberFine * 0.14f
                    + fiberMicro * 0.06f;
            }
        }

        byte[] normalBytes = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
        {
            int y0 = Math.Max(0, y - 1);
            int y1 = Math.Min(Size - 1, y + 1);
            for (int x = 0; x < Size; x++)
            {
                int x0 = Math.Max(0, x - 1);
                int x1 = Math.Min(Size - 1, x + 1);
                float dx = (heightField[y * Size + x1] - heightField[y * Size + x0]) * 6.4f;
                float dy = (heightField[y1 * Size + x] - heightField[y0 * Size + x]) * 6.4f;
                Vector3 normal = new Vector3(-dx, -dy, 1.0f).Normalized();
                int idx = (y * Size + x) * 4;
                normalBytes[idx + 0] = GodotMath.UnitFloatToByte(normal.X * 0.5f + 0.5f);
                normalBytes[idx + 1] = GodotMath.UnitFloatToByte(normal.Y * 0.5f + 0.5f);
                normalBytes[idx + 2] = GodotMath.UnitFloatToByte(normal.Z * 0.5f + 0.5f);
                normalBytes[idx + 3] = 255;
            }
        }

        using Image albedoImg = Image.CreateFromData(Size, Size, false, Image.Format.Rgba8, albedoBytes);
        albedoImg.GenerateMipmaps();
        albedoTex = ImageTexture.CreateFromImage(albedoImg);

        using Image normalImg = Image.CreateFromData(Size, Size, false, Image.Format.Rgba8, normalBytes);
        normalImg.GenerateMipmaps(renormalize: true);
        normalTex = ImageTexture.CreateFromImage(normalImg);
    }
}
