using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Renders active sparse 16 m x 16 m <see cref="DynamicWaterField"/> blocks as Forward+ refractive
/// heightfield meshes, syncs player-placed logs and boulders to <see cref="DynamicWaterField.ObstacleRevision"/>,
/// updates the <c>32x32</c> <c>u_dyn_mask_tex</c> handoff mask on watershed shaders, and provides
/// an optional <c>F8</c> debug overlay showing wet (green) and dry (blue) blocks.
/// </summary>
public sealed partial class DynamicWaterRenderer3D : Node3D
{
    private const int BlockCells = DynamicWaterField.BlockCells; // 64
    private static readonly float BlockSpanMeters = (float)DynamicWaterField.BlockSpanMeters.Meters().ToDisplayDouble();
    private const int CellTextureSide = DynamicWaterField.VisualCellsSide;
    private const int GridVertsSide = BlockCells + 1; // 65 point samples, including both endpoints
    private const int TextureSide = GridVertsSide + 2;
    private const int TexelCount = TextureSide * TextureSide;
    private const int MaskGridSize = 32; // 32x32 blocks = 512x512 m

    private const int SurfaceBlocksSide = 8; // 8x8 blocks = 128x128 m rolling window
    private const int SurfaceTexelsPerBlock = 16; // 1.0 m texels (4x4 cell average)
    private const int SurfaceTexSize = SurfaceBlocksSide * SurfaceTexelsPerBlock; // 128x128
    private const float SurfaceUploadIntervalSeconds = 0.25f; // <= 4 Hz throttled upload
    private const int PlaneByteCount = CellTextureSide * CellTextureSide * 4 * sizeof(float);
    private const int BedAndIceByteCount = TexelCount * 4 * sizeof(ushort);

    // Must match water_optics.gdshaderinc and hydrology_water.gdshader wave wrap periods.
    private const int FlowPhasePrimeA = 65521;
    private const int FlowPhasePrimeB = 65519;
    private const double LakeWaveBaseFreqRadPerSec = 0.15;
    private const double WorldRippleWrapMeters = 200.0;

    private sealed class BlockVisual
    {
        public int Bx;
        public int Bz;
        public double OriginXMeters;
        public double OriginZMeters;
        public int BuiltVersion = -1;
        public int LatestVersion;
        public int BuiltBlockBedRevision = -1;
        public int LatestBlockBedRevision = -1;
        public bool HasWater;
        public float FxStrength = 1.0f;
        public float DebugApproxYMeters;
        public MeshInstance3D MeshInst = null!;
        public ShaderMaterial Material = null!;
        public Image StageVelXImage = null!;
        public ImageTexture StageVelXTexture = null!;
        public Image BedAndIceImage = null!;
        public ImageTexture BedAndIceTexture = null!;
        public Image DepthVelZImage = null!;
        public ImageTexture DepthVelZTexture = null!;
        public byte[] StageVelXBytes = new byte[PlaneByteCount];
        public byte[] DepthVelZBytes = new byte[PlaneByteCount];
        public byte[] BedAndIceBytes = new byte[BedAndIceByteCount];
    }

    private struct BlockPackWorkItem
    {
        public BlockVisual Entry;
        public int TargetVersion;
        public bool PackedOk;
    }

    private sealed class SurfaceScratch
    {
        public readonly Meter[] Snow = new Meter[BlockCells * BlockCells];
        public readonly Fraction[] Wetness = new Fraction[BlockCells * BlockCells];
        public readonly Meter[] Deposit = new Meter[BlockCells * BlockCells];
    }

    private readonly Dictionary<(int Bx, int Bz), BlockVisual> _blocks = new();
    private readonly List<DynamicWaterBlockSnapshot> _snapshots = new(64);
    private readonly HashSet<(int Bx, int Bz)> _seenBlocks = new();
    private readonly List<(int Bx, int Bz)> _removeQueue = new();
    private readonly HashSet<(int Bx, int Bz)> _dirtyNeighborBlocks = new();
    private readonly HashSet<(int Bx, int Bz)> _queuedThisFrame = new();
    private readonly List<BlockPackWorkItem> _rebuildQueue = new(64);
    private readonly List<(Node3D Node, double WorldXMeters, double WorldYMeters, double WorldZMeters)> _obstacleNodes = new();
    private ArrayMesh? _waterGridMesh;

