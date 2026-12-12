using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// High-resolution GPU-instanced 3D ballistic turbulence spray droplets and aerated boulder-boil mist puffs
/// driven by <see cref="DynamicWaterField.CollectTurbulenceEmitters"/> in floating-origin space with live
/// atmospheric sun/sky tinting.
/// </summary>
public sealed partial class TurbulenceParticles3D : MultiMeshInstance3D
{
    public const int MaxParticles = 3072;
    private const float BaseMaxEmitterRadiusMeters = 26.0f;
    private const float InfiniteMaxEmitterRadiusMeters = 48.0f;
    private const int FloatsPerInstance = 20; // 12 Transform3D + 4 Color + 4 CustomData
    private const float GravityMps2 = 9.80665f;

    private struct ParticleState
    {
        public bool Active;
        public double PosXMeters;
        public double PosYMeters;
        public double PosZMeters;
        public Vector3 VelMps;
        public float AgeSeconds;
        public float LifeSeconds;
        public float BaseScaleMeters;
        public float GroundYMeters;
        public bool IsMistPuff;
        public bool ReenteredWater;
    }

    private struct CachedLogObstacle
    {
        public double Sx;
        public double Sz;
        public double Dx;
        public double Dz;
        public double InvLenSq;
        public double RadiusPadSq;
        public double MinY;
        public double MaxY;
    }

    private readonly ParticleState[] _particles = new ParticleState[MaxParticles];
    private readonly float[] _instanceBuffer = new float[MaxParticles * FloatsPerInstance];
    private readonly List<DynamicWaterTurbulenceEmitter> _emitters = new(1024);
    private readonly List<DynamicWaterTurbulenceEmitter> _jumpEmitters = new(512);
    private readonly List<CachedLogObstacle> _nearbyLogs = new(16);
    private readonly Random _rng = new(1337);
    private ShaderMaterial _material = null!;
    private Vector3 _sunColorLinear = new(1.0f, 0.96f, 0.90f);
    private Vector3 _skyColorLinear = new(0.55f, 0.70f, 0.84f);
    private float _sunEnergy = 1.0f;
    private int _cursor;
    private float _spawnCarryCount;
    private int _frameIndex;
    private bool _emittersInitialized;
    private int _cachedObstacleRevision = -1;
    private double _lastEmitterFocusXMeters = double.NaN;
    private double _lastEmitterFocusZMeters = double.NaN;
    private double _lastOriginXMeters = double.NaN;
    private double _lastOriginZMeters = double.NaN;
    private float _waterFxLodDistanceMeters = 162.0f;

    public int ActiveParticleCount { get; private set; }
    public int LastEmitterCount => _emitters.Count;
    public float WaterFxLodDistanceMeters => _waterFxLodDistanceMeters;

    public void SetWaterFxLodDistanceMeters(float maxDistanceMeters)
    {
        _waterFxLodDistanceMeters = maxDistanceMeters;
        if (maxDistanceMeters <= 0f)
        {
            Visible = false;
            VisibilityRangeEnd = 0f;
            VisibilityRangeEndMargin = 0f;
            ClearAll();
            return;
        }

        Visible = true;
        if (float.IsPositiveInfinity(maxDistanceMeters))
        {
            VisibilityRangeEnd = 0f;
            VisibilityRangeEndMargin = 0f;
        }
        else
        {
            VisibilityRangeEnd = maxDistanceMeters;
            VisibilityRangeEndMargin = MathF.Min(12.0f, maxDistanceMeters * 0.15f);
        }
        _emittersInitialized = false;
    }

