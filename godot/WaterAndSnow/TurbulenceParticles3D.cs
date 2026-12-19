using System;
using System.Collections.Generic;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// High-resolution GPU-instanced 3D ballistic turbulence spray droplets and aerated boulder-boil mist puffs
/// driven by <see cref="DynamicWaterField.CopyJumpEmitters"/> in floating-origin space with live
/// atmospheric sun/sky tinting.
/// </summary>
public sealed partial class TurbulenceParticles3D : MultiMeshInstance3D
{
    public const int MaxParticles = 3072;
    private const float BaseMaxEmitterRadiusMeters = 26.0f;
    private const int FloatsPerInstance = 20; // 12 Transform3D + 4 Color + 4 CustomData
    private const float GravityMps2 = 9.80665f;
    private const float ReentryThresholdMeters = 0.015f;
    private const float ReentryHeightOffsetMeters = 0.012f;
    private const double GroundResampleDistanceSqMeters2 = 0.25; // re-sample downstream water/bed every 0.5 m

    private struct ParticleState
    {
        public bool Active;
        public double PosXMeters;
        public double PosYMeters;
        public double PosZMeters;
        public double LastGroundSampleXMeters;
        public double LastGroundSampleZMeters;
        public Vector3 VelMps;
        public float AgeSeconds;
        public float LifeSeconds;
        public float BaseScaleMeters;
        public float GroundYMeters;
        public float Seed01;
        public bool IsMistPuff;
        public bool ReenteredWater;
    }

    private struct CachedLogObstacle
    {
        public double StartXMeters;
        public double StartZMeters;
        public double DeltaXMeters;
        public double DeltaZMeters;
        public double InvLengthSqPerM2;
        public double PaddedRadiusSqMeters2;
        public double MinYMeters;
        public double MaxYMeters;
    }

