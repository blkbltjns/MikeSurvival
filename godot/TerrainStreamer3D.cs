using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Infinite 3D terrain and feature chunk streamer with floating-origin rebasing.
/// Streams 64 m × 64 m chunks around the survivor in three LOD tiers (1 m hero /
/// 2 m near / 8 m canopy horizon with vertical edge skirts) plus a nested
/// two-ring alpine horizon mesh out to 3,840 m, prioritizes the camera look cone,
/// prepares chunk terrain and feature buckets on background threads (1 upload/frame),
/// grounds rooted 3D trees and biome ground cover on <see cref="TerrainField"/>,
/// and seamlessly swaps chunk features when async LLM authoring commits.
/// </summary>
public partial class TerrainStreamer3D : Node3D
{
    private const int LoadRadiusChunks = 5;
    private const float LoadMaxDistChunks = 5.2f;
    private const float UnloadRadiusChunks = 6.2f;
    private const float LlmAuthorRadiusChunks = 3.3f;
    private const int MaxConcurrentBackgroundBuilds = 4;
    private const int MaxUploadsPerFrame = 1;
    private const double FloatingOriginThresholdM = 256.0;
    private const float EdgeSkirtDepthM = 10.0f;
    private const float FarRingHoleRadiusM = 300.0f;
    private const float FarRingSkirtDepthM = 14.0f;

    private sealed class LoadedChunk
    {
        public ChunkCoord Coord;
        public Node3D Root = null!;
        public MeshInstance3D TerrainMesh = null!;
        public Node3D FeaturesRoot = null!;
        public int LodStepM;
        public int FeatureVersion;
        public float[] GridHeights = null!;
        public int ExposedRootCount;
        public int GrassTuftCount;
    }

    private sealed class PreparedBucket
    {
        public Mesh Mesh = null!;
        public Material Material = null!;
        public List<Transform3D> Transforms = null!;
        public bool CastShadow;
        public float VisibilityRangeEndM;
        public float VisibilityRangeEndMarginM;
        public float LodBias;
    }

    private sealed class PreparedChunk
    {
        public ChunkCoord Coord;
        public int LodStepM;
        public int FeatureVersion;
        public bool Failed;
        public string ErrorMessage = "";
        public Vector3[] Verts = null!;
        public Vector3[] Normals = null!;
        public float[] Tangents = null!;
        public Color[] Colors = null!;
        public float[] Custom0 = null!;
        public Vector2[] Uvs = null!;
        public Vector2[] Uvs2 = null!;
        public int[] Indices = null!;
        public float[] GridHeights = null!;
        public byte[] GridSurfaces = null!;
        public List<PreparedBucket> FeatureBuckets = new();
        public Vector3[] LakeVerts = null!;
        public Vector3[] LakeNormals = null!;
        public float[] LakeCustom0 = null!;
        public Vector2[] LakeUvs = null!;
        public Vector2[] LakeUvs2 = null!;
        public int[] LakeIndices = null!;
        public Vector3[] StreamVerts = null!;
        public Vector3[] StreamNormals = null!;
        public float[] StreamTangents = null!;
        public float[] StreamCustom0 = null!;
        public Vector2[] StreamUvs = null!;
        public Vector2[] StreamUvs2 = null!;
        public int[] StreamIndices = null!;
        public int ExposedRootCount;
        public int GrassTuftCount;
    }

    private struct BorderTreeSample
    {
        public float LocalX;
        public float LocalZ;
        public float HeightM;
        public bool IsConifer;
    }

    private sealed class PreparedFarRing
    {
        public double OriginXMeters;
        public double OriginZMeters;
        public Vector3[] Verts = null!;
        public Vector3[] Normals = null!;
        public float[] Tangents = null!;
        public Color[] Colors = null!;
        public float[] Custom0 = null!;
        public Vector2[] Uvs = null!;
        public Vector2[] Uvs2 = null!;
        public int[] Indices = null!;
        public int TriangleCount;
        public float[] InnerHeights = null!;
        public bool[] InnerActive = null!;
        public float[] OuterHeights = null!;
        public bool[] OuterActive = null!;
        public List<Transform3D> ConiferXforms = null!;
        public List<Color> ConiferColors = null!;
        public List<Transform3D> DecidXforms = null!;
        public List<Color> DecidColors = null!;
        public bool Failed;
        public string ErrorMessage = "";
    }

    private readonly Dictionary<ChunkCoord, LoadedChunk> _loaded = new();
    private readonly Dictionary<ChunkCoord, (int TargetLod, int Version)> _desiredChunks = new();
    private readonly List<ChunkCoord> _unloadScratch = new();
    private readonly List<(ChunkCoord Coord, int TargetLod, int Version, float Priority, bool IsNearLodUpgrade)> _buildScratch = new();
    private readonly List<(ChunkCoord Coord, float Priority)> _llmScratch = new();
    private readonly HashSet<(ChunkCoord Coord, int Lod, int Version)> _inFlight = new();
    private readonly List<(ChunkCoord Coord, int Lod, int Version)> _inFlightRemoveScratch = new();
    private readonly ConcurrentQueue<PreparedChunk> _readyQueue = new();
    private readonly List<PreparedChunk> _readyPending = new();
    private readonly ConcurrentQueue<PreparedFarRing> _readyFarRing = new();
    private int _inFlightCount;
    private bool _farRingInFlight;
    private volatile bool _disposed;

    private WildernessAssets _assets = null!;
    private MeshInstance3D _farRingMesh = null!;
    private MultiMeshInstance3D _coniferImpostors = null!;
    private MultiMeshInstance3D _decidImpostors = null!;
    private bool _farRingInitialized;
    private float[] _farInnerHeights = null!;
    private bool[] _farInnerActive = null!;
    private float[] _farOuterHeights = null!;
    private bool[] _farOuterActive = null!;
    private double _farRingOriginX;
    private double _farRingOriginZ;
    private StandardMaterial3D _trackMat = null!;
    private BoxMesh _trackMesh = null!;

    public WildernessAssets Assets => _assets;
    public double OriginXMeters { get; private set; }
    public double OriginZMeters { get; private set; }
    public int LoadedChunkCount => _loaded.Count;
    public int FarRingTriangleCount { get; private set; }
    public int FarConiferImpostorCount { get; private set; }
    public int FarDeciduousImpostorCount { get; private set; }

    public sealed class PlacementTuning
    {
        public bool AspenRootsEnabled { get; set; } = false;
        public float ConiferRootMinHeightM { get; set; } = 5.8f;
        public float RootScaleMult { get; set; } = 1.0f;
        public float RootStartYOffsetM { get; set; } = -0.05f;
        public float RootTipYOffsetM { get; set; } = -0.18f;
        public float GrassSpreadMult { get; set; } = 0.92f;
        public float GrassHeightMult { get; set; } = 1.08f;
        public float ShrubSpreadMult { get; set; } = 1.05f;
        public float ShrubHeightMult { get; set; } = 1.15f;
        public float RockSinkFracOffset { get; set; } = 0.12f;
        public float WaterLevelOffsetM { get; set; } = -0.06f;
        public float WaterRimRadiusMult { get; set; } = 1.0f;
        public float WaterScaleMult { get; set; } = 1.04f;
    }

    public PlacementTuning Tuning { get; } = new PlacementTuning();

    public void SetSnowCover(float snowCover)
    {
        if (_assets != null && _assets.TerrainMaterial != null)
            _assets.TerrainMaterial.SetShaderParameter("u_snow_cover", snowCover);
    }

    public override void _Ready()
    {
        _assets = new WildernessAssets();
        _assets.LoadAll();

        _farRingMesh = new MeshInstance3D
        {
            MaterialOverride = _assets.TerrainMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(_farRingMesh);

        var impostorBounds = new Aabb(new Vector3(-1500f, -200f, -1500f), new Vector3(3000f, 800f, 3000f));
        _coniferImpostors = new MultiMeshInstance3D
        {
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = impostorBounds,
            Visible = false,
        };
        AddChild(_coniferImpostors);

        _decidImpostors = new MultiMeshInstance3D
        {
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = impostorBounds,
            Visible = false,
        };
        AddChild(_decidImpostors);

        _trackMat = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.24f, 0.19f, 0.14f),
            Roughness = 0.96f,
            Metallic = 0.0f,
        };