    public override void _Ready()
    {
        var quad = new QuadMesh
        {
            Size = new Vector2(1.0f, 1.0f)
        };

        var sprayShader = GD.Load<Shader>("res://Shaders/spray_particle.gdshader");
        _material = new ShaderMaterial
        {
            Shader = sprayShader
        };
        _material.SetShaderParameter("u_sun_color", _sunColorLinear);
        _material.SetShaderParameter("u_sky_color", _skyColorLinear);
        _material.SetShaderParameter("u_sun_energy", _sunEnergy);
        quad.Material = _material;

        Multimesh = new MultiMesh
        {
            Mesh = quad,
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            UseCustomData = true,
            InstanceCount = MaxParticles,
            VisibleInstanceCount = 0
        };

        CustomAabb = new Aabb(new Vector3(-128f, -64f, -128f), new Vector3(256f, 512f, 256f));
        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        SetWaterFxLodDistanceMeters(_waterFxLodDistanceMeters);
    }

    public void SetAtmosphere(Color sunColor, Color skyColor, float sunEnergy)
    {
        Color sunLin = GodotMath.ToLinearRgb(sunColor);
        Color skyLin = GodotMath.ToLinearRgb(skyColor);
        _sunColorLinear = new Vector3(sunLin.R, sunLin.G, sunLin.B);
        _skyColorLinear = new Vector3(skyLin.R, skyLin.G, skyLin.B);
        _sunEnergy = Math.Max(0f, sunEnergy);

        if (_material != null)
        {
            _material.SetShaderParameter("u_sun_color", _sunColorLinear);
            _material.SetShaderParameter("u_sky_color", _skyColorLinear);
            _material.SetShaderParameter("u_sun_energy", _sunEnergy);
        }
    }

    public void ClearAll()
    {
        Array.Clear(_particles, 0, _particles.Length);
        ActiveParticleCount = 0;
        _spawnCarryCount = 0f;
        _emittersInitialized = false;
        _cachedObstacleRevision = -1;
        _lastEmitterFocusXMeters = double.NaN;
        _lastEmitterFocusZMeters = double.NaN;
        _emitters.Clear();
        _jumpEmitters.Clear();
        _nearbyLogs.Clear();
        if (Multimesh != null)
            Multimesh.VisibleInstanceCount = 0;
    }

    /// <summary>
    /// Lock-free floating-origin rebase of active spray particles so rebases never lag a frame when DynamicWater is stepping.
    /// </summary>
    public void RebaseOrigin(
        double originXMeters,
        double originZMeters,
        double focusXMeters,
        double focusYMeters,
        double focusZMeters)
    {
        if (Multimesh == null) return;
        bool originChanged = double.IsNaN(_lastOriginXMeters)
            || Math.Abs(originXMeters - _lastOriginXMeters) > 1e-4
            || Math.Abs(originZMeters - _lastOriginZMeters) > 1e-4;
        if (!originChanged)
            return;

        _lastOriginXMeters = originXMeters;
        _lastOriginZMeters = originZMeters;

        float emitterRadiusM = float.IsPositiveInfinity(_waterFxLodDistanceMeters)
            ? InfiniteMaxEmitterRadiusMeters
            : Math.Clamp(_waterFxLodDistanceMeters, 4.0f, InfiniteMaxEmitterRadiusMeters);
        float boundR = MathF.Max(36f, emitterRadiusM + 10f);
        float localFocusX = (float)(focusXMeters - originXMeters);
        float localFocusY = (float)focusYMeters;
        float localFocusZ = (float)(focusZMeters - originZMeters);
        CustomAabb = new Aabb(
            new Vector3(localFocusX - boundR, localFocusY - 24f, localFocusZ - boundR),
            new Vector3(boundR * 2f, 64f, boundR * 2f));

        if (ActiveParticleCount <= 0)
            return;

        int visibleIdx = 0;
        for (int i = 0; i < MaxParticles && visibleIdx < ActiveParticleCount; i++)
        {
            ref readonly ParticleState p = ref _particles[i];
            if (!p.Active) continue;
            int offset = visibleIdx * FloatsPerInstance;
            _instanceBuffer[offset + 3] = (float)(p.PosXMeters - originXMeters);
            _instanceBuffer[offset + 11] = (float)(p.PosZMeters - originZMeters);
            visibleIdx++;
        }

        if (visibleIdx > 0)
        {
            if (visibleIdx < 128)
            {
                for (int j = 0; j < visibleIdx; j++)
                {
                    int o = j * FloatsPerInstance;
                    var xform = new Transform3D(
                        new Basis(
                            new Vector3(_instanceBuffer[o + 0], _instanceBuffer[o + 4], _instanceBuffer[o + 8]),
                            new Vector3(_instanceBuffer[o + 1], _instanceBuffer[o + 5], _instanceBuffer[o + 9]),
                            new Vector3(_instanceBuffer[o + 2], _instanceBuffer[o + 6], _instanceBuffer[o + 10])),
                        new Vector3(_instanceBuffer[o + 3], _instanceBuffer[o + 7], _instanceBuffer[o + 11]));
                    Multimesh.SetInstanceTransform(j, xform);
                }
            }
            else
            {
                Multimesh.Buffer = _instanceBuffer;
            }
        }
    }

