using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Renders live deterministic 3D forked cloud-to-ground lightning bolts driven by
/// <see cref="EcoLightningStrikeEvent"/> records from the Model, with a crisp white-blue
/// plasma core, electric-blue outer corona halo, impact spark starburst at the strike point,
/// Berger/Rakov multi-stroke return-stroke flicker, and high-contrast rim illumination.
/// </summary>
public sealed partial class LightningVisuals3D : Node3D
{
    private sealed class ActiveBolt
    {
        public MeshInstance3D MeshInst = null!;
        public StandardMaterial3D CoreMaterial = null!;
        public StandardMaterial3D GlowMaterial = null!;
        public StandardMaterial3D SparkMaterial = null!;
        public OmniLight3D FlashLight = null!;
        public double WorldX;
        public double WorldZ;
        public float BaseY;
        public float ElapsedSec;
        public float DurationSec;
        public float HoldSec;
        public float PeakIntensity;
        public float DistanceAtten;
        public int SubStrokes;
        public float StrokePhaseSeed;
    }

    private readonly List<ActiveBolt> _bolts = new List<ActiveBolt>(4);
    private double _lastOriginX = double.NaN;
    private double _lastOriginZ = double.NaN;

    /// <summary>Normalized instantaneous sky/sun/ambient flash boost in [0, 1] from active bolts.</summary>
    public float CurrentFlashBoost { get; private set; }

    public int ActiveBoltCount => _bolts.Count;

    public void SpawnBolt(
        EcoLightningStrikeEvent ev,
        double groundYMeters,
        double originX,
        double originZ,
        double playerX,
        double playerZ,
        float holdSec = 0.0f)
    {
        double wx = ev.WorldXMeters.Meters().ToDisplayDouble();
        double wz = ev.WorldZMeters.Meters().ToDisplayDouble();
        float strikeTopY = (float)groundYMeters + MathF.Max(0f, (float)ev.StrikeHeightMeters.Meters().ToDisplayDouble());
        ulong seed = ev.StrikeId != 0UL ? ev.StrikeId : 0x51F15EEDUL;

        float cloudSpanM = 420.0f + (float)(NextUnit(ref seed) * 140.0);
        float peakKa = (float)ev.PeakCurrentKiloAmps.ToDisplayDouble();
        float intensity = Math.Clamp((float)ev.FlashIntensityFrac.ToDisplayDouble(), 0.45f, 1.0f);
        float coreRadiusM = Math.Clamp(0.32f + 0.0055f * peakKa, 0.34f, 0.85f);

        // Surface 0: crisp opaque-alpha blinding white-blue plasma core (reads starkly even against bright sky).
        var coreMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Mix,
            NoDepthTest = false,
            AlbedoColor = new Color(1.0f, 0.99f, 1.0f, 1.0f),
            EmissionEnabled = true,
            Emission = new Color(0.94f, 0.97f, 1.0f),
            EmissionEnergyMultiplier = 14.0f * intensity,
        };