        _trackMesh = new BoxMesh { Size = new Vector3(0.14f, 0.05f, 0.22f) };
    }

    public override void _ExitTree()
    {
        _disposed = true;
        _inFlight.Clear();
        _desiredChunks.Clear();
        _readyPending.Clear();
        while (_readyQueue.TryDequeue(out _)) { }
        while (_readyFarRing.TryDequeue(out _)) { }
    }

    /// <summary>Converts 64-bit world coordinates to floating-origin local Godot Vector3.</summary>
    public Vector3 WorldToLocal(double worldX, double worldY, double worldZ)
        => new Vector3((float)(worldX - OriginXMeters), (float)worldY, (float)(worldZ - OriginZMeters));

    /// <summary>Rebases the floating origin if the survivor has walked far from local (0, 0),
    /// shifting all loaded chunk roots atomically with zero mesh rebuilds.</summary>
    public bool RebaseOriginIfNeeded(double playerWorldX, double playerWorldZ)
    {
        if (Math.Abs(playerWorldX - OriginXMeters) <= FloatingOriginThresholdM
            && Math.Abs(playerWorldZ - OriginZMeters) <= FloatingOriginThresholdM)
            return false;

        double chunkSize = WorldChunkStore.ChunkSizeMeters.Meters().ToDisplayDouble();
        OriginXMeters = Math.Floor(playerWorldX / chunkSize) * chunkSize;
        OriginZMeters = Math.Floor(playerWorldZ / chunkSize) * chunkSize;

        foreach (LoadedChunk chunk in _loaded.Values)
        {
            (Meter ox, Meter oz) = chunk.Coord.OriginMeters();
            chunk.Root.Position = WorldToLocal(
                ox.Meters().ToDisplayDouble(), 0.0, oz.Meters().ToDisplayDouble());
        }
        if (_farRingInitialized)
        {
            var farOffset = new Vector3(
                (float)(_farRingOriginX - OriginXMeters),
                0f,
                (float)(_farRingOriginZ - OriginZMeters));
            _farRingMesh.Position = farOffset;
            _coniferImpostors.Position = farOffset;
            _decidImpostors.Position = farOffset;
        }
        return true;
    }

    private void RemoveInFlightForCoord(ChunkCoord coord)
    {
        if (_inFlight.Count == 0)
            return;
        _inFlightRemoveScratch.Clear();
        foreach (var key in _inFlight)
        {
            if (key.Coord == coord)
                _inFlightRemoveScratch.Add(key);
        }
        foreach (var key in _inFlightRemoveScratch)
            _inFlight.Remove(key);
    }

    /// <summary>Streams chunks around the survivor, prioritizes the look cone,
    /// triggers async LLM zone authoring, prepares chunks on background workers,
    /// and uploads completed meshes with a strict per-frame budget.</summary>
    public int RebuildLoadedChunks(
        TerrainWorld world, Vector3 lookForward, LlmWorldAuthor author,
        double timeScale, string weatherDesc, double airTempC,
        int radiusChunks = 2, bool includeFar = false)
    {
        (Meter px, Meter pz) = world.ProjectedPositionMeters;
        ChunkCoord center = ChunkCoord.FromWorld(px, pz);
        var toClear = new List<ChunkCoord>();
        foreach (ChunkCoord coord in _loaded.Keys)
        {
            if (radiusChunks <= 0)
            {
                toClear.Add(coord);
            }
            else
            {
                int dx = Math.Abs(coord.ChunkX - center.ChunkX);
                int dz = Math.Abs(coord.ChunkZ - center.ChunkZ);
                if (dx <= radiusChunks && dz <= radiusChunks)
                    toClear.Add(coord);
            }
        }
        foreach (ChunkCoord coord in toClear)
        {
            _loaded[coord].Root.QueueFree();
            _loaded.Remove(coord);
            RemoveInFlightForCoord(coord);
        }
        _readyPending.Clear();
        while (_readyQueue.TryDequeue(out _)) { }
        if (includeFar)
        {
            _farRingInitialized = false;
            _farRingInFlight = false;
            while (_readyFarRing.TryDequeue(out _)) { }
        }
        UpdateStreaming(world, lookForward, author, timeScale, weatherDesc, airTempC, immediateBootstrap: true);
        return toClear.Count;
    }

    public void UpdateStreaming(
        TerrainWorld world, Vector3 lookForward, LlmWorldAuthor author,
        double timeScale, string weatherDesc, double airTempC, bool immediateBootstrap = false)
    {
        (Meter px, Meter pz) = world.ProjectedPositionMeters;
        double playerX = px.Meters().ToDisplayDouble();
        double playerZ = pz.Meters().ToDisplayDouble();
        bool rebased = RebaseOriginIfNeeded(playerX, playerZ);

        if (_readyFarRing.TryDequeue(out PreparedFarRing readyFar))
        {
            _farRingInFlight = false;
            if (readyFar.Failed)
            {
                GD.PrintErr($"[TerrainStreamer3D] Far ring build failed: {readyFar.ErrorMessage}");
            }
            else if (Math.Abs(readyFar.OriginXMeters - OriginXMeters) < 0.01
                && Math.Abs(readyFar.OriginZMeters - OriginZMeters) < 0.01)
            {
                ApplyPreparedFarRing(readyFar);
            }
        }

        bool farRingOutOfDate = !_farRingInitialized
            || Math.Abs(_farRingOriginX - OriginXMeters) > 0.01
            || Math.Abs(_farRingOriginZ - OriginZMeters) > 0.01;
        if (farRingOutOfDate)
        {
            if (immediateBootstrap || !_farRingInitialized)
            {
                PreparedFarRing farData = PrepareFarRingData(world.Terrain, OriginXMeters, OriginZMeters);
                ApplyPreparedFarRing(farData);
                _farRingInitialized = true;
            }
            else if (rebased || !_farRingInFlight)
            {
                if (!_farRingInFlight)
                {
                    _farRingInFlight = true;
                    TerrainField terrain = world.Terrain;
                    double targetOx = OriginXMeters;
                    double targetOz = OriginZMeters;
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            if (_disposed)
                                return;
                            PreparedFarRing farData = PrepareFarRingData(terrain, targetOx, targetOz);
                            if (!_disposed)
                                _readyFarRing.Enqueue(farData);
                        }
                        catch (Exception ex)
                        {
                            if (!_disposed)
                            {
                                _readyFarRing.Enqueue(new PreparedFarRing
                                {
                                    OriginXMeters = targetOx,
                                    OriginZMeters = targetOz,
                                    Failed = true,
                                    ErrorMessage = ex.Message,
                                });
                            }
                        }
                    });
                }
            }
        }

        ChunkCoord center = ChunkCoord.FromWorld(px, pz);

        // 1. Unload distant chunk meshes (committed state remains safe in WorldChunkStore).
        _unloadScratch.Clear();
        float unloadSq = UnloadRadiusChunks * UnloadRadiusChunks;
        double chunkSize = WorldChunkStore.ChunkSizeMeters.Meters().ToDisplayDouble();
        bool hasPendingFarOrigin = _farRingInitialized
            && (Math.Abs(_farRingOriginX - OriginXMeters) > 0.01
                || Math.Abs(_farRingOriginZ - OriginZMeters) > 0.01);
        double holeGuardSq = (FarRingHoleRadiusM + 12.0) * (FarRingHoleRadiusM + 12.0);
        foreach (ChunkCoord coord in _loaded.Keys)
        {
            float dx = coord.ChunkX - center.ChunkX;
            float dz = coord.ChunkZ - center.ChunkZ;
            double cxWorld = (coord.ChunkX + 0.5) * chunkSize;
            double czWorld = (coord.ChunkZ + 0.5) * chunkSize;
            double relCx = cxWorld - OriginXMeters;
            double relCz = czWorld - OriginZMeters;
            bool guardsFarRingHole = relCx * relCx + relCz * relCz < holeGuardSq;
            if (hasPendingFarOrigin)
            {
                double oldRelCx = cxWorld - _farRingOriginX;
                double oldRelCz = czWorld - _farRingOriginZ;
                if (oldRelCx * oldRelCx + oldRelCz * oldRelCz < holeGuardSq)
                    guardsFarRingHole = true;
            }
            if (dx * dx + dz * dz > unloadSq && !guardsFarRingHole)
                _unloadScratch.Add(coord);
        }
        foreach (ChunkCoord coord in _unloadScratch)
        {
            _loaded[coord].Root.QueueFree();
            _loaded.Remove(coord);
            RemoveInFlightForCoord(coord);
        }

        // 2. Gather chunks to build or upgrade LOD, prioritized by proximity, border distance & look direction.
        _desiredChunks.Clear();
        _buildScratch.Clear();
        _llmScratch.Clear();
        Vector2 fwd2 = new Vector2(lookForward.X, lookForward.Z);
        if (fwd2.LengthSquared() > 1e-4f) fwd2 = fwd2.Normalized();
        float playerChunkX = (float)(playerX / chunkSize);
        float playerChunkZ = (float)(playerZ / chunkSize);

        if (immediateBootstrap)
        {
            var bootstrapCoords = new List<ChunkCoord>((LoadRadiusChunks * 2 + 1) * (LoadRadiusChunks * 2 + 1));
            for (int dz = -LoadRadiusChunks; dz <= LoadRadiusChunks; dz++)
            {
                for (int dx = -LoadRadiusChunks; dx <= LoadRadiusChunks; dx++)
                {
                    if (MathF.Sqrt(dx * dx + dz * dz) <= LoadMaxDistChunks)
                        bootstrapCoords.Add(new ChunkCoord(center.ChunkX + dx, center.ChunkZ + dz));
                }
            }
            world.Chunks.EnsureProceduralBatch(world.Terrain, bootstrapCoords);
        }

        for (int dz = -LoadRadiusChunks; dz <= LoadRadiusChunks; dz++)
        {
            for (int dx = -LoadRadiusChunks; dx <= LoadRadiusChunks; dx++)
            {
                float gridDist = MathF.Sqrt(dx * dx + dz * dz);
                if (gridDist > LoadMaxDistChunks) continue;

                var coord = new ChunkCoord(center.ChunkX + dx, center.ChunkZ + dz);
                float cdx = (coord.ChunkX + 0.5f) - playerChunkX;
                float cdz = (coord.ChunkZ + 0.5f) - playerChunkZ;
                float contDist = MathF.Sqrt(cdx * cdx + cdz * cdz);

                double chunkMinX = coord.ChunkX * chunkSize;
                double chunkMaxX = chunkMinX + chunkSize;
                double chunkMinZ = coord.ChunkZ * chunkSize;
                double chunkMaxZ = chunkMinZ + chunkSize;
                double borderDx = playerX < chunkMinX ? (chunkMinX - playerX) : (playerX > chunkMaxX ? (playerX - chunkMaxX) : 0.0);
                double borderDz = playerZ < chunkMinZ ? (chunkMinZ - playerZ) : (playerZ > chunkMaxZ ? (playerZ - chunkMaxZ) : 0.0);
                float borderDistM = (float)Math.Sqrt(borderDx * borderDx + borderDz * borderDz);

                bool hasLoaded = _loaded.TryGetValue(coord, out LoadedChunk existing);
                bool wantLod1 = contDist <= 1.55f
                    || borderDistM <= 28.0f
                    || (hasLoaded && existing.LodStepM == 1 && contDist <= 1.85f);
                bool wantLod2 = !wantLod1 && (contDist <= 3.10f
                    || (hasLoaded && existing.LodStepM <= 2 && contDist <= 3.35f));
                int targetLod = wantLod1 ? 1
                    : wantLod2 ? 2
                    : 8;

                world.Chunks.GetOrCreateProcedural(world.Terrain, coord);
                if (contDist <= LlmAuthorRadiusChunks && author is not null)
                {
                    bool hasFwd = fwd2.LengthSquared() > 0.1f;
                    float dot = (contDist > 1e-3f && hasFwd) ? fwd2.Dot(new Vector2(cdx, cdz) / contDist) : 0f;
                    bool inFront = contDist <= 1.25f || (hasFwd && dot > 0.25f);
                    if (inFront)
                    {
                        float priority = gridDist == 0f ? -10f : contDist - 0.8f * dot;
                        _llmScratch.Add((coord, priority));
                    }
                }

                int stateVersion = 0;
                if (targetLod < 16 && world.Chunks.TryGet(coord, out ChunkState state))
                    stateVersion = state.Version;

                _desiredChunks[coord] = (targetLod, stateVersion);

                bool isLodUpgrade = !hasLoaded || existing.LodStepM > targetLod;
                bool isVersionRebuildOnly = hasLoaded && existing.LodStepM == targetLod
                    && targetLod < 16 && existing.FeatureVersion != stateVersion;
                bool needsBuild = isLodUpgrade
                    || (hasLoaded && existing.LodStepM != targetLod)
                    || isVersionRebuildOnly;

                if (needsBuild)
                {
                    bool isNearLodUpgrade = isLodUpgrade && (contDist <= 1.75f || borderDistM <= 28.0f);
                    float coneBonus = contDist <= 1.25f ? -4.0f
                        : (contDist > 1e-3f && fwd2.LengthSquared() > 0.1f)
                            ? -1.6f * fwd2.Dot(new Vector2(cdx, cdz) / contDist)
                            : 0f;
                    // Strictly prioritize near LOD1/LOD2 upgrades ahead of distant chunks and LLM version rebuilds.
                    float tierBonus = (isNearLodUpgrade && targetLod == 1) ? -25.0f
                        : isNearLodUpgrade ? -16.0f
                        : isLodUpgrade ? -6.0f
                        : isVersionRebuildOnly ? 6.0f
                        : 0f;
                    _buildScratch.Add((coord, targetLod, stateVersion, contDist + coneBonus + tierBonus, isNearLodUpgrade));
                }
            }
        }

        if (author is not null && _llmScratch.Count > 0)
        {
            _llmScratch.Sort((a, b) => a.Priority.CompareTo(b.Priority));
            foreach (var (coord, _) in _llmScratch)
            {
                author.RequestChunkIfEligible(world.Terrain, world.Chunks, coord,
                    timeScale, weatherDesc, airTempC);
            }
        }

        _buildScratch.Sort((a, b) => a.Priority.CompareTo(b.Priority));

        if (immediateBootstrap)
        {
            int buildCount = _buildScratch.Count;
            var snapshots = new (ChunkCoord Coord, int TargetLod, int StateVersion, WorldFeature[] Features, BorderTreeSample[] BorderTrees)[buildCount];
            for (int i = 0; i < buildCount; i++)
            {
                var (coord, targetLod, stateVersion, _, _) = _buildScratch[i];
                WorldFeature[] featuresSnapshot = Array.Empty<WorldFeature>();
                if (targetLod < 16 && world.Chunks.TryGet(coord, out ChunkState state))
                    featuresSnapshot = state.Features.ToArray();
                BorderTreeSample[] borderTrees = CollectBorderTrees(world.Chunks, coord, targetLod);
                snapshots[i] = (coord, targetLod, stateVersion, featuresSnapshot, borderTrees);
            }

            var preparedAll = new PreparedChunk[buildCount];
            TerrainField bootstrapTerrain = world.Terrain;
            Parallel.For(0, buildCount, i =>
            {
                var s = snapshots[i];
                preparedAll[i] = PrepareChunkData(
                    bootstrapTerrain, s.Coord, s.TargetLod, s.StateVersion, s.Features, s.BorderTrees);
            });

            for (int i = 0; i < buildCount; i++)
                ApplyPreparedChunk(preparedAll[i]);

            int totalRoots = 0;
            int totalGrass = 0;
            foreach (LoadedChunk c in _loaded.Values)
            {
                if (c.LodStepM == 1)
                {
                    totalRoots += c.ExposedRootCount;
                    totalGrass += c.GrassTuftCount;
                }
            }
            GD.Print($"[TerrainStreamer3D] Bootstrap LOD1 totals: chunks={_loaded.Count}, exposedRoots={totalRoots}, grassTufts={totalGrass}");
            return;
        }

        // 3. Drain ready builds, prioritizing near LOD1 upgrades ahead of distant or LLM-version builds.
        while (_readyQueue.TryDequeue(out PreparedChunk dequeued))
        {
            _inFlight.Remove((dequeued.Coord, dequeued.LodStepM, dequeued.FeatureVersion));
            if (dequeued.Failed)
            {
                GD.PrintErr($"[TerrainStreamer3D] Background chunk ({dequeued.Coord.ChunkX},{dequeued.Coord.ChunkZ}) failed: {dequeued.ErrorMessage}");
                continue;
            }
            _readyPending.Add(dequeued);
        }

        for (int i = _readyPending.Count - 1; i >= 0; i--)
        {
            PreparedChunk cand = _readyPending[i];
            if (!_desiredChunks.TryGetValue(cand.Coord, out var desired)
                || desired.TargetLod != cand.LodStepM
                || desired.Version != cand.FeatureVersion)
            {
                _readyPending.RemoveAt(i);
                continue;
            }
            if (_loaded.TryGetValue(cand.Coord, out LoadedChunk cur)
                && cur.LodStepM == cand.LodStepM
                && (cand.LodStepM >= 16 || cur.FeatureVersion == cand.FeatureVersion))
            {
                _readyPending.RemoveAt(i);
            }
        }

        float BorderDistMeters(ChunkCoord coord)
        {
            double cMinX = coord.ChunkX * chunkSize;
            double cMaxX = cMinX + chunkSize;
            double cMinZ = coord.ChunkZ * chunkSize;
            double cMaxZ = cMinZ + chunkSize;
            double bDx = playerX < cMinX ? (cMinX - playerX) : (playerX > cMaxX ? (playerX - cMaxX) : 0.0);
            double bDz = playerZ < cMinZ ? (cMinZ - playerZ) : (playerZ > cMaxZ ? (playerZ - cMaxZ) : 0.0);
            return (float)Math.Sqrt(bDx * bDx + bDz * bDz);
        }

        float ReadyUploadScore(PreparedChunk p)
        {
            float pdx = (p.Coord.ChunkX + 0.5f) - playerChunkX;
            float pdz = (p.Coord.ChunkZ + 0.5f) - playerChunkZ;
            float pDist = MathF.Sqrt(pdx * pdx + pdz * pdz);
            float pBorderM = BorderDistMeters(p.Coord);
            bool loaded = _loaded.TryGetValue(p.Coord, out LoadedChunk cur);
            bool upgrade = !loaded || cur.LodStepM > p.LodStepM;
            bool isNear = pDist <= 1.75f || pBorderM <= 28.0f;
            bool nearLod1Upgrade = upgrade && p.LodStepM == 1 && isNear;
            float bonus = nearLod1Upgrade ? -25.0f
                : (upgrade && isNear) ? -15.0f
                : upgrade ? -5.0f
                : 6.0f;
            return pDist + bonus;
        }

        if (_readyPending.Count > 1)
            _readyPending.Sort((a, b) => ReadyUploadScore(a).CompareTo(ReadyUploadScore(b)));

        int uploads = 0;
        while (_readyPending.Count > 0)
        {
            PreparedChunk ready = _readyPending[0];
            float pdx = (ready.Coord.ChunkX + 0.5f) - playerChunkX;
            float pdz = (ready.Coord.ChunkZ + 0.5f) - playerChunkZ;
            float pDist = MathF.Sqrt(pdx * pdx + pdz * pdz);
            float pBorderM = BorderDistMeters(ready.Coord);
            bool loaded = _loaded.TryGetValue(ready.Coord, out LoadedChunk cur);
            bool isNearLod1Upgrade = (!loaded || cur.LodStepM > ready.LodStepM)
                && ready.LodStepM == 1
                && (pDist <= 1.75f || pBorderM <= 28.0f);
            bool isTiny = ready.LodStepM >= 8;

            if (uploads >= MaxUploadsPerFrame && !isTiny && !isNearLod1Upgrade)
                break;
            if (uploads >= 2)
                break;

            _readyPending.RemoveAt(0);
            ApplyPreparedChunk(ready);
            uploads++;
            if (!isTiny && !isNearLod1Upgrade)
                break;
        }

        // 4. Dispatch highest-priority builds, reserving 1 background slot exclusively for near LOD upgrades
        //    so LLM version rebuilds can never starve an adjacent LOD1/LOD2 chunk across a creek.
        foreach (var (coord, targetLod, stateVersion, _, isNearLodUpgrade) in _buildScratch)
        {
            int inFlightNow = Volatile.Read(ref _inFlightCount);
            if (inFlightNow >= MaxConcurrentBackgroundBuilds)
                break;
            if (!isNearLodUpgrade && inFlightNow >= MaxConcurrentBackgroundBuilds - 1)
                continue;

            var key = (coord, targetLod, stateVersion);
            if (_inFlight.Contains(key))
                continue;

            WorldFeature[] featuresSnapshot = Array.Empty<WorldFeature>();
            if (targetLod < 16 && world.Chunks.TryGet(coord, out ChunkState state))
                featuresSnapshot = state.Features.ToArray();

            BorderTreeSample[] borderTrees = CollectBorderTrees(world.Chunks, coord, targetLod);
            _inFlight.Add(key);
            Interlocked.Increment(ref _inFlightCount);
            TerrainField terrain = world.Terrain;

            _ = Task.Run(() =>
            {
                try
                {
                    if (_disposed)
                        return;
                    PreparedChunk prepared = PrepareChunkData(
                        terrain, coord, targetLod, stateVersion, featuresSnapshot, borderTrees);
                    if (!_disposed)
                        _readyQueue.Enqueue(prepared);
                }
                catch (Exception ex)
                {
                    if (!_disposed)
                    {
                        _readyQueue.Enqueue(new PreparedChunk
                        {
                            Coord = coord,
                            LodStepM = targetLod,
                            FeatureVersion = stateVersion,
                            Failed = true,
                            ErrorMessage = ex.Message,
                        });
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _inFlightCount);
                }
            });
        }
    }

    private void ApplyPreparedChunk(PreparedChunk prepared)
    {
        (Meter ox, Meter oz) = prepared.Coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = prepared.Verts;
        arrays[(int)Mesh.ArrayType.Normal] = prepared.Normals;
        arrays[(int)Mesh.ArrayType.Tangent] = prepared.Tangents;
        arrays[(int)Mesh.ArrayType.Color] = prepared.Colors;
        arrays[(int)Mesh.ArrayType.TexUV] = prepared.Uvs;
        arrays[(int)Mesh.ArrayType.TexUV2] = prepared.Uvs2;
        arrays[(int)Mesh.ArrayType.Custom0] = prepared.Custom0;
        arrays[(int)Mesh.ArrayType.Index] = prepared.Indices;

        Mesh.ArrayFormat flags = (Mesh.ArrayFormat)(
            ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift)
            | (long)Mesh.ArrayFormat.FormatCustom0);

        var terrainMesh = new ArrayMesh();
        terrainMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, null, null, flags);

        if (!_loaded.TryGetValue(prepared.Coord, out LoadedChunk entry))
        {
            var root = new Node3D
            {
                Position = WorldToLocal(minX, 0.0, minZ),
            };
            var meshNode = new MeshInstance3D
            {
                MaterialOverride = _assets.TerrainMaterial,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
            };
            var featuresRoot = new Node3D();
            root.AddChild(meshNode);
            root.AddChild(featuresRoot);
            AddChild(root);

            entry = new LoadedChunk
            {
                Coord = prepared.Coord,
                Root = root,
                TerrainMesh = meshNode,
                FeaturesRoot = featuresRoot,
            };
            _loaded[prepared.Coord] = entry;
        }

        entry.TerrainMesh.Mesh = terrainMesh;
        entry.GridHeights = prepared.GridHeights;
        entry.LodStepM = prepared.LodStepM;

        foreach (Node child in entry.FeaturesRoot.GetChildren())
            child.QueueFree();

        foreach (PreparedBucket b in prepared.FeatureBuckets)
        {
            AddMultiMeshBucket(
                entry.FeaturesRoot, b.Mesh, b.Material, b.Transforms,
                castShadow: b.CastShadow,
                visibilityRangeEndM: b.VisibilityRangeEndM,
                visibilityRangeEndMarginM: b.VisibilityRangeEndMarginM,
                lodBias: b.LodBias);
        }

        if (prepared.LakeVerts != null && prepared.LakeIndices != null
            && prepared.LakeIndices.Length > 0 && WildernessAssets.HydrologyWaterMaterial != null)
        {
            var lakeArrays = new global::Godot.Collections.Array();
            lakeArrays.Resize((int)Mesh.ArrayType.Max);
            lakeArrays[(int)Mesh.ArrayType.Vertex] = prepared.LakeVerts;
            lakeArrays[(int)Mesh.ArrayType.Normal] = prepared.LakeNormals;
            lakeArrays[(int)Mesh.ArrayType.Custom0] = prepared.LakeCustom0;
            lakeArrays[(int)Mesh.ArrayType.TexUV] = prepared.LakeUvs;
            lakeArrays[(int)Mesh.ArrayType.TexUV2] = prepared.LakeUvs2;
            lakeArrays[(int)Mesh.ArrayType.Index] = prepared.LakeIndices;

            var lakeMesh = new ArrayMesh();
            lakeMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, lakeArrays, null, null, flags);
            var lakeInst = new MeshInstance3D
            {
                Name = "HydrologyLake",
                Mesh = lakeMesh,
                MaterialOverride = WildernessAssets.HydrologyWaterMaterial,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            entry.FeaturesRoot.AddChild(lakeInst);
        }

        if (prepared.StreamVerts != null && prepared.StreamIndices != null
            && prepared.StreamIndices.Length > 0 && WildernessAssets.HydrologyStreamMaterial != null)
        {
            var streamArrays = new global::Godot.Collections.Array();
            streamArrays.Resize((int)Mesh.ArrayType.Max);
            streamArrays[(int)Mesh.ArrayType.Vertex] = prepared.StreamVerts;
            streamArrays[(int)Mesh.ArrayType.Normal] = prepared.StreamNormals;
            streamArrays[(int)Mesh.ArrayType.Tangent] = prepared.StreamTangents;
            streamArrays[(int)Mesh.ArrayType.Custom0] = prepared.StreamCustom0;
            streamArrays[(int)Mesh.ArrayType.TexUV] = prepared.StreamUvs;
            streamArrays[(int)Mesh.ArrayType.TexUV2] = prepared.StreamUvs2;
            streamArrays[(int)Mesh.ArrayType.Index] = prepared.StreamIndices;

            var streamMesh = new ArrayMesh();
            streamMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, streamArrays, null, null, flags);
            var streamInst = new MeshInstance3D
            {
                Name = "HydrologyStream",
                Mesh = streamMesh,
                MaterialOverride = WildernessAssets.HydrologyStreamMaterial,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            entry.FeaturesRoot.AddChild(streamInst);
        }

        entry.ExposedRootCount = prepared.ExposedRootCount;
        entry.GrassTuftCount = prepared.GrassTuftCount;
        entry.FeatureVersion = prepared.LodStepM >= 16 ? -1 : prepared.FeatureVersion;
    }

    private static BorderTreeSample[] CollectBorderTrees(WorldChunkStore chunks, ChunkCoord coord, int targetLod)
    {
        if (targetLod > 2)
            return Array.Empty<BorderTreeSample>();

        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();
        double chunkSize = WorldChunkStore.ChunkSizeMeters.Meters().ToDisplayDouble();
        double maxX = minX + chunkSize;
        double maxZ = minZ + chunkSize;
        const double marginM = 5.5;
        var list = new List<BorderTreeSample>();

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dz == 0)
                    continue;
                var neighborCoord = new ChunkCoord(coord.ChunkX + dx, coord.ChunkZ + dz);
                if (!chunks.TryGet(neighborCoord, out ChunkState neighborState))
                    continue;

                foreach (WorldFeature f in neighborState.Features)
                {
                    if (f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree))
                        continue;
                    float h = (float)f.HeightMeters.Meters().ToDisplayDouble();
                    if (h < 4.5f)
                        continue;

                    double wx = f.XMeters.Meters().ToDisplayDouble();
                    double wz = f.ZMeters.Meters().ToDisplayDouble();
                    double dxBox = wx < minX ? minX - wx : (wx > maxX ? wx - maxX : 0.0);
                    double dzBox = wz < minZ ? minZ - wz : (wz > maxZ ? wz - maxZ : 0.0);
                    if (dxBox * dxBox + dzBox * dzBox > marginM * marginM)
                        continue;

                    list.Add(new BorderTreeSample
                    {
                        LocalX = (float)(wx - minX),
                        LocalZ = (float)(wz - minZ),
                        HeightM = h,
                        IsConifer = f.Kind == FeatureKind.ConiferTree,
                    });
                }
            }
        }

        return list.Count == 0 ? Array.Empty<BorderTreeSample>() : list.ToArray();
    }

    private PreparedChunk PrepareChunkData(
        TerrainField terrain, ChunkCoord coord, int lodStepM, int featureVersion,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees)
    {
        double size = WorldChunkStore.ChunkSizeMeters.Meters().ToDisplayDouble();
        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();

        var prepared = new PreparedChunk
        {
            Coord = coord,
            LodStepM = lodStepM,
            FeatureVersion = featureVersion,
        };

        PrepareTerrainChunkArrays(
            terrain,
            minX,
            minZ,
            (int)size,
            lodStepM,
            lodStepM <= 2 ? featuresSnapshot : null!,
            borderTrees,
            prepared);

        if (lodStepM >= 16)
        {
            prepared.FeatureVersion = -1;
            return prepared;
        }

        PrepareChunkFeatures(terrain, coord, lodStepM, featuresSnapshot, borderTrees, prepared, minX, minZ);
        return prepared;
    }

    private void PrepareChunkFeatures(
        TerrainField terrain, ChunkCoord coord, int lodStepM,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, PreparedChunk prepared, double minX, double minZ)
    {
        var buckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var rootBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var waterBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var monolithFootprints = new List<(float X, float Z, float Radius)>(16);

        bool splitSubCells = lodStepM == 1;
        bool distantLod = lodStepM >= 8;

        // Populate ground cover & giant rockfall monoliths FIRST so we record all giant boulder
        // footprints and prevent any tree, snag, deadfall log, or brush patch from poking through solid rock!
        if (lodStepM == 1)
        {
            bool hasStandingWater = prepared.LakeIndices != null && prepared.LakeIndices.Length > 0;
            PopulateHeroGroundCover(
                terrain, coord, prepared.GridHeights, prepared.GridSurfaces, hasStandingWater,
                featuresSnapshot, borderTrees, minX, minZ,
                prepared.FeatureBuckets, out int grassCount, monolithFootprints);
            prepared.GrassTuftCount = grassCount;
        }
        else
        {
            prepared.GrassTuftCount = 0;
            if (lodStepM == 2 || lodStepM == 4 || lodStepM == 8)
            {
                PopulateNearAlpineOutcrops(
                    terrain, coord, prepared.GridHeights, lodStepM, minX, minZ, prepared.FeatureBuckets, monolithFootprints);
            }
            if (lodStepM == 2)
            {
                PopulateMidRangeUnderstory(
                    terrain, coord, prepared.GridHeights, lodStepM, minX, minZ, prepared.FeatureBuckets);
            }
        }

        foreach (WorldFeature f in featuresSnapshot)
        {
            if (distantLod && f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree
                or FeatureKind.Boulder or FeatureKind.RockOverhang))
                continue;

            float h = (float)f.HeightMeters.Meters().ToDisplayDouble();
            if (distantLod && f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree && h < 5.0f)
                continue;

            float lx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
            float lz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
            if (monolithFootprints.Count > 0
                && f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.DeadfallLog or FeatureKind.BrushPatch
                && IsInsideRockFootprint(monolithFootprints, lx, lz, 0.94f))
                continue;
            if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.BrushPatch
                && WorldChunkStore.IsWaterOrCarvedBedForWoody(terrain, f.XMeters, f.ZMeters))
                continue;
            if (f.Kind == FeatureKind.DeciduousTree
                && !WorldChunkStore.IsAspenSiteClearOfRockslide(terrain, f.XMeters, f.ZMeters))
                continue;
            if (f.Kind is FeatureKind.TrailCairn or FeatureKind.AnimalSign or FeatureKind.RockOverhang
                && terrain.WaterAt(f.XMeters, f.ZMeters).IsSubmerged)
                continue;
            if (f.Kind == FeatureKind.Boulder && h > 1.8f
                && IsNearSubmergedWater(terrain, f.XMeters.Meters().ToDisplayDouble(), f.ZMeters.Meters().ToDisplayDouble(), 1.5f))
                continue;
            float y = SampleChunkOrTerrainHeight(
                prepared.GridHeights, lodStepM, terrain, lx, lz, f.XMeters, f.ZMeters);

            var rootXform = new Transform3D(
                Basis.FromEuler(new Vector3(
                    (float)f.LeanFrac.ToDisplayDouble() * 0.55f,
                    (float)f.YawRadians.ToDisplayDouble(),
                    0f)),
                new Vector3(lx, y, lz));

            float s = (float)f.ScaleFrac.ToDisplayDouble();
            float dead = (float)f.DeadnessFrac.ToDisplayDouble();
            uint hash = StableHash(f.Id);

            switch (f.Kind)
            {
                case FeatureKind.ConiferTree:
                {
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    if (lodStepM > 1)
                        slope = MathF.Max(slope, SampleChunkGridTriangleSlope(prepared.GridHeights, lodStepM, lx, lz));
                    float radialJitter = 0.85f + (hash & 0xFFu) / 255.0f * 0.30f;

                    WildernessAssets.MeshAsset treeAsset;
                    if (dead > 0.72f)
                    {
                        treeAsset = _assets.DeadSnag;
                    }
                    else if (h < 6.5f && _assets.ConiferSapling != null && (hash & 1u) == 0u)
                    {
                        treeAsset = _assets.ConiferSapling;
                    }
                    else if (_assets.ConiferTreeVariants.Length >= 3)
                    {
                        float specRoll = ((hash >> 2) & 0xFFu) / 255.0f;
                        int variantIdx = y < 128.0f
                            ? (specRoll < 0.55f ? 1 : (specRoll < 0.92f ? 0 : 2))
                            : (specRoll < 0.50f ? 1 : (specRoll < 0.82f ? 0 : 2));
                        treeAsset = _assets.ConiferTreeVariants[variantIdx];
                    }
                    else if (_assets.ConiferTreeVariants.Length >= 2)
                    {
                        float specRoll = ((hash >> 2) & 0xFFu) / 255.0f;
                        treeAsset = _assets.ConiferTreeVariants[specRoll < 0.80f ? 0 : 1];
                    }
                    else if (_assets.ConiferTreeVariants.Length == 1)
                    {
                        treeAsset = _assets.ConiferTreeVariants[0];
                    }
                    else
                    {
                        treeAsset = _assets.ConiferTree;
                    }
                    string coniferSurf = terrain.SurfaceAt(f.XMeters, f.ZMeters);
                    bool isHarshSite = coniferSurf == "gravel" || slope > 0.32f;
                    float leanScale = isHarshSite ? 0.65f : (y >= 128.0f ? 0.45f : 0.24f);
                    float leanRad = (float)f.LeanFrac.ToDisplayDouble() * leanScale;
                    Basis treeBasis;
                    if (isHarshSite && slope > 0.04f)
                    {
                        float downhillTilt = Math.Clamp(MathF.Max(leanRad, 0.26f), 0.26f, 0.49f);
                        float downhillYaw = MathF.Atan2(-gx, -gz) + (((hash >> 12) & 0xFFu) / 255.0f - 0.5f) * 0.45f;
                        treeBasis = Basis.FromEuler(new Vector3(downhillTilt, downhillYaw, 0f))
                            * Basis.FromEuler(new Vector3(0f, (float)f.YawRadians.ToDisplayDouble(), 0f));
                    }
                    else
                    {
                        treeBasis = Basis.FromEuler(new Vector3(
                            leanRad,
                            (float)f.YawRadians.ToDisplayDouble(),
                            0f));
                    }
                    float aboveGroundH = MathF.Max(0.2f, treeAsset.NativeHeightM - treeAsset.RootPlungeM);
                    float scaleY = h / aboveGroundH;
                    float sinkY = -(treeAsset.RootPlungeM * scaleY) - (distantLod
                        ? (0.55f + slope * 0.75f)
                        : (0.22f + slope * 0.28f));
                    var treeXform = new Transform3D(treeBasis, new Vector3(lx, y + sinkY, lz));
                    float scaleXZ = scaleY * radialJitter;
                    AddCellAssetToBuckets(buckets, lx, lz, treeAsset, treeXform * ScaledLocal(
                        Vector3.Zero, Vector3.Zero, new Vector3(scaleXZ, scaleY, scaleXZ)), splitSubCells);
                    // Selective exposed surface roots on mature conifers (slopes & ~28% of flat stands),
                    // independent of AspenRootsEnabled so aspens stay clean while pines keep real root knuckles.
                    if (slope > 0.14f || (hash % 10u) < 3u)
                        AddTreeRootsIfMature(rootBuckets, terrain, coord, prepared.GridHeights, f, treeAsset.RootBarkMaterial, lx, y, lz, h, hash, lodStepM);
                    break;
                }
                case FeatureKind.DeciduousTree:
                {
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    if (lodStepM > 1)
                        slope = MathF.Max(slope, SampleChunkGridTriangleSlope(prepared.GridHeights, lodStepM, lx, lz));
                    float radialJitter = 0.85f + ((hash >> 8) & 0xFFu) / 255.0f * 0.30f;

                    WildernessAssets.MeshAsset treeAsset;
                    if (_assets.DeciduousTreeVariants.Length >= 2)
                    {
                        int variantIdx = (int)((hash >> 4) & 1u);
                        treeAsset = _assets.DeciduousTreeVariants[variantIdx];
                    }
                    else if (_assets.DeciduousTreeVariants.Length == 1)
                    {
                        treeAsset = _assets.DeciduousTreeVariants[0];
                    }
                    else
                    {
                        treeAsset = _assets.DeciduousTree;
                    }
                    const float leanScale = 0.18f;
                    Basis treeBasis = Basis.FromEuler(new Vector3(
                        (float)f.LeanFrac.ToDisplayDouble() * leanScale,
                        (float)f.YawRadians.ToDisplayDouble(),
                        0f));
                    float aboveGroundH = MathF.Max(0.2f, treeAsset.NativeHeightM - treeAsset.RootPlungeM);
                    float scaleY = h / aboveGroundH;
                    float sinkY = -(treeAsset.RootPlungeM * scaleY) - (distantLod
                        ? (0.55f + slope * 0.75f)
                        : (0.22f + slope * 0.28f));
                    var treeXform = new Transform3D(treeBasis, new Vector3(lx, y + sinkY, lz));
                    float scaleXZ = scaleY * radialJitter;
                    AddCellAssetToBuckets(buckets, lx, lz, treeAsset, treeXform * ScaledLocal(
                        Vector3.Zero, Vector3.Zero, new Vector3(scaleXZ, scaleY, scaleXZ)), splitSubCells);
                    // Selective exposed surface roots on mature conifers (slopes & ~28% of flat stands),
                    // independent of AspenRootsEnabled so aspens stay clean while pines keep real root knuckles.
                    if (slope > 0.14f || (hash % 10u) < 3u)
                        AddTreeRootsIfMature(rootBuckets, terrain, coord, prepared.GridHeights, f, treeAsset.RootBarkMaterial, lx, y, lz, h, hash, lodStepM);
                    break;
                }
                case FeatureKind.DeadfallLog:
                {
                    WildernessAssets.MeshAsset logAsset = (hash & 1u) == 0u
                        ? _assets.DeadTreeTrunk
                        : _assets.DeadTreeTrunk02;

                    float yaw = (float)f.YawRadians.ToDisplayDouble();
                    float targetLenM = Math.Clamp(3.6f * s, 3.0f, 4.5f);
                    float halfLen = targetLenM * 0.44f;
                    double wx = f.XMeters.Meters().ToDisplayDouble();
                    double wz = f.ZMeters.Meters().ToDisplayDouble();
                    float rx = MathF.Cos(yaw);
                    float rz = -MathF.Sin(yaw);

                    // Sample terrain at both endpoints so deadfall logs pitch along the real slope chord
                    // and never hover in midair over convex banks or hillsides.
                    float yA = SampleHeroWorldHeight(prepared.GridHeights, lodStepM, terrain, minX, minZ, wx - rx * halfLen, wz - rz * halfLen);
                    float yB = SampleHeroWorldHeight(prepared.GridHeights, lodStepM, terrain, minX, minZ, wx + rx * halfLen, wz + rz * halfLen);
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    Vector3 up = new Vector3(
                        -(float)dhdx.ToDisplayDouble(),
                        1.0f,
                        -(float)dhdz.ToDisplayDouble()).Normalized();

                    Vector3 chord = new Vector3(rx * 2.0f * halfLen, yB - yA, rz * 2.0f * halfLen);
                    Vector3 dir = chord.LengthSquared() > 1e-6f
                        ? chord.Normalized()
                        : up.Cross(Vector3.Right).Normalized();

                    Basis basis = AlignLongestAxisToSlope(logAsset.NativeSizeM, dir, up, out float nativeLenM);
                    float scale = targetLenM / MathF.Max(0.1f, nativeLenM);
                    float midY = MathF.Min(y, 0.5f * (yA + yB));
                    float crownGap = MathF.Max(0f, y - 0.5f * (yA + yB));
                    float logEmbed = 0.28f * scale * logAsset.NativeHeightM;
                    Vector3 pos = new Vector3(lx, midY - 0.08f - crownGap * 0.45f, lz) - up * logEmbed;
                    AddCellAssetToBuckets(buckets, lx, lz, logAsset, new Transform3D(
                        basis * Basis.Identity.Scaled(new Vector3(scale, scale, scale)),
                        pos), splitSubCells);
                    break;
                }
                case FeatureKind.Boulder:
                {
                    WildernessAssets.MeshAsset rockAsset = _assets.BoulderVariants.Length > 0
                        ? _assets.BoulderVariants[(int)(hash % (uint)_assets.BoulderVariants.Length)]
                        : _assets.Boulder01;
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    float targetH = MathF.Max(0.55f, h);
                    float maxSpanScale = (targetH * 2.4f) / MathF.Max(0.05f, rockAsset.NativeSpanM);
                    float scale = MathF.Min(targetH / MathF.Max(0.05f, rockAsset.NativeHeightM), maxSpanScale);
                    float worldH = scale * rockAsset.NativeHeightM;
                    float xzScale = scale * (0.90f + ((hash >> 4) & 0x1Fu) / 31.0f * 0.25f);
                    float worldSpan = xzScale * rockAsset.NativeSpanM;
                    float embedFrac = Math.Clamp(0.46f + ((hash >> 9) & 0x1Fu) / 31.0f * 0.12f + Tuning.RockSinkFracOffset, 0.30f, 0.72f);
                    float slopeSink = slope * 0.48f * MathF.Max(worldH, worldSpan * 0.55f);
                    AddCellAssetToBuckets(buckets, lx, lz, rockAsset, rootXform * ScaledLocal(
                        new Vector3(0f, -embedFrac * worldH - slopeSink, 0f),
                        Vector3.Zero,
                        new Vector3(xzScale, scale, xzScale)), splitSubCells);
                    break;
                }
                case FeatureKind.RockOverhang:
                {
                    // Use solid closed 3D boulders/outcrops instead of open 1-sided RockFace01/02 cliff sheets!
                    WildernessAssets.MeshAsset faceAsset = (_assets.GraniteOutcropVariants != null && _assets.GraniteOutcropVariants.Length > 0 && (hash & 1u) == 0u)
                        ? _assets.GraniteOutcropVariants[0]
                        : _assets.Boulder01;
                    (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(f.XMeters, f.ZMeters);
                    float gx = (float)dhdx.ToDisplayDouble();
                    float gz = (float)dhdz.ToDisplayDouble();
                    float slope = MathF.Sqrt(gx * gx + gz * gz);
                    float targetH = MathF.Max(2.0f, h);
                    float scale = targetH / faceAsset.NativeHeightM;
                    AddCellAssetToBuckets(buckets, lx, lz, faceAsset, rootXform * ScaledLocal(
                        new Vector3(0f, -0.28f * targetH - slope * 0.35f * targetH, -0.35f * s),
                        new Vector3(Mathf.DegToRad(12f), 0f, 0f),
                        new Vector3(scale * 1.08f, scale, scale)), splitSubCells);
                    break;
                }
                case FeatureKind.BrushPatch:
                {
                    int count = 2 + (int)(hash & 1u);
                    for (int i = 0; i < count; i++)
                    {
                        uint subHash = StableHash($"{f.Id}_{i}");
                        uint pick = (subHash >> 2) % 3u;
                        WildernessAssets.MeshAsset brushAsset;
                        float scaleX;
                        float scaleY;
                        if (pick == 0u && _assets.ShrubVariants.Length > 0)
                        {
                            brushAsset = _assets.ShrubVariants[(int)((subHash >> 5) % (uint)_assets.ShrubVariants.Length)];
                            float targetH = Math.Clamp(h * (0.55f + (subHash & 0x1Fu) / 31.0f * 0.25f), 0.38f, 0.92f);
                            scaleY = targetH / MathF.Max(0.15f, brushAsset.NativeHeightM);
                            float xzSpread = 1.15f + (((subHash >> 10) & 0x1Fu) / 31.0f) * 0.20f;
                            scaleX = scaleY * xzSpread;
                        }
                        else if (pick == 1u && _assets.UnderstoryVariants.Length > 0)
                        {
                            brushAsset = _assets.UnderstoryVariants[(int)((subHash >> 5) % (uint)_assets.UnderstoryVariants.Length)];
                            float targetH = Math.Clamp(h * (0.20f + (subHash & 0x1Fu) / 31.0f * 0.15f), 0.14f, 0.32f);
                            float maxSpan = targetH * 1.45f;
                            scaleY = MathF.Min(
                                targetH / MathF.Max(0.03f, brushAsset.NativeHeightM),
                                maxSpan / MathF.Max(0.06f, brushAsset.NativeSpanM));
                            scaleX = scaleY;
                        }
                        else
                        {
                            brushAsset = _assets.DryBranches;
                            scaleY = Math.Clamp(0.85f * s, 0.65f, 1.25f) / brushAsset.NativeSpanM;
                            scaleX = scaleY;
                        }

                        float ang = i * 2.15f + ((subHash >> 8) & 0xFFu) / 255.0f * 0.9f;
                        float radius = (0.35f + ((subHash >> 16) & 0xFu) / 15.0f * 0.45f) * Math.Clamp(s, 0.7f, 1.3f);
                        float instYaw = ((subHash >> 20) & 0xFFu) / 255.0f * MathF.Tau;
                        float yOff = pick == 2u ? -0.065f : -0.03f;
                        AddCellAssetToBuckets(buckets, lx, lz, brushAsset, rootXform * ScaledLocal(
                            new Vector3(MathF.Cos(ang) * radius, yOff, MathF.Sin(ang) * radius),
                            new Vector3(0f, instYaw, 0f),
                            new Vector3(scaleX, scaleY, scaleX)), splitSubCells);
                    }
                    break;
                }
                case FeatureKind.WaterSeep:
                {
                    if (WildernessAssets.WaterSeepMesh == null || WildernessAssets.WaterSeepMaterial == null)
                        break;
                    float rRim = 1.45f * Math.Clamp(s, 0.8f, 1.3f) * Tuning.WaterRimRadiusMult;
                    float minRimY = float.PositiveInfinity;
                    for (int i = 0; i < 8; i++)
                    {
                        float ang = i * (MathF.Tau / 8.0f);
                        float px = lx + MathF.Cos(ang) * rRim;
                        float pz = lz + MathF.Sin(ang) * rRim;
                        float rimY = SampleChunkOrTerrainHeight(
                            prepared.GridHeights, lodStepM, terrain, px, pz,
                            Meter.Create(minX + px), Meter.Create(minZ + pz));
                        if (rimY < minRimY)
                            minRimY = rimY;
                    }
                    float waterY = minRimY + Tuning.WaterLevelOffsetM;
                    float waterScale = rRim * Tuning.WaterScaleMult;
                    var waterXform = new Transform3D(
                        Basis.FromEuler(new Vector3(0f, (float)f.YawRadians.ToDisplayDouble(), 0f))
                            * Basis.Identity.Scaled(new Vector3(waterScale, 1.0f, waterScale)),
                        new Vector3(lx, waterY, lz));
                    AddCellBucket(
                        waterBuckets, lx, lz,
                        WildernessAssets.WaterSeepMesh, WildernessAssets.WaterSeepMaterial,
                        waterXform, splitSubCells);
                    break;
                }
                case FeatureKind.TrailCairn:
                {
                    float yCursor = -0.03f * s;
                    for (int i = 0; i < 3; i++)
                    {
                        float stoneH = (0.34f - i * 0.08f) * s;
                        float scale = stoneH / _assets.Boulder01.NativeHeightM;
                        AddCellAssetToBuckets(buckets, lx, lz, _assets.Boulder01, rootXform * ScaledLocal(
                            new Vector3(0f, yCursor, 0f),
                            new Vector3(0f, i * 1.35f, 0f),
                            new Vector3(scale * 1.15f, scale * 0.85f, scale * 1.05f)), splitSubCells);
                        yCursor += stoneH * 0.72f;
                    }
                    break;
                }
                case FeatureKind.AnimalSign:
                {
                    for (int i = 0; i < 4; i++)
                    {
                        AddCellBucket(buckets, lx, lz, _trackMesh, _trackMat, rootXform * ScaledLocal(
                            new Vector3(i % 2 == 0 ? -0.18f : 0.18f, 0.02f, i * 0.55f - 0.8f),
                            Vector3.Zero,
                            Vector3.One), splitSubCells);
                    }
                    break;
                }
            }
        }

        bool castShadow = lodStepM == 1;
        float visibilityRangeEndM = lodStepM >= 8 ? 340.0f
            : lodStepM == 2 ? 220.0f
            : 0f;
        float visibilityRangeEndMarginM = lodStepM >= 8 ? 25.0f : 0f;
        float featureLodBias = lodStepM == 1 ? 0.24f
            : lodStepM == 2 ? 0.14f
            : 0.08f;

        AppendBuckets(
            prepared.FeatureBuckets, buckets,
            castShadow: castShadow,
            visibilityRangeEndM: visibilityRangeEndM,
            visibilityRangeEndMarginM: visibilityRangeEndMarginM,
            lodBias: featureLodBias);

        AppendBuckets(
            prepared.FeatureBuckets, waterBuckets,
            castShadow: false,
            visibilityRangeEndM: visibilityRangeEndM,
            visibilityRangeEndMarginM: visibilityRangeEndMarginM,
            lodBias: featureLodBias);

        int chunkRootCount = 0;
        foreach (var kv in rootBuckets)
            chunkRootCount += kv.Value.Count;
        AppendBuckets(
            prepared.FeatureBuckets, rootBuckets,
            castShadow: true,
            visibilityRangeEndM: 52.0f,
            visibilityRangeEndMarginM: 10.0f,
            lodBias: 0.35f);
        prepared.ExposedRootCount = chunkRootCount;
    }

    private static float SampleChunkOrTerrainHeight(
        float[] gridHeights, int lodStepM, TerrainField terrain, float lx, float lz, Meter xm, Meter zm)
    {
        if (gridHeights != null && lodStepM > 0)
        {
            int cells = Math.Max(1, 64 / lodStepM);
            int vSide = cells + 1;
            if (gridHeights.Length == vSide * vSide && lx >= 0f && lx <= 64f && lz >= 0f && lz <= 64f)
                return SampleChunkGridTriangleHeight(gridHeights, lodStepM, lx, lz);
        }
        return (float)terrain.ElevationAt(xm, zm).Meters().ToDisplayDouble();
    }

    private void AddTreeRootsIfMature(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        TerrainField terrain, ChunkCoord coord, float[] gridHeights, WorldFeature tree,
        Material rootBarkMat, float lx, float y, float lz, float h, uint hash, int lodStepM)
    {
        if (lodStepM != 1 || h < Tuning.ConiferRootMinHeightM || y >= 145.0f)
            return;

        Mesh[] roots = WildernessAssets.ExposedRootVariants;
        if (roots == null || roots.Length == 0)
            return;

        (Meter ox, Meter oz) = coord.OriginMeters();
        double minX = ox.Meters().ToDisplayDouble();
        double minZ = oz.Meters().ToDisplayDouble();
        double tx = tree.XMeters.Meters().ToDisplayDouble();
        double tz = tree.ZMeters.Meters().ToDisplayDouble();

        bool isMedium = h < 8.5f;
        int rootCount = isMedium
            ? 3 + (int)(hash % 2u)
            : 4 + (int)(hash % 2u);
        int startVariant = (int)((hash >> 3) % (uint)roots.Length);
        float baseYaw = ((hash >> 10) & 0xFFu) / 255.0f * MathF.Tau;
        var rng = new Random((int)StableHash($"eroots_{tree.Id}"));

        for (int i = 0; i < rootCount; i++)
        {
            int idx = (startVariant + i) % roots.Length;
            float nativeLen = WildernessAssets.ExposedRootLengthsM[idx];
            float sXZ;
            float sY;
            if (isMedium)
            {
                float tMed = Mathf.Clamp((h - 5.8f) / (8.5f - 5.8f), 0.0f, 1.0f);
                sXZ = Mathf.Clamp(0.50f + 0.12f * tMed + (float)rng.NextDouble() * 0.04f, 0.50f, 0.66f);
                sY = sXZ * 0.82f;
            }
            else
            {
                float tMat = Mathf.Clamp((h - 8.5f) / 10.0f, 0.0f, 1.0f);
                sXZ = Mathf.Clamp(0.68f + 0.16f * tMat + (float)rng.NextDouble() * 0.08f, 0.68f, 0.92f);
                sY = sXZ * 0.86f;
            }
            sXZ *= Tuning.RootScaleMult;
            sY *= Tuning.RootScaleMult;
            float effLen = nativeLen * sXZ;

            float yaw = baseYaw + i * (MathF.Tau / rootCount) + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.45f;
            float dx = MathF.Sin(yaw);
            float dz = MathF.Cos(yaw);

            float rStart = (0.04f + (float)rng.NextDouble() * 0.06f) * sXZ;
            double sx = tx + dx * rStart;
            double sz = tz + dz * rStart;
            double midX = sx + dx * (effLen * 0.45);
            double midZ = sz + dz * (effLen * 0.45);
            double tipX = sx + dx * (effLen * 0.90);
            double tipZ = sz + dz * (effLen * 0.90);

            float hTrunk = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, tx, tz);
            float hStart = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, sx, sz);
            float hMid = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ);
            float hTip = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, tipX, tipZ);

            float mx0 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX - 0.3, midZ);
            float mx1 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX + 0.3, midZ);
            float mz0 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ - 0.3);
            float mz1 = SampleHeroWorldHeight(gridHeights, lodStepM, terrain, minX, minZ, midX, midZ + 0.3);
            Vector3 midNormal = new Vector3(-(mx1 - mx0) / 0.6f, 1.0f, -(mz1 - mz0) / 0.6f).Normalized();

            float yStart = Mathf.Max(hTrunk, hStart) + Tuning.RootStartYOffsetM;
            float yTip = hTip + Tuning.RootTipYOffsetM;
            float chordMid = 0.5f * (yStart + yTip);
            float gapMid = chordMid - hMid;
            if (gapMid > 0.04f)
            {
                float sink = Mathf.Min(gapMid * 0.70f, 0.12f);
                yStart -= sink;
                yTip -= sink;
            }

            Vector3 forward = new Vector3(dx * effLen * 0.90f, yTip - yStart, dz * effLen * 0.90f).Normalized();
            Vector3 upHint = (midNormal * 0.65f + Vector3.Up * 0.35f).Normalized();
            Vector3 right = upHint.Cross(forward);
            if (right.LengthSquared() < 1e-6f)
                right = Vector3.Right;
            right = right.Normalized();
            Vector3 up = forward.Cross(right).Normalized();

            var b = new Basis(right * sXZ, up * sY, forward * sXZ);
            var origin = new Vector3((float)(sx - minX), yStart, (float)(sz - minZ));
            AddCellBucket(buckets, lx, lz, roots[idx], rootBarkMat ?? null!, new Transform3D(b, origin));
        }
    }

    private static float SampleHeroWorldHeight(
        float[] gridHeights, int lodStepM, TerrainField terrain, double minX, double minZ, double wx, double wz)
    {
        float lx = (float)(wx - minX);
        float lz = (float)(wz - minZ);
        return SampleChunkOrTerrainHeight(gridHeights, lodStepM, terrain, lx, lz, Meter.Create(wx), Meter.Create(wz));
    }

    private const byte SurfGrass = 0;
    private const byte SurfDirt = 1;
    private const byte SurfRock = 2;
    private const byte SurfSnow = 3;
    private const byte SurfGravel = 4;
    private const byte SurfRoad = 5;
    private const byte SurfSand = 6;
    private const byte SurfMud = 7;

    private static byte EncodeSurface(string surf) => surf switch
    {
        "grass" => SurfGrass,
        "dirt" => SurfDirt,
        "rock" => SurfRock,
        "snow" => SurfSnow,
        "gravel" => SurfGravel,
        "road" => SurfRoad,
        "sand" => SurfSand,
        "mud" => SurfMud,
        _ => SurfGrass,
    };

    private void PopulateHeroGroundCover(
        TerrainField terrain, ChunkCoord coord, float[] gridHeights, byte[] cachedSurfaces, bool hasStandingWater,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, double minX, double minZ,
        List<PreparedBucket> outputBuckets, out int grassCount,
        List<(float X, float Z, float Radius)> monolithFootprints = null!)
    {
        var coverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var grassCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var wildflowerBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var shrubCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var stumpBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var twigBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var screeCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var largeScreeCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var cragCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var monolithBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var rockFootprints = new List<(float X, float Z, float Radius)>(64);
        const int chunkSpanM = 64;
        const int gridSide = chunkSpanM + 1;
        bool hasMounded = gridHeights != null && gridHeights.Length == gridSide * gridSide;
        bool hasCachedSurfs = cachedSurfaces != null && cachedSurfaces.Length == gridSide * gridSide;
        float[] heights = hasMounded ? gridHeights! : new float[gridSide * gridSide];
        byte[] surfaces = hasCachedSurfs ? cachedSurfaces! : new byte[gridSide * gridSide];
        var canopyShade = new float[gridSide * gridSide];
        var coniferShade = new float[gridSide * gridSide];
        var aspenShade = new float[gridSide * gridSide];

        float minElev = float.PositiveInfinity;
        float maxElev = float.NegativeInfinity;
        for (int iz = 0; iz < gridSide; iz++)
        {
            Meter zm = Meter.Create(minZ + iz);
            int row = iz * gridSide;
            for (int ix = 0; ix < gridSide; ix++)
            {
                Meter xm = Meter.Create(minX + ix);
                float hVal = hasMounded
                    ? heights[row + ix]
                    : (float)terrain.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                if (!hasMounded)
                    heights[row + ix] = hVal;
                if (hVal < minElev)
                    minElev = hVal;
                if (hVal > maxElev)
                    maxElev = hVal;
                if (!hasCachedSurfs)
                    surfaces[row + ix] = EncodeSurface(terrain.SurfaceAt(xm, zm));
            }
        }

        // Build per-vertex canopy shade masks separately for conifers and aspens (including neighbor border trees)
        // so conifer stands keep dark needle duff while sunlit aspen groves grow lush meadow grass.
        void AccumulateTreeShade(float fx, float fz, float fh, bool isConifer)
        {
            float canopyStrength = Math.Clamp(0.45f + fh * 0.04f, 0.55f, 0.95f);
            int x0 = Math.Max(0, (int)MathF.Floor(fx - 4.6f));
            int x1 = Math.Min(chunkSpanM, (int)MathF.Ceiling(fx + 4.6f));
            int z0 = Math.Max(0, (int)MathF.Floor(fz - 4.6f));
            int z1 = Math.Min(chunkSpanM, (int)MathF.Ceiling(fz + 4.6f));
            float[] speciesShade = isConifer ? coniferShade : aspenShade;
            for (int iz = z0; iz <= z1; iz++)
            {
                float dz = iz - fz;
                for (int ix = x0; ix <= x1; ix++)
                {
                    float dx = ix - fx;
                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                    if (dist >= 4.6f)
                        continue;
                    int idx = iz * gridSide + ix;
                    float add = SmoothFalloff(dist, 4.6f) * canopyStrength * 0.65f;
                    canopyShade[idx] = MathF.Min(1.0f, canopyShade[idx] + add);
                    speciesShade[idx] = MathF.Min(1.0f, speciesShade[idx] + add);
                }
            }
        }

        if (featuresSnapshot != null)
        {
            foreach (WorldFeature f in featuresSnapshot)
            {
                if (f.Kind is not (FeatureKind.ConiferTree or FeatureKind.DeciduousTree))
                    continue;
                float fh = (float)f.HeightMeters.Meters().ToDisplayDouble();
                if (fh < 4.5f)
                    continue;
                float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                AccumulateTreeShade(fx, fz, fh, f.Kind == FeatureKind.ConiferTree);
            }
        }
        if (borderTrees != null)
        {
            for (int i = 0; i < borderTrees.Length; i++)
            {
                BorderTreeSample bt = borderTrees[i];
                if (bt.HeightM >= 4.5f)
                    AccumulateTreeShade(bt.LocalX, bt.LocalZ, bt.HeightM, bt.IsConifer);
            }
        }

        if (maxElev > 85.0f)
        {
            AddAlpineBedrockOutcropRibs(
                cragCoverBuckets, largeScreeCoverBuckets, surfaces, heights,
                coord, minX, minZ, isHero: true, rockFootprints: rockFootprints);
        }

        // Giant glacial erratic boulders & rockfall piles occur from valley floors all the way up mountain slopes.
        AddWoodlandRockfallPiles(
            terrain, monolithBuckets, cragCoverBuckets, largeScreeCoverBuckets, screeCoverBuckets,
            shrubCoverBuckets, coverBuckets, twigBuckets, surfaces, heights,
            coord, minX, minZ, isHero: true, rockFootprints: rockFootprints, monolithFootprints: monolithFootprints,
            grassBuckets: grassCoverBuckets, coniferShade: coniferShade);

        if (featuresSnapshot != null)
        {
            foreach (WorldFeature f in featuresSnapshot)
            {
                if (f.Kind != FeatureKind.Boulder && f.Kind != FeatureKind.RockOverhang)
                    continue;
                float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                if (fx < -4.0f || fx > 68.0f || fz < -4.0f || fz > 68.0f)
                    continue;
                float fh = (float)f.HeightMeters.Meters().ToDisplayDouble();
                uint hash = StableHash(f.Id);
                if (f.Kind == FeatureKind.Boulder)
                {
                    WildernessAssets.MeshAsset rockAsset = _assets.BoulderVariants.Length > 0
                        ? _assets.BoulderVariants[(int)(hash % (uint)_assets.BoulderVariants.Length)]
                        : _assets.Boulder01;
                    float targetH = MathF.Max(0.55f, fh);
                    float maxSpanScale = (targetH * 2.4f) / MathF.Max(0.05f, rockAsset.NativeSpanM);
                    float scale = MathF.Min(targetH / MathF.Max(0.05f, rockAsset.NativeHeightM), maxSpanScale);
                    float xzScale = scale * (0.90f + ((hash >> 4) & 0x1Fu) / 31.0f * 0.25f);
                    float rockRadius = MathF.Max(0.35f, 0.5f * xzScale * rockAsset.NativeSpanM);
                    rockFootprints.Add((fx, fz, rockRadius));
                }
                else
                {
                    WildernessAssets.MeshAsset faceAsset = (_assets.GraniteOutcropVariants != null && _assets.GraniteOutcropVariants.Length > 0 && (hash & 1u) == 0u)
                        ? _assets.GraniteOutcropVariants[0]
                        : _assets.Boulder01;
                    float targetH = MathF.Max(2.0f, fh);
                    float scale = targetH / MathF.Max(0.05f, faceAsset.NativeHeightM);
                    float rockRadius = MathF.Max(0.60f, 0.5f * scale * 1.08f * faceAsset.NativeSpanM);
                    rockFootprints.Add((fx, fz, rockRadius));
                }
            }
        }

        // Pass 1: Object-anchored collar growth wrapping trees, boulders, overhangs, and deadfall logs.
        if (featuresSnapshot != null)
        {
            foreach (WorldFeature f in featuresSnapshot)
            {
                float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                if (fx < 0.1f || fx > 63.9f || fz < 0.1f || fz > 63.9f)
                    continue;
                if (monolithFootprints != null && monolithFootprints.Count > 0
                    && f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.DeadfallLog or FeatureKind.BrushPatch
                    && IsInsideRockFootprint(monolithFootprints, fx, fz, 0.94f))
                    continue;
                if (f.Kind is FeatureKind.ConiferTree or FeatureKind.DeciduousTree or FeatureKind.BrushPatch
                    && WorldChunkStore.IsWaterOrCarvedBedForWoody(terrain, f.XMeters, f.ZMeters))
                    continue;
                if (f.Kind == FeatureKind.DeciduousTree
                    && !WorldChunkStore.IsAspenSiteClearOfRockslide(terrain, f.XMeters, f.ZMeters))
                    continue;
                byte groundSurf = SampleCachedSurface(surfaces, fx, fz);
                if (groundSurf == SurfSnow || groundSurf == SurfRoad)
                    continue;

                float fh = (float)f.HeightMeters.Meters().ToDisplayDouble();
                var collarRng = new Random((int)StableHash($"collar_{f.Id}"));

                switch (f.Kind)
                {
                    case FeatureKind.ConiferTree:
                    case FeatureKind.DeciduousTree:
                    {
                        if (groundSurf == SurfRock) break;
                        if (f.Kind == FeatureKind.DeciduousTree)
                        {
                            int baseTufts = 5 + collarRng.Next(4);
                            for (int i = 0; i < baseTufts; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, 0.28f, 1.25f, collarRng, out float gx, out float gz))
                                    continue;
                                float gyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                                float gSpread = 1.75f + (float)collarRng.NextDouble() * 0.50f;
                                AddGrassTuftCover(grassCoverBuckets, heights, gx, gz, gyaw, collarRng,
                                    minHeightM: 0.28f, maxHeightM: 0.62f, xzSpread: gSpread, normalTilt: 0.45f,
                                    rockFootprints: rockFootprints);
                            }
                        }
                        if (fh < 4.5f) break;
                        if (f.Kind == FeatureKind.ConiferTree)
                        {
                            // Mature Colorado conifer drip-zone: fallen pine limbs, bark flakes, and small granite pebbles/cobbles
                            // instead of lush meadow grass right around the trunk base.
                            int pinePebbles = 4 + collarRng.Next(4);
                            for (int i = 0; i < pinePebbles; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, 0.45f, 2.55f, collarRng, out float rx, out float rz))
                                    continue;
                                float ryaw = (float)(collarRng.NextDouble() * MathF.Tau);
                                AddScreeRockCover(screeCoverBuckets, heights, rx, rz, ryaw, collarRng, 0.10f, 0.28f, sinkFrac: 0.56f);
                            }
                            int barkBits = 3 + collarRng.Next(3);
                            for (int i = 0; i < barkBits; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, 0.40f, 2.20f, collarRng, out float bkx, out float bkz))
                                    continue;
                                float bkyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                                AddBarkDebrisCover(coverBuckets, heights, bkx, bkz, bkyaw, collarRng);
                            }
                        }
                        else
                        {
                            int count = 6 + collarRng.Next(4);
                            for (int i = 0; i < count; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, 0.35f, 1.70f, collarRng, out float px, out float pz))
                                    continue;
                                AddCollarPlant(coverBuckets, twigBuckets, heights, px, pz, collarRng, includeBark: true, rockFootprints: rockFootprints);
                            }
                        }
                        int limbs = (f.Kind == FeatureKind.ConiferTree ? 3 : 2) + collarRng.Next(3);
                        for (int i = 0; i < limbs; i++)
                        {
                            if (!TryPickCollarPoint(surfaces, fx, fz, 0.65f, 2.40f, collarRng, out float lx2, out float lz2))
                                continue;
                            float lyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, lx2, lz2, lyaw, collarRng, 1.40f, 2.40f);
                        }
                        if (collarRng.NextDouble() < 0.45
                            && TryPickCollarPoint(surfaces, fx, fz, 0.85f, 1.65f, collarRng, out float bx, out float bz)
                            && !IsInsideRockFootprint(rockFootprints, bx, bz, 0.68f))
                        {
                            float yaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, bx, bz, yaw, collarRng,
                                minHeightM: 0.42f, maxHeightM: 0.88f, fastOnly: false, xzSpread: 1.20f);
                        }
                        if (_assets.ConiferSapling != null
                            && collarRng.NextDouble() < 0.26
                            && TryPickCollarPoint(surfaces, fx, fz, 0.90f, 2.10f, collarRng, out float sx, out float sz)
                            && !IsInsideRockFootprint(rockFootprints, sx, sz, 0.85f))
                        {
                            float syaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddSaplingCover(shrubCoverBuckets, heights, sx, sz, syaw, collarRng,
                                minHeightM: 0.75f, maxHeightM: 1.75f);
                        }
                        break;
                    }
                    case FeatureKind.Boulder:
                    {
                        SampleCachedSlope(heights, fx, fz, out float dhdx, out float dhdz);
                        float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
                        uint bHash = StableHash(f.Id);
                        WildernessAssets.MeshAsset bAsset = _assets.BoulderVariants.Length > 0
                            ? _assets.BoulderVariants[(int)(bHash % (uint)_assets.BoulderVariants.Length)]
                            : _assets.Boulder01;
                        float bTargetH = MathF.Max(0.55f, fh);
                        float bMaxSpanScale = (bTargetH * 2.4f) / MathF.Max(0.05f, bAsset.NativeSpanM);
                        float bScale = MathF.Min(bTargetH / MathF.Max(0.05f, bAsset.NativeHeightM), bMaxSpanScale);
                        float bXzScale = bScale * (0.90f + ((bHash >> 4) & 0x1Fu) / 31.0f * 0.25f);
                        float boulderRadius = MathF.Max(0.45f, 0.5f * bXzScale * bAsset.NativeSpanM);

                        AddOutcropSpallCluster(
                            screeCoverBuckets, largeScreeCoverBuckets, surfaces, heights,
                            fx, fz, MathF.Max(0.40f, boulderRadius * 0.70f), MathF.Max(1.30f, boulderRadius * 1.40f), collarRng);

                        if (groundSurf == SurfRock || groundSurf == SurfGravel || (groundSurf == SurfDirt && slope > 0.18f))
                            AddDownhillScreeApron(screeCoverBuckets, largeScreeCoverBuckets, surfaces, heights, fx, fz, dhdx, dhdz, collarRng);

                        if (groundSurf == SurfDirt || groundSurf == SurfGrass)
                        {
                            int companions = 2 + collarRng.Next(3);
                            for (int i = 0; i < companions; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, MathF.Max(1.20f, boulderRadius * 1.15f), MathF.Max(3.60f, boulderRadius * 2.40f), collarRng, out float rx, out float rz))
                                    continue;
                                float ryaw = (float)(collarRng.NextDouble() * MathF.Tau);
                                AddRockOutcropCover(cragCoverBuckets, heights, rx, rz, ryaw, collarRng,
                                    minSpanM: 0.45f, maxSpanM: 1.35f, sinkFrac: 0.48f,
                                    screeBuckets: screeCoverBuckets, largeScreeBuckets: largeScreeCoverBuckets, surfaces: surfaces,
                                    rockFootprints: rockFootprints);
                            }

                            int count = 5 + collarRng.Next(4);
                            float collarMin = MathF.Max(0.55f, boulderRadius * 0.85f);
                            float collarMax = MathF.Max(1.60f, boulderRadius * 1.35f);
                            for (int i = 0; i < count; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, fx, fz, collarMin, collarMax, collarRng, out float px, out float pz))
                                    continue;
                                AddCollarPlant(coverBuckets, twigBuckets, heights, px, pz, collarRng, includeBark: false, rockFootprints: rockFootprints);
                            }
                            if (collarRng.NextDouble() < 0.55
                                && TryPickCollarPoint(surfaces, fx, fz, MathF.Max(0.75f, boulderRadius * 0.90f), MathF.Max(1.65f, boulderRadius * 1.45f), collarRng, out float bx, out float bz)
                                && !IsInsideRockFootprint(rockFootprints, bx, bz, 0.68f))
                            {
                                float yaw = (float)(collarRng.NextDouble() * MathF.Tau);
                                AddShrubCover(shrubCoverBuckets, heights, bx, bz, yaw, collarRng,
                                    minHeightM: 0.40f, maxHeightM: 0.85f, fastOnly: false, xzSpread: 1.20f);
                            }
                        }
                        break;
                    }
                    case FeatureKind.WaterSeep:
                    {
                        float seepScale = Math.Clamp((float)f.ScaleFrac.ToDisplayDouble(), 0.7f, 1.5f);
                        uint seepHash = StableHash(f.Id);
                        float seepSeed = (seepHash & 0xFFFFu) / 65535.0f * MathF.Tau;
                        float rBase = 1.6f + 0.5f * seepScale;

                        float SeepRadiusAt(float ang)
                            => rBase * (0.86f + 0.14f * MathF.Sin(3.0f * ang + seepSeed) + 0.08f * MathF.Cos(5.0f * ang));

                        int cobbles = 10 + collarRng.Next(7);
                        for (int i = 0; i < cobbles; i++)
                        {
                            float ang = (float)(collarRng.NextDouble() * MathF.Tau);
                            float r0 = SeepRadiusAt(ang);
                            float r = r0 * (0.55f + (float)collarRng.NextDouble() * 0.60f);
                            float px = Math.Clamp(fx + MathF.Cos(ang) * r, 0.05f, 63.95f);
                            float pz = Math.Clamp(fz + MathF.Sin(ang) * r, 0.05f, 63.95f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow)
                                continue;
                            float pyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, collarRng,
                                0.16f, 0.44f, sinkFrac: 0.52f);
                        }

                        int sedges = 20 + collarRng.Next(11);
                        for (int i = 0; i < sedges; i++)
                        {
                            float ang = (float)(collarRng.NextDouble() * MathF.Tau);
                            float r0 = SeepRadiusAt(ang);
                            float r = r0 * (0.90f + (float)collarRng.NextDouble() * 0.65f);
                            float px = Math.Clamp(fx + MathF.Cos(ang) * r, 0.05f, 63.95f);
                            float pz = Math.Clamp(fz + MathF.Sin(ang) * r, 0.05f, 63.95f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow)
                                continue;
                            float pyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            float spread = 1.45f + (float)collarRng.NextDouble() * 0.45f;
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, pyaw, collarRng,
                                minHeightM: 0.26f, maxHeightM: 0.56f, xzSpread: spread, normalTilt: 0.35f,
                                rockFootprints: rockFootprints);
                        }

                        int rimHerbs = 8 + collarRng.Next(5);
                        for (int i = 0; i < rimHerbs; i++)
                        {
                            float ang = (float)(collarRng.NextDouble() * MathF.Tau);
                            float r0 = SeepRadiusAt(ang);
                            float r = r0 * (1.00f + (float)collarRng.NextDouble() * 0.65f);
                            float px = Math.Clamp(fx + MathF.Cos(ang) * r, 0.05f, 63.95f);
                            float pz = Math.Clamp(fz + MathF.Sin(ang) * r, 0.05f, 63.95f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow)
                                continue;
                            float pyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddUndergrowthCover(coverBuckets, heights, px, pz, pyaw, collarRng, 0.14f, 0.32f,
                                rockFootprints: rockFootprints);
                        }

                        int wetShrubs = 2 + collarRng.Next(3);
                        for (int i = 0; i < wetShrubs; i++)
                        {
                            float ang = (float)(collarRng.NextDouble() * MathF.Tau);
                            float r0 = SeepRadiusAt(ang);
                            float r = r0 * (1.00f + (float)collarRng.NextDouble() * 0.65f);
                            float px = Math.Clamp(fx + MathF.Cos(ang) * r, 0.05f, 63.95f);
                            float pz = Math.Clamp(fz + MathF.Sin(ang) * r, 0.05f, 63.95f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow || IsInsideRockFootprint(rockFootprints, px, pz, 0.68f))
                                continue;
                            float pyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, px, pz, pyaw, collarRng,
                                minHeightM: 0.32f, maxHeightM: 0.68f, fastOnly: false, xzSpread: 1.25f);
                        }
                        break;
                    }
                    case FeatureKind.RockOverhang:
                    {
                        SampleCachedSlope(heights, fx, fz, out float dhdx, out float dhdz);
                        float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
                        if (groundSurf == SurfRock || groundSurf == SurfGravel || (groundSurf == SurfDirt && slope > 0.18f))
                            AddDownhillScreeApron(screeCoverBuckets, largeScreeCoverBuckets, surfaces, heights, fx, fz, dhdx, dhdz, collarRng);
                        break;
                    }
                    case FeatureKind.DeadfallLog:
                    {
                        if (groundSurf == SurfRock) break;
                        float yaw = (float)f.YawRadians.ToDisplayDouble();
                        float s = (float)f.ScaleFrac.ToDisplayDouble();
                        float halfLen = Math.Clamp(3.6f * s, 3.0f, 4.5f) * 0.5f;
                        float dx = MathF.Cos(yaw);
                        float dz = -MathF.Sin(yaw);
                        float nx = -dz;
                        float nz = dx;

                        int count = 7 + collarRng.Next(5);
                        for (int i = 0; i < count; i++)
                        {
                            float along = ((float)collarRng.NextDouble() * 2.0f - 1.0f) * halfLen;
                            float side = (i & 1) == 0 ? 1.0f : -1.0f;
                            float off = side * (0.28f + (float)collarRng.NextDouble() * 0.65f);
                            float px = Math.Clamp(fx + dx * along + nx * off, 0.05f, 63.95f);
                            float pz = Math.Clamp(fz + dz * along + nz * off, 0.05f, 63.95f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow || ps == SurfRock)
                                continue;
                            AddCollarPlant(coverBuckets, twigBuckets, heights, px, pz, collarRng, includeBark: true, rockFootprints: rockFootprints);
                        }
                        int logBushes = 1 + collarRng.Next(2);
                        for (int i = 0; i < logBushes; i++)
                        {
                            float along = ((float)collarRng.NextDouble() * 2.0f - 1.0f) * (halfLen * 0.85f);
                            float side = collarRng.NextDouble() < 0.5 ? 1.0f : -1.0f;
                            float off = side * (0.45f + (float)collarRng.NextDouble() * 0.60f);
                            float bx = Math.Clamp(fx + dx * along + nx * off, 0.05f, 63.95f);
                            float bz = Math.Clamp(fz + dz * along + nz * off, 0.05f, 63.95f);
                            byte bs = SampleCachedSurface(surfaces, bx, bz);
                            if (bs == SurfRoad || bs == SurfSnow || bs == SurfRock || IsInsideRockFootprint(rockFootprints, bx, bz, 0.68f))
                                continue;
                            float byaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, bx, bz, byaw, collarRng,
                                minHeightM: 0.42f, maxHeightM: 0.88f, fastOnly: false, xzSpread: 1.20f);
                        }
                        int logLimbs = 2 + collarRng.Next(3);
                        for (int i = 0; i < logLimbs; i++)
                        {
                            float along = ((float)collarRng.NextDouble() * 2.0f - 1.0f) * (halfLen * 1.10f);
                            float side = collarRng.NextDouble() < 0.5 ? 1.0f : -1.0f;
                            float off = side * (0.40f + (float)collarRng.NextDouble() * 1.40f);
                            float lx2 = Math.Clamp(fx + dx * along + nx * off, 0.05f, 63.95f);
                            float lz2 = Math.Clamp(fz + dz * along + nz * off, 0.05f, 63.95f);
                            byte ls = SampleCachedSurface(surfaces, lx2, lz2);
                            if (ls == SurfRoad || ls == SurfSnow || ls == SurfRock)
                                continue;
                            float lyaw = (float)(collarRng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, lx2, lz2, lyaw, collarRng, 1.40f, 2.40f);
                        }
                        break;
                    }
                }
            }
        }

        // Pass 1d-a: Rock/Dirt Border Escarpment Ledges (collected before grass passes so grass never clips ledges).
        uint rockBorderSeed = StableHash($"rock_border_{coord.ChunkX}_{coord.ChunkZ}");
        var rockBorderRng = new Random((int)rockBorderSeed);
        var placedBorderOutcrops = new List<(float X, float Z)>(32);
        for (int iz = 1; iz < chunkSpanM; iz += 2)
        {
            for (int ix = 1; ix < chunkSpanM; ix += 2)
            {
                byte cellSurf = surfaces[iz * gridSide + ix];
                if (cellSurf != SurfRock)
                    continue;

                float sumX = 0f;
                float sumZ = 0f;
                bool hasOrganicNeighbor = false;
                for (int oz = -2; oz <= 2; oz++)
                {
                    int nz = Math.Clamp(iz + oz, 0, chunkSpanM);
                    for (int ox = -2; ox <= 2; ox++)
                    {
                        int dSq = ox * ox + oz * oz;
                        if (dSq == 0 || dSq > 4)
                            continue;
                        int nx = Math.Clamp(ix + ox, 0, chunkSpanM);
                        byte nSurf = surfaces[nz * gridSide + nx];
                        if (nSurf == SurfDirt || nSurf == SurfGrass)
                        {
                            float invD = 1.0f / MathF.Sqrt(dSq);
                            sumX += ox * invD;
                            sumZ += oz * invD;
                            hasOrganicNeighbor = true;
                        }
                    }
                }

                if (!hasOrganicNeighbor)
                    continue;

                float normLen = MathF.Sqrt(sumX * sumX + sumZ * sumZ);
                float ex = normLen > 1e-4f ? sumX / normLen : 1f;
                float ez = normLen > 1e-4f ? sumZ / normLen : 0f;

                float wx = (float)minX + ix;
                float wz = (float)minZ + iz;
                float organicProb = Math.Clamp(
                    0.43f + 0.14f * MathF.Sin(wx * 0.41f - wz * 0.37f) * MathF.Cos(wx * 0.19f + wz * 0.29f),
                    0.28f, 0.56f);
                if (rockBorderRng.NextDouble() >= organicProb)
                    continue;

                float lx = Math.Clamp(ix + ex * 0.45f + ((float)rockBorderRng.NextDouble() - 0.5f) * 0.75f, 0.15f, 63.85f);
                float lz = Math.Clamp(iz + ez * 0.45f + ((float)rockBorderRng.NextDouble() - 0.5f) * 0.75f, 0.15f, 63.85f);
                byte ledgeSurf = SampleCachedSurface(surfaces, lx, lz);
                if (ledgeSurf == SurfRoad || ledgeSurf == SurfSnow)
                    continue;

                bool tooClose = false;
                for (int p = 0; p < placedBorderOutcrops.Count; p++)
                {
                    float dx = lx - placedBorderOutcrops[p].X;
                    float dz = lz - placedBorderOutcrops[p].Z;
                    if (dx * dx + dz * dz < 1.35f * 1.35f)
                    {
                        tooClose = true;
                        break;
                    }
                }
                if (tooClose)
                    continue;

                WildernessAssets.MeshAsset ledge = PickRockBorderLedgeAsset(rockBorderRng);
                if (ledge == null)
                    continue;

                float tx = -ez;
                float tz = ex;
                float baseYaw = ledge.NativeSizeM.X >= ledge.NativeSizeM.Z
                    ? MathF.Atan2(-tz, tx)
                    : MathF.Atan2(tx, tz);
                float flip = rockBorderRng.NextDouble() < 0.5 ? MathF.PI : 0f;
                float yaw = baseYaw + flip + ((float)rockBorderRng.NextDouble() * 2.0f - 1.0f) * 0.28f;

                float targetSpan = 1.4f + (float)rockBorderRng.NextDouble() * 1.8f;
                float targetHeight = 0.60f + (float)rockBorderRng.NextDouble() * 0.72f;
                float scaleXZ = targetSpan / MathF.Max(0.05f, ledge.NativeSpanM);
                float scaleY = MathF.Min(targetHeight / MathF.Max(0.05f, ledge.NativeHeightM), scaleXZ * 0.82f);
                float worldH = scaleY * ledge.NativeHeightM;
                float embedFrac = Math.Clamp(0.50f + (float)rockBorderRng.NextDouble() * 0.08f + Tuning.RockSinkFracOffset * 0.5f, 0.42f, 0.72f);

                float y = SampleCachedHeight(heights, lx, lz);
                SampleCachedSlope(heights, lx, lz, out float ldx, out float ldz);
                float lSlope = MathF.Sqrt(ldx * ldx + ldz * ldz);
                Vector3 normal = new Vector3(-ldx, 1.0f, -ldz).Normalized();
                Vector3 up = Vector3.Up.Lerp(normal, 0.50f).Normalized();
                float slopeSink = lSlope * 0.46f * MathF.Max(worldH, targetSpan * 0.55f);
                Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
                AddCellAssetToBuckets(
                    cragCoverBuckets, lx, lz, ledge,
                    new Transform3D(basis, new Vector3(lx, y - embedFrac * worldH - slopeSink, lz)),
                    splitSubCells: true);
                placedBorderOutcrops.Add((lx, lz));
                rockFootprints.Add((lx, lz, targetSpan * 0.5f));
                AddOutcropSpallCluster(
                    screeCoverBuckets, largeScreeCoverBuckets, surfaces, heights,
                    lx, lz, 0.45f, MathF.Max(1.10f, targetSpan * 0.72f), rockBorderRng);
            }
        }

        // Pass 1d-b: Spilled Talus/Scree Apron & border vegetation outside rock/gravel margins.
        for (int iz = 1; iz < chunkSpanM; iz += 2)
        {
            for (int ix = 1; ix < chunkSpanM; ix += 2)
            {
                byte cellSurf = surfaces[iz * gridSide + ix];
                if (cellSurf != SurfDirt && cellSurf != SurfGrass)
                    continue;

                int minRockDistSq = int.MaxValue;
                int minGravelDistSq = int.MaxValue;
                for (int oz = -5; oz <= 5; oz++)
                {
                    int nz = Math.Clamp(iz + oz, 0, chunkSpanM);
                    for (int ox = -5; ox <= 5; ox++)
                    {
                        int dSq = ox * ox + oz * oz;
                        if (dSq == 0 || dSq > 25)
                            continue;
                        int nx = Math.Clamp(ix + ox, 0, chunkSpanM);
                        byte nSurf = surfaces[nz * gridSide + nx];
                        if (nSurf == SurfRock && dSq < minRockDistSq)
                            minRockDistSq = dSq;
                        else if (nSurf == SurfGravel && dSq <= 9 && dSq < minGravelDistSq)
                            minGravelDistSq = dSq;
                    }
                }

                if (minRockDistSq == int.MaxValue && minGravelDistSq == int.MaxValue)
                    continue;

                float distToRockM = minRockDistSq != int.MaxValue
                    ? Math.Clamp(MathF.Sqrt(minRockDistSq), 1.0f, 5.0f)
                    : Math.Clamp(MathF.Sqrt(minGravelDistSq), 1.0f, 3.0f);
                float taper = Math.Clamp(1.0f - (distToRockM - 1.0f) / 4.5f, 0.05f, 1.0f);

                if (distToRockM <= 2.5f)
                {
                    int blockCount = 1 + rockBorderRng.Next(3);
                    for (int b = 0; b < blockCount; b++)
                    {
                        if (b > 0 && rockBorderRng.NextDouble() > 0.55 + 0.45 * taper)
                            continue;
                        float px = Math.Clamp(ix + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.75f, 0.05f, 63.95f);
                        float pz = Math.Clamp(iz + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.75f, 0.05f, 63.95f);
                        byte ps = SampleCachedSurface(surfaces, px, pz);
                        if (ps == SurfRoad || ps == SurfSnow)
                            continue;
                        float yaw = (float)(rockBorderRng.NextDouble() * MathF.Tau);
                        AddScreeRockCover(largeScreeCoverBuckets, heights, px, pz, yaw, rockBorderRng,
                            0.35f, 1.05f, sinkFrac: 0.49f);
                    }

                    int cobbleCount = 3 + rockBorderRng.Next(4);
                    for (int k = 0; k < cobbleCount; k++)
                    {
                        if (k >= 2 && rockBorderRng.NextDouble() > 0.45 + 0.55 * taper)
                            continue;
                        float px = Math.Clamp(ix + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.85f, 0.05f, 63.95f);
                        float pz = Math.Clamp(iz + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.85f, 0.05f, 63.95f);
                        byte ps = SampleCachedSurface(surfaces, px, pz);
                        if (ps == SurfRoad || ps == SurfSnow)
                            continue;
                        float yaw = (float)(rockBorderRng.NextDouble() * MathF.Tau);
                        AddScreeRockCover(screeCoverBuckets, heights, px, pz, yaw, rockBorderRng,
                            0.15f, 0.44f, sinkFrac: 0.50f);
                    }
                }
                else
                {
                    if (rockBorderRng.NextDouble() < 0.25 + 0.80 * taper)
                    {
                        int screeCount = Math.Max(1, (int)MathF.Round((2 + rockBorderRng.Next(3)) * (0.45f + 0.65f * taper)));
                        for (int k = 0; k < screeCount; k++)
                        {
                            float px = Math.Clamp(ix + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.85f, 0.05f, 63.95f);
                            float pz = Math.Clamp(iz + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.85f, 0.05f, 63.95f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow)
                                continue;
                            float yaw = (float)(rockBorderRng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, yaw, rockBorderRng,
                                0.12f, 0.36f, sinkFrac: 0.52f);
                        }
                    }

                    if (rockBorderRng.NextDouble() < 0.52)
                    {
                        int tufts = 1 + (rockBorderRng.NextDouble() < 0.45 ? 1 : 0);
                        for (int t = 0; t < tufts; t++)
                        {
                            float px = Math.Clamp(ix + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.65f, 0.05f, 63.95f);
                            float pz = Math.Clamp(iz + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.65f, 0.05f, 63.95f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow || ps == SurfRock)
                                continue;
                            float yaw = (float)(rockBorderRng.NextDouble() * MathF.Tau);
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, rockBorderRng,
                                minHeightM: 0.20f, maxHeightM: 0.46f, xzSpread: 1.15f, normalTilt: 0.48f,
                                rockFootprints: rockFootprints);
                        }
                    }

                    if (rockBorderRng.NextDouble() < 0.11)
                    {
                        float px = Math.Clamp(ix + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.50f, 0.05f, 63.95f);
                        float pz = Math.Clamp(iz + ((float)rockBorderRng.NextDouble() - 0.5f) * 1.50f, 0.05f, 63.95f);
                        byte ps = SampleCachedSurface(surfaces, px, pz);
                        if (ps != SurfRoad && ps != SurfSnow && ps != SurfRock && !IsInsideRockFootprint(rockFootprints, px, pz, 0.68f))
                        {
                            float yaw = (float)(rockBorderRng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, px, pz, yaw, rockBorderRng,
                                minHeightM: 0.38f, maxHeightM: 0.78f, fastOnly: false, xzSpread: 1.18f);
                        }
                    }
                }
            }
        }

        // Pass 1b: Lush overhanging forest growth bordering worn trail (SurfRoad) edges.
        uint trailSeed = StableHash($"trail_border_{coord.ChunkX}_{coord.ChunkZ}");
        var trailRng = new Random((int)trailSeed);
        for (int iz = 1; iz < chunkSpanM; iz += 2)
        {
            for (int ix = 1; ix < chunkSpanM; ix += 2)
            {
                byte cellSurf = surfaces[iz * gridSide + ix];
                if (cellSurf != SurfDirt && cellSurf != SurfGrass)
                    continue;

                bool nearRoad = false;
                for (int oz = -2; oz <= 2 && !nearRoad; oz++)
                {
                    int nz = Math.Clamp(iz + oz, 0, chunkSpanM);
                    for (int ox = -2; ox <= 2; ox++)
                    {
                        int nx = Math.Clamp(ix + ox, 0, chunkSpanM);
                        if (surfaces[nz * gridSide + nx] == SurfRoad)
                        {
                            nearRoad = true;
                            break;
                        }
                    }
                }
                if (!nearRoad)
                    continue;

                float bx = ix + (float)(trailRng.NextDouble() - 0.5) * 1.4f;
                float bz = iz + (float)(trailRng.NextDouble() - 0.5) * 1.4f;
                bx = Math.Clamp(bx, 0.1f, 63.9f);
                bz = Math.Clamp(bz, 0.1f, 63.9f);
                byte bSurf = SampleCachedSurface(surfaces, bx, bz);
                if (bSurf == SurfRoad || bSurf == SurfSnow)
                    continue;

                int borderTufts = 3 + trailRng.Next(3);
                for (int t = 0; t < borderTufts; t++)
                {
                    if (!TryPickClusterPoint(surfaces, bx, bz, 0.05f, 0.75f, trailRng, out float px, out float pz))
                        continue;
                    float yaw = (float)(trailRng.NextDouble() * MathF.Tau);
                    float spread = 1.35f + 0.35f * (float)trailRng.NextDouble();
                    AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, trailRng,
                        minHeightM: 0.34f, maxHeightM: 0.78f, xzSpread: spread, normalTilt: 0.48f,
                        rockFootprints: rockFootprints);
                }

                int borderFerns = 1 + trailRng.Next(3);
                for (int u = 0; u < borderFerns; u++)
                {
                    if (!TryPickClusterPoint(surfaces, bx, bz, 0.08f, 0.75f, trailRng, out float px, out float pz))
                        continue;
                    float yaw = (float)(trailRng.NextDouble() * MathF.Tau);
                    AddUndergrowthCover(coverBuckets, heights, px, pz, yaw, trailRng, 0.14f, 0.32f,
                        rockFootprints: rockFootprints);
                }

                if (trailRng.NextDouble() < 0.38 && !IsInsideRockFootprint(rockFootprints, bx, bz, 0.68f))
                {
                    float syaw = (float)(trailRng.NextDouble() * MathF.Tau);
                    AddShrubCover(shrubCoverBuckets, heights, bx, bz, syaw, trailRng,
                        minHeightM: 0.40f, maxHeightM: 0.90f, fastOnly: false, xzSpread: 1.24f);
                }
            }
        }

        // Pass 1c: Continuous layered Colorado woodland & meadow understory carpet.
        uint meadowSeed = StableHash($"meadow_carpet_{coord.ChunkX}_{coord.ChunkZ}");
        var meadowRng = new Random((int)meadowSeed);
        const float cellStepM = 1.45f;
        int cellCount = (int)MathF.Floor(chunkSpanM / cellStepM);
        for (int czIdx = 0; czIdx < cellCount; czIdx++)
        {
            for (int cxIdx = 0; cxIdx < cellCount; cxIdx++)
            {
                float cx = Math.Clamp((cxIdx + 0.15f + (float)meadowRng.NextDouble() * 0.70f) * cellStepM, 0.1f, 63.9f);
                float cz = Math.Clamp((czIdx + 0.15f + (float)meadowRng.NextDouble() * 0.70f) * cellStepM, 0.1f, 63.9f);
                byte surf = SampleCachedSurface(surfaces, cx, cz);
                if (surf != SurfGrass && surf != SurfDirt)
                    continue;

                float shade = SampleCachedHeight(canopyShade, cx, cz);
                float cShade = SampleCachedHeight(coniferShade, cx, cz);
                float aShade = SampleCachedHeight(aspenShade, cx, cz);
                float wx = (float)minX + cx;
                float wz = (float)minZ + cz;
                float meadowNoise = Math.Clamp(
                    0.50f
                    + 0.30f * MathF.Sin(wx * 0.21f + wz * 0.15f)
                    + 0.20f * MathF.Cos(wx * 0.49f - wz * 0.43f),
                    0.0f, 1.0f);

                int tufts = 0;
                float minH = 0.20f;
                float maxH = 0.48f;
                float spreadMin = 1.45f;
                float spreadMax = 1.95f;

                // Conifer canopy drip-zone: suppress lush grass so pine-needle duff, twigs & pebbles dominate under conifers!
                if (cShade >= 0.28f)
                    continue;

                bool inAspenGrove = aShade > 0.08f && cShade < 0.26f;
                if (inAspenGrove || (surf == SurfGrass && shade <= 0.30f))
                {
                    tufts = 6 + meadowRng.Next(4);
                    minH = 0.28f;
                    maxH = 0.64f;
                    spreadMin = 1.85f;
                    spreadMax = 2.55f;
                }
                else if (surf == SurfGrass)
                {
                    tufts = 4 + meadowRng.Next(3);
                    minH = 0.24f;
                    maxH = 0.54f;
                    spreadMin = 1.65f;
                    spreadMax = 2.15f;
                }
                else if (surf == SurfDirt && cShade < 0.24f && meadowNoise > 0.20f)
                {
                    tufts = 2 + meadowRng.Next(3);
                    minH = 0.20f;
                    maxH = 0.46f;
                    spreadMin = 1.45f;
                    spreadMax = 1.95f;
                }
                else
                {
                    continue;
                }

                int spawnedTufts = 0;
                for (int t = 0; t < tufts; t++)
                {
                    if (!TryPickClusterPoint(surfaces, cx, cz, 0.05f, 0.95f, meadowRng, out float px, out float pz))
                        continue;
                    byte ps = SampleCachedSurface(surfaces, px, pz);
                    if (ps != SurfGrass && ps != SurfDirt)
                        continue;
                    float yaw = (float)(meadowRng.NextDouble() * MathF.Tau);
                    float spread = spreadMin + (float)meadowRng.NextDouble() * (spreadMax - spreadMin);
                    AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, meadowRng,
                        minHeightM: minH, maxHeightM: maxH, xzSpread: spread, normalTilt: 0.48f,
                        rockFootprints: rockFootprints);
                    spawnedTufts++;
                }

                if (spawnedTufts >= 3 && meadowRng.NextDouble() < 0.14
                    && TryPickClusterPoint(surfaces, cx, cz, 0.08f, 0.38f, meadowRng, out float hx, out float hz))
                {
                    byte hs = SampleCachedSurface(surfaces, hx, hz);
                    if (hs == SurfGrass || hs == SurfDirt)
                    {
                        float hyaw = (float)(meadowRng.NextDouble() * MathF.Tau);
                        AddUndergrowthCover(coverBuckets, heights, hx, hz, hyaw, meadowRng, 0.14f, 0.28f,
                            rockFootprints: rockFootprints);
                    }
                }

                if ((inAspenGrove || surf == SurfGrass)
                    && meadowRng.NextDouble() < (inAspenGrove ? 0.09 : 0.05)
                    && TryPickClusterPoint(surfaces, cx, cz, 0.05f, 0.70f, meadowRng, out float sbx, out float sbz))
                {
                    byte sbs = SampleCachedSurface(surfaces, sbx, sbz);
                    if ((sbs == SurfGrass || sbs == SurfDirt) && !IsInsideRockFootprint(rockFootprints, sbx, sbz, 0.68f))
                    {
                        float syaw = (float)(meadowRng.NextDouble() * MathF.Tau);
                        AddShrubCover(shrubCoverBuckets, heights, sbx, sbz, syaw, meadowRng,
                            minHeightM: 0.35f, maxHeightM: 0.75f, fastOnly: false, xzSpread: 1.22f);
                    }
                }
                else if (surf == SurfDirt && cShade < 0.65f && meadowRng.NextDouble() < 0.22)
                {
                    int wShrubs = 1 + (meadowRng.NextDouble() < 0.45 ? 1 : 0);
                    for (int sIdx = 0; sIdx < wShrubs; sIdx++)
                    {
                        if (!TryPickClusterPoint(surfaces, cx, cz, 0.05f, 0.80f, meadowRng, out float wsbx, out float wsbz))
                            continue;
                        byte sbs = SampleCachedSurface(surfaces, wsbx, wsbz);
                        if ((sbs == SurfDirt || sbs == SurfGrass) && !IsInsideRockFootprint(rockFootprints, wsbx, wsbz, 0.68f))
                        {
                            float syaw = (float)(meadowRng.NextDouble() * MathF.Tau);
                            float sSpread = 1.25f + (float)meadowRng.NextDouble() * 0.30f;
                            AddShrubCover(shrubCoverBuckets, heights, wsbx, wsbz, syaw, meadowRng,
                                minHeightM: 0.34f, maxHeightM: 0.78f, fastOnly: false, xzSpread: sSpread);
                        }
                    }
                }
            }
        }

        // Pass 2: Continuous undergrowth, developed bush thickets, alpine boulders & talus.
        uint coverSeed = StableHash($"groundcover_{coord.ChunkX}_{coord.ChunkZ}");
        var rng = new Random((int)coverSeed);
        const int clusterCount = 2800;

        for (int c = 0; c < clusterCount; c++)
        {
            float cx = (float)(rng.NextDouble() * chunkSpanM);
            float cz = (float)(rng.NextDouble() * chunkSpanM);
            byte centerSurf = SampleCachedSurface(surfaces, cx, cz);
            if (centerSurf == SurfRoad || centerSurf == SurfSnow)
                continue;

            float wx = (float)minX + cx;
            float wz = (float)minZ + cz;
            float clump = Math.Clamp(
                0.50f
                + 0.30f * MathF.Sin(wx * 0.21f + wz * 0.15f)
                + 0.20f * MathF.Cos(wx * 0.49f - wz * 0.43f),
                0.10f, 1.0f);
            float thicketField = Math.Clamp(
                0.48f
                + 0.34f * MathF.Sin(wx * 0.095f + wz * 0.065f)
                + 0.22f * MathF.Cos(wx * 0.21f - wz * 0.17f),
                0.0f, 1.0f);
            float talusField = Math.Clamp(
                0.48f
                + 0.32f * MathF.Sin(wx * 0.075f + wz * 0.055f)
                + 0.22f * MathF.Cos(wx * 0.19f - wz * 0.16f),
                0.0f, 1.0f);
            bool inThicket = thicketField > 0.50f;

            double roll = rng.NextDouble();
            const double pRockyPocket = 0.026;

            switch (centerSurf)
            {
                case SurfGrass:
                {
                    double pShrub = inThicket ? 0.16 : 0.08;
                    bool shadedGrass = inThicket
                        || SampleCachedSurface(surfaces, Math.Clamp(cx - 3f, 0f, 64f), cz) == SurfDirt
                        || SampleCachedSurface(surfaces, Math.Clamp(cx + 3f, 0f, 64f), cz) == SurfDirt
                        || SampleCachedSurface(surfaces, cx, Math.Clamp(cz - 3f, 0f, 64f)) == SurfDirt
                        || SampleCachedSurface(surfaces, cx, Math.Clamp(cz + 3f, 0f, 64f)) == SurfDirt;
                    double pBranches = shadedGrass ? 0.15 : 0.022;
                    if (roll < pShrub)
                    {
                        if (inThicket)
                        {
                            AddThicketCluster(shrubCoverBuckets, coverBuckets, twigBuckets, surfaces, heights, cx, cz, rng, rockFootprints);
                        }
                        else
                        {
                            int bushes = 1 + (rng.NextDouble() < 0.35 ? 1 : 0);
                            for (int i = 0; i < bushes; i++)
                            {
                                if (!TryPickClusterPoint(surfaces, cx, cz, 0.0f, 0.85f, rng, out float px, out float pz))
                                    continue;
                                if (IsInsideRockFootprint(rockFootprints, px, pz, 0.68f))
                                    continue;
                                float yaw = (float)(rng.NextDouble() * MathF.Tau);
                                AddShrubCover(shrubCoverBuckets, heights, px, pz, yaw, rng,
                                    minHeightM: 0.35f, maxHeightM: 0.75f, fastOnly: false, xzSpread: 1.20f);
                            }
                        }
                    }
                    else if (roll < pShrub + pRockyPocket)
                    {
                        AddWoodlandRockyPocket(cragCoverBuckets, screeCoverBuckets, largeScreeCoverBuckets, coverBuckets,
                            surfaces, heights, cx, cz, rng, rockFootprints);
                    }
                    else if (roll < pShrub + pRockyPocket + pBranches)
                    {
                        int sticks = 1 + rng.Next(3);
                        for (int i = 0; i < sticks; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.10f, 1.10f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, px, pz, yaw, rng, 0.60f, 1.60f);
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pBranches + 0.16)
                    {
                        int plants = 3 + rng.Next(3);
                        for (int i = 0; i < plants; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.12f, 0.90f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddUndergrowthCover(coverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.32f,
                                rockFootprints: rockFootprints);
                        }
                    }
                    break;
                }
                case SurfDirt:
                {
                    float clumpMod = Math.Clamp(0.65f + 0.45f * clump, 0.50f, 1.05f);
                    float cShade = SampleCachedHeight(coniferShade, cx, cz);
                    double pShrub = inThicket ? 0.26 : 0.16;
                    const double pTwigs = 0.16;
                    double pGrass = cShade < 0.24f ? 0.22 * clumpMod : 0.0;
                    const double pBark = 0.022;
                    const double pRoot = 0.020;
                    const double pStump = 0.008;
                    const double pPebble = 0.055;

                    if (roll < pShrub)
                    {
                        if (inThicket && rng.NextDouble() < 0.72)
                        {
                            AddThicketCluster(shrubCoverBuckets, coverBuckets, twigBuckets, surfaces, heights, cx, cz, rng, rockFootprints);
                        }
                        else
                        {
                            int bushes = 1 + rng.Next(3);
                            for (int i = 0; i < bushes; i++)
                            {
                                if (!TryPickClusterPoint(surfaces, cx, cz, 0.0f, 0.95f, rng, out float px, out float pz))
                                    continue;
                                if (IsInsideRockFootprint(rockFootprints, px, pz, 0.68f))
                                    continue;
                                float yaw = (float)(rng.NextDouble() * MathF.Tau);
                                AddShrubCover(shrubCoverBuckets, heights, px, pz, yaw, rng,
                                    minHeightM: 0.32f, maxHeightM: 0.85f, fastOnly: false, xzSpread: 1.20f);
                            }
                            int anchoredHerbs = 1 + rng.Next(2);
                            for (int i = 0; i < anchoredHerbs; i++)
                            {
                                if (!TryPickCollarPoint(surfaces, cx, cz, 0.10f, 0.55f, rng, out float px, out float pz))
                                    continue;
                                float yaw = (float)(rng.NextDouble() * MathF.Tau);
                                AddUndergrowthCover(coverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.30f,
                                    rockFootprints: rockFootprints);
                            }
                        }
                    }
                    else if (roll < pShrub + pRockyPocket)
                    {
                        AddWoodlandRockyPocket(cragCoverBuckets, screeCoverBuckets, largeScreeCoverBuckets, coverBuckets,
                            surfaces, heights, cx, cz, rng, rockFootprints);
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs)
                    {
                        int sticks = 1 + rng.Next(3);
                        for (int i = 0; i < sticks; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.10f, 1.15f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, px, pz, yaw, rng, 0.60f, 1.60f);
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs + pGrass)
                    {
                        int tufts = 3 + rng.Next(3);
                        int spawned = 0;
                        for (int i = 0; i < tufts; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.15f, 0.95f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            float spread = 1.15f + 0.35f * (float)rng.NextDouble();
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, rng,
                                minHeightM: 0.18f, maxHeightM: 0.46f, xzSpread: spread, normalTilt: 0.55f,
                                rockFootprints: rockFootprints);
                            spawned++;
                        }
                        if (spawned >= 2 && rng.NextDouble() < 0.45)
                        {
                            int tucked = 1 + rng.Next(2);
                            for (int i = 0; i < tucked; i++)
                            {
                                if (!TryPickClusterPoint(surfaces, cx, cz, 0.08f, 0.42f, rng, out float hx, out float hz))
                                    continue;
                                float hyaw = (float)(rng.NextDouble() * MathF.Tau);
                                AddUndergrowthCover(coverBuckets, heights, hx, hz, hyaw, rng, 0.14f, 0.30f,
                                    rockFootprints: rockFootprints);
                            }
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs + pGrass + pBark)
                    {
                        int pieces = 1 + rng.Next(2);
                        for (int i = 0; i < pieces; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.10f, 0.65f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddBarkDebrisCover(coverBuckets, heights, px, pz, yaw, rng);
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs + pGrass + pBark + pRoot)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddSingleRootCover(stumpBuckets, heights, cx, cz, yaw, rng, 1.20f, 2.05f);
                        if (rng.NextDouble() < 0.50 && TryPickClusterPoint(surfaces, cx, cz, 0.25f, 0.90f, rng, out float sx, out float sz))
                        {
                            float syaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddMossyForestStoneCover(screeCoverBuckets, heights, sx, sz, syaw, rng);
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs + pGrass + pBark + pRoot + pStump)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddStumpCover(stumpBuckets, heights, cx, cz, yaw, rng);
                        if (_assets.SingleRoot != null && TryPickCollarPoint(surfaces, cx, cz, 0.45f, 0.95f, rng, out float rx, out float rz))
                            AddSingleRootCover(stumpBuckets, heights, rx, rz, yaw + 0.8f, rng, 1.20f, 1.85f);
                        int collarCount = 3 + rng.Next(3);
                        for (int i = 0; i < collarCount; i++)
                        {
                            if (!TryPickCollarPoint(surfaces, cx, cz, 0.25f, 0.85f, rng, out float px, out float pz))
                                continue;
                            AddCollarPlant(coverBuckets, twigBuckets, heights, px, pz, rng, includeBark: false, rockFootprints: rockFootprints);
                        }
                    }
                    else if (roll < pShrub + pRockyPocket + pTwigs + pGrass + pBark + pRoot + pStump + pPebble)
                    {
                        int stones = 1 + rng.Next(2);
                        for (int i = 0; i < stones; i++)
                        {
                            float px = cx;
                            float pz = cz;
                            if (i > 0 && !TryPickClusterPoint(surfaces, cx, cz, 0.20f, 0.80f, rng, out px, out pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddMossyForestStoneCover(screeCoverBuckets, heights, px, pz, yaw, rng);
                        }
                    }
                    else if (_assets.ConiferSapling != null && roll < pShrub + pRockyPocket + pTwigs + pGrass + pBark + pRoot + pStump + pPebble + 0.032)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddSaplingCover(shrubCoverBuckets, heights, cx, cz, yaw, rng,
                            minHeightM: 0.65f, maxHeightM: 1.85f);
                    }
                    break;
                }
                case SurfGravel:
                {
                    SampleCachedSlope(heights, cx, cz, out float dhdx, out float dhdz);
                    float downYaw = (dhdx * dhdx + dhdz * dhdz) > 1e-5f
                        ? MathF.Atan2(-dhdz, -dhdx)
                        : (float)(rng.NextDouble() * MathF.Tau);
                    if (roll < 0.022)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddRockOutcropCover(cragCoverBuckets, heights, cx, cz, yaw, rng,
                            minSpanM: 0.70f, maxSpanM: 1.65f, sinkFrac: 0.48f,
                            screeBuckets: screeCoverBuckets, largeScreeBuckets: largeScreeCoverBuckets, surfaces: surfaces,
                            rockFootprints: rockFootprints);
                        int largeHugging = 2 + rng.Next(3);
                        for (int i = 0; i < largeHugging; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.55f, 1.55f, rng, out float px, out float pz))
                                continue;
                            float syaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(largeScreeCoverBuckets, heights, px, pz, syaw, rng, 0.35f, 1.15f, sinkFrac: 0.50f);
                        }
                    }
                    else if (talusField > 0.36f && roll < 0.022 + 0.19)
                    {
                        int blocks = 2 + rng.Next(3);
                        for (int i = 0; i < blocks; i++)
                        {
                            float ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.70f;
                            float r = 0.25f + (float)rng.NextDouble() * 1.85f;
                            float px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, 63.95f);
                            float pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, 63.95f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow) continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(largeScreeCoverBuckets, heights, px, pz, yaw, rng, 0.35f, 1.35f, sinkFrac: 0.50f);
                        }
                    }
                    else if (talusField > 0.34f && roll < 0.022 + 0.19 + 0.44)
                    {
                        int cobbles = 4 + rng.Next(6);
                        for (int i = 0; i < cobbles; i++)
                        {
                            float ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.75f;
                            float r = 0.15f + (float)rng.NextDouble() * 1.95f;
                            float px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, 63.95f);
                            float pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, 63.95f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow) continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.50f, sinkFrac: 0.48f);
                        }
                    }
                    else if (roll < 0.022 + 0.19 + 0.44 + 0.16)
                    {
                        int tufts = 1 + rng.Next(2);
                        for (int i = 0; i < tufts; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.10f, 0.65f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, rng,
                                minHeightM: 0.22f, maxHeightM: 0.50f, xzSpread: 1.15f, normalTilt: 0.50f,
                                rockFootprints: rockFootprints);
                        }
                    }
                    else if (roll < 0.022 + 0.19 + 0.44 + 0.16 + 0.07)
                    {
                        if (!IsInsideRockFootprint(rockFootprints, cx, cz, 0.68f))
                        {
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, cx, cz, yaw, rng,
                                minHeightM: 0.38f, maxHeightM: 0.74f, fastOnly: false, xzSpread: 1.18f);
                        }
                    }
                    break;
                }
                case SurfRock:
                {
                    SampleCachedSlope(heights, cx, cz, out float dhdx, out float dhdz);
                    float downYaw = (dhdx * dhdx + dhdz * dhdz) > 1e-5f
                        ? MathF.Atan2(-dhdz, -dhdx)
                        : (float)(rng.NextDouble() * MathF.Tau);
                    if (roll < 0.026)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddRockOutcropCover(cragCoverBuckets, heights, cx, cz, yaw, rng,
                            minSpanM: 0.80f, maxSpanM: 2.30f, sinkFrac: 0.48f,
                            screeBuckets: screeCoverBuckets, largeScreeBuckets: largeScreeCoverBuckets, surfaces: surfaces,
                            rockFootprints: rockFootprints);
                        int largeHugging = 2 + rng.Next(3);
                        for (int i = 0; i < largeHugging; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.60f, 1.65f, rng, out float px, out float pz))
                                continue;
                            float syaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(largeScreeCoverBuckets, heights, px, pz, syaw, rng, 0.35f, 1.30f, sinkFrac: 0.50f);
                        }
                    }
                    else if (talusField > 0.38f && roll < 0.026 + 0.18)
                    {
                        int blocks = 2 + rng.Next(3);
                        for (int i = 0; i < blocks; i++)
                        {
                            float ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.65f;
                            float r = 0.30f + (float)rng.NextDouble() * 2.10f;
                            float px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, 63.95f);
                            float pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, 63.95f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow) continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(largeScreeCoverBuckets, heights, px, pz, yaw, rng, 0.35f, 1.35f, sinkFrac: 0.50f);
                        }
                    }
                    else if (talusField > 0.36f && roll < 0.026 + 0.18 + 0.40)
                    {
                        int cobbles = 5 + rng.Next(5);
                        for (int i = 0; i < cobbles; i++)
                        {
                            float ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.70f;
                            float r = 0.25f + (float)rng.NextDouble() * 2.20f;
                            float px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, 63.95f);
                            float pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, 63.95f);
                            byte ps = SampleCachedSurface(surfaces, px, pz);
                            if (ps == SurfRoad || ps == SurfSnow) continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.50f, sinkFrac: 0.48f);
                        }
                    }
                    else if (roll < 0.08)
                    {
                        int cobbles = 2 + rng.Next(2);
                        for (int i = 0; i < cobbles; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.12f, 0.75f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.48f, sinkFrac: 0.48f);
                        }
                    }
                    break;
                }
                case SurfMud:
                case SurfSand:
                {
                    double branchProb = centerSurf == SurfSand ? 0.02 : 0.10;
                    if (roll < 0.16)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddScreeRockCover(screeCoverBuckets, heights, cx, cz, yaw, rng, 0.12f, 0.34f, sinkFrac: 0.42f);
                    }
                    else if (roll < 0.16 + branchProb)
                    {
                        float yaw = (float)(rng.NextDouble() * MathF.Tau);
                        AddDryBranchCover(twigBuckets, heights, cx, cz, yaw, rng);
                    }
                    else if (roll < 0.16 + branchProb + 0.12)
                    {
                        int tufts = 1 + rng.Next(2);
                        for (int i = 0; i < tufts; i++)
                        {
                            if (!TryPickClusterPoint(surfaces, cx, cz, 0.12f, 0.70f, rng, out float px, out float pz))
                                continue;
                            float yaw = (float)(rng.NextDouble() * MathF.Tau);
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, yaw, rng,
                                minHeightM: 0.28f, maxHeightM: 0.62f, xzSpread: 1.15f, normalTilt: 0.40f,
                                rockFootprints: rockFootprints);
                        }
                    }
                    break;
                }
            }
        }

        // Pass 1e: Rocky Colorado riverbanks, emergent mid-stream rapid boulders (wet-shaded), cobble beds,
        // driftwood (dry bank only), & riparian sedge/shrubs — covering BOTH standing lakes/tarns AND every
        // stream segment (including narrow 0.55 m rills that fall between 2 m grid points).
        var ripRng = new Random((int)StableHash($"riparian_{coord.ChunkX}_{coord.ChunkZ}"));
        Material wetRockMat = WildernessAssets.WetRiverRockMaterial;

        // Pass 1e-a: Lake & tarn shoreline dressing on 2 m grid (standing water only; streams dressed by spline below).
        for (int rz = 1; rz < 64; rz += 2)
        {
            bool nearChunkEdgeZ = rz <= 5 || rz >= 59;
            double wz = minZ + rz;
            for (int rx = 1; rx < 64; rx += 2)
            {
                // When this chunk contains no standing-water mesh, only cells within 5 m of the chunk edge
                // can possibly sit within 3.5 m of a lake/tarn in an adjacent chunk.
                if (!hasStandingWater && !nearChunkEdgeZ && rx > 5 && rx < 59)
                    continue;
                double wx = minX + rx;
                WaterSample ws = terrain.WaterAt(Meter.Create(wx), Meter.Create(wz));
                bool isStanding = ws.Kind is WaterKind.Lake or WaterKind.Tarn;
                float wet = (float)ws.WetnessFrac.ToDisplayDouble();
                float carveM = (float)ws.BedCarveMeters.Meters().ToDisplayDouble();
                if (!isStanding)
                {
                    if (ws.Kind is WaterKind.Rill or WaterKind.Creek or WaterKind.River)
                        continue;
                    if (wet < 0.14f || carveM > 0.02f)
                        continue;

                    // Strictly require an adjacent standing Lake/Tarn within 3.5 m and zero nearby stream reaches
                    // so Pass 1e-a never double-dresses stream banks owned by Pass 1e-b.
                    bool nearStanding =
                        terrain.WaterAt(Meter.Create(wx + 3.5), Meter.Create(wz)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx - 3.5), Meter.Create(wz)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx), Meter.Create(wz + 3.5)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx), Meter.Create(wz - 3.5)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx + 2.47), Meter.Create(wz + 2.47)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx - 2.47), Meter.Create(wz + 2.47)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx + 2.47), Meter.Create(wz - 2.47)).Kind is WaterKind.Lake or WaterKind.Tarn
                        || terrain.WaterAt(Meter.Create(wx - 2.47), Meter.Create(wz - 2.47)).Kind is WaterKind.Lake or WaterKind.Tarn;
                    if (!nearStanding)
                        continue;
                    if (terrain.Hydrology.FindNearestStream(Meter.Create(wx), Meter.Create(wz), Meter.Create(4.5)).Found)
                        continue;
                }

                if (ws.IsSubmerged)
                {
                    double depthM = ws.WaterDepthMeters.Meters().ToDisplayDouble();
                    if (depthM < 0.55 && ripRng.NextDouble() < 0.52)
                    {
                        float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.6f, 0.2f, 63.8f);
                        float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.6f, 0.2f, 63.8f);
                        if (SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                        {
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, ripRng,
                                0.24f, 0.65f, sinkFrac: 0.36f, materialOverride: wetRockMat);
                        }
                    }
                }
                else
                {
                    bool nearWater = wet >= 0.16f;
                    if (ripRng.NextDouble() < (nearWater ? 0.36 : 0.22))
                    {
                        float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.5f, 0.4f, 63.6f);
                        float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.5f, 0.4f, 63.6f);
                        if (SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                        {
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddRiverRockCover(cragCoverBuckets, heights, px, pz, pyaw, ripRng,
                                minSpanM: 0.65f, maxSpanM: 1.85f, sinkFrac: 0.34f, rockFootprints: rockFootprints,
                                materialOverride: wet >= 0.45f ? wetRockMat : null);
                        }
                    }
                    int bankCobbles = nearWater ? (2 + ripRng.Next(3)) : (1 + ripRng.Next(3));
                    for (int ci = 0; ci < bankCobbles; ci++)
                    {
                        float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.9f, 0.2f, 63.8f);
                        float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.9f, 0.2f, 63.8f);
                        if (SampleCachedSurface(surfaces, px, pz) == SurfRoad
                            || terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                            continue;
                        float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                        AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, ripRng,
                            0.20f, 0.62f, sinkFrac: 0.36f, materialOverride: wet >= 0.45f ? wetRockMat : null);
                    }
                    if (nearWater && ripRng.NextDouble() < 0.18)
                    {
                        float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.5f, 0.3f, 63.7f);
                        float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.5f, 0.3f, 63.7f);
                        if (SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                            && !terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).IsSubmerged)
                        {
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddDryBranchCover(twigBuckets, heights, px, pz, pyaw, ripRng, 0.70f, 1.80f);
                        }
                    }
                    if (ripRng.NextDouble() < (nearWater ? 0.40 : 0.22))
                    {
                        float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.6f, 0.3f, 63.7f);
                        float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.6f, 0.3f, 63.7f);
                        if (SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                            && !terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).IsSubmerged)
                        {
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, px, pz, pyaw, ripRng,
                                minHeightM: 0.60f, maxHeightM: 1.30f, fastOnly: false, xzSpread: 1.52f);
                        }
                    }
                    if (nearWater && ripRng.NextDouble() < 0.68)
                    {
                        int sedgeCount = 2 + ripRng.Next(3);
                        for (int si = 0; si < sedgeCount; si++)
                        {
                            float px = Math.Clamp(rx + ((float)ripRng.NextDouble() - 0.5f) * 1.8f, 0.2f, 63.8f);
                            float pz = Math.Clamp(rz + ((float)ripRng.NextDouble() - 0.5f) * 1.8f, 0.2f, 63.8f);
                            if (SampleCachedSurface(surfaces, px, pz) == SurfRoad
                                || terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                                || terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).IsSubmerged)
                                continue;
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, pyaw, ripRng,
                                minHeightM: 0.26f, maxHeightM: 0.58f, xzSpread: 1.28f, normalTilt: 0.35f,
                                rockFootprints: rockFootprints);
                        }
                    }
                }
            }
        }

        // Pass 1e-b: Direct spline-segment dressing for every rill, creek, and river in this chunk.
        var ripSegs = new List<StreamReachSegment>(128);
        terrain.Hydrology.CollectStreamSegmentsInBounds(
            Meter.Create(minX - 3.0), Meter.Create(minZ - 3.0),
            Meter.Create(minX + 67.0), Meter.Create(minZ + 67.0),
            ripSegs);
        for (int sIdx = 0; sIdx < ripSegs.Count; sIdx++)
        {
            StreamReachSegment seg = ripSegs[sIdx];
            double sx = seg.StartXMeters.Meters().ToDisplayDouble();
            double sz = seg.StartZMeters.Meters().ToDisplayDouble();
            double ex = seg.EndXMeters.Meters().ToDisplayDouble();
            double ez = seg.EndZMeters.Meters().ToDisplayDouble();
            double segDx = ex - sx;
            double segDz = ez - sz;
            double segLen = Math.Sqrt(segDx * segDx + segDz * segDz);
            if (segLen < 0.05) continue;

            float dirX = (float)(segDx / segLen);
            float dirZ = (float)(segDz / segLen);
            float rightX = dirZ;
            float rightZ = -dirX;

            float startW = (float)seg.StartWidthMeters.Meters().ToDisplayDouble();
            float endW = (float)seg.EndWidthMeters.Meters().ToDisplayDouble();
            float startD = (float)seg.StartMeanDepthMeters.Meters().ToDisplayDouble();
            float endD = (float)seg.EndMeanDepthMeters.Meters().ToDisplayDouble();
            float froude = (float)seg.FroudeNumber.Number().ToDisplayDouble();

            int steps = Math.Max(1, (int)Math.Round(segLen / 1.45));
            for (int st = 0; st < steps; st++)
            {
                float t = (st + 0.5f) / steps;
                float cx = (float)(sx + segDx * t - minX);
                float cz = (float)(sz + segDz * t - minZ);
                if (cx < -3.0f || cx > 67.0f || cz < -3.0f || cz > 67.0f)
                    continue;

                float widthM = Math.Max(0.45f, startW + (endW - startW) * t);
                float halfW = 0.5f * widthM;
                float meanDepthM = Math.Max(0.04f, startD + (endD - startD) * t);

                // 1) Emergent mid-stream rapid boulders gated to channels >= 1.15 m wide;
                //    narrow < 1.15 m rills get only small deeply-sunk 0.12-0.24 m bed pebbles so they stay clear.
                float midSpanMin = Math.Clamp(0.12f + widthM * 0.22f, 0.35f, 0.85f);
                float midSpanMax = Math.Clamp(0.28f + widthM * 0.42f, 0.65f, 1.90f);
                double rapidChance = Math.Clamp(0.18 + widthM * 0.07 + froude * 0.14, 0.18, 0.52);
                if (meanDepthM < 1.50f && ripRng.NextDouble() < rapidChance)
                {
                    float lat = ((float)ripRng.NextDouble() - 0.5f) * widthM * 0.72f;
                    float px = cx + rightX * lat;
                    float pz = cz + rightZ * lat;
                    if (px >= 0.4f && px <= 63.6f && pz >= 0.4f && pz <= 63.6f
                        && SampleCachedSurface(surfaces, px, pz) != SurfRoad
                        && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                        && terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).Kind is not (WaterKind.Lake or WaterKind.Tarn))
                    {
                        float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                        if (widthM < 1.15f)
                        {
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, ripRng,
                                0.12f, 0.24f, sinkFrac: 0.58f, materialOverride: wetRockMat);
                        }
                        else
                        {
                            AddRiverRockCover(cragCoverBuckets, heights, px, pz, pyaw, ripRng,
                                minSpanM: midSpanMin, maxSpanM: midSpanMax, sinkFrac: 0.24f,
                                rockFootprints: rockFootprints, materialOverride: wetRockMat);
                        }
                    }
                }

                // 2) Wet bed & immediate waterline cobbles (deeply-sunk tiny pebbles on narrow < 1.15 m rills).
                if (meanDepthM < 0.90f && ripRng.NextDouble() < 0.78)
                {
                    int bedCobbles = widthM < 1.15f ? (1 + ripRng.Next(2)) : (2 + ripRng.Next(3));
                    for (int ci = 0; ci < bedCobbles; ci++)
                    {
                        float lat = ((float)ripRng.NextDouble() - 0.5f) * (widthM + 0.35f);
                        float along = ((float)ripRng.NextDouble() - 0.5f) * 1.35f;
                        float px = cx + rightX * lat + dirX * along;
                        float pz = cz + rightZ * lat + dirZ * along;
                        if (px < 0.25f || px > 63.75f || pz < 0.25f || pz > 63.75f) continue;
                        if (SampleCachedSurface(surfaces, px, pz) == SurfRoad
                            || terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                            continue;
                        float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                        if (widthM < 1.15f)
                        {
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, ripRng,
                                0.12f, 0.24f, sinkFrac: 0.56f, materialOverride: wetRockMat);
                        }
                        else
                        {
                            float cobMin = Math.Clamp(0.16f + widthM * 0.04f, 0.18f, 0.32f);
                            float cobMax = Math.Clamp(0.38f + widthM * 0.09f, 0.42f, 0.76f);
                            AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, ripRng,
                                cobMin, cobMax, sinkFrac: 0.32f, materialOverride: wetRockMat);
                        }
                    }
                }

                // 3) Both left & right armored banks: wet waterline rocks, upper dry granite boulders,
                //    cobbles, dry-checked driftwood, willow shrubs & dense riparian sedge.
                for (int side = -1; side <= 1; side += 2)
                {
                    // Bank granite boulders offset cleanly outside the wetted edge (halfW + 0.35 + 0.45 * bSpan).
                    double bankBoulderChance = widthM < 1.15f ? 0.30 : 0.52;
                    if (ripRng.NextDouble() < bankBoulderChance)
                    {
                        float bMin = Math.Clamp(0.40f + widthM * 0.14f, 0.42f, 0.85f);
                        float bMax = Math.Clamp(0.95f + widthM * 0.32f, 1.05f, 2.10f);
                        float bSpan = bMin + (float)ripRng.NextDouble() * (bMax - bMin);
                        float bankOff = halfW + 0.35f + 0.45f * bSpan
                            + (float)ripRng.NextDouble() * Math.Clamp(0.65f + widthM * 0.25f, 0.70f, 1.80f);
                        float along = ((float)ripRng.NextDouble() - 0.5f) * 1.35f;
                        float px = cx + rightX * (side * bankOff) + dirX * along;
                        float pz = cz + rightZ * (side * bankOff) + dirZ * along;
                        if (px >= 0.4f && px <= 63.6f && pz >= 0.4f && pz <= 63.6f
                            && SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                        {
                            bool isSplashLine = (bankOff - 0.45f * bSpan) < halfW + 0.85f;
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddRiverRockCover(cragCoverBuckets, heights, px, pz, pyaw, ripRng,
                                minSpanM: bSpan, maxSpanM: bSpan, sinkFrac: 0.34f,
                                rockFootprints: rockFootprints,
                                materialOverride: isSplashLine ? wetRockMat : null);
                        }
                    }

                    // Bank cobbles.
                    int cobCount = widthM < 1.15f ? (1 + ripRng.Next(3)) : (2 + ripRng.Next(3));
                    for (int ci = 0; ci < cobCount; ci++)
                    {
                        float bankOff = halfW + 0.25f + (float)ripRng.NextDouble() * (1.10f + widthM * 0.25f);
                        float along = ((float)ripRng.NextDouble() - 0.5f) * 1.45f;
                        float px = cx + rightX * (side * bankOff) + dirX * along;
                        float pz = cz + rightZ * (side * bankOff) + dirZ * along;
                        if (px < 0.25f || px > 63.75f || pz < 0.25f || pz > 63.75f) continue;
                        if (SampleCachedSurface(surfaces, px, pz) == SurfRoad
                            || terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz)))
                            continue;
                        bool isSplashLine = bankOff < halfW + 0.65f;
                        float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                        AddScreeRockCover(screeCoverBuckets, heights, px, pz, pyaw, ripRng,
                            0.20f, 0.58f, sinkFrac: 0.36f,
                            materialOverride: isSplashLine ? wetRockMat : null);
                    }

                    // Washed-up driftwood strictly checked against !IsSubmerged, !SurfRoad, & !IsTrailAt.
                    if (ripRng.NextDouble() < 0.18)
                    {
                        float bankOff = halfW + 0.45f + (float)ripRng.NextDouble() * 1.45f;
                        float along = ((float)ripRng.NextDouble() - 0.5f) * 1.4f;
                        float px = cx + rightX * (side * bankOff) + dirX * along;
                        float pz = cz + rightZ * (side * bankOff) + dirZ * along;
                        if (px >= 0.35f && px <= 63.65f && pz >= 0.35f && pz <= 63.65f
                            && SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                            && !terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).IsSubmerged)
                        {
                            float pyaw = MathF.Atan2(dirX, dirZ) + ((float)ripRng.NextDouble() - 0.5f) * 0.85f;
                            AddDryBranchCover(twigBuckets, heights, px, pz, pyaw, ripRng, 0.70f, 1.80f);
                        }
                    }

                    // Willow-like bank shrubs strictly on dry non-trail bank.
                    if (ripRng.NextDouble() < 0.38)
                    {
                        float bankOff = halfW + 0.65f + (float)ripRng.NextDouble() * 1.85f;
                        float along = ((float)ripRng.NextDouble() - 0.5f) * 1.4f;
                        float px = cx + rightX * (side * bankOff) + dirX * along;
                        float pz = cz + rightZ * (side * bankOff) + dirZ * along;
                        if (px >= 0.35f && px <= 63.65f && pz >= 0.35f && pz <= 63.65f
                            && SampleCachedSurface(surfaces, px, pz) != SurfRoad
                            && !terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                            && !terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).IsSubmerged)
                        {
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddShrubCover(shrubCoverBuckets, heights, px, pz, pyaw, ripRng,
                                minHeightM: 0.58f, maxHeightM: 1.32f, fastOnly: false, xzSpread: 1.50f);
                        }
                    }

                    // Dense riparian sedges & grass tufts along bank edges.
                    if (ripRng.NextDouble() < 0.72)
                    {
                        int sedgeCount = 2 + ripRng.Next(3);
                        for (int si = 0; si < sedgeCount; si++)
                        {
                            float bankOff = halfW + 0.32f + (float)ripRng.NextDouble() * 1.55f;
                            float along = ((float)ripRng.NextDouble() - 0.5f) * 1.5f;
                            float px = cx + rightX * (side * bankOff) + dirX * along;
                            float pz = cz + rightZ * (side * bankOff) + dirZ * along;
                            if (px < 0.25f || px > 63.75f || pz < 0.25f || pz > 63.75f) continue;
                            if (SampleCachedSurface(surfaces, px, pz) == SurfRoad
                                || terrain.IsTrailAt(Meter.Create(minX + px), Meter.Create(minZ + pz))
                                || terrain.WaterAt(Meter.Create(minX + px), Meter.Create(minZ + pz)).IsSubmerged)
                                continue;
                            float pyaw = (float)(ripRng.NextDouble() * MathF.Tau);
                            AddGrassTuftCover(grassCoverBuckets, heights, px, pz, pyaw, ripRng,
                                minHeightM: 0.26f, maxHeightM: 0.58f, xzSpread: 1.28f, normalTilt: 0.35f,
                                rockFootprints: rockFootprints);
                        }
                    }
                }
            }
        }

        int chunkGrassCount = 0;
        foreach (var kv in grassCoverBuckets)
            chunkGrassCount += kv.Value.Count;
        grassCount = chunkGrassCount;

        // Pass 1c-wf: Bunched Colorado alpine wildflower drifts in sunlit meadows & aspen groves
        // (clusters of 6-14 leafy flowering plants of a dominant species per drift, never single random sticks!).
        if (_assets.WildflowerVariants.Length > 0)
        {
            uint wfSeed = StableHash($"wildflower_drifts_{coord.ChunkX}_{coord.ChunkZ}");
            var wfRng = new Random((int)wfSeed);
            int driftAttempts = 10 + wfRng.Next(7);
            for (int d = 0; d < driftAttempts; d++)
            {
                float dx = 3.0f + (float)wfRng.NextDouble() * 58.0f;
                float dz = 3.0f + (float)wfRng.NextDouble() * 58.0f;
                byte dSurf = SampleCachedSurface(surfaces, dx, dz);
                if (dSurf != SurfGrass)
                    continue;
                float dcShade = SampleCachedHeight(coniferShade, dx, dz);
                if (dcShade >= 0.22f)
                    continue;
                float dy = SampleCachedHeight(heights, dx, dz);
                if (dy > 135.0f)
                    continue;

                int primarySpecies = wfRng.Next(_assets.WildflowerVariants.Length);
                int secondarySpecies = wfRng.Next(_assets.WildflowerVariants.Length);
                float driftRadius = 1.35f + (float)wfRng.NextDouble() * 2.25f;
                float driftAngle = (float)(wfRng.NextDouble() * MathF.Tau);
                float driftCos = MathF.Cos(driftAngle);
                float driftSin = MathF.Sin(driftAngle);
                float aspect = 1.15f + (float)wfRng.NextDouble() * 0.75f;
                int clumpCount = 6 + wfRng.Next(9);

                for (int c = 0; c < clumpCount; c++)
                {
                    // Concentrate plants toward the heart of each natural wildflower bunch
                    float rNorm = MathF.Pow((float)wfRng.NextDouble(), 0.72f);
                    float ang = (float)(wfRng.NextDouble() * MathF.Tau);
                    float lxOff = MathF.Cos(ang) * rNorm * driftRadius * aspect;
                    float lzOff = MathF.Sin(ang) * rNorm * driftRadius;
                    float px = Math.Clamp(dx + lxOff * driftCos - lzOff * driftSin, 0.25f, 63.75f);
                    float pz = Math.Clamp(dz + lxOff * driftSin + lzOff * driftCos, 0.25f, 63.75f);
                    if (SampleCachedSurface(surfaces, px, pz) != SurfGrass)
                        continue;
                    if (SampleCachedHeight(coniferShade, px, pz) >= 0.24f)
                        continue;
                    if (IsInsideRockFootprint(rockFootprints, px, pz, 0.55f))
                        continue;

                    int spIdx = wfRng.NextDouble() < 0.80 ? primarySpecies : secondarySpecies;
                    WildernessAssets.MeshAsset wf = _assets.WildflowerVariants[spIdx];
                    float py = SampleCachedHeight(heights, px, pz);
                    Vector3 n = SampleCachedNormal(heights, px, pz);
                    Vector3 up = Vector3.Up.Lerp(n, 0.42f).Normalized();
                    float targetH = (0.30f + (float)wfRng.NextDouble() * 0.22f) * Tuning.GrassHeightMult;
                    float scY = targetH / MathF.Max(0.10f, wf.NativeHeightM);
                    float scXZ = scY * (0.88f + (float)wfRng.NextDouble() * 0.28f); // 1:1 botanical proportions!
                    float pyaw = (float)(wfRng.NextDouble() * MathF.Tau);
                    Basis b = BasisAlignedToNormal(up, pyaw, new Vector3(scXZ, scY, scXZ));
                    AddCellAssetToBuckets(wildflowerBuckets, px, pz, wf, new Transform3D(b, new Vector3(px, py - 0.03f, pz)));
                }
            }
        }

        AppendBuckets(
            outputBuckets, grassCoverBuckets,
            castShadow: false, visibilityRangeEndM: 52.0f, visibilityRangeEndMarginM: 10.0f,
            lodBias: 0.14f);

        AppendBuckets(
            outputBuckets, wildflowerBuckets,
            castShadow: false, visibilityRangeEndM: 58.0f, visibilityRangeEndMarginM: 12.0f,
            lodBias: 0.16f);

        AppendBuckets(
            outputBuckets, coverBuckets,
            castShadow: false, visibilityRangeEndM: 62.0f, visibilityRangeEndMarginM: 12.0f,
            lodBias: 0.12f);

        AppendBuckets(
            outputBuckets, shrubCoverBuckets,
            castShadow: false, visibilityRangeEndM: 88.0f, visibilityRangeEndMarginM: 16.0f,
            lodBias: 0.14f);

        AppendBuckets(
            outputBuckets, stumpBuckets,
            castShadow: true, visibilityRangeEndM: 60.0f, visibilityRangeEndMarginM: 12.0f,
            lodBias: 0.22f);

        AppendBuckets(
            outputBuckets, twigBuckets,
            castShadow: false, visibilityRangeEndM: 48.0f, visibilityRangeEndMarginM: 10.0f,
            lodBias: 0.14f);

        AppendBuckets(
            outputBuckets, screeCoverBuckets,
            castShadow: false, visibilityRangeEndM: 65.0f, visibilityRangeEndMarginM: 10.0f,
            lodBias: 0.15f);

        AppendBuckets(
            outputBuckets, largeScreeCoverBuckets,
            castShadow: false, visibilityRangeEndM: 110.0f, visibilityRangeEndMarginM: 12.0f,
            lodBias: 0.22f);

        AppendBuckets(
            outputBuckets, cragCoverBuckets,
            castShadow: true, visibilityRangeEndM: 165.0f, visibilityRangeEndMarginM: 25.0f,
            lodBias: 0.45f);

        AppendBuckets(
            outputBuckets, monolithBuckets,
            castShadow: true, visibilityRangeEndM: 750.0f, visibilityRangeEndMarginM: 60.0f,
            lodBias: 0.90f);
    }

    private void PopulateNearAlpineOutcrops(
        TerrainField terrain, ChunkCoord coord, float[] chunkGridHeights, int lodStepM,
        double minX, double minZ, List<PreparedBucket> outputBuckets,
        List<(float X, float Z, float Radius)> monolithFootprints = null!)
    {
        const int chunkSpanM = 64;
        const int gridSide = chunkSpanM + 1;

        float coarseMinElev = float.PositiveInfinity;
        float coarseMaxElev = float.NegativeInfinity;
        float coarseMaxRockfall = 0.0f;
        for (int iz = 0; iz <= chunkSpanM; iz += 8)
        {
            double wz = minZ + iz;
            for (int ix = 0; ix <= chunkSpanM; ix += 8)
            {
                double wx = minX + ix;
                float h = SampleChunkGridTriangleHeight(chunkGridHeights, lodStepM, ix, iz);
                if (h < coarseMinElev)
                    coarseMinElev = h;
                if (h > coarseMaxElev)
                    coarseMaxElev = h;
                float rf = SampleRockfallField((float)wx, (float)wz);
                if (rf > coarseMaxRockfall)
                    coarseMaxRockfall = rf;
            }
        }
        bool mightHaveAlpine = lodStepM <= 2 && coarseMaxElev > 95.0f;
        bool mightHaveRockfall = coarseMaxRockfall > 0.14f;
        if (!mightHaveAlpine && !mightHaveRockfall)
            return;

        var heights = new float[gridSide * gridSide];
        var surfaces = new byte[gridSide * gridSide];
        float minElev = float.PositiveInfinity;
        float maxElev = float.NegativeInfinity;
        for (int iz = 0; iz < gridSide; iz++)
        {
            Meter zm = Meter.Create(minZ + iz);
            int row = iz * gridSide;
            for (int ix = 0; ix < gridSide; ix++)
            {
                Meter xm = Meter.Create(minX + ix);
                float hVal = SampleChunkGridTriangleHeight(chunkGridHeights, lodStepM, ix, iz);
                heights[row + ix] = hVal;
                if (hVal < minElev)
                    minElev = hVal;
                if (hVal > maxElev)
                    maxElev = hVal;
                surfaces[row + ix] = EncodeSurface(terrain.SurfaceAt(xm, zm));
            }
        }

        var cragCoverBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        var monolithBuckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();

        if (lodStepM <= 2 && maxElev > 95.0f)
        {
            AddAlpineBedrockOutcropRibs(
                cragCoverBuckets, null!, surfaces, heights,
                coord, minX, minZ, isHero: false);
        }

        AddWoodlandRockfallPiles(
            terrain, monolithBuckets, lodStepM <= 2 ? cragCoverBuckets : null!, null!, null!, null!, null!, null!,
            surfaces, heights, coord, minX, minZ, isHero: false, monolithFootprints: monolithFootprints);

        if (lodStepM <= 2)
        {
            AppendBuckets(
                outputBuckets, cragCoverBuckets,
                castShadow: false, visibilityRangeEndM: 220.0f, visibilityRangeEndMarginM: 30.0f,
                lodBias: 0.50f);
        }

        AppendBuckets(
            outputBuckets, monolithBuckets,
            castShadow: false, visibilityRangeEndM: 750.0f, visibilityRangeEndMarginM: 60.0f,
            lodBias: 0.90f);
    }

    private void PopulateMidRangeUnderstory(
        TerrainField terrain, ChunkCoord coord, float[] chunkGridHeights, int lodStepM,
        double minX, double minZ, List<PreparedBucket> outputBuckets)
    {
        if (_assets.FastShrubVariants.Length == 0 && _assets.ConiferSapling == null)
            return;

        const int coarseStepM = 4;
        const int coarseSide = 17;
        var heights = new float[coarseSide * coarseSide];
        var surfaces = new byte[coarseSide * coarseSide];
        float minElev = float.PositiveInfinity;

        for (int iz = 0; iz < coarseSide; iz++)
        {
            float lz = iz * coarseStepM;
            Meter zm = Meter.Create(minZ + lz);
            int row = iz * coarseSide;
            for (int ix = 0; ix < coarseSide; ix++)
            {
                float lx = ix * coarseStepM;
                Meter xm = Meter.Create(minX + lx);
                float hVal = SampleChunkGridTriangleHeight(chunkGridHeights, lodStepM, lx, lz);
                heights[row + ix] = hVal;
                if (hVal < minElev)
                    minElev = hVal;
                surfaces[row + ix] = EncodeSurface(terrain.SurfaceAt(xm, zm));
            }
        }

        if (minElev >= 145.0f)
            return;

        var buckets = new Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>>();
        uint seed = StableHash($"mid_understory_{coord.ChunkX}_{coord.ChunkZ}");
        var rng = new Random((int)seed);
        const int clusterCount = 350;

        for (int c = 0; c < clusterCount; c++)
        {
            float cx = 0.5f + (float)rng.NextDouble() * 63.0f;
            float cz = 0.5f + (float)rng.NextDouble() * 63.0f;
            byte surf = SampleCoarseSurface(surfaces, cx, cz);
            if (surf != SurfDirt && surf != SurfGrass)
                continue;

            float cy = SampleChunkGridTriangleHeight(chunkGridHeights, lodStepM, cx, cz);
            if (cy >= 145.0f)
                continue;

            float wx = (float)minX + cx;
            float wz = (float)minZ + cz;
            float thicketField = Math.Clamp(
                0.48f
                + 0.34f * MathF.Sin(wx * 0.095f + wz * 0.065f)
                + 0.22f * MathF.Cos(wx * 0.21f - wz * 0.17f),
                0.0f, 1.0f);
            bool inThicket = thicketField > 0.50f;

            if (inThicket)
            {
                int bushes = 1 + (rng.NextDouble() < 0.45 ? 1 : 0);
                for (int i = 0; i < bushes; i++)
                {
                    float px = cx;
                    float pz = cz;
                    if (i > 0)
                    {
                        float ang = (float)(rng.NextDouble() * MathF.Tau);
                        float r = 0.45f + (float)rng.NextDouble() * 1.15f;
                        px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.2f, 63.8f);
                        pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.2f, 63.8f);
                        byte ps = SampleCoarseSurface(surfaces, px, pz);
                        if (ps != SurfDirt && ps != SurfGrass)
                            continue;
                    }
                    AddMidRangeShrub(buckets, heights, chunkGridHeights, lodStepM, px, pz, rng, 0.48f, 0.92f, xzSpread: 1.25f);
                }

                if (_assets.ConiferSapling != null && rng.NextDouble() < 0.28)
                {
                    float ang = (float)(rng.NextDouble() * MathF.Tau);
                    float r = 0.45f + (float)rng.NextDouble() * 1.35f;
                    float sx = Math.Clamp(cx + MathF.Cos(ang) * r, 0.2f, 63.8f);
                    float sz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.2f, 63.8f);
                    byte ss = SampleCoarseSurface(surfaces, sx, sz);
                    if (ss == SurfDirt || ss == SurfGrass)
                        AddMidRangeSapling(buckets, heights, chunkGridHeights, lodStepM, sx, sz, rng, 1.0f, 2.4f);
                }
            }
            else
            {
                double roll = rng.NextDouble();
                if (roll < 0.48)
                    AddMidRangeShrub(buckets, heights, chunkGridHeights, lodStepM, cx, cz, rng, 0.40f, 0.82f, xzSpread: 1.20f);
                else if (roll < 0.64 && _assets.ConiferSapling != null)
                    AddMidRangeSapling(buckets, heights, chunkGridHeights, lodStepM, cx, cz, rng, 1.0f, 2.4f);
            }
        }

        AppendBuckets(
            outputBuckets, buckets,
            castShadow: false, visibilityRangeEndM: 145.0f, visibilityRangeEndMarginM: 20.0f,
            lodBias: 0.25f);
    }

    private void AddMidRangeShrub(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float[] chunkGridHeights, int lodStepM,
        float lx, float lz, Random rng, float minHeightM, float maxHeightM, float xzSpread)
    {
        if (_assets.FastShrubVariants.Length == 0)
            return;

        float y = SampleChunkGridTriangleHeight(chunkGridHeights, lodStepM, lx, lz);
        Vector3 normal = SampleCoarseNormal(heights, lx, lz);
        Vector3 up = Vector3.Up.Lerp(normal, 0.35f).Normalized();
        WildernessAssets.MeshAsset shrub = _assets.FastShrubVariants[rng.Next(_assets.FastShrubVariants.Length)];
        float yaw = (float)(rng.NextDouble() * MathF.Tau);
        float clampedMin = Math.Clamp(minHeightM, 0.30f, 0.92f);
        float clampedMax = Math.Clamp(maxHeightM, clampedMin, 0.92f);
        float targetH = (clampedMin + (float)rng.NextDouble() * (clampedMax - clampedMin)) * Tuning.ShrubHeightMult;
        float scaleY = targetH / MathF.Max(0.15f, shrub.NativeHeightM);
        float clampedSpread = Math.Clamp(xzSpread, 1.15f, 1.55f);
        float scaleXZ = scaleY * clampedSpread * Tuning.ShrubSpreadMult * (0.95f + 0.10f * (float)rng.NextDouble());
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
        AddCellAssetToBuckets(buckets, lx, lz, shrub, new Transform3D(basis, new Vector3(lx, y - 0.05f, lz)), splitSubCells: false);
    }

    private void AddMidRangeSapling(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float[] chunkGridHeights, int lodStepM,
        float lx, float lz, Random rng, float minHeightM, float maxHeightM)
    {
        if (_assets.ConiferSapling == null)
            return;

        float y = SampleChunkGridTriangleHeight(chunkGridHeights, lodStepM, lx, lz);
        SampleCoarseSlope(heights, lx, lz, out float dhdx, out float dhdz);
        float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
        Vector3 normal = new Vector3(-dhdx, 1.0f, -dhdz).Normalized();
        Vector3 up = Vector3.Up.Lerp(normal, 0.15f).Normalized();
        float yaw = (float)(rng.NextDouble() * MathF.Tau);
        float targetH = minHeightM + (float)rng.NextDouble() * (maxHeightM - minHeightM);
        float aboveGroundH = MathF.Max(0.2f, _assets.ConiferSapling.NativeHeightM - _assets.ConiferSapling.RootPlungeM);
        float scaleY = targetH / aboveGroundH;
        float scaleXZ = scaleY * (0.90f + 0.22f * (float)rng.NextDouble());
        float sinkY = -(_assets.ConiferSapling.RootPlungeM * scaleY) - 0.04f - slope * 0.16f;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
        AddCellAssetToBuckets(buckets, lx, lz, _assets.ConiferSapling, new Transform3D(basis, new Vector3(lx, y + sinkY, lz)), splitSubCells: false);
    }

    private static byte SampleCoarseSurface(byte[] surfaces, float lx, float lz)
    {
        int ix = Math.Clamp((int)MathF.Round(lx * 0.25f), 0, 16);
        int iz = Math.Clamp((int)MathF.Round(lz * 0.25f), 0, 16);
        return surfaces[iz * 17 + ix];
    }

    private static float SampleCoarseHeight(float[] heights, float lx, float lz)
    {
        float gx = Math.Clamp(lx * 0.25f, 0f, 16f);
        float gz = Math.Clamp(lz * 0.25f, 0f, 16f);
        int ix = Math.Min(15, (int)gx);
        int iz = Math.Min(15, (int)gz);
        float fx = gx - ix;
        float fz = gz - iz;
        int row0 = iz * 17 + ix;
        int row1 = row0 + 17;
        float h0 = heights[row0] + (heights[row0 + 1] - heights[row0]) * fx;
        float h1 = heights[row1] + (heights[row1 + 1] - heights[row1]) * fx;
        return h0 + (h1 - h0) * fz;
    }

    private static void SampleCoarseSlope(float[] heights, float lx, float lz, out float dhdx, out float dhdz)
    {
        const float step = 2.0f;
        float x0 = MathF.Max(0f, lx - step);
        float x1 = MathF.Min(64f, lx + step);
        float z0 = MathF.Max(0f, lz - step);
        float z1 = MathF.Min(64f, lz + step);
        dhdx = (SampleCoarseHeight(heights, x1, lz) - SampleCoarseHeight(heights, x0, lz)) / MathF.Max(0.1f, x1 - x0);
        dhdz = (SampleCoarseHeight(heights, lx, z1) - SampleCoarseHeight(heights, lx, z0)) / MathF.Max(0.1f, z1 - z0);
    }

    private static Vector3 SampleCoarseNormal(float[] heights, float lx, float lz)
    {
        SampleCoarseSlope(heights, lx, lz, out float dhdx, out float dhdz);
        return new Vector3(-dhdx, 1.0f, -dhdz).Normalized();
    }

    private static float SampleRockfallField(float wx, float wz)
    {
        float o0 = RockfallValueNoise(wx * 0.0105f + 13.7f, wz * 0.0105f - 8.4f, 4129);
        float o1 = RockfallValueNoise(wx * 0.0215f - 5.3f, wz * 0.0215f + 19.1f, 9277);
        return o0 * 0.68f + o1 * 0.32f;
    }

    private static float RockfallValueNoise(float x, float z, int seed)
    {
        int x0 = (int)MathF.Floor(x);
        int z0 = (int)MathF.Floor(z);
        float fx = x - x0;
        float fz = z - z0;
        float u = fx * fx * (3.0f - 2.0f * fx);
        float v = fz * fz * (3.0f - 2.0f * fz);
        float v00 = RockfallHash01(x0, z0, seed);
        float v10 = RockfallHash01(x0 + 1, z0, seed);
        float v01 = RockfallHash01(x0, z0 + 1, seed);
        float v11 = RockfallHash01(x0 + 1, z0 + 1, seed);
        float nx0 = v00 + (v10 - v00) * u;
        float nx1 = v01 + (v11 - v01) * u;
        return nx0 + (nx1 - nx0) * v;
    }

    private static float RockfallHash01(int x, int z, int seed)
    {
        unchecked
        {
            uint h = (uint)x * 0x9E3779B1u ^ (uint)z * 0x85EBCA77u ^ (uint)seed * 0xC2B2AE3Du;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            h *= 0x846CA68Bu;
            h ^= h >> 16;
            return (h & 0x00FFFFFFu) * (1.0f / 16777216.0f);
        }
    }

    private static bool IsPointWaterOrRoadBlocked(TerrainField terrain, double px, double pz)
    {
        Meter xm = Meter.Create(px);
        Meter zm = Meter.Create(pz);
        if (terrain.IsTrailAt(xm, zm))
            return true;
        string surf = terrain.SurfaceAt(xm, zm);
        if (surf == "road" || surf == "mud")
            return true;
        WaterSample ws = terrain.WaterAt(xm, zm);
        return ws.IsSubmerged
            || ws.WetnessFrac.ToDisplayDouble() > 0.18
            || ws.BedCarveMeters.Meters().ToDisplayDouble() > 0.12;
    }

    private static bool IsFootprintClearOfWaterAndRoad(TerrainField terrain, double wx, double wz, float radiusM)
    {
        if (IsPointWaterOrRoadBlocked(terrain, wx, wz))
            return false;

        float innerR = radiusM * 0.5f;
        if (innerR > 0.25f)
        {
            const int innerAngles = 12;
            for (int i = 0; i < innerAngles; i++)
            {
                float ang = i * (MathF.Tau / innerAngles);
                if (IsPointWaterOrRoadBlocked(terrain, wx + MathF.Cos(ang) * innerR, wz + MathF.Sin(ang) * innerR))
                    return false;
            }
        }

        if (radiusM > 0.25f)
        {
            const int midAngles = 16;
            for (int i = 0; i < midAngles; i++)
            {
                float ang = i * (MathF.Tau / midAngles);
                if (IsPointWaterOrRoadBlocked(terrain, wx + MathF.Cos(ang) * radiusM, wz + MathF.Sin(ang) * radiusM))
                    return false;
            }
        }

        float outerR = radiusM + 1.8f;
        const int outerAngles = 16;
        for (int i = 0; i < outerAngles; i++)
        {
            float ang = i * (MathF.Tau / outerAngles);
            if (IsPointWaterOrRoadBlocked(terrain, wx + MathF.Cos(ang) * outerR, wz + MathF.Sin(ang) * outerR))
                return false;
        }

        return true;
    }

    private static bool IsNearSubmergedWater(TerrainField terrain, double wx, double wz, float radiusM)
    {
        if (terrain.WaterAt(Meter.Create(wx), Meter.Create(wz)).IsSubmerged)
            return true;
        const int angles = 8;
        for (int i = 0; i < angles; i++)
        {
            float ang = i * (MathF.Tau / angles);
            if (terrain.WaterAt(Meter.Create(wx + MathF.Cos(ang) * radiusM), Meter.Create(wz + MathF.Sin(ang) * radiusM)).IsSubmerged)
                return true;
        }
        return false;
    }

    private void AddWoodlandRockfallPiles(
        TerrainField terrain,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> monolithBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> cragBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> largeScreeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> shrubBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> coverBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> woodBuckets,
        byte[] surfaces, float[] heights, ChunkCoord coord, double minX, double minZ, bool isHero,
        List<(float X, float Z, float Radius)> rockFootprints = null!,
        List<(float X, float Z, float Radius)> monolithFootprints = null!,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> grassBuckets = null!,
        float[] coniferShade = null!)
    {
        uint chunkSeed = StableHash($"woodland_rockfall_{coord.ChunkX}_{coord.ChunkZ}");
        var chunkRng = new Random((int)chunkSeed);
        int maxCenters = 2 + chunkRng.Next(3);
        const float minSpacingSq = 15.0f * 15.0f;
        const int candidateCount = 56;

        var placed = new List<(float X, float Z)>(maxCenters);

        for (int i = 0; i < candidateCount && placed.Count < maxCenters; i++)
        {
            float cx = 5.5f + (float)chunkRng.NextDouble() * 53.0f;
            float cz = 5.5f + (float)chunkRng.NextDouble() * 53.0f;
            uint siteSeed = StableHash($"rockfall_pile_{coord.ChunkX}_{coord.ChunkZ}_{i}");
            var siteRng = new Random((int)siteSeed);

            float y = SampleCachedHeight(heights, cx, cz);
            if (y >= 290.0f)
                continue;

            byte surf = SampleCachedSurface(surfaces, cx, cz);
            if (surf == SurfRoad || surf == SurfSnow || surf == SurfMud)
                continue;

            float wx = (float)minX + cx;
            float wz = (float)minZ + cz;
            if (SampleRockfallField(wx, wz) <= 0.20f)
                continue;

            bool tooClose = false;
            for (int p = 0; p < placed.Count; p++)
            {
                float dx = cx - placed[p].X;
                float dz = cz - placed[p].Z;
                if (dx * dx + dz * dz < minSpacingSq)
                {
                    tooClose = true;
                    break;
                }
            }
            if (tooClose)
                continue;

            // Gigantic Colorado glacial erratics & rockfall monoliths (up on mountains AND rolled into valley floors!):
            // ~18% colossal landmark monoliths (20-28m span, 14-20m tall),
            // ~42% house-sized (14-22m span, 10-15.5m tall),
            // ~40% bus-sized (9.5-14.5m span, 6.5-10.0m tall).
            double sizeTier = siteRng.NextDouble();
            float primarySpan;
            float primaryHeight;
            if (sizeTier < 0.18)
            {
                primarySpan = 20.0f + (float)siteRng.NextDouble() * 8.0f;
                primaryHeight = 14.0f + (float)siteRng.NextDouble() * 6.0f;
            }
            else if (sizeTier < 0.60)
            {
                primarySpan = 14.0f + (float)siteRng.NextDouble() * 8.0f;
                primaryHeight = 10.0f + (float)siteRng.NextDouble() * 5.5f;
            }
            else
            {
                primarySpan = 9.5f + (float)siteRng.NextDouble() * 5.0f;
                primaryHeight = 6.5f + (float)siteRng.NextDouble() * 3.5f;
            }

            if (!IsFootprintClearOfWaterAndRoad(terrain, minX + cx, minZ + cz, primarySpan * 0.55f + 2.0f))
                continue;

            placed.Add((cx, cz));

            // ~68% of giant clusters have 2-3 huge boulders that rolled down and collided/wedged against each other!
            int monolithCount = 1 + (siteRng.NextDouble() < 0.68 ? (siteRng.NextDouble() < 0.38 ? 2 : 1) : 0);
            float collideBaseAng = (float)(siteRng.NextDouble() * MathF.Tau);
            for (int m = 0; m < monolithCount; m++)
            {
                float targetSpan;
                float targetHeight;
                float mx = cx;
                float mz = cz;
                if (m == 0)
                {
                    targetSpan = primarySpan;
                    targetHeight = primaryHeight;
                }
                else
                {
                    // Second/third boulder wedged tightly against the primary boulder where they stopped each other
                    float frac = m == 1 ? (0.55f + (float)siteRng.NextDouble() * 0.30f) : (0.38f + (float)siteRng.NextDouble() * 0.24f);
                    targetSpan = MathF.Max(5.5f, primarySpan * frac);
                    targetHeight = MathF.Max(4.2f, primaryHeight * frac);
                    float mAng = collideBaseAng + (m == 2 ? (1.15f + (float)siteRng.NextDouble() * 0.9f) : 0f);
                    float mDist = 0.42f * (primarySpan + targetSpan) * (0.82f + (float)siteRng.NextDouble() * 0.20f);
                    mx = Math.Clamp(cx + MathF.Cos(mAng) * mDist, 3.0f, 61.0f);
                    mz = Math.Clamp(cz + MathF.Sin(mAng) * mDist, 3.0f, 61.0f);
                    byte ms = SampleCachedSurface(surfaces, mx, mz);
                    if (ms == SurfRoad || ms == SurfSnow || ms == SurfMud)
                        continue;
                    if (!IsFootprintClearOfWaterAndRoad(terrain, minX + mx, minZ + mz, targetSpan * 0.55f + 2.0f))
                        continue;
                }

                WildernessAssets.MeshAsset rock = PickAlpineOutcropAsset(siteRng);
                if (rock == null)
                    continue;

                float my = SampleCachedHeight(heights, mx, mz);
                SampleCachedSlope(heights, mx, mz, out float dhdx, out float dhdz);
                float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
                Vector3 normal = new Vector3(-dhdx, 1.0f, -dhdz).Normalized();
                Vector3 up = Vector3.Up.Lerp(normal, 0.22f).Normalized();
                float yaw = (float)(siteRng.NextDouble() * MathF.Tau);

                float scaleXZ = targetSpan / MathF.Max(0.05f, rock.NativeSpanM);
                float scaleY = targetHeight / MathF.Max(0.05f, rock.NativeHeightM);
                scaleY = MathF.Min(scaleY, scaleXZ * 1.15f);
                float worldH = scaleY * rock.NativeHeightM;
                // Ground cleanly without burying the towering monolith: 30-38% base embed + downhill slope drop
                float embedFrac = 0.30f + (float)siteRng.NextDouble() * 0.08f;
                float slopeSink = slope * 0.38f * (targetSpan * 0.50f);

                Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
                AddCellAssetToBuckets(
                    monolithBuckets, mx, mz, rock,
                    new Transform3D(basis, new Vector3(mx, my - embedFrac * worldH - slopeSink, mz)),
                    splitSubCells: isHero);
                rockFootprints?.Add((mx, mz, targetSpan * 0.48f));
                monolithFootprints?.Add((mx, mz, targetSpan * 0.50f));
            }

            // Ring of medium-large companion boulders (2.2-6.2m) piled & scattered around the giant monoliths
            int companionCount = cragBuckets != null ? (6 + siteRng.Next(5)) : 0;
            float compMinR = MathF.Max(4.2f, primarySpan * 0.42f);
            float compMaxR = MathF.Max(11.5f, primarySpan * 0.90f + 4.5f);
            for (int c = 0; c < companionCount; c++)
            {
                if (!TryPickClusterPoint(surfaces, cx, cz, compMinR, compMaxR, siteRng, out float px, out float pz))
                    continue;
                if (!IsFootprintClearOfWaterAndRoad(terrain, minX + px, minZ + pz, 3.0f))
                    continue;
                float cyaw = (float)(siteRng.NextDouble() * MathF.Tau);
                AddRockOutcropCover(
                    cragBuckets!, heights, px, pz, cyaw, siteRng,
                    minSpanM: 2.2f, maxSpanM: 6.2f, sinkFrac: 0.44f, splitSubCells: isHero,
                    screeBuckets: isHero ? screeBuckets : null!,
                    largeScreeBuckets: isHero ? largeScreeBuckets : null!,
                    surfaces: surfaces,
                    rockFootprints: rockFootprints);
            }

            if (isHero)
            {
                // Generous multi-size skirt of spalled boulders, cobbles & angular rocks of every size around the pile
                int talusCount = 22 + siteRng.Next(12);
                float talusMinR = MathF.Max(3.6f, primarySpan * 0.38f);
                float talusMaxR = MathF.Max(15.0f, primarySpan * 1.15f + 5.5f);
                for (int t = 0; t < talusCount; t++)
                {
                    if (!TryPickClusterPoint(surfaces, cx, cz, talusMinR, talusMaxR, siteRng, out float tx, out float tz))
                        continue;
                    float tyaw = (float)(siteRng.NextDouble() * MathF.Tau);
                    double sizeRoll = siteRng.NextDouble();
                    if (largeScreeBuckets != null && sizeRoll < 0.52)
                        AddScreeRockCover(largeScreeBuckets, heights, tx, tz, tyaw, siteRng, 0.70f, 1.85f, sinkFrac: 0.46f);
                    else if (screeBuckets != null)
                        AddScreeRockCover(screeBuckets, heights, tx, tz, tyaw, siteRng, 0.24f, 0.78f, sinkFrac: 0.48f);
                }

                int collarCount = 12 + siteRng.Next(8);
                for (int b = 0; b < collarCount; b++)
                {
                    if (!TryPickCollarPoint(surfaces, cx, cz, compMinR, compMaxR, siteRng, out float bx, out float bz))
                        continue;
                    float byaw = (float)(siteRng.NextDouble() * MathF.Tau);
                    double roll = siteRng.NextDouble();
                    if (shrubBuckets != null && roll < 0.30 && !IsInsideRockFootprint(rockFootprints, bx, bz, 0.68f))
                    {
                        AddShrubCover(shrubBuckets, heights, bx, bz, byaw, siteRng,
                            minHeightM: 0.42f, maxHeightM: 0.88f, fastOnly: false, xzSpread: 1.22f);
                    }
                    else if (coverBuckets != null && roll < 0.75)
                    {
                        AddUndergrowthCover(coverBuckets, heights, bx, bz, byaw, siteRng, 0.14f, 0.32f,
                            rockFootprints: rockFootprints);
                    }
                    else if (woodBuckets != null || coverBuckets != null)
                    {
                        AddDryBranchCover(woodBuckets ?? coverBuckets!, heights, bx, bz, byaw, siteRng);
                    }
                }

                // Soften the boulder-to-grass base seam with tall hugging meadow grass tufts around the exact rock perimeter
                if (grassBuckets != null)
                {
                    int seamTufts = 16 + siteRng.Next(9);
                    float seamMinR = MathF.Max(2.2f, primarySpan * 0.42f);
                    float seamMaxR = MathF.Max(4.5f, primarySpan * 0.66f);
                    for (int g = 0; g < seamTufts; g++)
                    {
                        if (!TryPickCollarPoint(surfaces, cx, cz, seamMinR, seamMaxR, siteRng, out float gx, out float gz))
                            continue;
                        byte gs = SampleCachedSurface(surfaces, gx, gz);
                        if (gs != SurfGrass && gs != SurfDirt)
                            continue;
                        if (coniferShade != null && SampleCachedHeight(coniferShade, gx, gz) >= 0.26f)
                            continue;
                        float gyaw = (float)(siteRng.NextDouble() * MathF.Tau);
                        AddGrassTuftCover(grassBuckets, heights, gx, gz, gyaw, siteRng,
                            minHeightM: 0.28f, maxHeightM: 0.58f, xzSpread: 1.65f, normalTilt: 0.45f);
                    }
                }
            }
        }
    }

    private void AddAlpineBedrockOutcropRibs(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> cragBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        byte[] surfaces, float[] heights, ChunkCoord coord, double minX, double minZ, bool isHero,
        List<(float X, float Z, float Radius)> rockFootprints = null!,
        List<(float X, float Z, float Radius)> monolithFootprints = null!,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> grassBuckets = null!,
        float[] coniferShade = null!)
    {
        uint outcropSeed = StableHash($"alpine_outcrop_{coord.ChunkX}_{coord.ChunkZ}");
        var outcropRng = new Random((int)outcropSeed);
        int maxOutcrops = isHero ? 12 + outcropRng.Next(9) : 5 + outcropRng.Next(5);
        const float minWidthM = 3.8f;
        const float maxWidthM = 8.5f;
        const float minHeightM = 2.2f;
        const float maxHeightM = 4.8f;
        const float minSpacingSq = 5.5f * 5.5f;
        const int candidateCount = 90;

        var placed = new List<(float X, float Z)>(maxOutcrops);

        for (int i = 0; i < candidateCount && placed.Count < maxOutcrops; i++)
        {
            float lx = 0.5f + (float)outcropRng.NextDouble() * 63.0f;
            float lz = 0.5f + (float)outcropRng.NextDouble() * 63.0f;
            uint siteSeed = StableHash($"alpine_rib_{coord.ChunkX}_{coord.ChunkZ}_{i}");
            var ribRng = new Random((int)siteSeed);

            byte surf = SampleCachedSurface(surfaces, lx, lz);
            float y = SampleCachedHeight(heights, lx, lz);
            SampleCachedSlope(heights, lx, lz, out float dhdx, out float dhdz);
            float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);

            bool surfaceMatch = surf == SurfRock || (surf == SurfGravel && y >= 95.0f && slope >= 0.16f);
            if (!surfaceMatch)
                continue;

            float wx = (float)minX + lx;
            float wz = (float)minZ + lz;
            float talusField = Math.Clamp(
                0.48f
                + 0.32f * MathF.Sin(wx * 0.075f + wz * 0.055f)
                + 0.22f * MathF.Cos(wx * 0.19f - wz * 0.16f),
                0.0f, 1.0f);

            bool steepFace = slope >= 0.24f;
            bool ridgeShoulder = y >= 135.0f && talusField > 0.42f;
            if (!steepFace && !ridgeShoulder)
                continue;

            bool tooClose = false;
            for (int p = 0; p < placed.Count; p++)
            {
                float dx = lx - placed[p].X;
                float dz = lz - placed[p].Z;
                if (dx * dx + dz * dz < minSpacingSq)
                {
                    tooClose = true;
                    break;
                }
            }
            if (tooClose)
                continue;

            WildernessAssets.MeshAsset rock = PickAlpineOutcropAsset(ribRng);
            if (rock == null)
                continue;

            Vector3 normal = new Vector3(-dhdx, 1.0f, -dhdz).Normalized();
            Vector3 up = Vector3.Up.Lerp(normal, 0.45f).Normalized();

            // Contour strike vector (-dhdz, dhdx) aligns rib formation along geological strata.
            float strikeX = -dhdz;
            float strikeZ = dhdx;
            float strikeLenSq = strikeX * strikeX + strikeZ * strikeZ;
            float yaw;
            if (strikeLenSq > 1e-5f)
            {
                float baseYaw = rock.NativeSizeM.X >= rock.NativeSizeM.Z
                    ? MathF.Atan2(-strikeZ, strikeX)
                    : MathF.Atan2(strikeX, strikeZ);
                float flip = ribRng.NextDouble() < 0.5 ? MathF.PI : 0f;
                yaw = baseYaw + flip + ((float)ribRng.NextDouble() * 2.0f - 1.0f) * 0.32f;
            }
            else
            {
                yaw = (float)(ribRng.NextDouble() * MathF.Tau);
            }

            bool giantRib = ribRng.NextDouble() < 0.22;
            float targetSpan = giantRib
                ? 7.8f + (float)ribRng.NextDouble() * 4.6f
                : minWidthM + (float)ribRng.NextDouble() * (maxWidthM - minWidthM);
            float targetHeight = giantRib
                ? 4.8f + (float)ribRng.NextDouble() * 3.0f
                : minHeightM + (float)ribRng.NextDouble() * (maxHeightM - minHeightM);
            float scaleXZ = targetSpan / MathF.Max(0.05f, rock.NativeSpanM);
            float scaleY = targetHeight / MathF.Max(0.05f, rock.NativeHeightM);
            scaleY = MathF.Min(scaleY, scaleXZ * 1.22f);
            float worldH = scaleY * rock.NativeHeightM;
            float embedFrac = 0.48f + (float)ribRng.NextDouble() * 0.08f;
            float embeddedY = y - embedFrac * worldH - slope * 0.46f * MathF.Max(worldH, targetSpan * 0.55f);

            Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
            AddCellAssetToBuckets(cragBuckets, lx, lz, rock, new Transform3D(basis, new Vector3(lx, embeddedY, lz)), splitSubCells: isHero);
            placed.Add((lx, lz));
            rockFootprints?.Add((lx, lz, targetSpan * 0.5f));

            if (isHero && screeBuckets != null)
            {
                var down = new Vector2(-dhdx, -dhdz);
                float downYaw = down.LengthSquared() > 1e-5f
                    ? MathF.Atan2(down.Y, down.X)
                    : (float)(ribRng.NextDouble() * MathF.Tau);
                int screeCount = 6 + ribRng.Next(5);
                for (int s = 0; s < screeCount; s++)
                {
                    float ang = downYaw + ((float)ribRng.NextDouble() * 2.0f - 1.0f) * 1.05f;
                    float dist = 0.42f * targetSpan + (float)ribRng.NextDouble() * 2.20f;
                    float px = Math.Clamp(lx + MathF.Cos(ang) * dist, 0.05f, 63.95f);
                    float pz = Math.Clamp(lz + MathF.Sin(ang) * dist, 0.05f, 63.95f);
                    byte ps = SampleCachedSurface(surfaces, px, pz);
                    if (ps == SurfRoad || ps == SurfSnow)
                        continue;
                    float syaw = (float)(ribRng.NextDouble() * MathF.Tau);
                    AddScreeRockCover(screeBuckets, heights, px, pz, syaw, ribRng, 0.25f, 0.95f, sinkFrac: 0.42f);
                }
            }
        }
    }

    private WildernessAssets.MeshAsset PickAlpineOutcropAsset(Random rng)
    {
        // Use ONLY high-detail craggy sculpted solid boulders for giant monoliths
        // (never smooth low-detail RockMoss01 or open-skirt RockMoss02!).
        if (_assets.Rock09 != null && rng.NextDouble() < 0.25)
            return _assets.Rock09;
        return _assets.Boulder01;
    }

    private void AddDownhillScreeApron(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> largeScreeBuckets,
        byte[] surfaces, float[] heights, float fx, float fz, float dhdx, float dhdz, Random rng)
    {
        var down = new Vector2(-dhdx, -dhdz);
        float downYaw = down.LengthSquared() > 1e-5f
            ? MathF.Atan2(down.Y, down.X)
            : (float)(rng.NextDouble() * MathF.Tau);

        int count = 14 + rng.Next(9);
        for (int i = 0; i < count; i++)
        {
            float ang;
            float r;
            if (i < count * 2 / 5)
            {
                // Tight collar ring around boulder base, gently biased downhill.
                ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 2.15f;
                r = 0.60f + (float)rng.NextDouble() * 1.40f;
            }
            else
            {
                // Downhill talus apron fanning 1.0–4.6 m downslope.
                ang = downYaw + ((float)rng.NextDouble() * 2.0f - 1.0f) * 0.95f;
                r = 1.00f + (float)rng.NextDouble() * 3.60f;
            }

            float px = Math.Clamp(fx + MathF.Cos(ang) * r, 0.05f, 63.95f);
            float pz = Math.Clamp(fz + MathF.Sin(ang) * r, 0.05f, 63.95f);
            byte s = SampleCachedSurface(surfaces, px, pz);
            if (s == SurfRoad || s == SurfSnow)
                continue;

            float yaw = (float)(rng.NextDouble() * MathF.Tau);
            if (rng.NextDouble() < 0.35)
                AddScreeRockCover(largeScreeBuckets, heights, px, pz, yaw, rng, 0.35f, 1.35f, sinkFrac: 0.44f);
            else
                AddScreeRockCover(screeBuckets, heights, px, pz, yaw, rng, 0.14f, 0.50f, sinkFrac: 0.42f);
        }
    }

    private void AddWoodlandRockyPocket(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> cragBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> largeScreeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> coverBuckets,
        byte[] surfaces, float[] heights, float cx, float cz, Random rng,
        List<(float X, float Z, float Radius)> rockFootprints = null!)
    {
        int rocks = 1 + rng.Next(2);
        for (int i = 0; i < rocks; i++)
        {
            float rx = cx;
            float rz = cz;
            if (i > 0 && !TryPickClusterPoint(surfaces, cx, cz, 0.45f, 1.30f, rng, out rx, out rz))
                continue;
            float ryaw = (float)(rng.NextDouble() * MathF.Tau);
            AddRockOutcropCover(cragBuckets, heights, rx, rz, ryaw, rng,
                minSpanM: 0.45f, maxSpanM: 1.35f, sinkFrac: 0.48f,
                screeBuckets: screeBuckets, largeScreeBuckets: largeScreeBuckets, surfaces: surfaces,
                rockFootprints: rockFootprints);
        }

        int hugging = 2 + rng.Next(3);
        for (int i = 0; i < hugging; i++)
        {
            if (!TryPickClusterPoint(surfaces, cx, cz, 0.40f, 1.25f, rng, out float px, out float pz))
                continue;
            float pyaw = (float)(rng.NextDouble() * MathF.Tau);
            double plantRoll = rng.NextDouble();
            if (plantRoll < 0.58)
                AddUndergrowthCover(coverBuckets, heights, px, pz, pyaw, rng, 0.14f, 0.32f,
                    rockFootprints: rockFootprints);
            else
                AddGrassTuftCover(coverBuckets, heights, px, pz, pyaw, rng,
                    minHeightM: 0.28f, maxHeightM: 0.65f, xzSpread: 1.15f, normalTilt: 0.50f,
                    rockFootprints: rockFootprints);
        }
    }

    private static bool TryPickCollarPoint(
        byte[] surfaces, float cx, float cz, float minRadius, float maxRadius,
        Random rng, out float px, out float pz)
    {
        float ang = (float)(rng.NextDouble() * MathF.Tau);
        float r = minRadius + (float)rng.NextDouble() * (maxRadius - minRadius);
        px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, 63.95f);
        pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, 63.95f);
        byte s = SampleCachedSurface(surfaces, px, pz);
        return s != SurfRoad && s != SurfSnow && s != SurfRock;
    }

    private void AddCollarPlant(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> coverBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> woodBuckets,
        float[] heights, float px, float pz, Random rng, bool includeBark,
        List<(float X, float Z, float Radius)> rockFootprints = null!)
    {
        float yaw = (float)(rng.NextDouble() * MathF.Tau);
        double roll = rng.NextDouble();
        if (roll < 0.52)
        {
            AddUndergrowthCover(coverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.32f,
                rockFootprints: rockFootprints);
        }
        else if (roll < 0.82)
        {
            AddGrassTuftCover(coverBuckets, heights, px, pz, yaw, rng,
                minHeightM: 0.28f, maxHeightM: 0.68f, xzSpread: 1.15f, normalTilt: 0.50f,
                rockFootprints: rockFootprints);
        }
        else if (!includeBark || roll < 0.955)
        {
            AddDryBranchCover(woodBuckets, heights, px, pz, yaw, rng);
        }
        else
        {
            AddBarkDebrisCover(coverBuckets, heights, px, pz, yaw, rng);
        }
    }

    private void AddThicketCluster(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> shrubBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> coverBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> woodBuckets,
        byte[] surfaces, float[] heights, float cx, float cz, Random rng,
        List<(float X, float Z, float Radius)> rockFootprints = null!)
    {
        int bushes = 2 + rng.Next(2);
        for (int i = 0; i < bushes; i++)
        {
            if (!TryPickClusterPoint(surfaces, cx, cz, 0.0f, 1.15f, rng, out float px, out float pz))
                continue;
            if (IsInsideRockFootprint(rockFootprints, px, pz, 0.68f))
                continue;
            float yaw = (float)(rng.NextDouble() * MathF.Tau);
            float xzSpread = 1.15f + 0.20f * (float)rng.NextDouble();
            AddShrubCover(shrubBuckets, heights, px, pz, yaw, rng,
                minHeightM: 0.38f, maxHeightM: 0.85f, fastOnly: false, xzSpread: xzSpread);
        }

        int underPlants = 3 + rng.Next(3);
        for (int i = 0; i < underPlants; i++)
        {
            if (!TryPickClusterPoint(surfaces, cx, cz, 0.15f, 1.25f, rng, out float px, out float pz))
                continue;
            float yaw = (float)(rng.NextDouble() * MathF.Tau);
            AddUndergrowthCover(coverBuckets, heights, px, pz, yaw, rng, 0.14f, 0.32f,
                rockFootprints: rockFootprints);
        }

        if (_assets.ConiferSapling != null && rng.NextDouble() < 0.30
            && TryPickClusterPoint(surfaces, cx, cz, 0.25f, 1.25f, rng, out float sx, out float sz))
        {
            float syaw = (float)(rng.NextDouble() * MathF.Tau);
            AddSaplingCover(shrubBuckets, heights, sx, sz, syaw, rng, minHeightM: 0.65f, maxHeightM: 1.85f);
        }

        if (TryPickClusterPoint(surfaces, cx, cz, 0.10f, 1.00f, rng, out float tx, out float tz))
        {
            float yaw = (float)(rng.NextDouble() * MathF.Tau);
            AddDryBranchCover(woodBuckets, heights, tx, tz, yaw, rng);
        }
    }

    private static bool TryPickClusterPoint(
        byte[] surfaces, float cx, float cz, float minRadius, float maxRadius,
        Random rng, out float px, out float pz)
    {
        float ang = (float)(rng.NextDouble() * MathF.Tau);
        float r = minRadius + (float)rng.NextDouble() * (maxRadius - minRadius);
        px = Math.Clamp(cx + MathF.Cos(ang) * r, 0.05f, 63.95f);
        pz = Math.Clamp(cz + MathF.Sin(ang) * r, 0.05f, 63.95f);
        byte s = SampleCachedSurface(surfaces, px, pz);
        return s != SurfRoad && s != SurfSnow;
    }

    private static byte SampleCachedSurface(byte[] surfaces, float lx, float lz)
    {
        int ix = Math.Clamp((int)MathF.Round(lx), 0, 64);
        int iz = Math.Clamp((int)MathF.Round(lz), 0, 64);
        return surfaces[iz * 65 + ix];
    }

    private static float SampleCachedHeight(float[] heights, float lx, float lz)
        => SampleChunkGridTriangleHeight(heights, 1, lx, lz);

    private static float SampleChunkGridTriangleHeight(float[] gridHeights, int stepM, float lx, float lz)
    {
        int cells = Math.Max(1, 64 / stepM);
        int vSide = cells + 1;
        return SampleGridTriangleHeight(gridHeights, vSide, 0f, stepM, lx, lz);
    }

    private static float SampleChunkGridTriangleSlope(float[] gridHeights, int stepM, float lx, float lz)
    {
        int cells = Math.Max(1, 64 / stepM);
        int vSide = cells + 1;
        SampleGridTriangleHeightAndSlope(gridHeights, vSide, 0f, stepM, lx, lz, out float gx, out float gz);
        return MathF.Sqrt(gx * gx + gz * gz);
    }

    private static float SampleGridTriangleHeight(
        float[] grid, int vSide, float outerHalfM, float stepM, float lx, float lz)
    {
        float gx = (lx + outerHalfM) / stepM;
        float gz = (lz + outerHalfM) / stepM;
        int ix = Math.Clamp((int)MathF.Floor(gx), 0, vSide - 2);
        int iz = Math.Clamp((int)MathF.Floor(gz), 0, vSide - 2);
        float fx = Math.Clamp(gx - ix, 0f, 1f);
        float fz = Math.Clamp(gz - iz, 0f, 1f);
        int i00 = iz * vSide + ix;
        int i10 = i00 + 1;
        int i01 = i00 + vSide;
        int i11 = i01 + 1;
        float h00 = grid[i00];
        float h10 = grid[i10];
        float h01 = grid[i01];
        float h11 = grid[i11];
        if (fx + fz <= 1.0f)
            return h00 + fx * (h10 - h00) + fz * (h01 - h00);
        return h11 + (1.0f - fx) * (h01 - h11) + (1.0f - fz) * (h10 - h11);
    }

    private static float SampleGridTriangleHeightAndSlope(
        float[] grid, int vSide, float outerHalfM, float stepM, float lx, float lz,
        out float dhdx, out float dhdz)
    {
        float gx = (lx + outerHalfM) / stepM;
        float gz = (lz + outerHalfM) / stepM;
        int ix = Math.Clamp((int)MathF.Floor(gx), 0, vSide - 2);
        int iz = Math.Clamp((int)MathF.Floor(gz), 0, vSide - 2);
        float fx = Math.Clamp(gx - ix, 0f, 1f);
        float fz = Math.Clamp(gz - iz, 0f, 1f);
        int i00 = iz * vSide + ix;
        int i10 = i00 + 1;
        int i01 = i00 + vSide;
        int i11 = i01 + 1;
        float h00 = grid[i00];
        float h10 = grid[i10];
        float h01 = grid[i01];
        float h11 = grid[i11];
        float invStep = 1.0f / stepM;
        if (fx + fz <= 1.0f)
        {
            dhdx = (h10 - h00) * invStep;
            dhdz = (h01 - h00) * invStep;
            return h00 + fx * (h10 - h00) + fz * (h01 - h00);
        }
        dhdx = (h11 - h01) * invStep;
        dhdz = (h11 - h10) * invStep;
        return h11 + (1.0f - fx) * (h01 - h11) + (1.0f - fz) * (h10 - h11);
    }

    private static void SampleCachedSlope(float[] heights, float lx, float lz, out float dhdx, out float dhdz)
    {
        const float step = 0.85f;
        float x0 = MathF.Max(0f, lx - step);
        float x1 = MathF.Min(64f, lx + step);
        float z0 = MathF.Max(0f, lz - step);
        float z1 = MathF.Min(64f, lz + step);
        dhdx = (SampleCachedHeight(heights, x1, lz) - SampleCachedHeight(heights, x0, lz)) / MathF.Max(0.1f, x1 - x0);
        dhdz = (SampleCachedHeight(heights, lx, z1) - SampleCachedHeight(heights, lx, z0)) / MathF.Max(0.1f, z1 - z0);
    }

    private static Vector3 SampleCachedNormal(float[] heights, float lx, float lz)
    {
        SampleCachedSlope(heights, lx, lz, out float dhdx, out float dhdz);
        return new Vector3(-dhdx, 1.0f, -dhdz).Normalized();
    }

    private static bool IsInsideRockFootprint(
        List<(float X, float Z, float Radius)> rockFootprints, float lx, float lz, float radiusScale = 0.72f)
    {
        if (rockFootprints == null)
            return false;
        for (int i = 0; i < rockFootprints.Count; i++)
        {
            var fp = rockFootprints[i];
            float r = fp.Radius * radiusScale;
            float dx = lx - fp.X;
            float dz = lz - fp.Z;
            if (dx * dx + dz * dz < r * r)
                return true;
        }
        return false;
    }

    private void AddGrassTuftCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw,
        Random rng, float minHeightM, float maxHeightM, float xzSpread, float normalTilt,
        List<(float X, float Z, float Radius)> rockFootprints = null!)
    {
        if (_assets.GrassTuftVariants.Length == 0) return;
        if (IsInsideRockFootprint(rockFootprints, lx, lz, 0.72f)) return;

        float y = SampleCachedHeight(heights, lx, lz);
        Vector3 normal = SampleCachedNormal(heights, lx, lz);
        Vector3 up = Vector3.Up.Lerp(normal, normalTilt).Normalized();
        WildernessAssets.MeshAsset tuft = _assets.GrassTuftVariants[rng.Next(_assets.GrassTuftVariants.Length)];
        float targetH = (minHeightM + (float)rng.NextDouble() * (maxHeightM - minHeightM)) * Tuning.GrassHeightMult;
        float scaleY = targetH / MathF.Max(0.12f, tuft.NativeHeightM);
        float scaleXZ = scaleY * xzSpread * Tuning.GrassSpreadMult;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
        AddCellAssetToBuckets(buckets, lx, lz, tuft, new Transform3D(basis, new Vector3(lx, y - 0.03f, lz)));
    }

    private void AddUndergrowthCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng, float minHeightM, float maxHeightM,
        List<(float X, float Z, float Radius)> rockFootprints = null!)
    {
        WildernessAssets.MeshAsset[] pool = _assets.UnderstoryVariants.Length > 0
            ? _assets.UnderstoryVariants
            : _assets.NettleVariants;
        if (pool.Length == 0) return;
        if (IsInsideRockFootprint(rockFootprints, lx, lz, 0.68f)) return;

        float y = SampleCachedHeight(heights, lx, lz);
        Vector3 normal = SampleCachedNormal(heights, lx, lz);
        Vector3 up = Vector3.Up.Lerp(normal, 0.50f).Normalized();
        WildernessAssets.MeshAsset plant = pool[rng.Next(pool.Length)];
        float clampedMin = Math.Clamp(minHeightM, 0.14f, 0.32f);
        float clampedMax = Math.Clamp(maxHeightM, clampedMin, 0.32f);
        float targetH = clampedMin + (float)rng.NextDouble() * (clampedMax - clampedMin);
        float maxSpan = targetH * 1.45f;
        float scale = MathF.Min(
            targetH / MathF.Max(0.03f, plant.NativeHeightM),
            maxSpan / MathF.Max(0.06f, plant.NativeSpanM));
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scale, scale, scale));
        AddCellAssetToBuckets(buckets, lx, lz, plant, new Transform3D(basis, new Vector3(lx, y - 0.03f, lz)));
    }

    private void AddSaplingCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng, float minHeightM, float maxHeightM)
    {
        if (_assets.ConiferSapling == null) return;

        float y = SampleCachedHeight(heights, lx, lz);
        SampleCachedSlope(heights, lx, lz, out float dhdx, out float dhdz);
        float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
        Vector3 normal = new Vector3(-dhdx, 1.0f, -dhdz).Normalized();
        Vector3 up = Vector3.Up.Lerp(normal, 0.15f).Normalized();
        float targetH = minHeightM + (float)rng.NextDouble() * (maxHeightM - minHeightM);
        float aboveGroundH = MathF.Max(0.2f, _assets.ConiferSapling.NativeHeightM - _assets.ConiferSapling.RootPlungeM);
        float scaleY = targetH / aboveGroundH;
        float scaleXZ = scaleY * (0.90f + 0.22f * (float)rng.NextDouble());
        float sinkY = -(_assets.ConiferSapling.RootPlungeM * scaleY) - 0.04f - slope * 0.16f;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
        AddCellAssetToBuckets(buckets, lx, lz, _assets.ConiferSapling, new Transform3D(basis, new Vector3(lx, y + sinkY, lz)));
    }

    private void AddShrubCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng, float minHeightM, float maxHeightM,
        bool fastOnly = false, float xzSpread = 1.20f)
    {
        WildernessAssets.MeshAsset[] pool = (fastOnly && _assets.FastShrubVariants.Length > 0)
            ? _assets.FastShrubVariants
            : _assets.ShrubVariants;
        if (pool.Length == 0) return;

        float y = SampleCachedHeight(heights, lx, lz);
        Vector3 normal = SampleCachedNormal(heights, lx, lz);
        Vector3 up = Vector3.Up.Lerp(normal, 0.35f).Normalized();
        WildernessAssets.MeshAsset shrub = pool[rng.Next(pool.Length)];
        float clampedMin = Math.Clamp(minHeightM, 0.30f, 0.92f);
        float clampedMax = Math.Clamp(maxHeightM, clampedMin, 0.92f);
        float targetH = (clampedMin + (float)rng.NextDouble() * (clampedMax - clampedMin)) * Tuning.ShrubHeightMult;
        float scaleY = targetH / MathF.Max(0.15f, shrub.NativeHeightM);
        float clampedSpread = Math.Clamp(xzSpread, 1.15f, 1.55f);
        float scaleXZ = scaleY * clampedSpread * Tuning.ShrubSpreadMult * (0.95f + 0.10f * (float)rng.NextDouble());
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
        AddCellAssetToBuckets(buckets, lx, lz, shrub, new Transform3D(basis, new Vector3(lx, y - 0.05f, lz)));
    }

    private void AddStumpCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng)
    {
        WildernessAssets.MeshAsset[] pool = _assets.StumpVariants;
        WildernessAssets.MeshAsset stump = (pool != null && pool.Length > 0)
            ? pool[rng.Next(pool.Length)]
            : _assets.TreeStump;
        if (stump == null) return;

        float y = SampleCachedHeight(heights, lx, lz);
        SampleCachedSlope(heights, lx, lz, out float sdx, out float sdz);
        float slope = MathF.Sqrt(sdx * sdx + sdz * sdz);
        Vector3 normal = new Vector3(-sdx, 1.0f, -sdz).Normalized();
        Vector3 up = Vector3.Up.Lerp(normal, 0.36f).Normalized();
        float targetH = 0.45f + (float)rng.NextDouble() * 0.60f;
        float scaleY = targetH / MathF.Max(0.15f, stump.NativeHeightM);
        float scaleXZ = scaleY * (0.92f + 0.20f * (float)rng.NextDouble());
        float worldRadius = 0.5f * scaleXZ * stump.NativeSpanM;
        float slopeSink = slope * 0.52f * worldRadius;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scaleXZ, scaleY, scaleXZ));
        AddCellAssetToBuckets(buckets, lx, lz, stump, new Transform3D(basis, new Vector3(lx, y - 0.24f * targetH - slopeSink, lz)));
    }

    private WildernessAssets.MeshAsset PickFracturedGraniteAsset(Random rng)
    {
        // Never spawn open 1-sided cliff-face sheets (RockFace01/RockFace02) in the open;
        // use only full-3D closed solid granite boulders and outcrops.
        double roll = rng.NextDouble();
        WildernessAssets.MeshAsset[] outcrops = _assets.GraniteOutcropVariants;
        if (roll < 0.45 && outcrops != null && outcrops.Length > 0)
            return outcrops[rng.Next(outcrops.Length)];
        if (roll < 0.82 && _assets.Boulder01 != null)
            return _assets.Boulder01;
        if (_assets.Rock09 != null)
            return _assets.Rock09;
        if (outcrops != null && outcrops.Length > 0)
            return outcrops[rng.Next(outcrops.Length)];
        return _assets.Boulder01;
    }

    private void AddOutcropSpallCluster(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> largeScreeBuckets,
        byte[] surfaces, float[] heights, float lx, float lz,
        float minRadiusM, float maxRadiusM, Random rng)
    {
        if (screeBuckets == null)
            return;
        int count = 5 + rng.Next(6);
        for (int i = 0; i < count; i++)
        {
            float ang = (float)(rng.NextDouble() * MathF.Tau);
            float r = minRadiusM + (float)rng.NextDouble() * (maxRadiusM - minRadiusM);
            float px = Math.Clamp(lx + MathF.Cos(ang) * r, 0.05f, 63.95f);
            float pz = Math.Clamp(lz + MathF.Sin(ang) * r, 0.05f, 63.95f);
            if (surfaces != null)
            {
                byte ps = SampleCachedSurface(surfaces, px, pz);
                if (ps == SurfRoad || ps == SurfSnow)
                    continue;
            }
            float syaw = (float)(rng.NextDouble() * MathF.Tau);
            float sinkFrac = 0.42f + (float)rng.NextDouble() * 0.10f;
            bool isLarge = largeScreeBuckets != null && rng.NextDouble() < 0.28;
            float minSpan = isLarge ? 0.34f : 0.12f;
            float maxSpan = isLarge ? 0.52f : 0.36f;
            AddScreeRockCover(
                isLarge ? largeScreeBuckets! : screeBuckets,
                heights, px, pz, syaw, rng, minSpan, maxSpan, sinkFrac: sinkFrac);
        }
    }

    private void AddRockOutcropCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        float minSpanM = 0.75f, float maxSpanM = 2.20f, float sinkFrac = 0.48f,
        bool splitSubCells = true,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets = null!,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> largeScreeBuckets = null!,
        byte[] surfaces = null!,
        List<(float X, float Z, float Radius)> rockFootprints = null!)
    {
        WildernessAssets.MeshAsset crag = PickFracturedGraniteAsset(rng);
        if (crag == null) return;

        float y = SampleCachedHeight(heights, lx, lz);
        SampleCachedSlope(heights, lx, lz, out float dhdx, out float dhdz);
        float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
        Vector3 normal = new Vector3(-dhdx, 1.0f, -dhdz).Normalized();
        Vector3 up = Vector3.Up.Lerp(normal, 0.55f).Normalized();
        float targetSpan = minSpanM + (float)rng.NextDouble() * (maxSpanM - minSpanM);
        float scale = targetSpan / MathF.Max(0.05f, crag.NativeSpanM);
        float scaleY = scale * (0.85f + 0.30f * (float)rng.NextDouble());
        float worldH = scaleY * crag.NativeHeightM;
        float effSink = Math.Clamp(sinkFrac + ((float)rng.NextDouble() - 0.5f) * 0.06f, 0.44f, 0.56f);
        float slopeSink = slope * 0.45f * worldH;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scale, scaleY, scale));
        AddCellAssetToBuckets(buckets, lx, lz, crag, new Transform3D(basis, new Vector3(lx, y - effSink * worldH - slopeSink, lz)), splitSubCells);
        rockFootprints?.Add((lx, lz, targetSpan * 0.5f));

        if (screeBuckets != null)
        {
            AddOutcropSpallCluster(
                screeBuckets, largeScreeBuckets, surfaces, heights,
                lx, lz, 0.35f, MathF.Max(0.95f, targetSpan * 0.75f), rng);
        }
    }

    private void AddRiverRockCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        float minSpanM, float maxSpanM, float sinkFrac,
        List<(float X, float Z, float Radius)> rockFootprints = null!,
        Material materialOverride = null!)
    {
        WildernessAssets.MeshAsset crag = PickFracturedGraniteAsset(rng);
        if (crag == null) return;

        float y = SampleCachedHeight(heights, lx, lz);
        SampleCachedSlope(heights, lx, lz, out float dhdx, out float dhdz);
        float slope = MathF.Sqrt(dhdx * dhdx + dhdz * dhdz);
        Vector3 normal = new Vector3(-dhdx, 1.0f, -dhdz).Normalized();
        Vector3 up = Vector3.Up.Lerp(normal, 0.30f).Normalized();
        float targetSpan = minSpanM + (float)rng.NextDouble() * (maxSpanM - minSpanM);
        float scale = targetSpan / MathF.Max(0.05f, crag.NativeSpanM);
        float scaleY = scale * (0.72f + 0.34f * (float)rng.NextDouble());
        float worldH = scaleY * crag.NativeHeightM;
        float effSink = Math.Clamp(sinkFrac + ((float)rng.NextDouble() - 0.5f) * 0.06f, 0.18f, 0.42f);
        float slopeSink = MathF.Min(slope, 0.45f) * 0.28f * worldH;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scale, scaleY, scale));
        AddCellAssetToBuckets(buckets, lx, lz, crag, new Transform3D(basis, new Vector3(lx, y - effSink * worldH - slopeSink, lz)), splitSubCells: true, materialOverride: materialOverride);
        rockFootprints?.Add((lx, lz, targetSpan * 0.48f));
    }

    private void AddBarkDebrisCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng)
    {
        if (_assets.BarkDebrisVariants.Length == 0) return;

        float y = SampleCachedHeight(heights, lx, lz);
        Vector3 normal = SampleCachedNormal(heights, lx, lz);
        WildernessAssets.MeshAsset bark = _assets.BarkDebrisVariants[rng.Next(_assets.BarkDebrisVariants.Length)];
        float targetSpan = 0.18f + (float)rng.NextDouble() * 0.18f;
        float scale = targetSpan / MathF.Max(0.05f, bark.NativeSpanM);
        Basis basis = BasisAlignedToNormal(normal, yaw, new Vector3(scale, scale, scale));
        Vector3 pos = new Vector3(lx, y - 0.012f, lz) - normal * 0.018f;
        AddCellAssetToBuckets(buckets, lx, lz, bark, new Transform3D(basis, pos));
    }

    private void AddSingleRootCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng, float minLenM, float maxLenM)
    {
        if (_assets.SingleRoot == null) return;

        float y = SampleCachedHeight(heights, lx, lz);
        Vector3 normal = SampleCachedNormal(heights, lx, lz);
        Vector3 rawDir = new Vector3(MathF.Cos(yaw), 0f, MathF.Sin(yaw));
        float targetLen = minLenM + (float)rng.NextDouble() * (maxLenM - minLenM);
        float halfLen = 0.45f * targetLen;
        float bx = Math.Clamp(lx - rawDir.X * halfLen, 0.1f, 63.9f);
        float bz = Math.Clamp(lz - rawDir.Z * halfLen, 0.1f, 63.9f);
        float fx = Math.Clamp(lx + rawDir.X * halfLen, 0.1f, 63.9f);
        float fz = Math.Clamp(lz + rawDir.Z * halfLen, 0.1f, 63.9f);
        float yBack = SampleCachedHeight(heights, bx, bz);
        float yFwd = SampleCachedHeight(heights, fx, fz);
        Vector3 chord = new Vector3(fx - bx, yFwd - yBack, fz - bz);
        Vector3 dir = chord.LengthSquared() > 1e-5f
            ? chord.Normalized()
            : normal.Cross(Vector3.Right).Normalized();

        Basis basis = AlignLongestAxisToSlope(_assets.SingleRoot.NativeSizeM, dir, normal, out float nativeLenM);
        float scale = targetLen / MathF.Max(0.2f, nativeLenM);
        float groundedY = MathF.Min(y, 0.5f * (yBack + yFwd)) - 0.08f;
        AddCellAssetToBuckets(buckets, lx, lz, _assets.SingleRoot, new Transform3D(
            basis * Basis.Identity.Scaled(new Vector3(scale, scale, scale)),
            new Vector3(lx, groundedY, lz)));
    }

    private void AddDryBranchCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        float minLenM = 0.60f, float maxLenM = 1.60f)
    {
        WildernessAssets.MeshAsset[] pool = _assets.DryBranchVariants;
        WildernessAssets.MeshAsset branch = (pool != null && pool.Length > 0)
            ? pool[rng.Next(pool.Length)]
            : _assets.DryBranches;
        if (branch == null) return;

        float y = SampleCachedHeight(heights, lx, lz);
        Vector3 normal = SampleCachedNormal(heights, lx, lz);
        float targetSpan = minLenM + (float)rng.NextDouble() * (maxLenM - minLenM);
        float scale = targetSpan / MathF.Max(0.20f, branch.NativeSpanM);
        Basis basis = BasisAlignedToNormal(normal, yaw, new Vector3(scale, scale, scale));
        float sinkY = 0.065f + (1.0f - normal.Y) * 0.10f;
        AddCellAssetToBuckets(buckets, lx, lz, branch, new Transform3D(basis, new Vector3(lx, y - sinkY, lz)));
    }

    private WildernessAssets.MeshAsset PickRockBorderLedgeAsset(Random rng)
        => PickFracturedGraniteAsset(rng);

    private void AddMossyForestStoneCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> screeBuckets,
        float[] heights, float lx, float lz, float yaw, Random rng)
    {
        // Never use open-skirt RockMoss02 on sloped forest floors; use solid RockMoss01 or scree cobbles.
        if (_assets.RockMoss01 != null && rng.NextDouble() < 0.42)
        {
            WildernessAssets.MeshAsset stone = _assets.RockMoss01;
            float y = SampleCachedHeight(heights, lx, lz);
            Vector3 normal = SampleCachedNormal(heights, lx, lz);
            var jitterAxis = new Vector3(
                ((float)rng.NextDouble() - 0.5f) * 0.30f,
                1.0f,
                ((float)rng.NextDouble() - 0.5f) * 0.30f).Normalized();
            Vector3 up = normal.Lerp(jitterAxis, 0.25f).Normalized();
            float targetSpan = 0.16f + (float)rng.NextDouble() * 0.22f;
            float scale = targetSpan / MathF.Max(0.05f, stone.NativeSpanM);
            float scaleY = scale * (0.78f + 0.26f * (float)rng.NextDouble());
            float worldH = scaleY * stone.NativeHeightM;
            float embedFrac = 0.52f + (float)rng.NextDouble() * 0.06f;
            float stoneSlope = MathF.Sqrt(MathF.Max(0f, 1f - normal.Y * normal.Y)) / MathF.Max(0.25f, normal.Y);
            float slopeSink = stoneSlope * 0.44f * targetSpan;
            Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scale, scaleY, scale));
            AddCellAssetToBuckets(screeBuckets, lx, lz, stone,
                new Transform3D(basis, new Vector3(lx, y - embedFrac * worldH - slopeSink, lz)));
            return;
        }

        AddScreeRockCover(screeBuckets, heights, lx, lz, yaw, rng, 0.16f, 0.38f, sinkFrac: 0.55f);
    }

    private void AddScreeRockCover(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float[] heights, float lx, float lz, float yaw, Random rng,
        float minSpanM, float maxSpanM, float sinkFrac = 0.50f,
        Material materialOverride = null!)
    {
        WildernessAssets.MeshAsset[] pool = _assets.ScreeVariants;
        WildernessAssets.MeshAsset scree = (pool != null && pool.Length > 0)
            ? pool[rng.Next(pool.Length)]
            : _assets.ScreeRock;
        if (scree == null) return;

        float y = SampleCachedHeight(heights, lx, lz);
        Vector3 normal = SampleCachedNormal(heights, lx, lz);
        var jitterAxis = new Vector3(
            ((float)rng.NextDouble() - 0.5f) * 0.36f,
            1.0f,
            ((float)rng.NextDouble() - 0.5f) * 0.36f).Normalized();
        Vector3 up = normal.Lerp(jitterAxis, 0.28f).Normalized();
        float targetSpan = minSpanM + (float)rng.NextDouble() * (maxSpanM - minSpanM);
        float scale = targetSpan / MathF.Max(0.05f, scree.NativeSpanM);
        float scaleY = scale * (0.82f + 0.28f * (float)rng.NextDouble());
        float worldH = scaleY * scree.NativeHeightM;
        float embedFrac = MathF.Max(0.42f, sinkFrac - 0.04f) + (float)rng.NextDouble() * 0.13f + Tuning.RockSinkFracOffset;
        embedFrac = Math.Clamp(embedFrac, 0.25f, 0.78f);
        float screeSlope = MathF.Sqrt(MathF.Max(0f, 1f - normal.Y * normal.Y)) / MathF.Max(0.25f, normal.Y);
        float slopeSink = screeSlope * 0.44f * targetSpan;
        Basis basis = BasisAlignedToNormal(up, yaw, new Vector3(scale, scaleY, scale));
        AddCellAssetToBuckets(buckets, lx, lz, scree, new Transform3D(basis, new Vector3(lx, y - embedFrac * worldH - slopeSink, lz)), materialOverride: materialOverride);
    }

    private static Vector3 SampleSurfaceNormal(TerrainField terrain, Meter xm, Meter zm)
    {
        (Fraction dhdx, Fraction dhdz) = terrain.GradientAt(xm, zm);
        return new Vector3(
            -(float)dhdx.ToDisplayDouble(),
            1.0f,
            -(float)dhdz.ToDisplayDouble()).Normalized();
    }

    private static Basis BasisAlignedToNormal(Vector3 up, float yawRad, Vector3 scale)
    {
        Vector3 forward = new Vector3(MathF.Sin(yawRad), 0f, MathF.Cos(yawRad));
        Vector3 right = up.Cross(forward);
        if (right.LengthSquared() < 1e-6f)
            right = up.Cross(Vector3.Right);
        right = right.Normalized();
        forward = right.Cross(up).Normalized();
        return new Basis(right * scale.X, up * scale.Y, forward * scale.Z);
    }

    private static Basis AlignLongestAxisToSlope(Vector3 nativeSizeM, Vector3 dir, Vector3 up, out float nativeLenM)
    {
        if (nativeSizeM.X >= nativeSizeM.Y && nativeSizeM.X >= nativeSizeM.Z)
        {
            nativeLenM = nativeSizeM.X;
            Vector3 zAxis = dir.Cross(up).Normalized();
            Vector3 orthoUp = zAxis.Cross(dir).Normalized();
            return new Basis(dir, orthoUp, zAxis);
        }
        if (nativeSizeM.Z >= nativeSizeM.Y)
        {
            nativeLenM = nativeSizeM.Z;
            Vector3 xAxis = up.Cross(dir).Normalized();
            Vector3 orthoUp = dir.Cross(xAxis).Normalized();
            return new Basis(xAxis, orthoUp, dir);
        }
        nativeLenM = nativeSizeM.Y;
        Vector3 logX = up.Cross(dir).Normalized();
        Vector3 logZ = logX.Cross(dir).Normalized();
        var b = new Basis(logX, dir, logZ);
        return b.Determinant() < 0f ? new Basis(-logX, dir, logZ) : b;
    }

    private static uint StableHash(string id)
    {
        uint h = 2166136261u;
        for (int i = 0; i < id.Length; i++)
            h = (h ^ id[i]) * 16777619u;
        return h;
    }

    private static int SubCellKey(float lx, float lz)
    {
        int cx = Math.Clamp((int)(lx / 32.0f), 0, 1);
        int cz = Math.Clamp((int)(lz / 32.0f), 0, 1);
        return (cz << 1) | cx;
    }

    private static void AddCellAssetToBuckets(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float lx, float lz,
        WildernessAssets.MeshAsset asset,
        Transform3D instanceXform,
        bool splitSubCells = true,
        Material materialOverride = null!)
    {
        int cell = splitSubCells ? SubCellKey(lx, lz) : 0;
        foreach ((Mesh mesh, Transform3D local) in asset.Parts)
            AddCellBucket(buckets, cell, mesh, materialOverride, instanceXform * local);
    }

    private static void AddCellBucket(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        float lx, float lz,
        Mesh mesh, Material material, Transform3D xform,
        bool splitSubCells = true)
        => AddCellBucket(buckets, splitSubCells ? SubCellKey(lx, lz) : 0, mesh, material, xform);

    private static void AddCellBucket(
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        int cell, Mesh mesh, Material material, Transform3D xform)
    {
        var key = (cell, mesh, material);
        if (!buckets.TryGetValue(key, out List<Transform3D> list))
        {
            list = new List<Transform3D>();
            buckets[key] = list;
        }
        list.Add(xform);
    }

    private static void AppendBuckets(
        List<PreparedBucket> output,
        Dictionary<(int Cell, Mesh Mesh, Material Material), List<Transform3D>> buckets,
        bool castShadow, float visibilityRangeEndM, float visibilityRangeEndMarginM, float lodBias)
    {
        foreach (var kv in buckets)
        {
            if (kv.Value.Count == 0) continue;
            output.Add(new PreparedBucket
            {
                Mesh = kv.Key.Mesh,
                Material = kv.Key.Material,
                Transforms = kv.Value,
                CastShadow = castShadow,
                VisibilityRangeEndM = visibilityRangeEndM,
                VisibilityRangeEndMarginM = visibilityRangeEndMarginM,
                LodBias = lodBias,
            });
        }
    }

    private static Transform3D ScaledLocal(Vector3 pos, Vector3 rotRad, Vector3 scale)
        => new Transform3D(Basis.FromEuler(rotRad) * Basis.Identity.Scaled(scale), pos);

    private static void AddMultiMeshBucket(
        Node3D parent, Mesh mesh, Material material, List<Transform3D> transforms,
        bool castShadow = true, float visibilityRangeEndM = 0f, float visibilityRangeEndMarginM = 0f,
        float lodBias = 1.0f)
    {
        if (transforms.Count == 0) return;

        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = mesh,
            InstanceCount = transforms.Count,
        };
        for (int i = 0; i < transforms.Count; i++)
            mm.SetInstanceTransform(i, transforms[i]);

        var mmi = new MultiMeshInstance3D
        {
            Multimesh = mm,
            LodBias = lodBias,
            CastShadow = castShadow
                ? GeometryInstance3D.ShadowCastingSetting.On
                : GeometryInstance3D.ShadowCastingSetting.Off,
        };
        if (visibilityRangeEndM > 0f)
        {
            mmi.VisibilityRangeEnd = visibilityRangeEndM;
            mmi.VisibilityRangeEndMargin = visibilityRangeEndMarginM;
        }
        if (material != null)
            mmi.MaterialOverride = material;

        parent.AddChild(mmi);
    }

    private static float SmoothFalloff(float dist, float radius)
    {
        if (dist >= radius) return 0f;
        float t = 1f - dist / radius;
        return t * t * (3f - 2f * t);
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float SegmentDistance2D(float px, float pz, float ax, float az, float bx, float bz)
    {
        float abx = bx - ax;
        float abz = bz - az;
        float lenSq = abx * abx + abz * abz;
        if (lenSq <= 1e-6f)
            return MathF.Sqrt((px - ax) * (px - ax) + (pz - az) * (pz - az));
        float t = Math.Clamp(((px - ax) * abx + (pz - az) * abz) / lenSq, 0f, 1f);
        float cx = ax + abx * t;
        float cz = az + abz * t;
        return MathF.Sqrt((px - cx) * (px - cx) + (pz - cz) * (pz - cz));
    }

    private static void PrepareTerrainChunkArrays(
        TerrainField field, double minX, double minZ, int chunkSizeM, int stepM,
        WorldFeature[] featuresSnapshot, BorderTreeSample[] borderTrees, PreparedChunk output)
    {
        int cells = Math.Max(1, chunkSizeM / stepM);
        int vSide = cells + 1;
        int gridVerts = vSide * vSide;
        // Edge skirt vertices (4 sides × vSide) prevent T-junction sky seams between 2 m and 8 m LOD chunks.
        int skirtVerts = vSide * 4;
        int totalVerts = gridVerts + skirtVerts;

        var verts = new Vector3[totalVerts];
        var normals = new Vector3[totalVerts];
        var tangents = new float[totalVerts * 4];
        var colors = new Color[totalVerts];
        var custom0 = new float[totalVerts * 4];
        var uvs = new Vector2[totalVerts];
        var uvs2 = new Vector2[totalVerts];
        var contactAo = new float[gridVerts];
        var canopyShade = new float[gridVerts];
        var gridHeights = new float[gridVerts];
        var waterSamples = new WaterSample[gridVerts];
        byte[] gridSurfaces = stepM == 1 ? new byte[gridVerts] : null!;
        float[] organicFloorWeights = stepM == 1 ? new float[gridVerts] : null!;
        Array.Fill(contactAo, 1.0f);

        // Pre-sample padded surface grid once for LOD1/LOD2 (4.4x fewer SurfaceAt calls than 5-tap per vertex,
        // 100% seamless across chunk borders, and directly reused by PopulateHeroGroundCover).
        int surfPad = stepM == 1 ? 2 : (stepM == 2 ? 1 : 0);
        int surfSide = vSide + surfPad * 2;
        byte[] paddedSurfs = surfPad > 0 ? new byte[surfSide * surfSide] : null!;
        if (surfPad > 0)
        {
            for (int sz = 0; sz < surfSide; sz++)
            {
                Meter zmS = Meter.Create(minZ + (sz - surfPad) * stepM);
                int sRow = sz * surfSide;
                for (int sx = 0; sx < surfSide; sx++)
                {
                    Meter xmS = Meter.Create(minX + (sx - surfPad) * stepM);
                    paddedSurfs[sRow + sx] = EncodeSurface(field.SurfaceAt(xmS, zmS));
                }
            }
        }

        for (int iz = 0; iz < vSide; iz++)
        {
            double lz = iz * stepM;
            double wz = minZ + lz;
            Meter zm = Meter.Create(wz);
            for (int ix = 0; ix < vSide; ix++)
            {
                double lx = ix * stepM;
                double wx = minX + lx;
                Meter xm = Meter.Create(wx);
                float y = (float)field.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                double gradStepM = stepM * 0.5;
                double hx1 = field.ElevationAt(Meter.Create(wx + gradStepM), zm).Meters().ToDisplayDouble();
                double hx0 = field.ElevationAt(Meter.Create(wx - gradStepM), zm).Meters().ToDisplayDouble();
                double hz1 = field.ElevationAt(xm, Meter.Create(wz + gradStepM)).Meters().ToDisplayDouble();
                double hz0 = field.ElevationAt(xm, Meter.Create(wz - gradStepM)).Meters().ToDisplayDouble();
                float gx = (float)((hx1 - hx0) / (2.0 * gradStepM));
                float gz = (float)((hz1 - hz0) / (2.0 * gradStepM));

                int idx = iz * vSide + ix;
                Color w0;
                Color w1;
                if (surfPad > 0)
                {
                    int psx = ix + surfPad;
                    int psz = iz + surfPad;
                    byte cSurf = paddedSurfs[psz * surfSide + psx];
                    if (gridSurfaces != null)
                        gridSurfaces[idx] = cSurf;
                    SurfaceWeightsFromByte(cSurf, out Color c0, out Color c1);
                    if (stepM == 1)
                    {
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx + 1)], out Color e10, out Color e11);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx - 1)], out Color w10, out Color w11);
                        SurfaceWeightsFromByte(paddedSurfs[(psz + 1) * surfSide + psx], out Color s10, out Color s11);
                        SurfaceWeightsFromByte(paddedSurfs[(psz - 1) * surfSide + psx], out Color n10, out Color n11);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx + 2)], out Color e20, out Color e21);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx - 2)], out Color w20, out Color w21);
                        SurfaceWeightsFromByte(paddedSurfs[(psz + 2) * surfSide + psx], out Color s20, out Color s21);
                        SurfaceWeightsFromByte(paddedSurfs[(psz - 2) * surfSide + psx], out Color n20, out Color n21);
                        w0 = (c0 * 2.0f + (e10 + w10 + s10 + n10) * 0.5f + (e20 + w20 + s20 + n20) * 0.5f) / 6.0f;
                        w1 = (c1 * 2.0f + (e11 + w11 + s11 + n11) * 0.5f + (e21 + w21 + s21 + n21) * 0.5f) / 6.0f;
                    }
                    else
                    {
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx + 1)], out Color e0, out Color e1);
                        SurfaceWeightsFromByte(paddedSurfs[psz * surfSide + (psx - 1)], out Color w_0, out Color w_1);
                        SurfaceWeightsFromByte(paddedSurfs[(psz + 1) * surfSide + psx], out Color s0, out Color s1);
                        SurfaceWeightsFromByte(paddedSurfs[(psz - 1) * surfSide + psx], out Color n0, out Color n1);
                        w0 = (c0 * 2.0f + e0 + w_0 + s0 + n0) / 6.0f;
                        w1 = (c1 * 2.0f + e1 + w_1 + s1 + n1) / 6.0f;
                    }
                }
                else
                {
                    SampleBlendedSurfaceWeights(field, wx, wz, stepM, out w0, out w1);
                }
                WaterSample ws = field.WaterAt(xm, zm);
                waterSamples[idx] = ws;
                float wetness = (float)ws.WetnessFrac.ToDisplayDouble();
                if (wetness > 0.02f)
                    contactAo[idx] = MathF.Min(contactAo[idx], 1.0f - 0.50f * wetness);

                if (stepM == 1)
                {
                    float edgeDist = MathF.Min(MathF.Min(ix, cells - ix), MathF.Min(iz, cells - iz));
                    float borderTaper = edgeDist > 0f ? SmoothStep(0.0f, 2.5f, edgeDist) : 0f;
                    float surfWeight = (w0.R > 0.5f || w0.G > 0.5f) && wetness < 0.25f && !ws.IsSubmerged
                        ? SampleOrganicFloorWeight(field, wx, wz) * borderTaper
                        : 0f;
                    organicFloorWeights[idx] = surfWeight;
                    y += surfWeight * SampleForestFloorHummockNoiseM(wx, wz);
                }

                gridHeights[idx] = y;
                verts[idx] = new Vector3((float)lx, y, (float)lz);
                normals[idx] = new Vector3(-gx, 1.0f, -gz).Normalized();

                Vector3 tan = new Vector3(1.0f, gx, 0.0f).Normalized();
                tangents[idx * 4 + 0] = tan.X;
                tangents[idx * 4 + 1] = tan.Y;
                tangents[idx * 4 + 2] = tan.Z;
                tangents[idx * 4 + 3] = -1.0f;

                uvs[idx] = new Vector2((float)(wx / 8.0), (float)(wz / 8.0));

                colors[idx] = w0;
                custom0[idx * 4 + 0] = w1.R;
                custom0[idx * 4 + 1] = w1.G;
                custom0[idx * 4 + 2] = w1.B;
                custom0[idx * 4 + 3] = w1.A;
            }
        }

        if (stepM <= 2)
        {
            float[] treeMounds = stepM == 1 ? new float[gridVerts] : null!;
            float[] seepCarves = stepM == 1 ? new float[gridVerts] : null!;

            void AccumulateTreeTerrain(float fx, float fz, float h, uint treeHash, bool allowMound, bool isConifer)
            {
                if (h < 4.5f)
                    return;
                float canopyStrength = Math.Clamp(0.45f + h * 0.04f, 0.55f, 0.95f);
                bool addMound = allowMound && h >= 5.5f;
                float moundRadius = 0f;
                float moundHeight = 0f;
                if (addMound)
                {
                    moundRadius = 1.6f + ((treeHash >> 4) & 0xFFu) / 255.0f * 1.2f;
                    moundHeight = 0.08f + ((treeHash >> 12) & 0xFFu) / 255.0f * 0.07f;
                }
                int x0 = Math.Max(0, (int)MathF.Floor((fx - 4.6f) / stepM));
                int x1 = Math.Min(cells, (int)MathF.Ceiling((fx + 4.6f) / stepM));
                int z0 = Math.Max(0, (int)MathF.Floor((fz - 4.6f) / stepM));
                int z1 = Math.Min(cells, (int)MathF.Ceiling((fz + 4.6f) / stepM));
                for (int iz = z0; iz <= z1; iz++)
                {
                    float vz = iz * stepM;
                    float dz = vz - fz;
                    for (int ix = x0; ix <= x1; ix++)
                    {
                        float vx = ix * stepM;
                        float dx = vx - fx;
                        float dist = MathF.Sqrt(dx * dx + dz * dz);
                        if (dist >= 4.6f) continue;
                        int idx = iz * vSide + ix;
                        canopyShade[idx] = MathF.Min(1.0f, canopyShade[idx] + SmoothFalloff(dist, 4.6f) * canopyStrength * 0.65f);
                        // Conifer drip-zone: replace bright green meadow grass (w0.x) with pine-needle duff & dirt (w0.y)
                        // under mature conifers so pines sit on needles, dirt, and rocks rather than lush lawn!
                        if (isConifer && dist < 4.2f && colors[idx].R > 0.001f)
                        {
                            float duffShift = SmoothFalloff(dist, 4.2f) * Math.Clamp(0.75f + h * 0.025f, 0.78f, 0.96f);
                            float moved = colors[idx].R * duffShift;
                            colors[idx] = new Color(colors[idx].R - moved, colors[idx].G + moved, colors[idx].B, colors[idx].A);
                        }
                        if (dist < 1.9f)
                        {
                            float ao = 1.0f - (1.0f - 0.48f) * SmoothFalloff(dist, 1.9f);
                            contactAo[idx] = MathF.Min(contactAo[idx], ao);
                        }
                        if (addMound && dist < moundRadius)
                        {
                            float edgeDist = MathF.Min(
                                MathF.Min(vx, chunkSizeM - vx),
                                MathF.Min(vz, chunkSizeM - vz));
                            if (edgeDist > 0f)
                            {
                                float borderTaper = SmoothStep(0.0f, 2.5f, edgeDist);
                                float moundDelta = SmoothFalloff(dist, moundRadius) * moundHeight * borderTaper * organicFloorWeights[idx];
                                treeMounds[idx] = MathF.Min(0.22f, treeMounds[idx] + moundDelta);
                            }
                        }
                    }
                }
            }

            if (featuresSnapshot != null)
            {
                foreach (WorldFeature f in featuresSnapshot)
                {
                    float fx = (float)(f.XMeters.Meters().ToDisplayDouble() - minX);
                    float fz = (float)(f.ZMeters.Meters().ToDisplayDouble() - minZ);
                    float h = (float)f.HeightMeters.Meters().ToDisplayDouble();
                    float s = (float)f.ScaleFrac.ToDisplayDouble();

                    switch (f.Kind)
                    {
                        case FeatureKind.ConiferTree:
                        case FeatureKind.DeciduousTree:
                        {
                            AccumulateTreeTerrain(fx, fz, h, StableHash(f.Id), allowMound: stepM == 1, isConifer: f.Kind == FeatureKind.ConiferTree);
                            break;
                        }
                        case FeatureKind.Boulder:
                        {
                            if (h < 0.7f) break;
                            int x0 = Math.Max(0, (int)MathF.Floor((fx - 1.6f) / stepM));
                            int x1 = Math.Min(cells, (int)MathF.Ceiling((fx + 1.6f) / stepM));
                            int z0 = Math.Max(0, (int)MathF.Floor((fz - 1.6f) / stepM));
                            int z1 = Math.Min(cells, (int)MathF.Ceiling((fz + 1.6f) / stepM));
                            for (int iz = z0; iz <= z1; iz++)
                            {
                                float dz = iz * stepM - fz;
                                for (int ix = x0; ix <= x1; ix++)
                                {
                                    float dx = ix * stepM - fx;
                                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                                    if (dist >= 1.6f) continue;
                                    int idx = iz * vSide + ix;
                                    float ao = 1.0f - (1.0f - 0.50f) * SmoothFalloff(dist, 1.6f);
                                    contactAo[idx] = MathF.Min(contactAo[idx], ao);
                                }
                            }
                            break;
                        }
                        case FeatureKind.DeadfallLog:
                        {
                            float yaw = (float)f.YawRadians.ToDisplayDouble();
                            float halfLen = Math.Clamp(3.6f * s, 3.0f, 4.5f) * 0.5f;
                            float ldx = MathF.Cos(yaw) * halfLen;
                            float ldz = -MathF.Sin(yaw) * halfLen;
                            float ax = fx - ldx, az = fz - ldz;
                            float bx = fx + ldx, bz = fz + ldz;
                            float reach = halfLen + 1.2f;
                            int x0 = Math.Max(0, (int)MathF.Floor((fx - reach) / stepM));
                            int x1 = Math.Min(cells, (int)MathF.Ceiling((fx + reach) / stepM));
                            int z0 = Math.Max(0, (int)MathF.Floor((fz - reach) / stepM));
                            int z1 = Math.Min(cells, (int)MathF.Ceiling((fz + reach) / stepM));
                            for (int iz = z0; iz <= z1; iz++)
                            {
                                float vz = iz * stepM;
                                for (int ix = x0; ix <= x1; ix++)
                                {
                                    float dist = SegmentDistance2D(ix * stepM, vz, ax, az, bx, bz);
                                    if (dist >= 1.2f) continue;
                                    int idx = iz * vSide + ix;
                                    float ao = 1.0f - (1.0f - 0.46f) * SmoothFalloff(dist, 1.2f);
                                    contactAo[idx] = MathF.Min(contactAo[idx], ao);
                                }
                            }
                            break;
                        }
                        case FeatureKind.BrushPatch:
                        {
                            int x0 = Math.Max(0, (int)MathF.Floor((fx - 1.6f) / stepM));
                            int x1 = Math.Min(cells, (int)MathF.Ceiling((fx + 1.6f) / stepM));
                            int z0 = Math.Max(0, (int)MathF.Floor((fz - 1.6f) / stepM));
                            int z1 = Math.Min(cells, (int)MathF.Ceiling((fz + 1.6f) / stepM));
                            for (int iz = z0; iz <= z1; iz++)
                            {
                                float dz = iz * stepM - fz;
                                for (int ix = x0; ix <= x1; ix++)
                                {
                                    float dx = ix * stepM - fx;
                                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                                    if (dist >= 1.6f) continue;
                                    int idx = iz * vSide + ix;
                                    float ao = 1.0f - (1.0f - 0.62f) * SmoothFalloff(dist, 1.6f);
                                    contactAo[idx] = MathF.Min(contactAo[idx], ao);
                                }
                            }
                            break;
                        }
                        case FeatureKind.WaterSeep:
                        {
                            if (stepM != 1)
                                break;
                            float seepScale = Math.Clamp(s, 0.7f, 1.5f);
                            uint seepHash = StableHash(f.Id);
                            float seepSeed = (seepHash & 0xFFFFu) / 65535.0f * MathF.Tau;
                            float maxReach = (1.6f + 0.5f * seepScale) * 1.08f + 1.55f;
                            int x0 = Math.Max(0, (int)MathF.Floor(fx - maxReach));
                            int x1 = Math.Min(cells, (int)MathF.Ceiling(fx + maxReach));
                            int z0 = Math.Max(0, (int)MathF.Floor(fz - maxReach));
                            int z1 = Math.Min(cells, (int)MathF.Ceiling(fz + maxReach));
                            for (int iz = z0; iz <= z1; iz++)
                            {
                                float dz = iz - fz;
                                for (int ix = x0; ix <= x1; ix++)
                                {
                                    float dx = ix - fx;
                                    float dist = MathF.Sqrt(dx * dx + dz * dz);
                                    float ang = MathF.Atan2(dz, dx);
                                    float r0 = (1.6f + 0.5f * seepScale)
                                        * (0.86f + 0.14f * MathF.Sin(3.0f * ang + seepSeed) + 0.08f * MathF.Cos(5.0f * ang));
                                    if (dist >= r0 + 1.50f)
                                        continue;

                                    int idx = iz * vSide + ix;
                                    if (dist < r0)
                                    {
                                        float bowl = SmoothFalloff(dist, r0);
                                        float edgeDist = MathF.Min(MathF.Min(ix, cells - ix), MathF.Min(iz, cells - iz));
                                        float borderTaper = edgeDist > 0f ? SmoothStep(0.0f, 2.5f, edgeDist) : 0f;
                                        float depth = 0.30f * bowl * borderTaper;
                                        seepCarves[idx] = MathF.Max(seepCarves[idx], depth);
                                    }

                                    float mudBlend = dist <= r0 + 0.55f
                                        ? 1.0f
                                        : SmoothFalloff(dist - (r0 + 0.55f), 0.95f);
                                    float keep = 1.0f - mudBlend;
                                    colors[idx] = new Color(
                                        colors[idx].R * keep,
                                        colors[idx].G * keep,
                                        colors[idx].B * keep,
                                        colors[idx].A * keep);
                                    int c4 = idx * 4;
                                    custom0[c4 + 0] *= keep;
                                    custom0[c4 + 1] *= keep;
                                    custom0[c4 + 2] *= keep;
                                    custom0[c4 + 3] = custom0[c4 + 3] * keep + mudBlend;

                                    float aoFalloff = dist <= r0 * 0.75f
                                        ? 1.0f
                                        : SmoothFalloff(dist - r0 * 0.75f, r0 + 1.50f - r0 * 0.75f);
                                    float ao = 1.0f - (1.0f - 0.48f) * aoFalloff;
                                    contactAo[idx] = MathF.Min(contactAo[idx], ao);
                                }
                            }
                            break;
                        }
                    }
                }
            }

            if (borderTrees != null)
            {
                for (int i = 0; i < borderTrees.Length; i++)
                {
                    BorderTreeSample bt = borderTrees[i];
                    AccumulateTreeTerrain(bt.LocalX, bt.LocalZ, bt.HeightM, 0u, allowMound: false, isConifer: bt.IsConifer);
                }
            }

            if (stepM == 1)
            {
                for (int i = 0; i < gridVerts; i++)
                {
                    float delta = (seepCarves[i] > 0f ? 0f : treeMounds[i]) - seepCarves[i];
                    if (delta != 0f)
                        verts[i] = new Vector3(verts[i].X, verts[i].Y + delta, verts[i].Z);
                }

                // Recompute vertex normals & tangents after forest-floor micro-hummock, tree-mound, and seep displacement.
                for (int iz = 0; iz < vSide; iz++)
                {
                    double wz = minZ + iz * stepM;
                    for (int ix = 0; ix < vSide; ix++)
                    {
                        int idx = iz * vSide + ix;
                        float gx;
                        float gz;
                        if (ix > 0 && ix < cells && iz > 0 && iz < cells)
                        {
                            gx = (verts[idx + 1].Y - verts[idx - 1].Y) / (2.0f * stepM);
                            gz = (verts[idx + vSide].Y - verts[idx - vSide].Y) / (2.0f * stepM);
                        }
                        else
                        {
                            // World-space finite differences on chunk borders ensure identical normals/tangents across seams.
                            double wx = minX + ix * stepM;
                            Meter xm = Meter.Create(wx);
                            Meter zm = Meter.Create(wz);
                            float hx1 = (float)field.ElevationAt(Meter.Create(wx + stepM), zm).Meters().ToDisplayDouble()
                                + SampleForestFloorMicroReliefM(field, wx + stepM, wz);
                            float hx0 = (float)field.ElevationAt(Meter.Create(wx - stepM), zm).Meters().ToDisplayDouble()
                                + SampleForestFloorMicroReliefM(field, wx - stepM, wz);
                            float hz1 = (float)field.ElevationAt(xm, Meter.Create(wz + stepM)).Meters().ToDisplayDouble()
                                + SampleForestFloorMicroReliefM(field, wx, wz + stepM);
                            float hz0 = (float)field.ElevationAt(xm, Meter.Create(wz - stepM)).Meters().ToDisplayDouble()
                                + SampleForestFloorMicroReliefM(field, wx, wz - stepM);
                            gx = (hx1 - hx0) / (2.0f * stepM);
                            gz = (hz1 - hz0) / (2.0f * stepM);
                        }

                        normals[idx] = new Vector3(-gx, 1.0f, -gz).Normalized();
                        Vector3 tan = new Vector3(1.0f, gx, 0.0f).Normalized();
                        tangents[idx * 4 + 0] = tan.X;
                        tangents[idx * 4 + 1] = tan.Y;
                        tangents[idx * 4 + 2] = tan.Z;
                        tangents[idx * 4 + 3] = -1.0f;
                    }
                }

                for (int i = 0; i < gridVerts; i++)
                    gridHeights[i] = verts[i].Y;
            }
        }

        for (int i = 0; i < gridVerts; i++)
            uvs2[i] = new Vector2(contactAo[i], canopyShade[i]);

        // Skirt indices: north (iz=0), south (iz=cells), west (ix=0), east (ix=cells)
        int skirtStart = gridVerts;
        for (int i = 0; i < vSide; i++)
        {
            CopySkirtVertex(i, skirtStart + i, verts, normals, tangents, colors, custom0, uvs, uvs2);
            CopySkirtVertex(cells * vSide + i, skirtStart + vSide + i, verts, normals, tangents, colors, custom0, uvs, uvs2);
            CopySkirtVertex(i * vSide, skirtStart + vSide * 2 + i, verts, normals, tangents, colors, custom0, uvs, uvs2);
            CopySkirtVertex(i * vSide + cells, skirtStart + vSide * 3 + i, verts, normals, tangents, colors, custom0, uvs, uvs2);
        }

        var indices = new List<int>(cells * cells * 6 + cells * 4 * 6);
        for (int iz = 0; iz < cells; iz++)
        {
            for (int ix = 0; ix < cells; ix++)
            {
                int i00 = iz * vSide + ix;
                int i10 = i00 + 1;
                int i01 = i00 + vSide;
                int i11 = i01 + 1;
                indices.Add(i00); indices.Add(i10); indices.Add(i01);
                indices.Add(i10); indices.Add(i11); indices.Add(i01);
            }
        }

        for (int i = 0; i < cells; i++)
        {
            // North edge skirt
            AddSkirtQuad(indices, i, i + 1, skirtStart + i, skirtStart + i + 1);
            // South edge skirt
            AddSkirtQuad(indices, cells * vSide + i + 1, cells * vSide + i,
                skirtStart + vSide + i + 1, skirtStart + vSide + i);
            // West edge skirt
            AddSkirtQuad(indices, (i + 1) * vSide, i * vSide,
                skirtStart + vSide * 2 + i + 1, skirtStart + vSide * 2 + i);
            // East edge skirt
            AddSkirtQuad(indices, i * vSide + cells, (i + 1) * vSide + cells,
                skirtStart + vSide * 3 + i, skirtStart + vSide * 3 + i + 1);
        }

        output.Verts = verts;
        output.Normals = normals;
        output.Tangents = tangents;
        output.Colors = colors;
        output.Custom0 = custom0;
        output.Uvs = uvs;
        output.Uvs2 = uvs2;
        output.Indices = indices.ToArray();
        output.GridHeights = gridHeights;
        output.GridSurfaces = gridSurfaces;
        BuildChunkLakeMesh(field, vSide, cells, stepM, minX, minZ, gridHeights, waterSamples, output);
        BuildChunkStreamRibbonMesh(field, minX, minZ, chunkSizeM, stepM, output);
    }

    private static bool IsStandingWater(WaterSample ws)
        => ws.IsSubmerged && (ws.Kind == WaterKind.Lake || ws.Kind == WaterKind.Tarn);

    private static void BuildChunkStreamRibbonMesh(
        TerrainField field, double minX, double minZ, int chunkSizeM, int stepM, PreparedChunk output)
    {
        // Build smooth spline-aligned stream ribbons across LOD1, LOD2, and LOD8 chunks.
        if (stepM > 8)
            return;

        var segs = new List<StreamReachSegment>(128);
        field.Hydrology.CollectStreamSegmentsInBounds(
            Meter.Create(minX - 18.0), Meter.Create(minZ - 18.0),
            Meter.Create(minX + chunkSizeM + 18.0), Meter.Create(minZ + chunkSizeM + 18.0),
            segs);
        if (segs.Count == 0)
            return;

        // Collect all incident unit tangents per node across the 18 m chunk halo so aligned neighbors
        // miter cleanly across bends & chunk borders while opposing/steep tributary vectors are ignored.
        static (long Qx, long Qz) NodeKey(double x, double z)
            => ((long)Math.Round(x * 10.0), (long)Math.Round(z * 10.0));

        var nodeDirs = new Dictionary<(long Qx, long Qz), List<(double Ux, double Uz)>>(segs.Count * 2);
        static void AddNodeDir(
            Dictionary<(long Qx, long Qz), List<(double Ux, double Uz)>> map,
            (long Qx, long Qz) key, double ux, double uz)
        {
            if (!map.TryGetValue(key, out List<(double Ux, double Uz)> list))
            {
                list = new List<(double Ux, double Uz)>(3);
                map[key] = list;
            }
            list.Add((ux, uz));
        }

        for (int i = 0; i < segs.Count; i++)
        {
            StreamReachSegment seg = segs[i];
            double sx = seg.StartXMeters.Meters().ToDisplayDouble();
            double sz = seg.StartZMeters.Meters().ToDisplayDouble();
            double ex = seg.EndXMeters.Meters().ToDisplayDouble();
            double ez = seg.EndZMeters.Meters().ToDisplayDouble();
            double dx = ex - sx;
            double dz = ez - sz;
            double len = Math.Sqrt(dx * dx + dz * dz);
            if (len < 1e-4) continue;
            double ux = dx / len;
            double uz = dz / len;

            AddNodeDir(nodeDirs, NodeKey(sx, sz), ux, uz);
            AddNodeDir(nodeDirs, NodeKey(ex, ez), ux, uz);
        }

        // 5-across cross-section profile: outer bank tuck (-0.04 m) + parabolic channel depth.
        ReadOnlySpan<float> uAcross = stackalloc float[] { 0.0f, 0.22f, 0.50f, 0.78f, 1.0f };
        ReadOnlySpan<float> sAcross = stackalloc float[] { -1.0f, -0.56f, 0.0f, 0.56f, 1.0f };
        ReadOnlySpan<float> yTuck = stackalloc float[] { -0.04f, 0.0f, 0.0f, 0.0f, -0.04f };
        ReadOnlySpan<float> depthProf = stackalloc float[] { 0.0f, 0.72f, 1.25f, 0.72f, 0.0f };
        ReadOnlySpan<float> alphaProf = stackalloc float[] { 0.0f, 1.0f, 1.0f, 1.0f, 0.0f };

        int estOwned = Math.Max(8, segs.Count);
        var sVerts = new List<Vector3>(estOwned * 10);
        var sNormals = new List<Vector3>(estOwned * 10);
        var sTangents = new List<float>(estOwned * 40);
        var sCustom0 = new List<float>(estOwned * 40);
        var sUvs = new List<Vector2>(estOwned * 10);
        var sUvs2 = new List<Vector2>(estOwned * 10);
        var sIndices = new List<int>(estOwned * 24);

        double maxX = minX + chunkSizeM;
        double maxZ = minZ + chunkSizeM;

        for (int i = 0; i < segs.Count; i++)
        {
            StreamReachSegment seg = segs[i];
            double sx = seg.StartXMeters.Meters().ToDisplayDouble();
            double sz = seg.StartZMeters.Meters().ToDisplayDouble();
            double ex = seg.EndXMeters.Meters().ToDisplayDouble();
            double ez = seg.EndZMeters.Meters().ToDisplayDouble();

            // Exact single-chunk ownership by segment midpoint: zero double-drawn overlapping transparent ribbons!
            double midX = 0.5 * (sx + ex);
            double midZ = 0.5 * (sz + ez);
            if (midX < minX || midX >= maxX || midZ < minZ || midZ >= maxZ)
                continue;

            // Feather creek mouths seamlessly into standing Lake/Tarn surfaces and skip fully submerged lake sub-segments.
            WaterSample wsStart = field.WaterAt(Meter.Create(sx), Meter.Create(sz));
            WaterSample wsEnd = field.WaterAt(Meter.Create(ex), Meter.Create(ez));
            bool startInStanding = wsStart.Kind is WaterKind.Lake or WaterKind.Tarn;
            bool endInStanding = wsEnd.Kind is WaterKind.Lake or WaterKind.Tarn;
            if (startInStanding && endInStanding)
                continue;
            float startAlphaScale = startInStanding ? 0.0f : 1.0f;
            float endAlphaScale = endInStanding ? 0.0f : 1.0f;

            double dx = ex - sx;
            double dz = ez - sz;
            double lenXZ = Math.Sqrt(dx * dx + dz * dz);
            if (lenXZ < 1e-4) continue;
            double segUx = dx / lenXZ;
            double segUz = dz / lenXZ;

            void ResolveRight(double wx, double wz, out float rx, out float rz, out float miterScale)
            {
                double tx = segUx;
                double tz = segUz;
                miterScale = 1.0f;
                if (nodeDirs.TryGetValue(NodeKey(wx, wz), out List<(double Ux, double Uz)> dirs))
                {
                    double sumX = 0.0;
                    double sumZ = 0.0;
                    for (int d = 0; d < dirs.Count; d++)
                    {
                        double dUx = dirs[d].Ux;
                        double dUz = dirs[d].Uz;
                        if (dUx * segUx + dUz * segUz > 0.25)
                        {
                            sumX += dUx;
                            sumZ += dUz;
                        }
                    }
                    double tLen = Math.Sqrt(sumX * sumX + sumZ * sumZ);
                    if (tLen > 1e-4)
                    {
                        double nx = sumX / tLen;
                        double nz = sumZ / tLen;
                        double alignDot = nx * segUx + nz * segUz;
                        if (alignDot > 0.25)
                        {
                            tx = nx;
                            tz = nz;
                            miterScale = MathF.Min(1.45f, 1.0f / MathF.Max((float)alignDot, 0.62f));
                        }
                    }
                }
                // Right-handed check: right = (tz, 0, -tx), so right x up = (tx, 0, tz) = +fwd.
                rx = (float)tz;
                rz = (float)(-tx);
            }

            ResolveRight(sx, sz, out float startRx, out float startRz, out float startMiterScale);
            ResolveRight(ex, ez, out float endRx, out float endRz, out float endMiterScale);

            float sy = (float)seg.StartWaterSurfaceMeters.Meters().ToDisplayDouble();
            float ey = (float)seg.EndWaterSurfaceMeters.Meters().ToDisplayDouble();
            float startW = MathF.Max(0.35f, (float)seg.StartWidthMeters.Meters().ToDisplayDouble());
            float endW = MathF.Max(0.35f, (float)seg.EndWidthMeters.Meters().ToDisplayDouble());
            float startHalfW = 0.5f * startW + 0.25f;
            float endHalfW = 0.5f * endW + 0.25f;
            float startDepth = MathF.Max(0.02f, (float)seg.StartMeanDepthMeters.Meters().ToDisplayDouble());
            float endDepth = MathF.Max(0.02f, (float)seg.EndMeanDepthMeters.Meters().ToDisplayDouble());
            float startChain = (float)seg.StartChainDistMeters.Meters().ToDisplayDouble();
            float endChain = (float)seg.EndChainDistMeters.Meters().ToDisplayDouble();
            float speedMps = MathF.Max(0.0f, (float)seg.CurrentSpeedMps.Mps().ToDisplayDouble());
            float froude = MathF.Max(0.0f, (float)seg.FroudeNumber.Number().ToDisplayDouble());
            float slopeFrac = (float)seg.SlopeFrac.RiseOverRun().ToDisplayDouble();

            Vector3 fwd3 = new Vector3((float)dx, ey - sy, (float)dz).Normalized();
            Vector3 startRight3 = new Vector3(startRx, 0f, startRz).Normalized();
            Vector3 endRight3 = new Vector3(endRx, 0f, endRz).Normalized();
            Vector3 startNrm = fwd3.Cross(startRight3).Normalized();
            if (startNrm.Y < 0f) startNrm = -startNrm;
            Vector3 endNrm = fwd3.Cross(endRight3).Normalized();
            if (endNrm.Y < 0f) endNrm = -endNrm;

            int baseIdx = sVerts.Count;
            float localSx = (float)(sx - minX);
            float localSz = (float)(sz - minZ);
            float localEx = (float)(ex - minX);
            float localEz = (float)(ez - minZ);

            // Prevent 1 m / 2 m terrain triangles from bridging over narrow < 1.2 m rills while keeping
            // outer bank-tuck vertices firmly embedded beneath the banks (capped at <= +0.20 m lift).
            // Cross-border and coarse-LOD vertices evaluate the exact world-space lattice via field.ElevationAt
            // so adjacent chunks sharing a boundary vertex always compute the identical Y (zero seam step).
            float[] gridH = output.GridHeights;
            int gCells = Math.Max(1, chunkSizeM / stepM);
            int gSide = gCells + 1;
            float ResolveRibbonVertexY(float lx, float lz, float baseY, int colIdx, float tuck)
            {
                float meshY;
                float gx = lx / stepM;
                float gz = lz / stepM;
                if (gridH != null && stepM <= 2 && gx >= 0f && gx <= gCells && gz >= 0f && gz <= gCells)
                {
                    int ix0 = Math.Clamp((int)MathF.Floor(gx), 0, gCells - 1);
                    int iz0 = Math.Clamp((int)MathF.Floor(gz), 0, gCells - 1);
                    float fx = Math.Clamp(gx - ix0, 0f, 1f);
                    float fz = Math.Clamp(gz - iz0, 0f, 1f);
                    float h00 = gridH[iz0 * gSide + ix0];
                    float h10 = gridH[iz0 * gSide + ix0 + 1];
                    float h01 = gridH[(iz0 + 1) * gSide + ix0];
                    float h11 = gridH[(iz0 + 1) * gSide + ix0 + 1];
                    meshY = (h00 * (1f - fx) + h10 * fx) * (1f - fz) + (h01 * (1f - fx) + h11 * fx) * fz;
                }
                else
                {
                    double wx = minX + lx;
                    double wz = minZ + lz;
                    double latStep = stepM <= 2 ? stepM : 1.0;
                    double wx0 = Math.Floor(wx / latStep) * latStep;
                    double wz0 = Math.Floor(wz / latStep) * latStep;
                    float fx = (float)Math.Clamp((wx - wx0) / latStep, 0.0, 1.0);
                    float fz = (float)Math.Clamp((wz - wz0) / latStep, 0.0, 1.0);
                    float h00 = (float)field.ElevationAt(Meter.Create(wx0), Meter.Create(wz0)).Meters().ToDisplayDouble();
                    float h10 = (float)field.ElevationAt(Meter.Create(wx0 + latStep), Meter.Create(wz0)).Meters().ToDisplayDouble();
                    float h01 = (float)field.ElevationAt(Meter.Create(wx0), Meter.Create(wz0 + latStep)).Meters().ToDisplayDouble();
                    float h11 = (float)field.ElevationAt(Meter.Create(wx0 + latStep), Meter.Create(wz0 + latStep)).Meters().ToDisplayDouble();
                    meshY = (h00 * (1f - fx) + h10 * fx) * (1f - fz) + (h01 * (1f - fx) + h11 * fx) * fz;
                }
                if (colIdx == 0 || colIdx == 4)
                    return MathF.Min(baseY + tuck, meshY - 0.06f);
                float desired = MathF.Max(baseY, meshY + 0.035f);
                return MathF.Min(desired, baseY + 0.20f);
            }

            // Row 0: Start cross-section (5 vertices)
            for (int k = 0; k < 5; k++)
            {
                float off = sAcross[k] * startHalfW * startMiterScale;
                float vx = localSx + startRx * off;
                float vz = localSz + startRz * off;
                float vy = ResolveRibbonVertexY(vx, vz, sy, k, yTuck[k]);
                sVerts.Add(new Vector3(vx, vy, vz));
                sNormals.Add(startNrm);
                sTangents.Add(startRight3.X);
                sTangents.Add(startRight3.Y);
                sTangents.Add(startRight3.Z);
                sTangents.Add(1.0f);
                sUvs.Add(new Vector2(uAcross[k], startChain));
                sUvs2.Add(new Vector2(startW, slopeFrac));
                sCustom0.Add(startDepth * depthProf[k]);
                sCustom0.Add(speedMps);
                sCustom0.Add(froude);
                sCustom0.Add(alphaProf[k] * startAlphaScale);
            }

            // Row 1: End cross-section (5 vertices)
            for (int k = 0; k < 5; k++)
            {
                float off = sAcross[k] * endHalfW * endMiterScale;
                float vx = localEx + endRx * off;
                float vz = localEz + endRz * off;
                float vy = ResolveRibbonVertexY(vx, vz, ey, k, yTuck[k]);
                sVerts.Add(new Vector3(vx, vy, vz));
                sNormals.Add(endNrm);
                sTangents.Add(endRight3.X);
                sTangents.Add(endRight3.Y);
                sTangents.Add(endRight3.Z);
                sTangents.Add(1.0f);
                sUvs.Add(new Vector2(uAcross[k], endChain));
                sUvs2.Add(new Vector2(endW, slopeFrac));
                sCustom0.Add(endDepth * depthProf[k]);
                sCustom0.Add(speedMps);
                sCustom0.Add(froude);
                sCustom0.Add(alphaProf[k] * endAlphaScale);
            }

            for (int k = 0; k < 4; k++)
            {
                int s0 = baseIdx + k;
                int s1 = s0 + 1;
                int e0 = baseIdx + 5 + k;
                int e1 = e0 + 1;
                sIndices.Add(s0); sIndices.Add(s1); sIndices.Add(e0);
                sIndices.Add(s1); sIndices.Add(e1); sIndices.Add(e0);
            }
        }

        if (sIndices.Count == 0)
            return;

        output.StreamVerts = sVerts.ToArray();
        output.StreamNormals = sNormals.ToArray();
        output.StreamTangents = sTangents.ToArray();
        output.StreamCustom0 = sCustom0.ToArray();
        output.StreamUvs = sUvs.ToArray();
        output.StreamUvs2 = sUvs2.ToArray();
        output.StreamIndices = sIndices.ToArray();
    }

    private static void BuildChunkLakeMesh(
        TerrainField field, int vSide, int cells, int stepM, double minX, double minZ,
        float[] gridHeights, WaterSample[] waterSamples, PreparedChunk output)
    {
        bool anyStanding = false;
        int gridVerts = vSide * vSide;
        for (int i = 0; i < gridVerts; i++)
        {
            if (IsStandingWater(waterSamples[i]))
            {
                anyStanding = true;
                break;
            }
        }
        if (!anyStanding)
            return;

        // Track which vertices belong to at least one standing-water cell (Lake/Tarn + 1-cell bank tuck).
        var usedVert = new bool[gridVerts];
        var cellMask = new bool[cells * cells];
        int wettedCells = 0;
        for (int iz = 0; iz < cells; iz++)
        {
            int row = iz * vSide;
            int crow = iz * cells;
            for (int ix = 0; ix < cells; ix++)
            {
                int i00 = row + ix;
                int i10 = i00 + 1;
                int i01 = i00 + vSide;
                int i11 = i01 + 1;
                if (IsStandingWater(waterSamples[i00]) || IsStandingWater(waterSamples[i10])
                    || IsStandingWater(waterSamples[i01]) || IsStandingWater(waterSamples[i11]))
                {
                    cellMask[crow + ix] = true;
                    usedVert[i00] = true;
                    usedVert[i10] = true;
                    usedVert[i01] = true;
                    usedVert[i11] = true;
                    wettedCells++;
                }
            }
        }
        if (wettedCells == 0)
            return;

        var waterY = new float[gridVerts];
        var waterDepth = new float[gridVerts];
        var waterSpeed = new float[gridVerts];
        var waterFroude = new float[gridVerts];
        var waterAlpha = new float[gridVerts];
        var waterFlow = new Vector2[gridVerts];

        for (int iz = 0; iz < vSide; iz++)
        {
            int row = iz * vSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                int idx = row + ix;
                if (!usedVert[idx]) continue;

                WaterSample ws = waterSamples[idx];
                if (IsStandingWater(ws))
                {
                    float wy = (float)ws.WaterSurfaceMeters.Meters().ToDisplayDouble();
                    float bedY = gridHeights[idx];
                    waterY[idx] = wy;
                    waterDepth[idx] = MathF.Max(0.0f, wy - bedY);
                    waterSpeed[idx] = (float)ws.CurrentSpeedMps.Mps().ToDisplayDouble();
                    waterFroude[idx] = (float)ws.FroudeNumber.Number().ToDisplayDouble();
                    waterAlpha[idx] = wy > bedY ? 1.0f : 0.0f;
                    waterFlow[idx] = new Vector2((float)ws.FlowDirX.ToDisplayDouble(), (float)ws.FlowDirZ.ToDisplayDouble());
                }
                else
                {
                    float sumY = 0f, sumSpd = 0f, sumFr = 0f, sumFx = 0f, sumFz = 0f;
                    int cnt = 0;
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        int nz = iz + dz;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = ix + dx;
                            WaterSample nb = (nx >= 0 && nx < vSide && nz >= 0 && nz < vSide)
                                ? waterSamples[nz * vSide + nx]
                                : field.WaterAt(Meter.Create(minX + nx * stepM), Meter.Create(minZ + nz * stepM));
                            if (!IsStandingWater(nb)) continue;
                            sumY += (float)nb.WaterSurfaceMeters.Meters().ToDisplayDouble();
                            sumSpd += (float)nb.CurrentSpeedMps.Mps().ToDisplayDouble();
                            sumFr += (float)nb.FroudeNumber.Number().ToDisplayDouble();
                            sumFx += (float)nb.FlowDirX.ToDisplayDouble();
                            sumFz += (float)nb.FlowDirZ.ToDisplayDouble();
                            cnt++;
                        }
                    }
                    float estY = cnt > 0 ? (sumY / cnt) - 0.02f : gridHeights[idx] - 0.05f;
                    waterY[idx] = estY;
                    waterDepth[idx] = MathF.Max(0.0f, estY - gridHeights[idx]);
                    waterSpeed[idx] = cnt > 0 ? sumSpd / cnt : 0f;
                    waterFroude[idx] = cnt > 0 ? sumFr / cnt : 0f;
                    waterAlpha[idx] = 0.0f;
                    waterFlow[idx] = cnt > 0 ? new Vector2(sumFx / cnt, sumFz / cnt) : Vector2.Zero;
                }
            }
        }

        // Pack only used standing-water vertices with unclamped RgbaFloat Custom0 and consistent world normals.
        var remap = new int[gridVerts];
        Array.Fill(remap, -1);
        var wVerts = new List<Vector3>(wettedCells * 2);
        var wNormals = new List<Vector3>(wettedCells * 2);
        var wCustom0 = new List<float>(wettedCells * 8);
        var wUvs = new List<Vector2>(wettedCells * 2);
        var wUvs2 = new List<Vector2>(wettedCells * 2);

        float SampleLakeNeighborWaterY(int gxIdx, int gzIdx, float fallbackY)
        {
            if (gxIdx >= 0 && gxIdx < vSide && gzIdx >= 0 && gzIdx < vSide)
            {
                int nIdx = gzIdx * vSide + gxIdx;
                if (usedVert[nIdx])
                    return waterY[nIdx];
            }
            double nwx = minX + gxIdx * stepM;
            double nwz = minZ + gzIdx * stepM;
            WaterSample nws = field.WaterAt(Meter.Create(nwx), Meter.Create(nwz));
            if (IsStandingWater(nws))
                return (float)nws.WaterSurfaceMeters.Meters().ToDisplayDouble();

            float sY = 0f;
            int sCnt = 0;
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    WaterSample nb = field.WaterAt(
                        Meter.Create(nwx + dx * stepM),
                        Meter.Create(nwz + dz * stepM));
                    if (!IsStandingWater(nb)) continue;
                    sY += (float)nb.WaterSurfaceMeters.Meters().ToDisplayDouble();
                    sCnt++;
                }
            }
            return sCnt > 0 ? (sY / sCnt) - 0.02f : fallbackY;
        }

        for (int iz = 0; iz < vSide; iz++)
        {
            float lz = iz * stepM;
            double wz = minZ + lz;
            int row = iz * vSide;
            for (int ix = 0; ix < vSide; ix++)
            {
                int idx = row + ix;
                if (!usedVert[idx]) continue;

                float lx = ix * stepM;
                double wx = minX + lx;
                float yC = waterY[idx];

                // Use the identical neighbor evaluator on both interior and chunk borders so shoreline normals never seam.
                float yL = SampleLakeNeighborWaterY(ix - 1, iz, yC);
                float yR = SampleLakeNeighborWaterY(ix + 1, iz, yC);
                float yU = SampleLakeNeighborWaterY(ix, iz - 1, yC);
                float yD = SampleLakeNeighborWaterY(ix, iz + 1, yC);
                float gx = (yR - yL) / (2.0f * stepM);
                float gz = (yD - yU) / (2.0f * stepM);
                Vector3 nrm = new Vector3(-gx, 1.0f, -gz).Normalized();

                remap[idx] = wVerts.Count;
                wVerts.Add(new Vector3(lx, waterY[idx], lz));
                wNormals.Add(nrm);
                wCustom0.Add(waterDepth[idx]);
                wCustom0.Add(waterSpeed[idx]);
                wCustom0.Add(waterFroude[idx]);
                wCustom0.Add(waterAlpha[idx]);
                wUvs.Add(new Vector2((float)(wx / 8.0), (float)(wz / 8.0)));
                wUvs2.Add(waterFlow[idx]);
            }
        }

        var wIndices = new List<int>(wettedCells * 6);
        float maxQuadJumpY = MathF.Max(1.6f, 1.4f * stepM);
        for (int iz = 0; iz < cells; iz++)
        {
            int row = iz * vSide;
            int crow = iz * cells;
            for (int ix = 0; ix < cells; ix++)
            {
                if (!cellMask[crow + ix]) continue;
                int i00 = row + ix;
                int i10 = i00 + 1;
                int i01 = i00 + vSide;
                int i11 = i01 + 1;
                float minY = MathF.Min(MathF.Min(waterY[i00], waterY[i10]), MathF.Min(waterY[i01], waterY[i11]));
                float maxY = MathF.Max(MathF.Max(waterY[i00], waterY[i10]), MathF.Max(waterY[i01], waterY[i11]));
                if (maxY - minY > maxQuadJumpY) continue;
                int v00 = remap[i00];
                int v10 = remap[i10];
                int v01 = remap[i01];
                int v11 = remap[i11];
                wIndices.Add(v00); wIndices.Add(v10); wIndices.Add(v01);
                wIndices.Add(v10); wIndices.Add(v11); wIndices.Add(v01);
            }
        }

        output.LakeVerts = wVerts.ToArray();
        output.LakeNormals = wNormals.ToArray();
        output.LakeCustom0 = wCustom0.ToArray();
        output.LakeUvs = wUvs.ToArray();
        output.LakeUvs2 = wUvs2.ToArray();
        output.LakeIndices = wIndices.ToArray();
    }

    private static bool IsOrganicFloorSurface(string surface)
        => surface == "dirt" || surface == "grass";

    private static float SampleOrganicFloorWeight(TerrainField field, double wx, double wz)
    {
        int organicCount = 0;
        if (IsOrganicFloorSurface(field.SurfaceAt(Meter.Create(wx + 2.0), Meter.Create(wz)))) organicCount++;
        if (IsOrganicFloorSurface(field.SurfaceAt(Meter.Create(wx - 2.0), Meter.Create(wz)))) organicCount++;
        if (IsOrganicFloorSurface(field.SurfaceAt(Meter.Create(wx), Meter.Create(wz + 2.0)))) organicCount++;
        if (IsOrganicFloorSurface(field.SurfaceAt(Meter.Create(wx), Meter.Create(wz - 2.0)))) organicCount++;
        float w4 = organicCount * 0.25f;
        return w4 * w4;
    }

    private static float SampleForestFloorHummockNoiseM(double wx, double wz)
    {
        float x = (float)wx;
        float z = (float)wz;
        float m1 = MathF.Sin(x * 0.98f + z * 0.58f);
        float m2 = MathF.Cos(x * -0.52f + z * 1.02f + 1.37f);
        float m3 = MathF.Sin(x * 0.34f - z * 1.09f + 2.81f);
        float mediumMounds = 0.11f * (0.42f * m1 + 0.35f * m2 + 0.23f * m3);

        float r1 = MathF.Sin(x * 2.15f - z * 1.48f + 0.65f);
        float r2 = MathF.Cos(x * 1.32f + z * 2.26f + 2.11f);
        float r3 = MathF.Sin(x * -2.41f - z * 1.03f + 4.19f);
        float duffRipples = 0.055f * (0.40f * r1 + 0.35f * r2 + 0.25f * r3);

        return mediumMounds + duffRipples;
    }

    private static float SampleForestFloorMicroReliefM(TerrainField field, double wx, double wz)
    {
        string surf = field.SurfaceAt(Meter.Create(wx), Meter.Create(wz));
        if (!IsOrganicFloorSurface(surf))
            return 0f;
        return SampleOrganicFloorWeight(field, wx, wz) * SampleForestFloorHummockNoiseM(wx, wz);
    }

    private static void SampleBlendedSurfaceWeights(TerrainField field, double wx, double wz, int stepM, out Color w0, out Color w1)
    {
        // Widen hard 1m vertex surface boundaries into a ~3m organic transition band so the terrain
        // shader's multi-scale height-blend can interlock grass clumps, dirt, gravel scree, and rock cleanly.
        SurfaceWeights(field.SurfaceAt(Meter.Create(wx), Meter.Create(wz)), out Color c0, out Color c1);
        if (stepM > 2)
        {
            w0 = c0;
            w1 = c1;
            return;
        }
        const double r = 1.65;
        SurfaceWeights(field.SurfaceAt(Meter.Create(wx + r), Meter.Create(wz)), out Color e0, out Color e1);
        SurfaceWeights(field.SurfaceAt(Meter.Create(wx - r), Meter.Create(wz)), out Color w_0, out Color w_1);
        SurfaceWeights(field.SurfaceAt(Meter.Create(wx), Meter.Create(wz + r)), out Color s0, out Color s1);
        SurfaceWeights(field.SurfaceAt(Meter.Create(wx), Meter.Create(wz - r)), out Color n0, out Color n1);
        w0 = (c0 * 2.0f + e0 + w_0 + s0 + n0) / 6.0f;
        w1 = (c1 * 2.0f + e1 + w_1 + s1 + n1) / 6.0f;
    }

    private static void SurfaceWeightsFromByte(byte surf, out Color w0, out Color w1)
    {
        w0 = new Color(0f, 0f, 0f, 0f);
        w1 = new Color(0f, 0f, 0f, 0f);
        switch (surf)
        {
            case SurfGrass:  w0.R = 1f; break;
            case SurfDirt:   w0.G = 1f; break;
            case SurfRock:   w0.B = 1f; break;
            case SurfSnow:   w0.A = 1f; break;
            case SurfGravel: w1.R = 1f; break;
            case SurfRoad:   w1.G = 1f; break;
            case SurfSand:   w1.B = 1f; break;
            case SurfMud:    w1.A = 1f; break;
            default:         w0.R = 1f; break;
        }
    }

    private static void SurfaceWeights(string surface, out Color w0, out Color w1)
    {
        w0 = new Color(0f, 0f, 0f, 0f);
        w1 = new Color(0f, 0f, 0f, 0f);
        switch (surface)
        {
            case "grass":  w0.R = 1f; break;
            case "dirt":   w0.G = 1f; break;
            case "rock":   w0.B = 1f; break;
            case "snow":   w0.A = 1f; break;
            case "gravel": w1.R = 1f; break;
            case "road":   w1.G = 1f; break;
            case "sand":   w1.B = 1f; break;
            case "mud":    w1.A = 1f; break;
            default:       w0.R = 1f; break;
        }
    }

    private static void CopySkirtVertex(
        int src, int dst, Vector3[] verts, Vector3[] normals,
        float[] tangents, Color[] colors, float[] custom0, Vector2[] uvs, Vector2[] uvs2)
    {
        verts[dst] = verts[src] + new Vector3(0f, -EdgeSkirtDepthM, 0f);
        normals[dst] = normals[src];
        colors[dst] = colors[src];
        uvs[dst] = uvs[src];
        uvs2[dst] = uvs2[src];
        int s4 = src * 4;
        int d4 = dst * 4;
        tangents[d4 + 0] = tangents[s4 + 0];
        tangents[d4 + 1] = tangents[s4 + 1];
        tangents[d4 + 2] = tangents[s4 + 2];
        tangents[d4 + 3] = tangents[s4 + 3];
        custom0[d4 + 0] = custom0[s4 + 0];
        custom0[d4 + 1] = custom0[s4 + 1];
        custom0[d4 + 2] = custom0[s4 + 2];
        custom0[d4 + 3] = custom0[s4 + 3];
    }

    private static void AddSkirtQuad(List<int> indices, int topA, int topB, int botA, int botB)
    {
        indices.Add(topA); indices.Add(botA); indices.Add(topB);
        indices.Add(topB); indices.Add(botA); indices.Add(botB);
    }

    private static PreparedFarRing PrepareFarRingData(
        TerrainField field, double originX, double originZ)
    {
        var verts = new List<Vector3>(15000);
        var normals = new List<Vector3>(15000);
        var tangents = new List<float>(60000);
        var colors = new List<Color>(15000);
        var custom0 = new List<float>(60000);
        var uvs = new List<Vector2>(15000);
        var uvs2 = new List<Vector2>(15000);
        var indices = new List<int>(60000);

        float[] innerHeights = AddRingGrid(
            field, originX, originZ,
            outerHalfM: 1408, stepM: 32, innerHoleSquareM: 0, innerHoleCircleM: FarRingHoleRadiusM,
            verts, normals, tangents, colors, custom0, uvs, uvs2, indices,
            out bool[] innerActive);

        float[] outerHeights = AddRingGrid(
            field, originX, originZ,
            outerHalfM: 3840, stepM: 96, innerHoleSquareM: 1344, innerHoleCircleM: 0f,
            verts, normals, tangents, colors, custom0, uvs, uvs2, indices,
            out bool[] outerActive);

        PrepareFarImpostors(
            field, originX, originZ, innerHeights, innerActive, outerHeights, outerActive,
            out List<Transform3D> coniferXforms, out List<Color> coniferColors,
            out List<Transform3D> decidXforms, out List<Color> decidColors);

        return new PreparedFarRing
        {
            OriginXMeters = originX,
            OriginZMeters = originZ,
            Verts = verts.ToArray(),
            Normals = normals.ToArray(),
            Tangents = tangents.ToArray(),
            Colors = colors.ToArray(),
            Custom0 = custom0.ToArray(),
            Uvs = uvs.ToArray(),
            Uvs2 = uvs2.ToArray(),
            Indices = indices.ToArray(),
            TriangleCount = indices.Count / 3,
            InnerHeights = innerHeights,
            InnerActive = innerActive,
            OuterHeights = outerHeights,
            OuterActive = outerActive,
            ConiferXforms = coniferXforms,
            ConiferColors = coniferColors,
            DecidXforms = decidXforms,
            DecidColors = decidColors,
        };
    }

    private void ApplyPreparedFarRing(PreparedFarRing prepared)
    {
        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = prepared.Verts;
        arrays[(int)Mesh.ArrayType.Normal] = prepared.Normals;
        arrays[(int)Mesh.ArrayType.Tangent] = prepared.Tangents;
        arrays[(int)Mesh.ArrayType.Color] = prepared.Colors;
        arrays[(int)Mesh.ArrayType.TexUV] = prepared.Uvs;
        arrays[(int)Mesh.ArrayType.TexUV2] = prepared.Uvs2;
        arrays[(int)Mesh.ArrayType.Custom0] = prepared.Custom0;
        arrays[(int)Mesh.ArrayType.Index] = prepared.Indices;

        Mesh.ArrayFormat flags = (Mesh.ArrayFormat)(
            ((long)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift)
            | (long)Mesh.ArrayFormat.FormatCustom0);

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, null, null, flags);

        _farInnerHeights = prepared.InnerHeights;
        _farInnerActive = prepared.InnerActive;
        _farOuterHeights = prepared.OuterHeights;
        _farOuterActive = prepared.OuterActive;
        _farRingOriginX = prepared.OriginXMeters;
        _farRingOriginZ = prepared.OriginZMeters;

        _farRingMesh.Position = Vector3.Zero;
        _coniferImpostors.Position = Vector3.Zero;
        _decidImpostors.Position = Vector3.Zero;

        _farRingMesh.Mesh = mesh;
        FarRingTriangleCount = prepared.TriangleCount;

        AssignImpostorMultiMesh(
            _coniferImpostors, WildernessAssets.ConiferImpostorMesh,
            prepared.ConiferXforms, prepared.ConiferColors);
        AssignImpostorMultiMesh(
            _decidImpostors, WildernessAssets.DeciduousImpostorMesh,
            prepared.DecidXforms, prepared.DecidColors);
        FarConiferImpostorCount = prepared.ConiferXforms.Count;
        FarDeciduousImpostorCount = prepared.DecidXforms.Count;
        GD.Print($"[TerrainStreamer3D] Far impostors rebuilt: conifer={FarConiferImpostorCount}, decid={FarDeciduousImpostorCount}");
    }

    private static void PrepareFarImpostors(
        TerrainField terrain, double originX, double originZ,
        float[] innerHeights, bool[] innerActive, float[] outerHeights, bool[] outerActive,
        out List<Transform3D> coniferXforms, out List<Color> coniferColors,
        out List<Transform3D> decidXforms, out List<Color> decidColors)
    {
        var cXforms = new List<Transform3D>(32000);
        var cColors = new List<Color>(32000);
        var dXforms = new List<Transform3D>(6000);
        var dColors = new List<Color>(6000);

        const int innerCells = 88;
        const int outerCells = 80;

        float SampleRingHeight(float sx, float sz)
        {
            if (MathF.Abs(sx) < 1344f && MathF.Abs(sz) < 1344f)
                return SampleGridTriangleHeight(innerHeights, 89, 1408f, 32f, sx, sz);
            if (MathF.Abs(sx) < 1408f && MathF.Abs(sz) < 1408f)
            {
                int iIx = Math.Clamp((int)MathF.Floor((sx + 1408f) / 32f), 0, innerCells - 1);
                int iIz = Math.Clamp((int)MathF.Floor((sz + 1408f) / 32f), 0, innerCells - 1);
                int oIx = Math.Clamp((int)MathF.Floor((sx + 3840f) / 96f), 0, outerCells - 1);
                int oIz = Math.Clamp((int)MathF.Floor((sz + 3840f) / 96f), 0, outerCells - 1);
                bool inAct = innerActive[iIz * innerCells + iIx];
                bool outAct = outerActive[oIz * outerCells + oIx];
                float innerY = SampleGridTriangleHeight(innerHeights, 89, 1408f, 32f, sx, sz);
                float outerY = SampleGridTriangleHeight(outerHeights, 81, 3840f, 96f, sx, sz);
                if (inAct && (!outAct || innerY <= outerY))
                    return innerY;
                return outerY;
            }
            return SampleGridTriangleHeight(outerHeights, 81, 3840f, 96f, sx, sz);
        }

        void PopulateRing(float spacingM, float minDistM, float maxDistM, string ringTag)
        {
            int minIx = (int)MathF.Floor((float)(originX - maxDistM) / spacingM);
            int maxIx = (int)MathF.Ceiling((float)(originX + maxDistM) / spacingM);
            int minIz = (int)MathF.Floor((float)(originZ - maxDistM) / spacingM);
            int maxIz = (int)MathF.Ceiling((float)(originZ + maxDistM) / spacingM);
            float minSq = minDistM * minDistM;
            float maxSq = maxDistM * maxDistM;

            for (int iz = minIz; iz <= maxIz; iz++)
            {
                for (int ix = minIx; ix <= maxIx; ix++)
                {
                    uint h = StableHash($"{ringTag}_{ix}_{iz}");
                    float jx = (((h & 0xFFu) / 255.0f) - 0.5f) * 0.84f * spacingM;
                    float jz = ((((h >> 8) & 0xFFu) / 255.0f) - 0.5f) * 0.84f * spacingM;
                    double wx = (ix + 0.5) * spacingM + jx;
                    double wz = (iz + 0.5) * spacingM + jz;

                    float lx = (float)(wx - originX);
                    float lz = (float)(wz - originZ);
                    float distSq = lx * lx + lz * lz;
                    if (distSq < minSq || distSq >= maxSq)
                        continue;

                    float meshY;
                    float gx;
                    float gz;
                    bool cellActive;
                    if (MathF.Abs(lx) < 1344f && MathF.Abs(lz) < 1344f)
                    {
                        int cIx = Math.Clamp((int)MathF.Floor((lx + 1408f) / 32f), 0, innerCells - 1);
                        int cIz = Math.Clamp((int)MathF.Floor((lz + 1408f) / 32f), 0, innerCells - 1);
                        cellActive = innerActive[cIz * innerCells + cIx];
                        if (!cellActive)
                            continue;
                        meshY = SampleGridTriangleHeightAndSlope(innerHeights, 89, 1408f, 32f, lx, lz, out gx, out gz);
                    }
                    else if (MathF.Abs(lx) < 1408f && MathF.Abs(lz) < 1408f)
                    {
                        int iIx = Math.Clamp((int)MathF.Floor((lx + 1408f) / 32f), 0, innerCells - 1);
                        int iIz = Math.Clamp((int)MathF.Floor((lz + 1408f) / 32f), 0, innerCells - 1);
                        int oIx = Math.Clamp((int)MathF.Floor((lx + 3840f) / 96f), 0, outerCells - 1);
                        int oIz = Math.Clamp((int)MathF.Floor((lz + 3840f) / 96f), 0, outerCells - 1);
                        bool inAct = innerActive[iIz * innerCells + iIx];
                        bool outAct = outerActive[oIz * outerCells + oIx];
                        if (!inAct && !outAct)
                            continue;
                        float innerY = SampleGridTriangleHeightAndSlope(innerHeights, 89, 1408f, 32f, lx, lz, out float igx, out float igz);
                        float outerY = SampleGridTriangleHeightAndSlope(outerHeights, 81, 3840f, 96f, lx, lz, out float ogx, out float ogz);
                        if (inAct && (!outAct || innerY <= outerY))
                        {
                            meshY = innerY;
                            gx = igx;
                            gz = igz;
                        }
                        else
                        {
                            meshY = outerY;
                            gx = ogx;
                            gz = ogz;
                        }
                    }
                    else
                    {
                        int cIx = Math.Clamp((int)MathF.Floor((lx + 3840f) / 96f), 0, outerCells - 1);
                        int cIz = Math.Clamp((int)MathF.Floor((lz + 3840f) / 96f), 0, outerCells - 1);
                        cellActive = outerActive[cIz * outerCells + cIx];
                        if (!cellActive)
                            continue;
                        meshY = SampleGridTriangleHeightAndSlope(outerHeights, 81, 3840f, 96f, lx, lz, out gx, out gz);
                    }

                    if (meshY >= 192.0f)
                        continue;

                    float slopePct = MathF.Sqrt(gx * gx + gz * gz) * 100.0f;
                    if (slopePct >= 38.0f)
                        continue;

                    float elevM = (float)terrain.ElevationAt(Meter.Create(wx), Meter.Create(wz)).Meters().ToDisplayDouble();
                    if (elevM >= 154.0f)
                        continue;

                    byte surf = EncodeSurface(terrain.SurfaceAt(Meter.Create(wx), Meter.Create(wz)));
                    if (surf == SurfSnow || surf == SurfRock || surf == SurfSand || surf == SurfRoad || surf == SurfMud)
                        continue;
                    WaterSample impWs = terrain.WaterAt(Meter.Create(wx), Meter.Create(wz));
                    if (impWs.IsSubmerged
                        || impWs.BedCarveMeters.Meters().ToDisplayDouble() > 0.15
                        || impWs.WetnessFrac.ToDisplayDouble() > 0.35)
                        continue;
                    if (surf == SurfGravel && slopePct >= 20.0f)
                        continue;
                    if (elevM < 10.5f && surf == SurfGrass)
                        continue;
                    if (!(surf == SurfGrass || surf == SurfDirt || (surf == SurfGravel && elevM < 142.0f)))
                        continue;

                    if (elevM > 120.0f)
                    {
                        float probeM = (MathF.Abs(lx) < 1312f && MathF.Abs(lz) < 1312f) ? 32.0f : 48.0f;
                        float hN = SampleRingHeight(lx, lz - probeM);
                        float hS = SampleRingHeight(lx, lz + probeM);
                        float hE = SampleRingHeight(lx + probeM, lz);
                        float hW = SampleRingHeight(lx - probeM, lz);
                        float laplacian = (hN + hS + hE + hW) * 0.25f - meshY;
                        if (laplacian < -1.2f)
                            continue;
                    }

                    float distM = MathF.Sqrt(distSq);
                    float ang = MathF.Atan2(lz, lx);
                    float edgeM = 318.0f
                        + 36.0f * MathF.Sin(ang * 4.0f + 0.7f)
                        + 22.0f * MathF.Cos(ang * 7.0f - 1.1f);
                    float handoffFade = SmoothStep(edgeM, edgeM + 65.0f, distM);
                    if (handoffFade <= 0.0f)
                        continue;

                    float n1 = 0.5f + 0.5f * MathF.Sin((float)wx * 0.011f + 0.7f * MathF.Cos((float)wz * 0.013f));
                    float n2 = 0.5f + 0.5f * MathF.Cos((float)wz * 0.023f - 0.6f * MathF.Sin((float)wx * 0.019f));
                    float n3 = 0.5f + 0.5f * MathF.Sin(((float)wx - (float)wz) * 0.007f + 1.3f);
                    float stand = n1 * 0.48f + n2 * 0.32f + n3 * 0.20f;
                    if (elevM > 115.0f && stand < 0.48f)
                        continue;
                    float clearingMask = SmoothStep(0.20f, 0.48f, stand);

                    float baseDensity;
                    if (elevM < 132.0f && (surf == SurfDirt || surf == SurfGrass))
                    {
                        float valleyStand = SmoothStep(0.24f, 0.52f, stand);
                        if (surf == SurfDirt)
                            baseDensity = stand > 0.30f ? 0.85f + 0.11f * valleyStand : 0.62f + 0.23f * valleyStand;
                        else
                            baseDensity = stand > 0.30f ? 0.72f + 0.22f * valleyStand : 0.16f + 0.56f * clearingMask;
                    }
                    else
                    {
                        baseDensity = surf == SurfDirt
                            ? 0.78f + 0.16f * clearingMask
                            : surf == SurfGrass
                                ? 0.12f + 0.68f * clearingMask
                                : 0.26f * stand;
                    }
                    float effElevM = elevM + (stand - 0.5f) * 14.0f;
                    float subalpineT = SmoothStep(132.0f, 144.0f, effElevM);
                    float krummholzFade = 1.0f - SmoothStep(142.0f, 154.0f, effElevM);
                    float treeline = (1.0f - subalpineT) + subalpineT * (0.36f * krummholzFade);
                    float acceptProb = baseDensity * treeline * handoffFade;

                    float rollAccept = ((h >> 16) & 0xFFu) / 255.0f;
                    if (rollAccept >= acceptProb)
                        continue;

                    uint h2 = StableHash($"{ringTag}_b_{ix}_{iz}");
                    float rollSpecies = (h2 & 0xFFu) / 255.0f;
                    bool isDecid = false;
                    if (surf != SurfGravel && elevM >= 8.0f && elevM <= 102.0f && slopePct < 24.0f)
                    {
                        double aspenAff = WorldChunkStore.SampleClonalAspenAffinity(
                            terrain.Seed, Meter.Create(wx), Meter.Create(wz), GradePct.Pct(slopePct), impWs.WetnessFrac).ToDisplayDouble();
                        double thresh = WorldChunkStore.ClonalAspenThreshold.ToDisplayDouble();
                        if (aspenAff >= thresh)
                        {
                            float groveT = SmoothStep((float)thresh, (float)thresh + 0.055f, (float)aspenAff);
                            isDecid = rollSpecies < (0.88f * groveT);
                        }
                    }

                    float rollHeight = ((h2 >> 8) & 0xFFu) / 255.0f;
                    float rollYaw = ((h2 >> 16) & 0xFFu) / 255.0f * MathF.Tau;
                    float radialScale = 0.94f + (((h2 >> 24) & 0xFFu) / 255.0f) * 0.12f;

                    float treeHeightM;
                    if (isDecid)
                    {
                        treeHeightM = 7.5f + rollHeight * 5.5f;
                    }
                    else if (surf == SurfGravel)
                    {
                        treeHeightM = 2.6f + rollHeight * 2.9f;
                    }
                    else if (elevM >= 142.0f)
                    {
                        float tKrumm = SmoothStep(142.0f, 154.0f, elevM);
                        float hMin = 4.8f;
                        float hMax = 8.5f - 2.0f * tKrumm;
                        treeHeightM = hMin + rollHeight * (hMax - hMin);
                    }
                    else
                    {
                        float tLine = SmoothStep(128.0f, 145.0f, elevM);
                        float hMin = 6.5f + (5.5f - 6.5f) * tLine;
                        float hMax = 17.5f + (10.5f - 17.5f) * tLine;
                        float baseH = hMin + rollHeight * (hMax - hMin);
                        if (tLine < 0.35f)
                        {
                            if (rollHeight > 0.90f)
                                baseH = 17.5f + ((rollHeight - 0.90f) / 0.10f) * 1.6f;
                            else if (rollHeight < 0.12f)
                                baseH = 5.5f + (rollHeight / 0.12f) * 1.2f;
                        }
                        treeHeightM = baseH;
                    }

                    float slopeSink = MathF.Min(1.2f, slopePct * 0.025f);
                    Basis b = Basis.FromEuler(new Vector3(0f, rollYaw, 0f)).Scaled(
                        new Vector3(treeHeightM * radialScale, treeHeightM, treeHeightM * radialScale));
                    var xform = new Transform3D(b, new Vector3(lx, meshY - 0.65f - slopeSink, lz));

                    uint h3 = StableHash($"{ringTag}_c_{ix}_{iz}");
                    float t1 = (h3 & 0xFFu) / 255.0f;
                    float t2 = ((h3 >> 8) & 0xFFu) / 255.0f;
                    if (isDecid)
                    {
                        if (dXforms.Count < 6000)
                        {
                            dXforms.Add(xform);
                            dColors.Add(new Color(
                                0.78f + t1 * 0.16f,
                                0.76f + (t1 * 0.5f + t2 * 0.5f) * 0.15f,
                                0.56f + t2 * 0.13f));
                        }
                    }
                    else
                    {
                        if (cXforms.Count < 32000)
                        {
                            cXforms.Add(xform);
                            float tTint = ((h3 >> 16) & 0xFFu) / 255.0f;
                            Color cTint;
                            if (tTint < 0.09f)
                            {
                                float v = 0.74f + t1 * 0.16f;
                                cTint = new Color(v * 1.03f, v * 0.98f, v * 0.93f);
                            }
                            else if (tTint < 0.38f)
                            {
                                cTint = new Color(
                                    0.84f + t1 * 0.18f,
                                    0.84f + t2 * 0.16f,
                                    0.62f + t1 * 0.14f);
                            }
                            else if (tTint < 0.72f)
                            {
                                cTint = new Color(
                                    0.54f + t1 * 0.14f,
                                    0.64f + t2 * 0.15f,
                                    0.58f + t1 * 0.14f);
                            }
                            else
                            {
                                cTint = new Color(
                                    0.68f + t1 * 0.16f,
                                    0.78f + (t1 * 0.5f + t2 * 0.5f) * 0.18f,
                                    0.68f + t2 * 0.16f);
                            }
                            cColors.Add(cTint);
                        }
                    }
                }
            }
        }

        PopulateRing(6.2f, 316.0f, 720.0f, "imp62");
        PopulateRing(11.0f, 720.0f, 1460.0f, "imp110");

        coniferXforms = cXforms;
        coniferColors = cColors;
        decidXforms = dXforms;
        decidColors = dColors;
    }

    private static void AssignImpostorMultiMesh(
        MultiMeshInstance3D mmi, ArrayMesh mesh, List<Transform3D> xforms, List<Color> colors)
    {
        if (mmi == null)
            return;
        if (mesh == null || xforms.Count == 0)
        {
            mmi.Visible = false;
            mmi.Multimesh = null!;
            return;
        }

        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = mesh,
            InstanceCount = xforms.Count,
        };
        for (int i = 0; i < xforms.Count; i++)
        {
            mm.SetInstanceTransform(i, xforms[i]);
            mm.SetInstanceColor(i, colors[i]);
        }
        mmi.Multimesh = mm;
        mmi.CustomAabb = new Aabb(new Vector3(-1500f, -200f, -1500f), new Vector3(3000f, 800f, 3000f));
        mmi.Visible = true;
    }

    private static float[] AddRingGrid(
        TerrainField field, double originX, double originZ,
        int outerHalfM, int stepM, int innerHoleSquareM, float innerHoleCircleM,
        List<Vector3> verts, List<Vector3> normals, List<float> tangents,
        List<Color> colors, List<float> custom0, List<Vector2> uvs, List<Vector2> uvs2,
        List<int> indices, out bool[] active)
    {
        int cells = (outerHalfM * 2) / stepM;
        int vSide = cells + 1;
        int baseVert = verts.Count;
        var gridHeights = new float[vSide * vSide];

        for (int iz = 0; iz < vSide; iz++)
        {
            double lz = -outerHalfM + iz * stepM;
            double wz = originZ + lz;
            Meter zm = Meter.Create(wz);
            for (int ix = 0; ix < vSide; ix++)
            {
                double lx = -outerHalfM + ix * stepM;
                double wx = originX + lx;
                Meter xm = Meter.Create(wx);
                float y = (float)field.ElevationAt(xm, zm).Meters().ToDisplayDouble();
                gridHeights[iz * vSide + ix] = y;
                double gradStepM = stepM * 0.5;
                double hx1 = field.ElevationAt(Meter.Create(wx + gradStepM), zm).Meters().ToDisplayDouble();
                double hx0 = field.ElevationAt(Meter.Create(wx - gradStepM), zm).Meters().ToDisplayDouble();
                double hz1 = field.ElevationAt(xm, Meter.Create(wz + gradStepM)).Meters().ToDisplayDouble();
                double hz0 = field.ElevationAt(xm, Meter.Create(wz - gradStepM)).Meters().ToDisplayDouble();
                float gx = (float)((hx1 - hx0) / (2.0 * gradStepM));
                float gz = (float)((hz1 - hz0) / (2.0 * gradStepM));

                verts.Add(new Vector3((float)lx, y, (float)lz));
                normals.Add(new Vector3(-gx, 1.0f, -gz).Normalized());
                Vector3 tan = new Vector3(1.0f, gx, 0.0f).Normalized();
                tangents.Add(tan.X);
                tangents.Add(tan.Y);
                tangents.Add(tan.Z);
                tangents.Add(-1.0f);

                uvs.Add(new Vector2((float)(wx / 8.0), (float)(wz / 8.0)));
                uvs2.Add(new Vector2(1.0f, 0.0f));

                SampleBlendedSurfaceWeights(field, wx, wz, stepM, out Color w0, out Color w1);
                colors.Add(w0);
                custom0.Add(w1.R);
                custom0.Add(w1.G);
                custom0.Add(w1.B);
                custom0.Add(w1.A);
            }
        }

        active = new bool[cells * cells];
        for (int iz = 0; iz < cells; iz++)
        {
            float cz = -outerHalfM + (iz + 0.5f) * stepM;
            for (int ix = 0; ix < cells; ix++)
            {
                float cx = -outerHalfM + (ix + 0.5f) * stepM;
                bool skip = (innerHoleSquareM > 0 && MathF.Abs(cx) < innerHoleSquareM && MathF.Abs(cz) < innerHoleSquareM)
                    || (innerHoleCircleM > 0f && cx * cx + cz * cz < innerHoleCircleM * innerHoleCircleM);
                if (skip) continue;

                active[iz * cells + ix] = true;
                int i00 = baseVert + iz * vSide + ix;
                int i10 = i00 + 1;
                int i01 = i00 + vSide;
                int i11 = i01 + 1;
                indices.Add(i00); indices.Add(i10); indices.Add(i01);
                indices.Add(i10); indices.Add(i11); indices.Add(i01);
            }
        }

        // Inner boundary downward skirts prevent any T-junction or LOD seam at hole edges.
        var skirtVertMap = new Dictionary<int, int>();
        int GetSkirtVert(int srcIdx)
        {
            if (skirtVertMap.TryGetValue(srcIdx, out int dst))
                return dst;
            dst = verts.Count;
            skirtVertMap[srcIdx] = dst;
            verts.Add(verts[srcIdx] + new Vector3(0f, -FarRingSkirtDepthM, 0f));
            normals.Add(normals[srcIdx]);
            colors.Add(colors[srcIdx]);
            uvs.Add(uvs[srcIdx]);
            uvs2.Add(uvs2[srcIdx]);
            int s4 = srcIdx * 4;
            tangents.Add(tangents[s4 + 0]);
            tangents.Add(tangents[s4 + 1]);
            tangents.Add(tangents[s4 + 2]);
            tangents.Add(tangents[s4 + 3]);
            custom0.Add(custom0[s4 + 0]);
            custom0.Add(custom0[s4 + 1]);
            custom0.Add(custom0[s4 + 2]);
            custom0.Add(custom0[s4 + 3]);
            return dst;
        }

        for (int iz = 0; iz < cells; iz++)
        {
            for (int ix = 0; ix < cells; ix++)
            {
                if (!active[iz * cells + ix]) continue;
                int i00 = baseVert + iz * vSide + ix;
                int i10 = i00 + 1;
                int i01 = i00 + vSide;
                int i11 = i01 + 1;

                if (iz > 0 && !active[(iz - 1) * cells + ix])
                    AddSkirtQuad(indices, i00, i10, GetSkirtVert(i00), GetSkirtVert(i10));
                if (iz + 1 < cells && !active[(iz + 1) * cells + ix])
                    AddSkirtQuad(indices, i11, i01, GetSkirtVert(i11), GetSkirtVert(i01));
                if (ix > 0 && !active[iz * cells + (ix - 1)])
                    AddSkirtQuad(indices, i01, i00, GetSkirtVert(i01), GetSkirtVert(i00));
                if (ix + 1 < cells && !active[iz * cells + (ix + 1)])
                    AddSkirtQuad(indices, i10, i11, GetSkirtVert(i10), GetSkirtVert(i11));
            }
        }

        return gridHeights;
    }
}