    private readonly byte[] _maskBytes = new byte[MaskGridSize * MaskGridSize];
    private Image? _maskImage;
    private ImageTexture? _maskTexture;
    private int _maskBaseBx = int.MinValue;
    private int _maskBaseBz = int.MinValue;
    private bool _maskDirty = true;

    // Each column writes its own texels; Godot resources stay on the main thread.
    private readonly SurfaceScratch[] _surfaceColumns =
        Array.ConvertAll(new int[SurfaceBlocksSide], _ => new SurfaceScratch());
    private int _nextSurfaceRow, _buildingBaseBx, _buildingBaseBz, _buildingRevision;
    private bool _surfaceBlocksDirty;
    private bool _surfaceRefreshPending;
    private readonly byte[] _surfaceBytes = new byte[SurfaceTexSize * SurfaceTexSize * 3];
    private readonly float[] _surfaceFloat = new float[SurfaceTexSize * SurfaceTexSize * 3];
    private readonly float[] _surfaceBlur = new float[SurfaceTexSize * SurfaceTexSize * 3];
    private Image? _surfaceImage;
    private ImageTexture? _surfaceTexture;
    private int _surfaceBaseBx = int.MinValue;
    private int _surfaceBaseBz = int.MinValue;
    private int _syncedSurfaceRevision = -1;
    private float _surfaceTexCooldownSeconds;
    private ulong _lastSurfaceCheckTicksUsec;
    private ShaderMaterial? _terrainMat;

    private ShaderMaterial? _waterMat;
    private WildernessAssets? _assets;
    private Material? _logMat;
    private Material? _boulderMat;
    private StandardMaterial3D? _debugMat;

    private Node3D _blocksRoot = null!;
    private Node3D _obstaclesRoot = null!;
    private MeshInstance3D _debugMeshInst = null!;

    private int _syncedObstacleRevision = -1;
    private double _lastOriginXMeters = double.NaN;
    private double _lastOriginZMeters = double.NaN;
    private double _lastFocusXMeters = double.NaN;
    private double _lastFocusZMeters = double.NaN;
    private float _waterFxLodDistanceMeters = 162.0f;
    private bool _debugOverlayVisible;

    public ShaderMaterial WaterMaterial => _waterMat ?? throw new InvalidOperationException("DynamicWaterRenderer3D is not ready or has exited the tree.");
    public float WaterFxLodDistanceMeters => _waterFxLodDistanceMeters;
    public int ActiveBlockCount => _blocks.Count;
    public int WetBlockCount { get; private set; }
    public int RebuiltBlocksLastFrame { get; private set; }
    public double LastMeshRebuildMs { get; private set; }
    public double LastSurfaceTexMs { get; private set; }
    public double LastMaskTexMs { get; private set; }
    public double LastObstaclesMs { get; private set; }

    public bool DebugOverlayVisible
    {
        get => _debugOverlayVisible;
        set
        {
            _debugOverlayVisible = value;
            if (_debugMeshInst != null)
                _debugMeshInst.Visible = value;
        }
    }

    public override void _Ready()
    {
        BuildWaterGridMesh();

        _blocksRoot = new Node3D { Name = "DynamicWaterBlocks" };
        AddChild(_blocksRoot);

        _obstaclesRoot = new Node3D { Name = "DynamicWaterObstacles" };
        AddChild(_obstaclesRoot);

        _debugMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        };
        _debugMeshInst = new MeshInstance3D
        {
            Name = "DynamicWaterDebugOverlay",
            Mesh = new ImmediateMesh(),
            MaterialOverride = _debugMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = _debugOverlayVisible,
        };
        AddChild(_debugMeshInst);

        _maskImage = Image.CreateEmpty(MaskGridSize, MaskGridSize, false, Image.Format.R8);
        _maskTexture = ImageTexture.CreateFromImage(_maskImage);