    private readonly ParticleState[] _particles = new ParticleState[MaxParticles];
    private readonly float[] _instanceBuffer = new float[MaxParticles * FloatsPerInstance];
    private readonly List<DynamicWaterTurbulenceEmitter> _emitters = new(1024);
    private readonly List<DynamicWaterTurbulenceEmitter> _jumpEmitters = new(512);
    private readonly List<CachedLogObstacle> _nearbyLogs = new(16);
    private IReadOnlyList<DynamicWaterLogObstacle> _cachedLogs = Array.Empty<DynamicWaterLogObstacle>();
    private readonly Random _rng = new(1337);
    private ShaderMaterial _material = null!;
    private Vector3 _sunColorLinear = new(1.0f, 0.96f, 0.90f);
    private Vector3 _skyColorLinear = new(0.55f, 0.70f, 0.84f);
    private float _sunEnergy = 1.0f;
    private int _cursor;
    private float _spawnCarryCount;
    private int _frameIndex;
    private bool _emittersInitialized;
    private int _cachedObstacleRevision = int.MinValue;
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
            ClearVisualParticles();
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
        var quad = new QuadMesh { Size = new Vector2(1.0f, 1.0f) };
        var sprayShader = GD.Load<Shader>("res://Shaders/spray_particle.gdshader");
        _material = new ShaderMaterial { Shader = sprayShader };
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
            VisibleInstanceCount = 0,
        };

        CustomAabb = new Aabb(new Vector3(-128f, -64f, -128f), new Vector3(256f, 512f, 256f));
        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        SetWaterFxLodDistanceMeters(_waterFxLodDistanceMeters);
    }

    public override void _ExitTree()
    {
        ClearAll();
        MultiMesh? mm = Multimesh;
        Multimesh = null;
        if (mm != null && IsInstanceValid(mm))
        {
            Mesh? quad = mm.Mesh;
            mm.Dispose();
            if (quad != null && IsInstanceValid(quad))
                quad.Dispose();
        }
        if (_material != null && IsInstanceValid(_material))
        {
            _material.Dispose();
            _material = null!;
        }
    }

    public void SetAtmosphere(Color sunColor, Color skyColor, float sunEnergy)
    {
        Color sunLin = sunColor.SrgbToLinear();
        Color skyLin = skyColor.SrgbToLinear();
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

    private void ClearVisualParticles()
    {
        Array.Clear(_particles, 0, _particles.Length);
        ActiveParticleCount = 0;
        _spawnCarryCount = 0f;
        if (Multimesh != null)
            Multimesh.VisibleInstanceCount = 0;
    }

    public void ClearAll()
    {
        ClearVisualParticles();
        _emittersInitialized = false;
        _cachedObstacleRevision = int.MinValue;
        _cachedLogs = Array.Empty<DynamicWaterLogObstacle>();
        _lastEmitterFocusXMeters = double.NaN;
        _lastEmitterFocusZMeters = double.NaN;
        _emitters.Clear();
        _jumpEmitters.Clear();
        _nearbyLogs.Clear();
    }

    private float ComputeEmitterRadiusMeters()
        => Math.Clamp(_waterFxLodDistanceMeters, 4.0f, BaseMaxEmitterRadiusMeters);

    private void UpdateCullingAabb(
        double originXMeters,
        double originZMeters,
        double focusXMeters,
        double focusYMeters,
        double focusZMeters,
        float emitterRadiusMeters)
    {
        float boundRadiusMeters = MathF.Max(36f, emitterRadiusMeters + 10f);
        float localFocusX = (float)(focusXMeters - originXMeters);
        float localFocusY = (float)focusYMeters;
        float localFocusZ = (float)(focusZMeters - originZMeters);
        CustomAabb = new Aabb(
            new Vector3(localFocusX - boundRadiusMeters, localFocusY - 24f, localFocusZ - boundRadiusMeters),
            new Vector3(boundRadiusMeters * 2f, 64f, boundRadiusMeters * 2f));
    }

    // Invariant: _instanceBuffer slot j corresponds 1-to-1 with the j-th active entry in _particles[0..MaxParticles)
    // written during the most recent UpdateParticles call; RebaseOrigin mutates only translation slots in place.
    private void UploadInstanceBuffer(int visibleIdx, bool includeColorAndCustom)
    {
        if (visibleIdx <= 0 || Multimesh == null)
            return;

        if (visibleIdx < 128)
        {
            for (int j = 0; j < visibleIdx; j++)
            {
                int o = j * FloatsPerInstance;
                float scale = _instanceBuffer[o + 0];
                var xform = new Transform3D(
                    Basis.FromScale(new Vector3(scale, scale, scale)),
                    new Vector3(_instanceBuffer[o + 3], _instanceBuffer[o + 7], _instanceBuffer[o + 11]));
                Multimesh.SetInstanceTransform(j, xform);
                if (includeColorAndCustom)
                {
                    Multimesh.SetInstanceColor(j, new Color(
                        _instanceBuffer[o + 12], _instanceBuffer[o + 13], _instanceBuffer[o + 14], _instanceBuffer[o + 15]));
                    Multimesh.SetInstanceCustomData(j, new Color(
                        _instanceBuffer[o + 16], _instanceBuffer[o + 17], _instanceBuffer[o + 18], _instanceBuffer[o + 19]));
                }
            }
        }
        else
        {
            Multimesh.Buffer = _instanceBuffer;
        }
    }

    /// <summary>
    /// Rebase active spray particles when the floating origin shifts.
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
        UpdateCullingAabb(originXMeters, originZMeters, focusXMeters, focusYMeters, focusZMeters, ComputeEmitterRadiusMeters());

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

        UploadInstanceBuffer(visibleIdx, includeColorAndCustom: false);
    }

    public void UpdateParticles(
        DynamicWaterField dynamicWater,
        double originXMeters,
        double originZMeters,
        double focusXMeters,
        double focusYMeters,
        double focusZMeters,
        float deltaSeconds,
        Func<double, double, double>? sampleSnowSurfaceYMeters = null)
    {
        if (Multimesh == null || dynamicWater == null) return;

        bool focusJumped = double.IsNaN(_lastEmitterFocusXMeters)
            || Math.Abs(focusXMeters - _lastEmitterFocusXMeters) > 12.0
            || Math.Abs(focusZMeters - _lastEmitterFocusZMeters) > 12.0;

        // Keep nearby turbulent emitters refreshed even at FX LOD = 0 so hydraulic-jump audio boost never drops out.
        if (_waterFxLodDistanceMeters <= 0f)
        {
            if (Visible)
                Visible = false;
            if (ActiveParticleCount > 0 || Multimesh.VisibleInstanceCount > 0)
                ClearVisualParticles();
            if ((_frameIndex & 3) == 0 || !_emittersInitialized || focusJumped)
            {
                dynamicWater.CopyJumpEmitters(
                    _emitters,
                    Meter.Create(focusXMeters),
                    Meter.Create(focusZMeters),
                    Meter.Create(BaseMaxEmitterRadiusMeters),
                    maxCount: 256,
                    minIntensityFrac: Fraction.Of(0.56));
                _emittersInitialized = true;
                _lastEmitterFocusXMeters = focusXMeters;
                _lastEmitterFocusZMeters = focusZMeters;
            }
            _frameIndex++;
            return;
        }

        float dt = Math.Clamp(deltaSeconds, 0.001f, 0.05f);
        _lastOriginXMeters = originXMeters;
        _lastOriginZMeters = originZMeters;
        float emitterRadiusMeters = ComputeEmitterRadiusMeters();
        UpdateCullingAabb(originXMeters, originZMeters, focusXMeters, focusYMeters, focusZMeters, emitterRadiusMeters);

        int obsRev = unchecked(dynamicWater.ObstacleRevision * 397 ^ dynamicWater.VisualObstacleRevision);
        if ((_frameIndex & 3) == 0 || !_emittersInitialized || focusJumped || obsRev != _cachedObstacleRevision)
        {
            dynamicWater.CopyJumpEmitters(
                _emitters,
                Meter.Create(focusXMeters),
                Meter.Create(focusZMeters),
                Meter.Create(emitterRadiusMeters),
                maxCount: 1024,
                minIntensityFrac: Fraction.Of(0.56));
            _emittersInitialized = true;
            _lastEmitterFocusXMeters = focusXMeters;
            _lastEmitterFocusZMeters = focusZMeters;

            if (obsRev != _cachedObstacleRevision)
            {
                _cachedLogs = dynamicWater.Logs;
                _cachedObstacleRevision = obsRev;
            }
            RefreshNearbyLogsCache(_cachedLogs, focusXMeters, focusZMeters, emitterRadiusMeters + 4.0);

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
            float spawnRatePerSec = Math.Clamp(_jumpEmitters.Count * 110.0f, 120f, 3600f);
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

            p.AgeSeconds += dt * (p.ReenteredWater ? (p.IsMistPuff ? 10.0f : 5.2f) : 1.0f);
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

            // Re-sample downstream water/bed elevation when spray travels past 0.5 m from its last sample.
            double gdx = p.PosXMeters - p.LastGroundSampleXMeters;
            double gdz = p.PosZMeters - p.LastGroundSampleZMeters;
            if (gdx * gdx + gdz * gdz >= GroundResampleDistanceSqMeters2)
            {
                p.LastGroundSampleXMeters = p.PosXMeters;
                p.LastGroundSampleZMeters = p.PosZMeters;
                if (dynamicWater.TrySampleDynamic(Meter.Create(p.PosXMeters), Meter.Create(p.PosZMeters), out DynamicWaterSample dynSample))
                {
                    p.GroundYMeters = (float)dynSample.WaterSurfaceMeters.Meters().ToDisplayDouble() - 0.04f;
                }
                else if (dynSample.BedElevMeters.IsFinite() && dynSample.BedElevMeters != Meter.Zero)
                {
                    p.GroundYMeters = (float)dynSample.BedElevMeters.Meters().ToDisplayDouble() - 0.04f;
                }
            }

            // Spray droplets hitting a solid snowbank or terrain bank are absorbed instead of flying through it.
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

            if (p.ReenteredWater || p.PosYMeters <= p.GroundYMeters + ReentryThresholdMeters)
            {
                p.PosYMeters = p.GroundYMeters + ReentryHeightOffsetMeters;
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
            float distFromFocusMeters = MathF.Sqrt((float)(dFocusX * dFocusX + dFocusZ * dFocusZ));
            float lodFade = 1.0f - GodotMath.SmoothStep01(emitterRadiusMeters * 0.72f, emitterRadiusMeters, distFromFocusMeters);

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

            _instanceBuffer[offset + 12] = 1.0f;
            _instanceBuffer[offset + 13] = 1.0f;
            _instanceBuffer[offset + 14] = 1.0f;
            _instanceBuffer[offset + 15] = alpha;

            _instanceBuffer[offset + 16] = p.VelMps.X;
            _instanceBuffer[offset + 17] = p.VelMps.Y;
            _instanceBuffer[offset + 18] = p.VelMps.Z;
            _instanceBuffer[offset + 19] = p.IsMistPuff ? (1.0f + p.Seed01) : 0.0f;

            visibleIdx++;
        }

        ActiveParticleCount = visibleIdx;
        UploadInstanceBuffer(visibleIdx, includeColorAndCustom: true);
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

                double jitterXMeters = (_rng.NextDouble() - 0.5) * 0.24;
                double jitterZMeters = (_rng.NextDouble() - 0.5) * 0.24;
                double jitterYMeters = _rng.NextDouble() * 0.03;

                double emXMeters = em.XMeters.Meters().ToDisplayDouble();
                double emYMeters = em.YMeters.Meters().ToDisplayDouble();
                double emZMeters = em.ZMeters.Meters().ToDisplayDouble();
                float emVxMps = (float)em.VelXMps.Mps().ToDisplayDouble();
                float emVyMps = (float)em.VelYMps.Mps().ToDisplayDouble();
                float emVzMps = (float)em.VelZMps.Mps().ToDisplayDouble();
                float emTurbFrac = (float)em.TurbulenceFrac.ToDisplayDouble();

                float vx = emVxMps * 0.85f + ((float)_rng.NextDouble() - 0.5f) * (isMist ? 0.55f : 0.85f);
                float vz = emVzMps * 0.85f + ((float)_rng.NextDouble() - 0.5f) * (isMist ? 0.55f : 0.85f);
                // Bernoulli stagnation energy bound: ballistic droplet vertical launch cannot exceed local flow energy.
                float flowSpeedMps = MathF.Sqrt(emVxMps * emVxMps + emVzMps * emVzMps);
                float maxPhysicalVyMps = Math.Clamp(flowSpeedMps * 0.65f, 0.25f, 2.2f);
                float rawVy = isMist
                    ? emVyMps * (0.28f + 0.30f * (float)_rng.NextDouble())
                    : emVyMps * (0.55f + 0.65f * (float)_rng.NextDouble()) + (em.IsHydraulicJump ? 0.28f : 0.08f);
                float vy = MathF.Min(rawVy, maxPhysicalVyMps);

                float dropletDiameterMeters = 0.010f + 0.012f * emTurbFrac * (0.65f + 0.70f * (float)_rng.NextDouble());
                float mistDiameterMeters = 0.080f + 0.100f * emTurbFrac * (0.65f + 0.70f * (float)_rng.NextDouble());

                double spawnXMeters = emXMeters + jitterXMeters;
                double spawnZMeters = emZMeters + jitterZMeters;
                _particles[idx] = new ParticleState
                {
                    Active = true,
                    PosXMeters = spawnXMeters,
                    PosYMeters = emYMeters + jitterYMeters,
                    PosZMeters = spawnZMeters,
                    LastGroundSampleXMeters = spawnXMeters,
                    LastGroundSampleZMeters = spawnZMeters,
                    VelMps = new Vector3(vx, vy, vz),
                    AgeSeconds = 0f,
                    LifeSeconds = isMist
                        ? 0.42f + 0.36f * (float)_rng.NextDouble()
                        : 0.36f + 0.44f * (float)_rng.NextDouble(),
                    BaseScaleMeters = isMist ? mistDiameterMeters : dropletDiameterMeters,
                    GroundYMeters = (float)emYMeters - 0.04f,
                    Seed01 = (float)_rng.NextDouble(),
                    IsMistPuff = isMist,
                    ReenteredWater = false,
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
            double startXMeters = log.StartXMeters.Meters().ToDisplayDouble();
            double startZMeters = log.StartZMeters.Meters().ToDisplayDouble();
            double endXMeters = log.EndXMeters.Meters().ToDisplayDouble();
            double endZMeters = log.EndZMeters.Meters().ToDisplayDouble();
            double radiusMeters = log.RadiusMeters.Meters().ToDisplayDouble();
            double padMeters = radiusMeters + maxRadiusMeters;
            double minX = Math.Min(startXMeters, endXMeters);
            double maxX = Math.Max(startXMeters, endXMeters);
            double minZ = Math.Min(startZMeters, endZMeters);
            double maxZ = Math.Max(startZMeters, endZMeters);
            if (focusXMeters < minX - padMeters || focusXMeters > maxX + padMeters
                || focusZMeters < minZ - padMeters || focusZMeters > maxZ + padMeters)
                continue;

            bool nearEmitter = false;
            double emitPadMeters = radiusMeters + 3.0;
            for (int e = 0; e < _emitters.Count; e++)
            {
                DynamicWaterTurbulenceEmitter em = _emitters[e];
                double emX = em.XMeters.Meters().ToDisplayDouble();
                double emZ = em.ZMeters.Meters().ToDisplayDouble();
                if (emX >= minX - emitPadMeters && emX <= maxX + emitPadMeters
                    && emZ >= minZ - emitPadMeters && emZ <= maxZ + emitPadMeters)
                {
                    nearEmitter = true;
                    break;
                }
            }
            if (!nearEmitter) continue;

            double deltaXMeters = endXMeters - startXMeters;
            double deltaZMeters = endZMeters - startZMeters;
            double lenSqMeters2 = deltaXMeters * deltaXMeters + deltaZMeters * deltaZMeters;
            double centerYMeters = log.CenterYMeters.Meters().ToDisplayDouble();
            double paddedRadiusMeters = radiusMeters + 0.14;
            _nearbyLogs.Add(new CachedLogObstacle
            {
                StartXMeters = startXMeters,
                StartZMeters = startZMeters,
                DeltaXMeters = deltaXMeters,
                DeltaZMeters = deltaZMeters,
                InvLengthSqPerM2 = lenSqMeters2 > 1e-9 ? 1.0 / lenSqMeters2 : 0.0,
                PaddedRadiusSqMeters2 = paddedRadiusMeters * paddedRadiusMeters,
                MinYMeters = centerYMeters - 0.05,
                MaxYMeters = centerYMeters + radiusMeters + 0.22,
            });
        }
    }

    private static bool IsNearLogBark(double wx, double wy, double wz, List<CachedLogObstacle> logs)
    {
        for (int i = 0; i < logs.Count; i++)
        {
            CachedLogObstacle log = logs[i];
            if (wy < log.MinYMeters || wy > log.MaxYMeters)
                continue;
            double t = log.InvLengthSqPerM2 > 0.0
                ? Math.Clamp(((wx - log.StartXMeters) * log.DeltaXMeters + (wz - log.StartZMeters) * log.DeltaZMeters) * log.InvLengthSqPerM2, 0.0, 1.0)
                : 0.0;
            double closestX = log.StartXMeters + log.DeltaXMeters * t;
            double closestZ = log.StartZMeters + log.DeltaZMeters * t;
            double dx = wx - closestX;
            double dz = wz - closestZ;
            if (dx * dx + dz * dz <= log.PaddedRadiusSqMeters2)
                return true;
        }
        return false;
    }
}
