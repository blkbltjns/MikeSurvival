using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public sealed partial class DynamicWaterRenderer3D
{
    private void RepositionObstacleRoot(double originXMeters, double originZMeters)
    {
        _obstaclesRoot.Position = Vector3.Zero;
        for (int i = 0; i < _obstacleNodes.Count; i++)
        {
            var obs = _obstacleNodes[i];
            obs.Node.Position = new Vector3(
                (float)(obs.WorldXMeters - originXMeters),
                (float)obs.WorldYMeters,
                (float)(obs.WorldZMeters - originZMeters));
        }
    }

    private void ClearObstacleNodes(bool queueFreeNodes)
    {
        if (IsInstanceValid(_obstaclesRoot))
        {
            foreach (Node child in _obstaclesRoot.GetChildren())
            {
                if (child is MeshInstance3D mi && IsInstanceValid(mi))
                {
                    Mesh? m = mi.Mesh;
                    mi.Mesh = null;
                    mi.MaterialOverride = null;
                    if (m != null && IsInstanceValid(m))
                        m.Dispose();
                }
                if (queueFreeNodes && IsInstanceValid(child))
                    child.QueueFree();
            }
        }
        _obstacleNodes.Clear();
    }

    private void RebuildPlayerObstacleMeshes(DynamicWaterField dynamicWater, double originXMeters, double originZMeters)
    {
        ClearObstacleNodes(queueFreeNodes: true);
        _obstaclesRoot.Position = Vector3.Zero;

        IReadOnlyList<DynamicWaterLogObstacle> logs = dynamicWater.Logs;
        for (int i = 0; i < logs.Count; i++)
        {
            DynamicWaterLogObstacle log = logs[i];
            if (log.SourceTag != 0)
                continue;

            double sx = log.StartXMeters.Meters().ToDisplayDouble();
            double sz = log.StartZMeters.Meters().ToDisplayDouble();
            double ex = log.EndXMeters.Meters().ToDisplayDouble();
            double ez = log.EndZMeters.Meters().ToDisplayDouble();
            double cy = log.CenterYMeters.Meters().ToDisplayDouble();
            float r = (float)log.RadiusMeters.Meters().ToDisplayDouble();

            double midWx = (sx + ex) * 0.5;
            double midWz = (sz + ez) * 0.5;
            var diff = new Vector3((float)(ex - sx), 0f, (float)(ez - sz));
            float rawLen = diff.Length();
            Vector3 dir = rawLen > 1e-4f ? diff / rawLen : Vector3.Forward;
            float lengthMeters = MathF.Max(0.1f, rawLen);

            var cyl = new CylinderMesh
            {
                TopRadius = r,
                BottomRadius = r,
                Height = lengthMeters,
                RadialSegments = 18,
                Rings = 2,
            };

            var inst = new MeshInstance3D
            {
                Name = $"DynLog_{log.Id}",
                Mesh = cyl,
                MaterialOverride = _logMat,
            };
            _obstaclesRoot.AddChild(inst);

            Vector3 midLocal = new Vector3((float)(midWx - originXMeters), (float)cy, (float)(midWz - originZMeters));
            Vector3 right = dir.Cross(Vector3.Up);
            if (right.LengthSquared() < 1e-6f)
                right = Vector3.Right;
            right = right.Normalized();
            Vector3 forward = right.Cross(dir).Normalized();
            inst.Transform = new Transform3D(new Basis(right, dir, forward), midLocal);
            _obstacleNodes.Add((inst, midWx, cy, midWz));
        }

        IReadOnlyList<DynamicWaterBoulderObstacle> boulders = dynamicWater.Boulders;
        for (int i = 0; i < boulders.Count; i++)
        {
            DynamicWaterBoulderObstacle b = boulders[i];
            if (b.SourceTag != 0)
                continue;
            AddBoulderObstacleMesh(b, originXMeters, originZMeters);
        }
    }

    private void AddBoulderObstacleMesh(
        DynamicWaterBoulderObstacle boulder,
        double originXMeters,
        double originZMeters)
    {
        double bx = boulder.CenterXMeters.Meters().ToDisplayDouble();
        double by = boulder.BaseBedMeters.Meters().ToDisplayDouble();
        double bz = boulder.CenterZMeters.Meters().ToDisplayDouble();
        var inst = new MeshInstance3D
        {
            Name = $"DynBoulder_{boulder.Id}",
            Mesh = BuildBoulderDomeMesh(boulder),
            MaterialOverride = _boulderMat,
            Position = new Vector3(
                (float)(bx - originXMeters),
                (float)by,
                (float)(bz - originZMeters)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _obstaclesRoot.AddChild(inst);
        _obstacleNodes.Add((inst, bx, by, bz));
    }

    private static ArrayMesh BuildBoulderDomeMesh(DynamicWaterBoulderObstacle boulder)
    {
        const int rings = 10;
        const int totalRings = rings + 1; // ring 1..rings + skirt ring
        const int segs = 20;
        float rMax = (float)boulder.RadiusMeters.Meters().ToDisplayDouble();
        float hMax = (float)boulder.HeightMeters.Meters().ToDisplayDouble();

        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);

        float skirtDepth = -MathF.Max(0.08f, MathF.Min(0.45f, hMax * 0.55f));
        float crownBump = MathF.Min(0.015f, hMax * 0.08f);
        Vector3 apex = new Vector3(0f, hMax + crownBump, 0f);

        // Rings 1..totalRings (ring 0 is the single non-degenerate apex vertex above).
        var ringVerts = new Vector3[totalRings * (segs + 1)];
        for (int ir = 1; ir <= totalRings; ir++)
        {
            bool isSkirt = ir == totalRings;
            float frac = isSkirt ? 1.0f : ir / (float)rings;
            float r = isSkirt ? rMax * 1.02f : rMax * frac;
            float u = Math.Max(0f, 1.0f - frac * frac);
            float baseH = hMax * MathF.Sqrt(u);
            int row = (ir - 1) * (segs + 1);
            for (int iseg = 0; iseg <= segs; iseg++)
            {
                float ang = iseg / (float)segs * MathF.Tau;
                float facet = 1.0f
                    + (0.095f * MathF.Sin(ang * 3.0f + boulder.Id * 1.7f)
                     + 0.055f * MathF.Cos(ang * 5.0f - boulder.Id * 2.3f)) * MathF.Sin(frac * MathF.PI);
                float rAngular = r * (1.0f + 0.08f * MathF.Cos(ang * 2.0f + boulder.Id * 0.9f) * frac);
                float x = rAngular * MathF.Cos(ang);
                float z = rAngular * MathF.Sin(ang);
                float y = isSkirt ? skirtDepth : baseH * facet + (1.0f - frac) * crownBump;
                ringVerts[row + iseg] = new Vector3(x, y, z);
            }
        }

        // Godot front faces use clockwise winding when viewed from outside: (v2 - v0) x (v1 - v0) points outward.
        for (int iseg = 0; iseg < segs; iseg++)
        {
            st.AddVertex(apex);
            st.AddVertex(ringVerts[iseg]);
            st.AddVertex(ringVerts[iseg + 1]);
        }

        for (int ir = 1; ir < totalRings; ir++)
        {
            int rowA = (ir - 1) * (segs + 1);
            int rowB = ir * (segs + 1);
            for (int iseg = 0; iseg < segs; iseg++)
            {
                int i00 = rowA + iseg;
                int i10 = i00 + 1;
                int i01 = rowB + iseg;
                int i11 = i01 + 1;
                st.AddVertex(ringVerts[i00]);
                st.AddVertex(ringVerts[i01]);
                st.AddVertex(ringVerts[i10]);
                st.AddVertex(ringVerts[i10]);
                st.AddVertex(ringVerts[i01]);
                st.AddVertex(ringVerts[i11]);
            }
        }

        st.Index();
        st.GenerateNormals();
        return st.Commit();
    }

    private void RebuildDebugOverlay(double originXMeters, double originZMeters, TerrainField? terrain)
    {
        if (_debugMeshInst.Mesh is not ImmediateMesh im) return;
        im.ClearSurfaces();
        if (_blocks.Count == 0) return;

        im.SurfaceBegin(Mesh.PrimitiveType.Lines);
        foreach (BlockVisual blk in _blocks.Values)
        {
            Color col = blk.HasWater
                ? new Color(0.15f, 0.96f, 0.45f, 0.92f)
                : new Color(0.28f, 0.62f, 0.98f, 0.72f);

            float x0 = (float)(blk.OriginXMeters - originXMeters);
            float z0 = (float)(blk.OriginZMeters - originZMeters);
            float x1 = x0 + BlockSpanMeters;
            float z1 = z0 + BlockSpanMeters;

            float y0 = blk.DebugApproxYMeters - 0.1f;
            if (!blk.HasWater && terrain != null)
            {
                y0 = (float)terrain.ElevationAt(
                    Meter.Create(blk.OriginXMeters + BlockSpanMeters * 0.5),
                    Meter.Create(blk.OriginZMeters + BlockSpanMeters * 0.5)).Meters().ToDisplayDouble();
            }
            float y1 = y0 + 2.4f;

            im.SurfaceSetColor(col);
            AddWireBox(im, x0, y0, z0, x1, y1, z1);
        }
        im.SurfaceEnd();
    }

    private static void AddWireBox(ImmediateMesh im, float x0, float y0, float z0, float x1, float y1, float z1)
    {
        var p000 = new Vector3(x0, y0, z0);
        var p100 = new Vector3(x1, y0, z0);
        var p010 = new Vector3(x0, y1, z0);
        var p110 = new Vector3(x1, y1, z0);
        var p001 = new Vector3(x0, y0, z1);
        var p101 = new Vector3(x1, y0, z1);
        var p011 = new Vector3(x0, y1, z1);
        var p111 = new Vector3(x1, y1, z1);

        static void Seg(ImmediateMesh m, Vector3 a, Vector3 b) { m.SurfaceAddVertex(a); m.SurfaceAddVertex(b); }
        Seg(im, p000, p100); Seg(im, p100, p101); Seg(im, p101, p001); Seg(im, p001, p000);
        Seg(im, p010, p110); Seg(im, p110, p111); Seg(im, p111, p011); Seg(im, p011, p010);
        Seg(im, p000, p010); Seg(im, p100, p110); Seg(im, p101, p111); Seg(im, p001, p011);
    }

    private static Material BuildBarkMaterial(WildernessAssets assets)
    {
        Texture2D? barkAlbedo = null;
        Texture2D? barkNormal = null;

        if (assets.DeadTreeTrunk?.Parts.Count > 0)
        {
            Mesh? m = assets.DeadTreeTrunk.Parts[0].Mesh;
            if (m != null && m.GetSurfaceCount() > 0)
            {
                Material? src = m.SurfaceGetMaterial(0);
                if (src is ShaderMaterial sm)
                {
                    Variant albVar = sm.GetShaderParameter("u_albedo_tex");
                    if (albVar.Obj is Texture2D tAlb)
                        barkAlbedo = tAlb;
                    Variant nrmVar = sm.GetShaderParameter("u_normal_tex");
                    if (nrmVar.Obj is Texture2D tNrm && (float)sm.GetShaderParameter("u_has_normal") > 0.5f)
                        barkNormal = tNrm;
                }
                else if (src is StandardMaterial3D std)
                {
                    barkAlbedo = std.AlbedoTexture;
                    barkNormal = std.NormalTexture;
                }
            }
        }

        var mat = new StandardMaterial3D
        {
            AlbedoColor = barkAlbedo != null ? new Color(0.85f, 0.82f, 0.78f) : new Color(0.42f, 0.28f, 0.16f),
            AlbedoTexture = barkAlbedo,
            Roughness = 0.90f,
            MetallicSpecular = 0.12f,
            Uv1Scale = new Vector3(2.0f, 3.0f, 1.0f),
            SpecularMode = BaseMaterial3D.SpecularModeEnum.SchlickGgx,
        };
        if (barkNormal != null)
        {
            mat.NormalEnabled = true;
            mat.NormalTexture = barkNormal;
            mat.NormalScale = 1.2f;
        }
        return mat;
    }
}