    public void UpdateParticles(
        DynamicWaterField dynamicWater,
        double originXMeters,
        double originZMeters,
        double focusXMeters,
        double focusYMeters,
        double focusZMeters,
        float deltaSeconds,
        Func<double, double, double> sampleSnowSurfaceYMeters = null)
    {
        if (Multimesh == null || dynamicWater == null) return;
        if (_waterFxLodDistanceMeters <= 0f)
        {
            if (Visible)
                Visible = false;
            if (ActiveParticleCount > 0 || Multimesh.VisibleInstanceCount > 0)
                ClearAll();
            return;
        }
        float dt = Math.Clamp(deltaSeconds, 0.001f, 0.05f);
        _lastOriginXMeters = originXMeters;
        _lastOriginZMeters = originZMeters;
        float emitterRadiusM = float.IsPositiveInfinity(_waterFxLodDistanceMeters)
            ? InfiniteMaxEmitterRadiusMeters
            : Math.Clamp(_waterFxLodDistanceMeters, 4.0f, InfiniteMaxEmitterRadiusMeters);

        // Keep culling bounds centered on the active floating-origin focus.
        float boundR = MathF.Max(36f, emitterRadiusM + 10f);
        float localFocusX = (float)(focusXMeters - originXMeters);
        float localFocusY = (float)focusYMeters;
        float localFocusZ = (float)(focusZMeters - originZMeters);
        CustomAabb = new Aabb(
            new Vector3(localFocusX - boundR, localFocusY - 24f, localFocusZ - boundR),
            new Vector3(boundR * 2f, 64f, boundR * 2f));

        IReadOnlyList<DynamicWaterLogObstacle> logs = dynamicWater.Logs;
        bool focusJumped = double.IsNaN(_lastEmitterFocusXMeters)
            || Math.Abs(focusXMeters - _lastEmitterFocusXMeters) > 12.0
            || Math.Abs(focusZMeters - _lastEmitterFocusZMeters) > 12.0;
        int obsRev = dynamicWater.ObstacleRevision;

        if ((_frameIndex & 3) == 0 || !_emittersInitialized || focusJumped || obsRev != _cachedObstacleRevision)
        {
            dynamicWater.CollectTurbulenceEmitters(
                _emitters,
                Meter.Create(focusXMeters),
                Meter.Create(focusZMeters),
                Meter.Create(emitterRadiusM),
                maxCount: 1024,
                minIntensityFrac: 0.56f);
            _emittersInitialized = true;
            _lastEmitterFocusXMeters = focusXMeters;
            _lastEmitterFocusZMeters = focusZMeters;

            RefreshNearbyLogsCache(logs, focusXMeters, focusZMeters, emitterRadiusM + 4.0);
            _cachedObstacleRevision = obsRev;

            _jumpEmitters.Clear();
            bool hasLogs = _nearbyLogs.Count > 0;
            for (int i = 0; i < _emitters.Count; i++)
            {
                DynamicWaterTurbulenceEmitter em = _emitters[i];
                double emX = em.XMeters.Meters().ToDisplayDouble();
                double emY = em.YMeters.Meters().ToDisplayDouble();
                double emZ = em.ZMeters.Meters().ToDisplayDouble();
                if (hasLogs && IsNearLogBark(emX, emY, emZ, _nearbyLogs))
                    continue;
                float vx = (float)em.VelXMps.Mps().ToDisplayDouble();
                float vz = (float)em.VelZMps.Mps().ToDisplayDouble();
                float turbFrac = (float)em.TurbulenceFrac.ToDisplayDouble();
                float flowSpeedSq = vx * vx + vz * vz;
                if (em.IsHydraulicJump || (turbFrac >= 0.68f && flowSpeedSq >= 1.35f * 1.35f))
                    _jumpEmitters.Add(em);
            }
        }

        if (_jumpEmitters.Count > 0)
        {
            float totalWeight = _jumpEmitters.Count * 5.0f;
            float spawnRatePerSec = Math.Clamp(totalWeight * 22.0f, 120f, 3600f);
            _spawnCarryCount += spawnRatePerSec * dt;
            int toSpawn = (int)_spawnCarryCount;
            _spawnCarryCount -= toSpawn;

            for (int s = 0; s < toSpawn; s++)
            {
                DynamicWaterTurbulenceEmitter em = _jumpEmitters[_rng.Next(_jumpEmitters.Count)];
                SpawnFromEmitter(em);
            }
        }

        int visibleIdx = 0;
        bool checkLogs = _nearbyLogs.Count > 0;
        float dragMist = MathF.Max(0f, 1.0f - 2.8f * dt);
        float dragDrop = MathF.Max(0f, 1.0f - 0.28f * dt);
        float gravMist = GravityMps2 * 0.16f * dt;
        float gravDrop = GravityMps2 * dt;

        for (int i = 0; i < MaxParticles; i++)
        {
            ref ParticleState p = ref _particles[i];
            if (!p.Active) continue;

            p.AgeSeconds += dt * (p.ReenteredWater ? 5.2f : 1.0f);
            if (p.AgeSeconds >= p.LifeSeconds)
            {
                p.Active = false;
                continue;
            }

            if (p.IsMistPuff)
            {
                p.VelMps.Y -= gravMist;
                p.VelMps *= dragMist;
            }
            else
            {
                p.VelMps.Y -= gravDrop;
                p.VelMps *= dragDrop;
            }

            p.PosXMeters += p.VelMps.X * dt;
            p.PosYMeters += p.VelMps.Y * dt;
            p.PosZMeters += p.VelMps.Z * dt;

            // Water spray droplets hitting a solid snowbank or terrain bank are absorbed instead of flying through it.
            if (sampleSnowSurfaceYMeters != null)
            {
                double solidSurfaceY = sampleSnowSurfaceYMeters(p.PosXMeters, p.PosZMeters);
                if (solidSurfaceY > p.GroundYMeters + 0.06 && p.PosYMeters <= solidSurfaceY + 0.02)
                {
                    bool overOpenWater = dynamicWater.TrySampleWater(
                            Meter.Create(p.PosXMeters),
                            Meter.Create(p.PosZMeters),
                            out WaterSample ws)
                        && (ws.IsSubmerged || ws.WaterDepthMeters > SnowpackPhysics.OpenWaterSnowMeltDepthMeters);
                    if (!overOpenWater)
                    {
                        p.Active = false;
                        continue;
                    }
                }
            }

            if (p.PosYMeters <= p.GroundYMeters + 0.015)
            {
                p.PosYMeters = p.GroundYMeters + 0.012;
                p.ReenteredWater = true;
                p.VelMps *= 0.25f;
            }

            // Suppress particles that arc onto top of dry log bark so bark silhouettes stay clean.
            if (checkLogs && p.PosYMeters <= p.GroundYMeters + 0.45 && IsNearLogBark(p.PosXMeters, p.PosYMeters, p.PosZMeters, _nearbyLogs))
                p.ReenteredWater = true;

            float lifeFrac = Math.Clamp(p.AgeSeconds / p.LifeSeconds, 0f, 1f);
            float fadeIn = Math.Clamp(lifeFrac / 0.14f, 0f, 1f);
            float fadeOut = 1.0f - lifeFrac;
            double dFocusX = p.PosXMeters - focusXMeters;
            double dFocusZ = p.PosZMeters - focusZMeters;
            float distFromFocusM = MathF.Sqrt((float)(dFocusX * dFocusX + dFocusZ * dFocusZ));
            float lodFade = 1.0f - GodotMath.SmoothStep01(emitterRadiusM * 0.72f, emitterRadiusM, distFromFocusM);

            float alpha;
            float scale;
            if (p.IsMistPuff)
            {
                alpha = fadeIn * fadeOut * fadeOut * 0.16f * lodFade;
                scale = p.BaseScaleMeters * (0.75f + 1.15f * lifeFrac);
            }
            else
            {
                alpha = fadeIn * (1.0f - lifeFrac * lifeFrac) * 0.32f * lodFade;
                scale = p.BaseScaleMeters * (1.0f - 0.35f * lifeFrac);
            }

            int offset = visibleIdx * FloatsPerInstance;
            // Transform3D (3x4 row-major) in floating-origin local coordinates.
            _instanceBuffer[offset + 0] = scale;
            _instanceBuffer[offset + 1] = 0f;
            _instanceBuffer[offset + 2] = 0f;
            _instanceBuffer[offset + 3] = (float)(p.PosXMeters - originXMeters);

            _instanceBuffer[offset + 4] = 0f;
            _instanceBuffer[offset + 5] = scale;
            _instanceBuffer[offset + 6] = 0f;
            _instanceBuffer[offset + 7] = (float)p.PosYMeters;

            _instanceBuffer[offset + 8] = 0f;
            _instanceBuffer[offset + 9] = 0f;
            _instanceBuffer[offset + 10] = scale;
            _instanceBuffer[offset + 11] = (float)(p.PosZMeters - originZMeters);

            // Color RGBA
            _instanceBuffer[offset + 12] = 1.0f;
            _instanceBuffer[offset + 13] = 1.0f;
            _instanceBuffer[offset + 14] = 1.0f;
            _instanceBuffer[offset + 15] = alpha;

            // CustomData (velX, velY, velZ, isMistFlag)
            _instanceBuffer[offset + 16] = p.VelMps.X;
            _instanceBuffer[offset + 17] = p.VelMps.Y;
            _instanceBuffer[offset + 18] = p.VelMps.Z;
            _instanceBuffer[offset + 19] = p.IsMistPuff ? 1.0f : 0.0f;

            visibleIdx++;
        }

        ActiveParticleCount = visibleIdx;
        if (visibleIdx > 0)
        {
            if (visibleIdx < 128)
            {
                for (int j = 0; j < visibleIdx; j++)
                {
                    int o = j * FloatsPerInstance;
                    var xform = new Transform3D(
                        new Basis(
                            new Vector3(_instanceBuffer[o + 0], _instanceBuffer[o + 4], _instanceBuffer[o + 8]),
                            new Vector3(_instanceBuffer[o + 1], _instanceBuffer[o + 5], _instanceBuffer[o + 9]),
                            new Vector3(_instanceBuffer[o + 2], _instanceBuffer[o + 6], _instanceBuffer[o + 10])),
                        new Vector3(_instanceBuffer[o + 3], _instanceBuffer[o + 7], _instanceBuffer[o + 11]));
                    Multimesh.SetInstanceTransform(j, xform);
                    Multimesh.SetInstanceColor(j, new Color(
                        _instanceBuffer[o + 12], _instanceBuffer[o + 13], _instanceBuffer[o + 14], _instanceBuffer[o + 15]));
                    Multimesh.SetInstanceCustomData(j, new Color(
                        _instanceBuffer[o + 16], _instanceBuffer[o + 17], _instanceBuffer[o + 18], _instanceBuffer[o + 19]));
                }
            }
            else
            {
                Multimesh.Buffer = _instanceBuffer;
            }
        }
        Multimesh.VisibleInstanceCount = visibleIdx;
        _frameIndex++;
    }