        _surfaceImage = Image.CreateEmpty(SurfaceTexSize, SurfaceTexSize, false, Image.Format.Rgb8);
        _surfaceTexture = ImageTexture.CreateFromImage(_surfaceImage);

        Shader waterShader = GD.Load<Shader>("res://Shaders/dynamic_water.gdshader");
        _waterMat = new ShaderMaterial { Shader = waterShader, RenderPriority = 1 };
        _waterMat.SetShaderParameter("u_normal_scale", 0.24f);
        _waterMat.SetShaderParameter("u_refraction_blend", 1.0f);
        _waterMat.SetShaderParameter("u_screen_reflection_strength", 1.0f);
    }

    public void InitializeMaterials(WildernessAssets? assets)
    {
        if (assets == null) return;
        _assets = assets;

        if (_waterMat != null)
        {
            assets.RegisterDynamicWaterTarget(_waterMat.Shader, SetShaderParamOnAllBlocks);
            ApplyWaterNormalMaps(_waterMat);
            foreach (BlockVisual blk in _blocks.Values)
                ApplyWaterNormalMaps(blk.Material);
        }

        _boulderMat = assets.WetRiverRockMaterial
            ?? throw new InvalidOperationException("WildernessAssets.WetRiverRockMaterial must be initialized before DynamicWaterRenderer3D.InitializeMaterials.");
        _logMat = BuildBarkMaterial(assets);
        _terrainMat = assets.TerrainMaterial;
        if (_terrainMat != null && _surfaceTexture != null)
        {
            _terrainMat.SetShaderParameter("u_dyn_surface_tex", _surfaceTexture);
            _terrainMat.SetShaderParameter("u_dyn_surface_span_m", SurfaceBlocksSide * BlockSpanMeters);
        }
    }

    public void SetFlowTime(double elapsedWorldSeconds)
    {
        // Retain the fractional part of each half-second interval even in long sessions.
        // Outer lake heave frequencies in hydrology_water.gdshader are 11 and 13 times LakeWaveBaseFreqRadPerSec.
        double intervals = elapsedWorldSeconds * 2.0;
        double index = Math.Floor(intervals);
        var phase = new Vector4(
            (float)(index % FlowPhasePrimeA),
            (float)(index % FlowPhasePrimeB),
            (float)(intervals - index),
            (float)(elapsedWorldSeconds % (Math.Tau / LakeWaveBaseFreqRadPerSec)));
        if (_waterMat != null)
            SetAllWaterParam("u_water_motion", phase);
        _assets?.HydrologyWaterMaterial?.SetShaderParameter("u_water_motion", phase);
    }

    public void SetAtmosphere(
        Vector3 sunDir,
        Vector3 sunColor,
        Vector3 skyZenith,
        Vector3 skyHorizon,
        Vector3 fogColor,
        float fogDensity)
    {
        if (_waterMat == null) return;
        ApplyWaterAtmosphere(_waterMat, sunDir, sunColor, skyZenith, skyHorizon, fogColor, fogDensity);
        foreach (BlockVisual blk in _blocks.Values)
            ApplyWaterAtmosphere(blk.Material, sunDir, sunColor, skyZenith, skyHorizon, fogColor, fogDensity);
    }

    private void ApplyWaterNormalMaps(ShaderMaterial mat)
    {
        if (_assets == null) return;
        mat.SetShaderParameter("u_water_normal_a", _assets.WaterNormalMapA);
        mat.SetShaderParameter("u_water_normal_b", _assets.WaterNormalMapB);
        mat.SetShaderParameter("u_water_foam_tex", _assets.WaterFoamTexture);
    }

    private static void ApplyWaterAtmosphere(
        ShaderMaterial mat,
        Vector3 sunDir,
        Vector3 sunColor,
        Vector3 skyZenith,
        Vector3 skyHorizon,
        Vector3 fogColor,
        float fogDensity)
    {
        mat.SetShaderParameter("u_sun_dir", sunDir);
        mat.SetShaderParameter("u_sun_color", sunColor);
        mat.SetShaderParameter("u_sky_zenith", skyZenith);
        mat.SetShaderParameter("u_sky_horizon", skyHorizon);
        mat.SetShaderParameter("u_fog_color", fogColor);
        mat.SetShaderParameter("u_fog_density", fogDensity);
    }

    internal int SetShaderParamOnAllBlocks(string param, Variant value)
    {
        if (_waterMat == null || !IsInstanceValid(_waterMat))
            return 0;
        _waterMat.SetShaderParameter(param, value);
        int count = 1;
        foreach (BlockVisual blk in _blocks.Values)
        {
            if (blk.Material != null && IsInstanceValid(blk.Material))
            {
                blk.Material.SetShaderParameter(param, value);
                count++;
            }
        }
        return count;
    }

    private void SetAllWaterParam(StringName param, Variant value)
    {
        if (_waterMat == null) return;
        _waterMat.SetShaderParameter(param, value);
        foreach (BlockVisual blk in _blocks.Values)
            blk.Material.SetShaderParameter(param, value);
    }

    public void SetWaterFxLodDistanceMeters(float maxDistanceMeters)
    {
        _waterFxLodDistanceMeters = maxDistanceMeters;
        if (_waterMat == null)
            return;

        float globalStrength = maxDistanceMeters <= 0f ? 0.0f : 1.0f;
        ApplyBlockFxQuality(_waterMat, globalStrength);

        bool hasFocus = !double.IsNaN(_lastFocusXMeters) && !double.IsNaN(_lastFocusZMeters);
        foreach (BlockVisual blk in _blocks.Values)
        {
            float strength = ComputeBlockFxStrength(blk, hasFocus ? _lastFocusXMeters : blk.OriginXMeters, hasFocus ? _lastFocusZMeters : blk.OriginZMeters);
            blk.FxStrength = strength;
            ApplyBlockFxQuality(blk.Material, strength);
        }
    }

    private float ComputeBlockFxStrength(BlockVisual blk, double focusXMeters, double focusZMeters)
    {
        if (_waterFxLodDistanceMeters <= 0f)
            return 0.0f;
        if (float.IsPositiveInfinity(_waterFxLodDistanceMeters))
            return 1.0f;
        float dist = MathF.Sqrt((float)BlockCenterDistSq(blk, focusXMeters, focusZMeters));
        float fadeStart = MathF.Max(0.0f, _waterFxLodDistanceMeters * 0.72f);
        float fadeEnd = _waterFxLodDistanceMeters + BlockSpanMeters * 0.5f;
        return 1.0f - GodotMath.SmoothStep01(fadeStart, fadeEnd, dist);
    }

    private static void ApplyBlockFxQuality(ShaderMaterial mat, float strength)
    {
        if (mat == null) return;
        float t = Math.Clamp(strength, 0.0f, 1.0f);
        mat.SetShaderParameter("u_normal_scale", Mathf.Lerp(0.08f, 0.24f, t));
        mat.SetShaderParameter("u_refraction_blend", t);
        mat.SetShaderParameter("u_screen_reflection_strength", t);
    }

    /// <summary>
    /// Main-thread floating-origin rebase of all block meshes, obstacles, and shader origin uniforms.
    /// </summary>
    public void RebaseOrigin(double originXMeters, double originZMeters)
    {
        if (_waterMat == null) return;
        bool originChanged = double.IsNaN(_lastOriginXMeters)
            || Math.Abs(originXMeters - _lastOriginXMeters) > 1e-4
            || Math.Abs(originZMeters - _lastOriginZMeters) > 1e-4;
        if (!originChanged)
            return;

        _lastOriginXMeters = originXMeters;
        _lastOriginZMeters = originZMeters;

        // Wrap origin modulo WorldRippleWrapMeters (200 m) matching water_optics.gdshaderinc periodic ripples.
        float modOx = (float)(originXMeters - Math.Floor(originXMeters / WorldRippleWrapMeters) * WorldRippleWrapMeters);
        float modOz = (float)(originZMeters - Math.Floor(originZMeters / WorldRippleWrapMeters) * WorldRippleWrapMeters);
        var originMod = new Vector2(modOx, modOz);
        SetAllWaterParam("u_world_origin_mod_xz", originMod);
        _assets?.HydrologyWaterMaterial?.SetShaderParameter("u_world_origin_mod_xz", originMod);

        foreach (BlockVisual blk in _blocks.Values)
        {
            blk.MeshInst.Position = new Vector3(
                (float)(blk.OriginXMeters - originXMeters),
                0f,
                (float)(blk.OriginZMeters - originZMeters));
        }
        RepositionObstacleRoot(originXMeters, originZMeters);

        if (_maskBaseBx != int.MinValue && _maskTexture != null)
        {
            float maskOriginLocalX = (float)(_maskBaseBx * BlockSpanMeters - originXMeters);
            float maskOriginLocalZ = (float)(_maskBaseBz * BlockSpanMeters - originZMeters);
            SetHydrologyMaskUniforms(
                _assets?.HydrologyWaterMaterial,
                new Vector2(maskOriginLocalX, maskOriginLocalZ),
                MaskGridSize * BlockSpanMeters);
        }
        if (_surfaceBaseBx != int.MinValue && _terrainMat != null && _surfaceTexture != null)
            PushDynamicSurfaceUniforms(originXMeters, originZMeters);
    }

    public void Sync(
        DynamicWaterField dynamicWater,
        double originXMeters,
        double originZMeters,
        double focusXMeters,
        double focusZMeters,
        TerrainField? terrain = null)
    {
        if (dynamicWater == null || _waterMat == null || _waterGridMesh == null) return;

        long meshRebuildTotalTicks = 0;

        RebaseOrigin(originXMeters, originZMeters);
        _lastFocusXMeters = focusXMeters;
        _lastFocusZMeters = focusZMeters;

        dynamicWater.CopyActiveBlockSnapshots(_snapshots);
        _seenBlocks.Clear();
        _dirtyNeighborBlocks.Clear();
        _queuedThisFrame.Clear();
        _rebuildQueue.Clear();

        int wetCount = 0;
        int rebuiltCount = 0;
        bool blockSetChanged = false;
        bool hasBedEdits = dynamicWater.HasBedEdits;

        for (int i = 0; i < _snapshots.Count; i++)
        {
            DynamicWaterBlockSnapshot snap = _snapshots[i];
            var key = (snap.Bx, snap.Bz);
            _seenBlocks.Add(key);
            // The outer watershed remains visible unless a published control field is available for the near block.
            bool hasSurface = snap.HasWater && dynamicWater.TryGetBlockVisualCells(snap.Bx, snap.Bz, out _);
            if (hasSurface)
                wetCount++;

            if (!_blocks.TryGetValue(key, out BlockVisual? entry))
            {
                entry = CreateBlockVisual(snap, originXMeters, originZMeters, focusXMeters, focusZMeters, hasSurface);
                _blocks[key] = entry;
                blockSetChanged = true;
            }

            float wantFx = ComputeBlockFxStrength(entry, focusXMeters, focusZMeters);
            if (MathF.Abs(entry.FxStrength - wantFx) > 0.02f
                || (wantFx <= 0.001f && entry.FxStrength > 0.0f)
                || (wantFx >= 0.999f && entry.FxStrength < 1.0f))
            {
                entry.FxStrength = wantFx;
                ApplyBlockFxQuality(entry.Material, wantFx);
            }

            if (entry.HasWater != hasSurface)
            {
                entry.HasWater = hasSurface;
                entry.MeshInst.Visible = hasSurface;
                if (hasSurface)
                    entry.BuiltVersion = -1;
                blockSetChanged = true;
            }
            entry.LatestVersion = snap.Version;
            entry.LatestBlockBedRevision = snap.BlockBedRevision;

            bool versionDirty = entry.BuiltVersion != snap.Version;
            bool bedDirty = entry.BuiltBlockBedRevision != snap.BlockBedRevision;
            if (versionDirty || bedDirty)
            {
                if (bedDirty && hasBedEdits)
                    MarkSeamReadersDirty(snap.Bx, snap.Bz);

                if (!hasSurface)
                {
                    entry.BuiltVersion = snap.Version;
                    entry.BuiltBlockBedRevision = snap.BlockBedRevision;
                    continue;
                }

                _rebuildQueue.Add(new BlockPackWorkItem { Entry = entry, TargetVersion = snap.Version });
                _queuedThisFrame.Add(key);
            }
        }

        // Remove evicted blocks.
        _removeQueue.Clear();
        foreach (var kv in _blocks)
        {
            if (!_seenBlocks.Contains(kv.Key))
                _removeQueue.Add(kv.Key);
        }
        for (int i = 0; i < _removeQueue.Count; i++)
        {
            var key = _removeQueue[i];
            if (_blocks.TryGetValue(key, out BlockVisual? removed))
            {
                _blocks.Remove(key);
                DisposeBlockVisual(removed, queueFreeNode: true);
                blockSetChanged = true;
            }
        }

        // Only bed edits cross a 16 m block boundary during packing via SampleBedDeltaMeters.
        foreach (var nbKey in _dirtyNeighborBlocks)
        {
            if (_queuedThisFrame.Contains(nbKey))
                continue;
            if (!_blocks.TryGetValue(nbKey, out BlockVisual? nbEntry) || !nbEntry.HasWater)
                continue;

            _rebuildQueue.Add(new BlockPackWorkItem { Entry = nbEntry, TargetVersion = nbEntry.LatestVersion });
        }

        if (_rebuildQueue.Count > 0)
        {
            long tMesh0 = Stopwatch.GetTimestamp();
            int count = _rebuildQueue.Count;
            if (count == 1)
            {
                BlockPackWorkItem item = _rebuildQueue[0];
                item.PackedOk = PackBlockVisual(item.Entry, dynamicWater);
                _rebuildQueue[0] = item;
            }
            else
            {
                Parallel.For(0, count, i =>
                {
                    BlockPackWorkItem item = _rebuildQueue[i];
                    item.PackedOk = PackBlockVisual(item.Entry, dynamicWater);
                    _rebuildQueue[i] = item;
                });
            }

            for (int i = 0; i < count; i++)
            {
                BlockPackWorkItem item = _rebuildQueue[i];
                if (!item.PackedOk) continue;

                BlockVisual entry = item.Entry;
                entry.StageVelXImage.SetData(CellTextureSide, CellTextureSide, false, Image.Format.Rgbaf, entry.StageVelXBytes);
                entry.DepthVelZImage.SetData(CellTextureSide, CellTextureSide, false, Image.Format.Rgbaf, entry.DepthVelZBytes);
                entry.DepthVelZTexture.Update(entry.DepthVelZImage);
                entry.StageVelXTexture.Update(entry.StageVelXImage);
                entry.BedAndIceImage.SetData(TextureSide, TextureSide, false, Image.Format.Rgbah, entry.BedAndIceBytes);
                entry.BedAndIceTexture.Update(entry.BedAndIceImage);
                entry.BuiltVersion = item.TargetVersion;
                entry.BuiltBlockBedRevision = entry.LatestBlockBedRevision;
                rebuiltCount++;
            }
            meshRebuildTotalTicks += Stopwatch.GetTimestamp() - tMesh0;
        }

        WetBlockCount = wetCount;
        RebuiltBlocksLastFrame = rebuiltCount;

        // The terrain streamer owns geological deposits; this renderer owns player-placed obstacles.
        long tObs0 = Stopwatch.GetTimestamp();
        if (_syncedObstacleRevision != dynamicWater.ObstacleRevision)
        {
            RebuildPlayerObstacleMeshes(dynamicWater, originXMeters, originZMeters);
            _syncedObstacleRevision = dynamicWater.ObstacleRevision;
        }
        long obstaclesTicks = Stopwatch.GetTimestamp() - tObs0;

        // Update 32x32 watershed clip mask centered on focus block.
        long tMask0 = Stopwatch.GetTimestamp();
        UpdateDynamicCoverageMask(focusXMeters, focusZMeters, originXMeters, originZMeters, blockSetChanged);
        long maskTicks = Stopwatch.GetTimestamp() - tMask0;

        // Update 128x128 RGB8 live snow/seepage/deposit surface-state texture (throttled <= 4 Hz).
        long tSurf0 = Stopwatch.GetTimestamp();
        if (blockSetChanged)
        {
            if (_nextSurfaceRow == 0)
                _surfaceBlocksDirty = true;
            else
                _surfaceRefreshPending = true;
        }
        UpdateDynamicSurfaceStateTexture(dynamicWater, focusXMeters, focusZMeters, originXMeters, originZMeters);
        long surfaceTicks = Stopwatch.GetTimestamp() - tSurf0;

        LastMeshRebuildMs = GodotMath.StopwatchTicksToMilliseconds(meshRebuildTotalTicks);
        LastObstaclesMs = GodotMath.StopwatchTicksToMilliseconds(obstaclesTicks);
        LastMaskTexMs = GodotMath.StopwatchTicksToMilliseconds(maskTicks);
        LastSurfaceTexMs = GodotMath.StopwatchTicksToMilliseconds(surfaceTicks);

        if (_debugOverlayVisible)
            RebuildDebugOverlay(originXMeters, originZMeters, terrain);
    }

    private static double BlockCenterDistSq(BlockVisual entry, double focusXMeters, double focusZMeters)
    {
        double cx = entry.OriginXMeters + BlockSpanMeters * 0.5;
        double cz = entry.OriginZMeters + BlockSpanMeters * 0.5;
        double dx = cx - focusXMeters;
        double dz = cz - focusZMeters;
        return dx * dx + dz * dz;
    }

    public override void _ExitTree()
    {
        if (_terrainMat != null && IsInstanceValid(_terrainMat))
            _terrainMat.SetShaderParameter("u_dyn_surface_tex", default(Variant));
        if (_assets?.HydrologyWaterMaterial != null && IsInstanceValid(_assets.HydrologyWaterMaterial))
            _assets.HydrologyWaterMaterial.SetShaderParameter("u_dyn_mask_tex", default(Variant));
        _assets?.ClearDynamicWaterTargetIfMatch(SetShaderParamOnAllBlocks);

        foreach (BlockVisual blk in _blocks.Values)
            DisposeBlockVisual(blk, queueFreeNode: false);
        _blocks.Clear();

        ClearObstacleNodes(queueFreeNodes: false);

        if (IsInstanceValid(_debugMeshInst))
        {
            Mesh? m = _debugMeshInst.Mesh;
            _debugMeshInst.Mesh = null;
            _debugMeshInst.MaterialOverride = null;
            if (m != null && IsInstanceValid(m)) m.Dispose();
        }

        if (_waterGridMesh != null && IsInstanceValid(_waterGridMesh)) _waterGridMesh.Dispose();
        _waterGridMesh = null;
        if (_maskTexture != null && IsInstanceValid(_maskTexture)) _maskTexture.Dispose();
        _maskTexture = null;
        if (_maskImage != null && IsInstanceValid(_maskImage)) _maskImage.Dispose();
        _maskImage = null;
        if (_surfaceTexture != null && IsInstanceValid(_surfaceTexture)) _surfaceTexture.Dispose();
        _surfaceTexture = null;
        if (_surfaceImage != null && IsInstanceValid(_surfaceImage)) _surfaceImage.Dispose();
        _surfaceImage = null;
        if (_waterMat != null && IsInstanceValid(_waterMat)) _waterMat.Dispose();
        _waterMat = null;
        if (_debugMat != null && IsInstanceValid(_debugMat)) _debugMat.Dispose();
        _debugMat = null;
        if (_logMat != null && IsInstanceValid(_logMat)) _logMat.Dispose();
        _logMat = null;

        _boulderMat = null;
        _terrainMat = null;
        _surfaceRefreshPending = false;
    }
}
