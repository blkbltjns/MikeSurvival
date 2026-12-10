using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Renders live deterministic 3D forked cloud-to-ground lightning bolts driven by
/// <see cref="EcoLightningStrikeEvent"/> records from the Model, with Berger/Rakov
/// multi-stroke return-stroke flicker and sky/ambient flash illumination decay.
/// </summary>
public sealed partial class LightningVisuals3D : Node3D
{
    private sealed class ActiveBolt
    {
        public MeshInstance3D MeshInst = null!;
        public StandardMaterial3D Material = null!;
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

        float cloudSpanM = 460.0f + (float)(NextUnit(ref seed) * 180.0);
        float peakKa = (float)ev.PeakCurrentKiloAmps.ToDisplayDouble();
        float intensity = Math.Clamp((float)ev.FlashIntensityFrac.ToDisplayDouble(), 0.35f, 1.0f);
        float coreRadiusM = Math.Clamp(0.24f + 0.0045f * peakKa, 0.24f, 0.72f);

        ArrayMesh boltMesh = BuildForkedBoltMesh(cloudSpanM, coreRadiusM, ref seed);
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            NoDepthTest = false,
            AlbedoColor = new Color(0.90f, 0.95f, 1.0f, 1.0f),
            EmissionEnabled = true,
            Emission = new Color(0.82f, 0.91f, 1.0f),
            EmissionEnergyMultiplier = 5.5f * intensity,
        };

        var mi = new MeshInstance3D
        {
            Name = $"LightningBolt_{ev.StrikeId:x}",
            Mesh = boltMesh,
            MaterialOverride = mat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3((float)(wx - originX), strikeTopY, (float)(wz - originZ)),
        };
        AddChild(mi);

        var flashLight = new OmniLight3D
        {
            LightColor = new Color(0.76f, 0.88f, 1.0f),
            LightEnergy = 18.0f * intensity,
            OmniRange = 220.0f,
            OmniAttenuation = 1.6f,
            ShadowEnabled = false,
            Position = new Vector3((float)(wx - originX), strikeTopY + 12.0f, (float)(wz - originZ)),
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
            Material = mat,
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
                b.FlashLight.Position = new Vector3(lx, b.BaseY + 12.0f, lz);
            }

            if (b.HoldSec > 0f)
            {
                b.HoldSec = MathF.Max(0f, b.HoldSec - dt);
                b.Material.AlbedoColor = new Color(0.92f, 0.96f, 1.0f, 1.0f);
                b.Material.EmissionEnergyMultiplier = 6.0f * b.PeakIntensity;
                b.FlashLight.LightEnergy = 18.0f * b.PeakIntensity;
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
            b.Material.AlbedoColor = new Color(0.90f, 0.95f, 1.0f, alpha);
            b.Material.EmissionEnergyMultiplier = (1.2f + 5.2f * flicker) * b.PeakIntensity;
            b.FlashLight.LightEnergy = 18.0f * b.PeakIntensity * flicker;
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
        // Primary return stroke peak (0..0.32), rapid dark inter-stroke dip, then 1-3 re-brightening strokes.
        float env = MathF.Exp(-u * 3.8f);
        if (u < 0.24f)
            return Math.Clamp(1.0f - u * 0.8f, 0.65f, 1.0f);

        float strokeFreq = subStrokes * MathF.PI * 1.85f;
        float pulse = 0.5f + 0.5f * MathF.Cos((u - 0.24f) * strokeFreq + seed * 1.4f);
        float sharpPulse = pulse * pulse;
        return Math.Clamp(env * (0.20f + 0.95f * sharpPulse), 0f, 1f);
    }

    private static ArrayMesh BuildForkedBoltMesh(float cloudSpanM, float coreRadiusM, ref ulong seed)
    {
        var verts = new List<Vector3>(1024);
        var uvs = new List<Vector2>(1024);
        var indices = new List<int>(2048);

        // Main jagged stepped-leader channel from cloud base down to strike point (0, 0, 0).
        int mainSegs = 22;
        var mainPts = new Vector3[mainSegs + 1];
        float topOffX = (float)((NextUnit(ref seed) - 0.5) * 95.0);
        float topOffZ = (float)((NextUnit(ref seed) - 0.5) * 95.0);
        for (int i = 0; i <= mainSegs; i++)
        {
            float t = (float)i / mainSegs; // 0 = ground strike point, 1 = cloud base
            float midEnv = MathF.Sin(t * MathF.PI);
            float jx = (float)((NextUnit(ref seed) - 0.5) * 28.0) * midEnv;
            float jz = (float)((NextUnit(ref seed) - 0.5) * 28.0) * midEnv;
            mainPts[i] = new Vector3(topOffX * t + jx, cloudSpanM * t, topOffZ * t + jz);
        }
        mainPts[0] = Vector3.Zero;

        AppendRibbonPolyline(mainPts, coreRadiusM, coreRadiusM * 1.55f, verts, uvs, indices);

        // Add 3-4 realistic downward-forking secondary leader branches.
        int branchCount = 3 + (int)(NextHash(ref seed) % 2UL);
        for (int b = 0; b < branchCount; b++)
        {
            int anchorIdx = 5 + (int)(NextHash(ref seed) % (ulong)(mainSegs - 8));
            Vector3 start = mainPts[anchorIdx];
            float ang = (float)(NextUnit(ref seed) * Math.PI * 2.0);
            float horizSpan = 30.0f + (float)(NextUnit(ref seed) * 55.0);
            float dropY = MathF.Min(start.Y * 0.72f, 75.0f + (float)(NextUnit(ref seed) * 140.0));
            int bSegs = 7;
            var bPts = new Vector3[bSegs + 1];
            bPts[0] = start;
            for (int k = 1; k <= bSegs; k++)
            {
                float bt = (float)k / bSegs;
                float bx = MathF.Cos(ang) * horizSpan * bt + (float)((NextUnit(ref seed) - 0.5) * 12.0) * bt;
                float bz = MathF.Sin(ang) * horizSpan * bt + (float)((NextUnit(ref seed) - 0.5) * 12.0) * bt;
                bPts[k] = new Vector3(start.X + bx, MathF.Max(2.0f, start.Y - dropY * bt), start.Z + bz);
            }
            AppendRibbonPolyline(bPts, coreRadiusM * 0.52f, coreRadiusM * 0.14f, verts, uvs, indices);
        }

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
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
