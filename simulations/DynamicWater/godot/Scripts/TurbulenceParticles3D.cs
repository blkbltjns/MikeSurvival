using System;
using System.Collections.Generic;
using DynamicWater.Sim;
using Godot;

namespace DynamicWaterSandbox;

/// <summary>
/// High-resolution GPU-instanced 3D ballistic turbulence spray droplets and aerated boulder-boil mist puffs
/// spawned strictly from <see cref="SparseShallowWaterSim.CollectTurbulenceEmitters"/> using a flat
/// <see cref="MultiMesh.Buffer"/> upload for 15,000-particle capacity at high frame rates.
/// </summary>
public sealed partial class TurbulenceParticles3D : MultiMeshInstance3D
{
    public const int MaxParticles = 15000;
    private const int FloatsPerInstance = 20; // 12 Transform3D + 4 Color + 4 CustomData
    private const float GravityMps2 = 9.80665f;

    private struct ParticleState
    {
        public bool Active;
        public Vector3 PosMeters;
        public Vector3 VelMps;
        public float AgeSeconds;
        public float LifeSeconds;
        public float BaseScaleMeters;
        public bool IsMistPuff;
        public bool ReenteredWater;
    }

    private readonly ParticleState[] _particles = new ParticleState[MaxParticles];
    private readonly float[] _instanceBuffer = new float[MaxParticles * FloatsPerInstance];
    private readonly List<TurbulenceEmitter> _emitters = new(1024);
    private readonly List<TurbulenceEmitter> _jumpEmitters = new(512);
    private readonly Random _rng = new(1337);
    private int _cursor;
    private float _spawnCarryCount;

    public int ActiveParticleCount { get; private set; }
    public int LastEmitterCount => _emitters.Count;

    public override void _Ready()
    {
        var quad = new QuadMesh
        {
            Size = new Vector2(1.0f, 1.0f)
        };

        var sprayShader = GD.Load<Shader>("res://Shaders/spray_particle.gdshader");
        quad.Material = new ShaderMaterial
        {
            Shader = sprayShader
        };

        Multimesh = new MultiMesh
        {
            Mesh = quad,
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            UseCustomData = true,
            InstanceCount = MaxParticles,
            VisibleInstanceCount = 0
        };

        CustomAabb = new Aabb(new Vector3(-4f, -4f, -4f), new Vector3(72f, 24f, 56f));
    }

    public void ClearAll()
    {
        Array.Clear(_particles, 0, _particles.Length);
        ActiveParticleCount = 0;
        _spawnCarryCount = 0f;
        if (Multimesh != null)
            Multimesh.VisibleInstanceCount = 0;
    }

    public void UpdateParticles(SparseShallowWaterSim sim, float deltaSeconds)
    {
        if (Multimesh == null) return;
        float dt = Math.Clamp(deltaSeconds, 0.001f, 0.05f);

        // Collect solver turbulence emitters; filter out points buried inside log bark cylinders.
        sim.CollectTurbulenceEmitters(_emitters, minIntensityFrac: 0.44f);
        IReadOnlyList<LogObstacle> logs = sim.Logs;

        _jumpEmitters.Clear();
        for (int i = 0; i < _emitters.Count; i++)
        {
            TurbulenceEmitter em = _emitters[i];
            if (IsNearLogBark(em.WorldXMeters, em.WorldYMeters, em.WorldZMeters, logs))
                continue;
            if (em.IsHydraulicJump || em.IntensityFrac >= 0.64f)
                _jumpEmitters.Add(em);
        }

        if (_emitters.Count > 0)
        {
            float totalWeight = _jumpEmitters.Count * 6.0f + _emitters.Count * 0.45f;
            float spawnRatePerSec = Math.Clamp(totalWeight * 28.0f, 300f, 13500f);
            _spawnCarryCount += spawnRatePerSec * dt;
            int toSpawn = (int)_spawnCarryCount;
            _spawnCarryCount -= toSpawn;

            for (int s = 0; s < toSpawn; s++)
            {
                bool pickJump = _jumpEmitters.Count > 0 && _rng.NextDouble() < 0.86;
                TurbulenceEmitter em = pickJump
                    ? _jumpEmitters[_rng.Next(_jumpEmitters.Count)]
                    : _emitters[_rng.Next(_emitters.Count)];
                if (!pickJump && IsNearLogBark(em.WorldXMeters, em.WorldYMeters, em.WorldZMeters, logs))
                    continue;
                SpawnFromEmitter(em);
            }
        }

        int visibleIdx = 0;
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
                p.VelMps.Y -= GravityMps2 * 0.16f * dt;
                p.VelMps *= MathF.Max(0f, 1.0f - 2.8f * dt);
            }
            else
            {
                p.VelMps.Y -= GravityMps2 * dt;
                p.VelMps *= MathF.Max(0f, 1.0f - 0.28f * dt);
            }

            p.PosMeters += p.VelMps * dt;

            DynamicWaterSample sample = sim.SampleAt(p.PosMeters.X, p.PosMeters.Z);
            float bedY = (float)sample.BedElevMeters;
            float surfY = (float)sample.WaterSurfaceMeters;

            if (p.PosMeters.Y < bedY + 0.008f)
            {
                p.PosMeters.Y = bedY + 0.008f;
                if (p.VelMps.Y < 0f)
                {
                    p.VelMps.Y = MathF.Abs(p.VelMps.Y) * 0.28f;
                    p.VelMps.X *= 0.62f;
                    p.VelMps.Z *= 0.62f;
                }
            }
            else if (sample.IsWet && p.PosMeters.Y <= surfY && p.VelMps.Y < 0f)
            {
                p.ReenteredWater = true;
            }