        // Surface 1: electric-blue outer corona glow ribbon wrapping main channel & major forks.
        var glowMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            NoDepthTest = false,
            AlbedoColor = new Color(0.42f, 0.70f, 1.0f, 0.46f),
            EmissionEnabled = true,
            Emission = new Color(0.38f, 0.66f, 1.0f),
            EmissionEnergyMultiplier = 4.8f * intensity,
        };

        // Surface 2: bright impact spark & corona starburst right at the attachment point on the tree.
        var sparkMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            NoDepthTest = false,
            AlbedoColor = new Color(1.0f, 0.96f, 0.90f, 0.95f),
            EmissionEnabled = true,
            Emission = new Color(0.94f, 0.93f, 1.0f),
            EmissionEnergyMultiplier = 12.5f * intensity,
        };

        ArrayMesh boltMesh = BuildForkedBoltMesh(cloudSpanM, coreRadiusM, coreMat, glowMat, sparkMat, ref seed);

        var mi = new MeshInstance3D
        {
            Name = $"LightningBolt_{ev.StrikeId:x}",
            Mesh = boltMesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3((float)(wx - originX), strikeTopY, (float)(wz - originZ)),
        };
        AddChild(mi);

        // Tight local high-contrast electric flash centered on the struck tree so nearby trunks get
        // dramatic blue-white rim light without washing distant mountains into flat grey fog.
        var flashLight = new OmniLight3D
        {
            LightColor = new Color(0.74f, 0.88f, 1.0f),
            LightEnergy = 26.0f * intensity,
            OmniRange = 95.0f,
            OmniAttenuation = 2.0f,
            ShadowEnabled = false,
            Position = new Vector3((float)(wx - originX), strikeTopY + 4.0f, (float)(wz - originZ)),
        };
        AddChild(flashLight);

        double dx = wx - playerX;
        double dz = wz - playerZ;
        double distM = Math.Sqrt(dx * dx + dz * dz);
        float distAtten = (float)(1.0 / (1.0 + (distM / 550.0) * (distM / 550.0)));
        int subStrokes = 2 + (int)(NextHash(ref seed) % 3UL); // 2-4 Berger/Rakov return strokes
        float duration = 0.14f + 0.025f * subStrokes;

        _bolts.Add(new ActiveBolt
        {
            MeshInst = mi,
            CoreMaterial = coreMat,
            GlowMaterial = glowMat,
            SparkMaterial = sparkMat,
            FlashLight = flashLight,
            WorldX = wx,
            WorldZ = wz,
            BaseY = strikeTopY,
            ElapsedSec = 0f,
            DurationSec = duration,
            HoldSec = MathF.Max(0f, holdSec),
            PeakIntensity = intensity,
            DistanceAtten = distAtten,
            SubStrokes = subStrokes,
            StrokePhaseSeed = (float)NextUnit(ref seed),
        });
        _lastOriginX = originX;
        _lastOriginZ = originZ;
        CurrentFlashBoost = MathF.Max(CurrentFlashBoost, Math.Clamp(intensity * distAtten, 0f, 1f));
    }

    public void UpdateBolts(double deltaSec, double originX, double originZ)
    {
        if (_bolts.Count == 0)
        {
            CurrentFlashBoost = 0f;
            return;
        }

        bool originChanged = !double.IsNaN(_lastOriginX)
            && (Math.Abs(originX - _lastOriginX) > 1e-4 || Math.Abs(originZ - _lastOriginZ) > 1e-4);
        _lastOriginX = originX;
        _lastOriginZ = originZ;

        float dt = (float)Math.Max(0.0, deltaSec);
        float maxBoost = 0f;

        for (int i = _bolts.Count - 1; i >= 0; i--)
        {
            ActiveBolt b = _bolts[i];
            if (originChanged)
            {
                float lx = (float)(b.WorldX - originX);
                float lz = (float)(b.WorldZ - originZ);
                b.MeshInst.Position = new Vector3(lx, b.BaseY, lz);
                b.FlashLight.Position = new Vector3(lx, b.BaseY + 4.0f, lz);
            }

            if (b.HoldSec > 0f)
            {
                b.HoldSec = MathF.Max(0f, b.HoldSec - dt);
                b.CoreMaterial.AlbedoColor = new Color(1.0f, 0.99f, 1.0f, 1.0f);
                b.CoreMaterial.EmissionEnergyMultiplier = 14.5f * b.PeakIntensity;
                b.GlowMaterial.AlbedoColor = new Color(0.42f, 0.70f, 1.0f, 0.48f);
                b.GlowMaterial.EmissionEnergyMultiplier = 5.0f * b.PeakIntensity;
                b.SparkMaterial.AlbedoColor = new Color(1.0f, 0.96f, 0.90f, 0.95f);
                b.SparkMaterial.EmissionEnergyMultiplier = 13.0f * b.PeakIntensity;
                b.FlashLight.LightEnergy = 26.0f * b.PeakIntensity;
                maxBoost = MathF.Max(maxBoost, Math.Clamp(b.PeakIntensity * b.DistanceAtten, 0f, 1f));
                continue;
            }

            b.ElapsedSec += dt;
            if (b.ElapsedSec >= b.DurationSec)
            {
                b.MeshInst.QueueFree();
                b.FlashLight.QueueFree();
                _bolts.RemoveAt(i);
                continue;
            }

            float u = b.ElapsedSec / b.DurationSec;
            float flicker = EvaluateReturnStrokeEnvelope(u, b.SubStrokes, b.StrokePhaseSeed);
            float alpha = Math.Clamp(flicker, 0f, 1f);
            b.CoreMaterial.AlbedoColor = new Color(1.0f, 0.99f, 1.0f, alpha);
            b.CoreMaterial.EmissionEnergyMultiplier = (2.5f + 12.0f * flicker) * b.PeakIntensity;
            b.GlowMaterial.AlbedoColor = new Color(0.42f, 0.70f, 1.0f, 0.46f * alpha);
            b.GlowMaterial.EmissionEnergyMultiplier = (1.0f + 4.2f * flicker) * b.PeakIntensity;
            b.SparkMaterial.AlbedoColor = new Color(1.0f, 0.96f, 0.90f, 0.92f * alpha);
            b.SparkMaterial.EmissionEnergyMultiplier = (1.5f + 11.5f * flicker) * b.PeakIntensity;
            b.FlashLight.LightEnergy = 26.0f * b.PeakIntensity * flicker;
            maxBoost = MathF.Max(maxBoost, Math.Clamp(b.PeakIntensity * b.DistanceAtten * flicker, 0f, 1f));
        }

        CurrentFlashBoost = maxBoost;
    }

    public void Clear()
    {
        for (int i = 0; i < _bolts.Count; i++)
        {
            _bolts[i].MeshInst.QueueFree();
            _bolts[i].FlashLight.QueueFree();
        }
        _bolts.Clear();
        CurrentFlashBoost = 0f;
    }

    private static float EvaluateReturnStrokeEnvelope(float u, int subStrokes, float seed)
    {
        // Primary return stroke peak (0..0.24), rapid dark inter-stroke dip, then 1-3 re-brightening strokes.
        float env = MathF.Exp(-u * 3.8f);
        if (u < 0.24f)
            return Math.Clamp(1.0f - u * 0.8f, 0.65f, 1.0f);

        float strokeFreq = subStrokes * MathF.PI * 1.85f;
        float pulse = 0.5f + 0.5f * MathF.Cos((u - 0.24f) * strokeFreq + seed * 1.4f);
        float sharpPulse = pulse * pulse;
        return Math.Clamp(env * (0.20f + 0.95f * sharpPulse), 0f, 1f);
    }

    private static ArrayMesh BuildForkedBoltMesh(
        float cloudSpanM,
        float coreRadiusM,
        StandardMaterial3D coreMat,
        StandardMaterial3D glowMat,
        StandardMaterial3D sparkMat,
        ref ulong seed)
    {
        var coreVerts = new List<Vector3>(2048);
        var coreUvs = new List<Vector2>(2048);
        var coreIndices = new List<int>(4096);

        var glowVerts = new List<Vector3>(2048);
        var glowUvs = new List<Vector2>(2048);
        var glowIndices = new List<int>(4096);

        var sparkVerts = new List<Vector3>(256);
        var sparkUvs = new List<Vector2>(256);
        var sparkIndices = new List<int>(512);

        // Main jagged stepped-leader channel from cloud base down to strike point (0, 0, 0).
        // Use non-uniform vertical spacing (finer near ground) so sharp kinks are unmistakably visible in ground-level shots!
        int mainSegs = 34;
        var mainPts = new Vector3[mainSegs + 1];
        float topOffX = (float)((NextUnit(ref seed) - 0.5) * 84.0);
        float topOffZ = (float)((NextUnit(ref seed) - 0.5) * 84.0);
        float curX = 0f;
        float curZ = 0f;
        mainPts[0] = Vector3.Zero;
        for (int i = 1; i <= mainSegs; i++)
        {
            float u = (float)i / mainSegs;
            // Ease-in height spacing gives ~8 detailed jagged steps inside the lower 45 m visible above the canopy.
            float hFrac = u * u * 0.72f + u * 0.28f;
            float y = cloudSpanM * hFrac;
            float stepScale = Mathf.Lerp(2.4f, 11.5f, u);
            float jx = (float)((NextUnit(ref seed) - 0.5) * 2.0) * stepScale;
            float jz = (float)((NextUnit(ref seed) - 0.5) * 2.0) * stepScale;
            curX = curX * 0.62f + jx;
            curZ = curZ * 0.62f + jz;
            mainPts[i] = new Vector3(topOffX * hFrac + curX, y, topOffZ * hFrac + curZ);
        }

        // Core & wide electric-blue corona glow along main return-stroke trunk.
        AppendRibbonPolyline(mainPts, coreRadiusM * 0.92f, coreRadiusM * 1.45f, coreVerts, coreUvs, coreIndices);
        AppendRibbonPolyline(mainPts, coreRadiusM * 2.85f, coreRadiusM * 4.40f, glowVerts, glowUvs, glowIndices);

        // 5 downward-forking secondary leader branches (2 anchored in lower 22-85 m for close-up ground visibility,
        // 3 anchored higher up in 90-280 m), plus fine tertiary sub-forks.
        int branchCount = 5;
        for (int b = 0; b < branchCount; b++)
        {
            int anchorIdx = b < 2
                ? 4 + b * 4 + (int)(NextHash(ref seed) % 3UL)
                : 12 + (int)(NextHash(ref seed) % (ulong)(mainSegs - 15));
            anchorIdx = Math.Clamp(anchorIdx, 3, mainSegs - 3);

            Vector3 start = mainPts[anchorIdx];
            float ang = (b * 1.28f) + (float)(NextUnit(ref seed) * 0.95);
            float scaleF = b < 2 ? 0.42f : 1.0f;
            float horizSpan = (18.0f + (float)(NextUnit(ref seed) * 34.0)) * scaleF;
            float dropY = MathF.Min(start.Y * 0.68f, (32.0f + (float)(NextUnit(ref seed) * 95.0)) * scaleF);
            int bSegs = 7;
            var bPts = new Vector3[bSegs + 1];
            bPts[0] = start;
            for (int k = 1; k <= bSegs; k++)
            {
                float bt = (float)k / bSegs;
                float jag = (float)((NextUnit(ref seed) - 0.5) * 9.5) * scaleF * bt;
                float jag2 = (float)((NextUnit(ref seed) - 0.5) * 9.5) * scaleF * bt;
                bPts[k] = new Vector3(
                    start.X + MathF.Cos(ang) * horizSpan * bt + jag,
                    MathF.Max(1.8f, start.Y - dropY * bt),
                    start.Z + MathF.Sin(ang) * horizSpan * bt + jag2);
            }

            AppendRibbonPolyline(bPts, coreRadiusM * 0.52f, coreRadiusM * 0.14f, coreVerts, coreUvs, coreIndices);
            AppendRibbonPolyline(bPts, coreRadiusM * 1.65f, coreRadiusM * 0.48f, glowVerts, glowUvs, glowIndices);

            // Tertiary sub-fork off mid-branch for crisp dendritic lightning structure.
            if (b < 3)
            {
                Vector3 subStart = bPts[3];
                float subAng = ang + (b % 2 == 0 ? 0.65f : -0.65f);
                var subPts = new Vector3[4];
                subPts[0] = subStart;
                for (int k = 1; k <= 3; k++)
                {
                    float st = k / 3.0f;
                    subPts[k] = new Vector3(
                        subStart.X + MathF.Cos(subAng) * (horizSpan * 0.45f) * st + (float)((NextUnit(ref seed) - 0.5) * 3.5),
                        MathF.Max(1.5f, subStart.Y - dropY * 0.38f * st),
                        subStart.Z + MathF.Sin(subAng) * (horizSpan * 0.45f) * st + (float)((NextUnit(ref seed) - 0.5) * 3.5));
                }
                AppendRibbonPolyline(subPts, coreRadiusM * 0.28f, coreRadiusM * 0.08f, coreVerts, coreUvs, coreIndices);
                AppendRibbonPolyline(subPts, coreRadiusM * 0.90f, coreRadiusM * 0.25f, glowVerts, glowUvs, glowIndices);
            }
        }

        // Bright impact spark & corona starburst right at (0, 0, 0) where the bolt strikes the tree.
        AppendImpactBurst(coreRadiusM, sparkVerts, sparkUvs, sparkIndices, ref seed);

        var mesh = new ArrayMesh();
        AddSurface(mesh, coreVerts, coreUvs, coreIndices, coreMat);
        AddSurface(mesh, glowVerts, glowUvs, glowIndices, glowMat);
        AddSurface(mesh, sparkVerts, sparkUvs, sparkIndices, sparkMat);
        return mesh;
    }

    private static void AppendImpactBurst(
        float coreRadiusM,
        List<Vector3> verts,
        List<Vector2> uvs,
        List<int> indices,
        ref ulong seed)
    {
        // Compact bright core starburst planes (3 crossed quads centered at strike attachment point).
        float flareR = Math.Clamp(coreRadiusM * 4.5f, 1.8f, 3.6f);
        Vector3 center = new Vector3(0f, 0.3f, 0f);
        AppendQuad(center - Vector3.Up * flareR, center + Vector3.Up * flareR, Vector3.Right, flareR, flareR, verts, uvs, indices);
        AppendQuad(center - Vector3.Up * flareR, center + Vector3.Up * flareR, Vector3.Forward, flareR, flareR, verts, uvs, indices);
        AppendQuad(center - Vector3.Right * flareR, center + Vector3.Right * flareR, Vector3.Forward, flareR, flareR, verts, uvs, indices);

        // 8 radial electric arc / splinter spark streaks exploding outward from the strike point.
        for (int s = 0; s < 8; s++)
        {
            float az = (s / 8.0f) * MathF.Tau + (float)(NextUnit(ref seed) * 0.45);
            float elev = -0.35f + (float)(NextUnit(ref seed) * 1.15);
            float len = 2.6f + (float)(NextUnit(ref seed) * 3.8);
            Vector3 d = new Vector3(MathF.Cos(az) * MathF.Cos(elev), MathF.Sin(elev), MathF.Sin(az) * MathF.Cos(elev)).Normalized();
            Vector3 mid = center + d * (len * 0.52f) + new Vector3(
                (float)((NextUnit(ref seed) - 0.5) * 0.8),
                (float)((NextUnit(ref seed) - 0.5) * 0.8),
                (float)((NextUnit(ref seed) - 0.5) * 0.8));
            Vector3 end = center + d * len;
            AppendRibbonPolyline(new[] { center, mid, end }, coreRadiusM * 0.36f, coreRadiusM * 0.05f, verts, uvs, indices);
        }
    }

    private static void AddSurface(
        ArrayMesh mesh,
        List<Vector3> verts,
        List<Vector2> uvs,
        List<int> indices,
        Material mat)
    {
        if (indices.Count < 3)
            return;
        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        int surfIdx = mesh.GetSurfaceCount();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(surfIdx, mat);
    }

    private static void AppendRibbonPolyline(
        Vector3[] pts,
        float startRadiusM,
        float endRadiusM,
        List<Vector3> verts,
        List<Vector2> uvs,
        List<int> indices)
    {
        // Build two crossed 90-degree vertical ribbon strips along each segment so the bolt
        // stays crisp and solid from every viewing azimuth.
        for (int s = 0; s < pts.Length - 1; s++)
        {
            Vector3 a = pts[s];
            Vector3 b = pts[s + 1];
            Vector3 seg = b - a;
            if (seg.LengthSquared() < 1e-4f)
                continue;
            Vector3 dir = seg.Normalized();
            Vector3 refAxis = MathF.Abs(dir.Y) < 0.92f ? Vector3.Up : Vector3.Right;
            Vector3 sideA = dir.Cross(refAxis).Normalized();
            Vector3 sideB = dir.Cross(sideA).Normalized();

            float t0 = (float)s / (pts.Length - 1);
            float t1 = (float)(s + 1) / (pts.Length - 1);
            float r0 = Mathf.Lerp(startRadiusM, endRadiusM, t0);
            float r1 = Mathf.Lerp(startRadiusM, endRadiusM, t1);

            AppendQuad(a, b, sideA, r0, r1, verts, uvs, indices);
            AppendQuad(a, b, sideB, r0, r1, verts, uvs, indices);
        }
    }

    private static void AppendQuad(
        Vector3 a,
        Vector3 b,
        Vector3 side,
        float r0,
        float r1,
        List<Vector3> verts,
        List<Vector2> uvs,
        List<int> indices)
    {
        int i0 = verts.Count;
        verts.Add(a - side * r0);
        verts.Add(a + side * r0);
        verts.Add(b - side * r1);
        verts.Add(b + side * r1);
        uvs.Add(new Vector2(0f, 0f));
        uvs.Add(new Vector2(1f, 0f));
        uvs.Add(new Vector2(0f, 1f));
        uvs.Add(new Vector2(1f, 1f));
        indices.Add(i0);
        indices.Add(i0 + 1);
        indices.Add(i0 + 2);
        indices.Add(i0 + 1);
        indices.Add(i0 + 3);
        indices.Add(i0 + 2);
    }

    private static ulong NextHash(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15UL;
        ulong z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private static double NextUnit(ref ulong state)
        => (NextHash(ref state) >> 11) * (1.0 / (1UL << 53));
}