    public float ComputeNearbyAudioBoost(double playerXMeters, double playerZMeters)
    {
        if (_emitters.Count == 0)
            return 0f;

        float bestBoost = 0f;
        for (int i = 0; i < _emitters.Count; i++)
        {
            DynamicWaterTurbulenceEmitter em = _emitters[i];
            double dx = em.XMeters.Meters().ToDisplayDouble() - playerXMeters;
            double dz = em.ZMeters.Meters().ToDisplayDouble() - playerZMeters;
            double distSq = dx * dx + dz * dz;
            if (distSq > 22.0 * 22.0)
                continue;

            float atten = (float)(1.0 / (1.0 + distSq / 36.0));
            float strength = (em.IsHydraulicJump ? 0.24f : 0.14f) * Math.Clamp((float)em.TurbulenceFrac.ToDisplayDouble(), 0f, 1f);
            float boost = strength * atten;
            if (boost > bestBoost)
                bestBoost = boost;
        }
        return Math.Clamp(bestBoost, 0f, 0.24f);
    }

    private void SpawnFromEmitter(in DynamicWaterTurbulenceEmitter em)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            int idx = (_cursor + attempt) % MaxParticles;
            if (!_particles[idx].Active || attempt == 5)
            {
                _cursor = (idx + 1) % MaxParticles;
                bool isMist = em.IsHydraulicJump && _rng.NextDouble() < 0.55;

                double jx = (_rng.NextDouble() - 0.5) * 0.24;
                double jz = (_rng.NextDouble() - 0.5) * 0.24;
                double jy = _rng.NextDouble() * 0.03;

                double emX = em.XMeters.Meters().ToDisplayDouble();
                double emY = em.YMeters.Meters().ToDisplayDouble();
                double emZ = em.ZMeters.Meters().ToDisplayDouble();
                float emVx = (float)em.VelXMps.Mps().ToDisplayDouble();
                float emVy = (float)em.VelYMps.Mps().ToDisplayDouble();
                float emVz = (float)em.VelZMps.Mps().ToDisplayDouble();
                float emTurb = (float)em.TurbulenceFrac.ToDisplayDouble();

                float vx = emVx * 0.85f + ((float)_rng.NextDouble() - 0.5f) * (isMist ? 0.55f : 0.85f);
                float vz = emVz * 0.85f + ((float)_rng.NextDouble() - 0.5f) * (isMist ? 0.55f : 0.85f);
                // Bernoulli stagnation energy bound: ballistic droplet vertical launch cannot exceed
                // the kinetic energy of the local stream flow (v_y <= 0.65 * U_local).
                float flowSpeedMps = MathF.Sqrt(emVx * emVx + emVz * emVz);
                float maxPhysicalVyMps = Math.Clamp(flowSpeedMps * 0.65f, 0.25f, 2.2f);
                float rawVy = isMist
                    ? emVy * (0.28f + 0.30f * (float)_rng.NextDouble())
                    : emVy * (0.55f + 0.65f * (float)_rng.NextDouble()) + (em.IsHydraulicJump ? 0.28f : 0.08f);
                float vy = MathF.Min(rawVy, maxPhysicalVyMps);

                float dropletDiameter = 0.010f + 0.012f * emTurb * (0.65f + 0.70f * (float)_rng.NextDouble());
                float mistDiameter = 0.080f + 0.100f * emTurb * (0.65f + 0.70f * (float)_rng.NextDouble());

                _particles[idx] = new ParticleState
                {
                    Active = true,
                    PosXMeters = emX + jx,
                    PosYMeters = emY + jy,
                    PosZMeters = emZ + jz,
                    VelMps = new Vector3(vx, vy, vz),
                    AgeSeconds = 0f,
                    LifeSeconds = isMist
                        ? 0.42f + 0.36f * (float)_rng.NextDouble()
                        : 0.36f + 0.44f * (float)_rng.NextDouble(),
                    BaseScaleMeters = isMist ? mistDiameter : dropletDiameter,
                    GroundYMeters = (float)emY - 0.04f,
                    IsMistPuff = isMist,
                    ReenteredWater = false
                };
                return;
            }
        }
    }

    private void RefreshNearbyLogsCache(
        IReadOnlyList<DynamicWaterLogObstacle> logs,
        double focusXMeters,
        double focusZMeters,
        double maxRadiusMeters)
    {
        _nearbyLogs.Clear();
        if (logs.Count == 0 || _emitters.Count == 0)
            return;

        for (int i = 0; i < logs.Count; i++)
        {
            DynamicWaterLogObstacle log = logs[i];
            double sx = log.StartXMeters.Meters().ToDisplayDouble();
            double sz = log.StartZMeters.Meters().ToDisplayDouble();
            double ex = log.EndXMeters.Meters().ToDisplayDouble();
            double ez = log.EndZMeters.Meters().ToDisplayDouble();
            double radius = log.RadiusMeters.Meters().ToDisplayDouble();
            double pad = radius + maxRadiusMeters;
            double minX = Math.Min(sx, ex);
            double maxX = Math.Max(sx, ex);
            double minZ = Math.Min(sz, ez);
            double maxZ = Math.Max(sz, ez);
            if (focusXMeters < minX - pad || focusXMeters > maxX + pad
                || focusZMeters < minZ - pad || focusZMeters > maxZ + pad)
                continue;

            bool nearEmitter = false;
            double emitPad = radius + 3.0;
            for (int e = 0; e < _emitters.Count; e++)
            {
                DynamicWaterTurbulenceEmitter em = _emitters[e];
                double emX = em.XMeters.Meters().ToDisplayDouble();
                double emZ = em.ZMeters.Meters().ToDisplayDouble();
                if (emX >= minX - emitPad && emX <= maxX + emitPad
                    && emZ >= minZ - emitPad && emZ <= maxZ + emitPad)
                {
                    nearEmitter = true;
                    break;
                }
            }
            if (!nearEmitter) continue;

            double dx = ex - sx;
            double dz = ez - sz;
            double lenSq = dx * dx + dz * dz;
            double centerY = log.CenterYMeters.Meters().ToDisplayDouble();
            double rPad = radius + 0.14;
            _nearbyLogs.Add(new CachedLogObstacle
            {
                Sx = sx,
                Sz = sz,
                Dx = dx,
                Dz = dz,
                InvLenSq = lenSq > 1e-9 ? 1.0 / lenSq : 0.0,
                RadiusPadSq = rPad * rPad,
                MinY = centerY - 0.05,
                MaxY = centerY + radius + 0.22,
            });
        }
    }

    private static bool IsNearLogBark(double wx, double wy, double wz, List<CachedLogObstacle> logs)
    {
        for (int i = 0; i < logs.Count; i++)
        {
            CachedLogObstacle log = logs[i];
            if (wy < log.MinY || wy > log.MaxY)
                continue;
            double t = log.InvLenSq > 0.0
                ? Math.Clamp(((wx - log.Sx) * log.Dx + (wz - log.Sz) * log.Dz) * log.InvLenSq, 0.0, 1.0)
                : 0.0;
            double cx = log.Sx + log.Dx * t;
            double cz = log.Sz + log.Dz * t;
            double dx = wx - cx;
            double dz = wz - cz;
            if (dx * dx + dz * dz <= log.RadiusPadSq)
                return true;
        }
        return false;
    }
}