            // Suppress particles that arc onto top of dry log bark so bark silhouettes stay clean.
            if (IsNearLogBark(p.PosMeters.X, p.PosMeters.Y, p.PosMeters.Z, logs))
                p.ReenteredWater = true;

            float lifeFrac = Math.Clamp(p.AgeSeconds / p.LifeSeconds, 0f, 1f);
            float fadeIn = Math.Clamp(lifeFrac / 0.14f, 0f, 1f);
            float fadeOut = 1.0f - lifeFrac;

            float alpha;
            float scale;
            if (p.IsMistPuff)
            {
                alpha = fadeIn * fadeOut * fadeOut * 0.18f;
                scale = p.BaseScaleMeters * (0.75f + 1.15f * lifeFrac);
            }
            else
            {
                alpha = fadeIn * (1.0f - lifeFrac * lifeFrac) * 0.86f;
                scale = p.BaseScaleMeters * (1.0f - 0.30f * lifeFrac);
            }

            int offset = visibleIdx * FloatsPerInstance;
            // Transform3D (3x4 row-major): uniform scale in diagonal, world pos in column 3.
            _instanceBuffer[offset + 0] = scale;
            _instanceBuffer[offset + 1] = 0f;
            _instanceBuffer[offset + 2] = 0f;
            _instanceBuffer[offset + 3] = p.PosMeters.X;

            _instanceBuffer[offset + 4] = 0f;
            _instanceBuffer[offset + 5] = scale;
            _instanceBuffer[offset + 6] = 0f;
            _instanceBuffer[offset + 7] = p.PosMeters.Y;

            _instanceBuffer[offset + 8] = 0f;
            _instanceBuffer[offset + 9] = 0f;
            _instanceBuffer[offset + 10] = scale;
            _instanceBuffer[offset + 11] = p.PosMeters.Z;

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
            Multimesh.Buffer = _instanceBuffer;
        Multimesh.VisibleInstanceCount = visibleIdx;
    }

    private void SpawnFromEmitter(in TurbulenceEmitter em)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            int idx = (_cursor + attempt) % MaxParticles;
            if (!_particles[idx].Active || attempt == 5)
            {
                _cursor = (idx + 1) % MaxParticles;
                bool isMist = em.IsHydraulicJump && _rng.NextDouble() < 0.24;

                float jx = ((float)_rng.NextDouble() - 0.5f) * 0.24f;
                float jz = ((float)_rng.NextDouble() - 0.5f) * 0.24f;
                float jy = (float)_rng.NextDouble() * 0.03f;

                float vx = em.VelXMps * 0.90f + ((float)_rng.NextDouble() - 0.5f) * (isMist ? 0.70f : 1.10f);
                float vz = em.VelZMps * 0.90f + ((float)_rng.NextDouble() - 0.5f) * (isMist ? 0.70f : 1.10f);
                float jumpBoost = em.IsHydraulicJump ? 0.58f : 0.14f;
                float vy = isMist
                    ? em.VelYMps * (0.35f + 0.35f * (float)_rng.NextDouble())
                    : em.VelYMps * (0.75f + 0.95f * (float)_rng.NextDouble()) + jumpBoost;

                // Fine droplet diameters ~0.016..0.048 m (radius 0.008..0.024 m); mist 0.06..0.16 m.
                float dropletDiameter = 0.016f + 0.028f * em.IntensityFrac * (0.65f + 0.70f * (float)_rng.NextDouble());
                float mistDiameter = 0.065f + 0.090f * em.IntensityFrac * (0.65f + 0.70f * (float)_rng.NextDouble());

                _particles[idx] = new ParticleState
                {
                    Active = true,
                    PosMeters = new Vector3(em.WorldXMeters + jx, em.WorldYMeters + jy, em.WorldZMeters + jz),
                    VelMps = new Vector3(vx, vy, vz),
                    AgeSeconds = 0f,
                    LifeSeconds = isMist
                        ? 0.42f + 0.36f * (float)_rng.NextDouble()
                        : 0.36f + 0.44f * (float)_rng.NextDouble(),
                    BaseScaleMeters = isMist ? mistDiameter : dropletDiameter,
                    IsMistPuff = isMist,
                    ReenteredWater = false
                };
                return;
            }
        }
    }

    private static bool IsNearLogBark(float wx, float wy, float wz, IReadOnlyList<LogObstacle> logs)
    {
        for (int i = 0; i < logs.Count; i++)
        {
            LogObstacle log = logs[i];
            double dx = log.EndXMeters - log.StartXMeters;
            double dz = log.EndZMeters - log.StartZMeters;
            double lenSq = dx * dx + dz * dz;
            double t = lenSq > 1e-9 ? Math.Clamp(((wx - log.StartXMeters) * dx + (wz - log.StartZMeters) * dz) / lenSq, 0.0, 1.0) : 0.0;
            double cx = log.StartXMeters + dx * t;
            double cz = log.StartZMeters + dz * t;
            double distXZ = Math.Sqrt((wx - cx) * (wx - cx) + (wz - cz) * (wz - cz));
            if (distXZ <= log.RadiusMeters + 0.14 && wy >= log.CenterYMeters - 0.05 && wy <= log.CenterYMeters + log.RadiusMeters + 0.22)
                return true;
        }
        return false;
    }
}
