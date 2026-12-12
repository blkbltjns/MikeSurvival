using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// Renders active sparse 16 m × 16 m <see cref="DynamicWaterField"/> blocks as Forward+ refractive
/// heightfield meshes, syncs player-placed logs and boulders to <see cref="DynamicWaterField.ObstacleRevision"/>,
/// updates the <c>32×32</c> <c>u_dyn_mask_tex</c> handoff mask on static hydrology shaders, and provides
/// an optional <c>F8</c> debug overlay showing active (green) vs. sleeping (blue) blocks.
/// </summary>
public sealed partial class DynamicWaterRenderer3D : Node3D
{
    private const int BlockCells = DynamicWaterField.BlockCells; // 64
    private const int GridVertsSide = BlockCells + 1;            // 65 (watertight 0..16 m)
    private const int VertCount = GridVertsSide * GridVertsSide; // 4225
    private const int MaskGridSize = 32;                         // 32×32 blocks = 512×512 m

    private const int TerrainGridSide = 18; // 0..17 m posts covering 0.125..16.125 m cell-center offsets
    private const int SurfBlocksSide = 8;                        // 8×8 blocks = 128×128 m rolling window
    private const int SurfTexelsPerBlock = 16;                   // 1.0 m texels (4×4 cell average)
    private const int SurfTexSize = SurfBlocksSide * SurfTexelsPerBlock; // 128×128
    private const float SurfaceUploadIntervalSec = 0.25f;        // <= 4 Hz throttled upload
    private const int BlockTexAByteCount = VertCount * 4 * sizeof(float);  // 67,600 bytes per 65×65 RGBA32F texture
    private const int BlockTexBByteCount = VertCount * 4 * sizeof(ushort); // 33,800 bytes per 65×65 RGBA16F texture

    private sealed class BlockVisual
    {
        public int Bx;
        public int Bz;
        public double OriginXMeters;
        public double OriginZMeters;
        public int BuiltVersion = -1;
        public int BuiltTexBVersion = -1;
        public int LatestVersion;
        public int TerrainBedRevision = -1;
        public int LatestBlockBedRevision = -1;
        public int TerrainSolvedBasinCount = -1;
        public float[] TerrainGridHeights = new float[TerrainGridSide * TerrainGridSide];
        public bool IsAwake;
        public bool HasWater;
        public bool HasTexBInitialized;
        public bool HadIce;
        public bool NeedsNeighborRefresh;
        public float FxStrength = 1.0f;
        public int WetCellCount;
        public float DebugApproxY;
        public MeshInstance3D MeshInst = null!;
        public ShaderMaterial Material = null!;
        public Image ImgA = null!;
        public ImageTexture TexA = null!;
        public Image ImgB = null!;
        public ImageTexture TexB = null!;
        public byte[] BytesA = new byte[BlockTexAByteCount];
        public byte[] BytesB = new byte[BlockTexBByteCount];
        public float[] BufGridSurfY = new float[VertCount];
        public float[] BufGridDepth = new float[VertCount];
        public float[] BufGridVelX = new float[VertCount];
        public float[] BufGridVelZ = new float[VertCount];
        public float[] BufGridFroude = new float[VertCount];
        public float[] BufGridTurb = new float[VertCount];
        public float[] BufGridIce = new float[VertCount];
    }

    private struct BlockPackWorkItem
    {
        public BlockVisual Entry;
        public int TargetVersion;
        public bool UpdateTexB;
        public bool PackedOk;
    }

    private readonly Dictionary<(int Bx, int Bz), BlockVisual> _blocks = new();
    private readonly List<DynamicWaterBlockSnapshot> _snapshots = new(64);
    private readonly HashSet<(int Bx, int Bz)> _seenBlocks = new();
    private readonly List<(int Bx, int Bz)> _removeQueue = new();
    private readonly HashSet<(int Bx, int Bz)> _previousMaskBlocks = new();
    private readonly HashSet<(int Bx, int Bz)> _dirtyNeighborBlocks = new();
    private readonly HashSet<(int Bx, int Bz)> _queuedThisFrame = new();
    private readonly List<BlockPackWorkItem> _rebuildQueue = new(64);
    private readonly List<(Node3D Node, double WorldX, double WorldY, double WorldZ)> _obstacleNodes = new();
    private int _frameIndex;
    private ArrayMesh _staticWaterMesh = null!;

    private readonly byte[] _maskBytes = new byte[MaskGridSize * MaskGridSize];
    private Image _maskImage = null!;
    private ImageTexture _maskTexture = null!;
    private int _maskBaseBx = int.MinValue;
    private int _maskBaseBz = int.MinValue;
    private bool _maskDirty = true;

    private readonly float[] _bufSnow = new float[BlockCells * BlockCells];
    private readonly float[] _bufSoil = new float[BlockCells * BlockCells];
    private readonly float[] _bufArmor = new float[BlockCells * BlockCells];
    private readonly float[] _bufSubWet = new float[BlockCells * BlockCells];
    private readonly float[] _bufDeposit = new float[BlockCells * BlockCells];
    private readonly byte[] _surfBytes = new byte[SurfTexSize * SurfTexSize * 4];
    private readonly float[] _surfFloat = new float[SurfTexSize * SurfTexSize * 4];
    private readonly float[] _surfBlur = new float[SurfTexSize * SurfTexSize * 4];
    private Image _surfImage = null!;
    private ImageTexture _surfTexture = null!;
    private int _surfBaseBx = int.MinValue;
    private int _surfBaseBz = int.MinValue;
    private int _syncedSurfaceRevision = -1;
    private double _lastSurfaceFocusXMeters = double.NaN;
    private double _lastSurfaceFocusZMeters = double.NaN;
    private float _surfaceTexCooldownSec;
    private ulong _lastSurfaceCheckTicksUsec;
    private ShaderMaterial _terrainMat = null!;

    private ShaderMaterial _waterMat = null!;
    private Material _logMat = null!;
    private Material _boulderMat = null!;
    private StandardMaterial3D _debugMat = null!;

    private Node3D _blocksRoot = null!;
    private Node3D _obstaclesRoot = null!;
    private MeshInstance3D _debugMeshInst = null!;

    private int _syncedObstacleRevision = -1;
    private int _syncedGeologyCount = -1;
    private double _lastOriginXMeters = double.NaN;
    private double _lastOriginZMeters = double.NaN;
    private double _lastFocusXMeters = double.NaN;
    private double _lastFocusZMeters = double.NaN;
    private float _waterFxLodDistanceMeters = 162.0f;
    private bool _debugOverlayVisible;

    public ShaderMaterial WaterMaterial => _waterMat;
    public float WaterFxLodDistanceMeters => _waterFxLodDistanceMeters;
    public int ActiveBlockCount => _blocks.Count;
    public int AwakeBlockCount { get; private set; }
    public int RebuiltBlocksLastFrame { get; private set; }
    public double LastTerrainGridMs { get; private set; }
    public double LastMeshRebuildMs { get; private set; }
    public double LastSurfaceTexMs { get; private set; }
    public double LastMaskTexMs { get; private set; }
    public double LastObstaclesMs { get; private set; }

    private long _frameTerrainGridTicks;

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
        BuildStaticWaterMesh();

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

        _surfImage = Image.CreateEmpty(SurfTexSize, SurfTexSize, false, Image.Format.Rgba8);
        _surfTexture = ImageTexture.CreateFromImage(_surfImage);

        Shader waterShader = GD.Load<Shader>("res://Shaders/dynamic_water.gdshader");
        _waterMat = new ShaderMaterial { Shader = waterShader };
        _waterMat.SetShaderParameter("u_water_normal_a", WildernessAssets.WaterNormalMapA);
        _waterMat.SetShaderParameter("u_water_normal_b", WildernessAssets.WaterNormalMapB);
        _waterMat.SetShaderParameter("u_foam_caustics", WildernessAssets.WaterFoamCausticsMap);
        _waterMat.SetShaderParameter("u_normal_scale", 0.24f);
        _waterMat.SetShaderParameter("u_refract_strength", 0.036f);
        _waterMat.SetShaderParameter("u_caustic_strength", 0.88f);
        _waterMat.SetShaderParameter("u_ssr_strength", 0.64f);
    }

    public void InitializeMaterials(WildernessAssets assets)
    {
        if (assets == null) return;

        if (_waterMat != null)
        {
            ApplyWaterNormalMaps(_waterMat);
            foreach (BlockVisual blk in _blocks.Values)
                ApplyWaterNormalMaps(blk.Material);
        }

        _boulderMat = WildernessAssets.WetRiverRockMaterial
            ?? throw new InvalidOperationException("WildernessAssets.WetRiverRockMaterial must be initialized before DynamicWaterRenderer3D.InitializeMaterials.");
        _logMat = BuildBarkMaterial(assets);
        _terrainMat = assets.TerrainMaterial;
        if (_terrainMat != null && _surfTexture != null)
        {
            _terrainMat.SetShaderParameter("u_dyn_surface_tex", _surfTexture);
            _terrainMat.SetShaderParameter("u_dyn_surface_span_m", SurfBlocksSide * DynamicWaterField.BlockSpanMeters);
        }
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

    private static void ApplyWaterNormalMaps(ShaderMaterial mat)
    {
        mat.SetShaderParameter("u_water_normal_a", WildernessAssets.WaterNormalMapA);
        mat.SetShaderParameter("u_water_normal_b", WildernessAssets.WaterNormalMapB);
        mat.SetShaderParameter("u_foam_caustics", WildernessAssets.WaterFoamCausticsMap);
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

    private void SetAllWaterParam(StringName param, Variant value)
    {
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
        float fadeEnd = _waterFxLodDistanceMeters + DynamicWaterField.BlockSpanMeters * 0.5f;
        return 1.0f - GodotMath.SmoothStep01(fadeStart, fadeEnd, dist);
    }

    private static void ApplyBlockFxQuality(ShaderMaterial mat, float strength)
    {
        if (mat == null) return;
        float t = Math.Clamp(strength, 0.0f, 1.0f);
        mat.SetShaderParameter("u_normal_scale", Mathf.Lerp(0.08f, 0.24f, t));
        mat.SetShaderParameter("u_refract_strength", 0.036f * t);
        mat.SetShaderParameter("u_caustic_strength", 0.88f * t);
        mat.SetShaderParameter("u_ssr_strength", 0.64f * t);
    }

    /// <summary>
    /// Lock-free floating-origin rebase of all block meshes, obstacles, and shader origin uniforms.
    /// Called unconditionally when the world floating origin shifts, even if the DynamicWater step lock is busy.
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

        float modOx = (float)(originXMeters - Math.Floor(originXMeters / 200.0) * 200.0);
        float modOz = (float)(originZMeters - Math.Floor(originZMeters / 200.0) * 200.0);
        var originMod = new Vector2(modOx, modOz);
        SetAllWaterParam("u_world_origin_mod_xz", originMod);
        if (WildernessAssets.HydrologyWaterMaterial != null)
            WildernessAssets.HydrologyWaterMaterial.SetShaderParameter("u_world_origin_mod_xz", originMod);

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
            float maskOriginLocalX = (float)(_maskBaseBx * DynamicWaterField.BlockSpanMeters - originXMeters);
            float maskOriginLocalZ = (float)(_maskBaseBz * DynamicWaterField.BlockSpanMeters - originZMeters);
            SetHydrologyMaskUniforms(
                WildernessAssets.HydrologyWaterMaterial,
                new Vector2(maskOriginLocalX, maskOriginLocalZ),
                MaskGridSize * DynamicWaterField.BlockSpanMeters);
        }
        if (_surfBaseBx != int.MinValue && _terrainMat != null && _surfTexture != null)
            PushDynamicSurfaceUniforms(originXMeters, originZMeters);
    }

    public void Sync(
        DynamicWaterField dynamicWater,
        double originXMeters,
        double originZMeters,
        double focusXMeters,
        double focusZMeters,
        TerrainField terrain = null!)
    {
        if (dynamicWater == null || _waterMat == null) return;

        _frameTerrainGridTicks = 0;
        long meshRebuildTotalTicks = 0;

        bool originChanged = double.IsNaN(_lastOriginXMeters)
            || Math.Abs(originXMeters - _lastOriginXMeters) > 1e-4
            || Math.Abs(originZMeters - _lastOriginZMeters) > 1e-4;
        _lastOriginXMeters = originXMeters;
        _lastOriginZMeters = originZMeters;
        _lastFocusXMeters = focusXMeters;
        _lastFocusZMeters = focusZMeters;

        // Keep world ripples continuous across floating-origin rebases without float precision loss.
        float modOx = (float)(originXMeters - Math.Floor(originXMeters / 200.0) * 200.0);
        float modOz = (float)(originZMeters - Math.Floor(originZMeters / 200.0) * 200.0);
        var originMod = new Vector2(modOx, modOz);
        if (originChanged)
            SetAllWaterParam("u_world_origin_mod_xz", originMod);
        else
            _waterMat.SetShaderParameter("u_world_origin_mod_xz", originMod);
        if (WildernessAssets.HydrologyWaterMaterial != null)
            WildernessAssets.HydrologyWaterMaterial.SetShaderParameter("u_world_origin_mod_xz", originMod);

        dynamicWater.CopyActiveBlockSnapshots(_snapshots);
        _seenBlocks.Clear();
        _dirtyNeighborBlocks.Clear();
        _queuedThisFrame.Clear();
        _rebuildQueue.Clear();

        int awakeCount = 0;
        int rebuiltCount = 0;
        bool blockSetChanged = false;

        for (int i = 0; i < _snapshots.Count; i++)
        {
            DynamicWaterBlockSnapshot snap = _snapshots[i];
            var key = (snap.Bx, snap.Bz);
            _seenBlocks.Add(key);
            if (snap.IsAwake)
                awakeCount++;

            if (!_blocks.TryGetValue(key, out BlockVisual entry))
            {
                var imgA = Image.CreateEmpty(GridVertsSide, GridVertsSide, false, Image.Format.Rgbaf);
                var texA = ImageTexture.CreateFromImage(imgA);
                var imgB = Image.CreateEmpty(GridVertsSide, GridVertsSide, false, Image.Format.Rgbah);
                var texB = ImageTexture.CreateFromImage(imgB);
                var blockMat = (ShaderMaterial)_waterMat.Duplicate();
                blockMat.SetShaderParameter("u_block_tex_a", texA);
                blockMat.SetShaderParameter("u_block_tex_b", texB);

                double snapOriginX = snap.OriginXMeters.Meters().ToDisplayDouble();
                double snapOriginZ = snap.OriginZMeters.Meters().ToDisplayDouble();
                var meshInst = new MeshInstance3D
                {
                    Name = $"DynWater_{snap.Bx}_{snap.Bz}",
                    Mesh = _staticWaterMesh,
                    MaterialOverride = blockMat,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    CustomAabb = new Aabb(new Vector3(-1f, -500f, -1f), new Vector3(18f, 3500f, 18f)),
                    Position = new Vector3(
                        (float)(snapOriginX - originXMeters),
                        0f,
                        (float)(snapOriginZ - originZMeters)),
                    Visible = snap.HasWater,
                };
                _blocksRoot.AddChild(meshInst);

                entry = new BlockVisual
                {
                    Bx = snap.Bx,
                    Bz = snap.Bz,
                    OriginXMeters = snapOriginX,
                    OriginZMeters = snapOriginZ,
                    MeshInst = meshInst,
                    Material = blockMat,
                    ImgA = imgA,
                    TexA = texA,
                    ImgB = imgB,
                    TexB = texB,
                };
                _blocks[key] = entry;
                float initFx = ComputeBlockFxStrength(entry, focusXMeters, focusZMeters);
                entry.FxStrength = initFx;
                ApplyBlockFxQuality(entry.Material, initFx);
                blockSetChanged = true;
                MarkSeamReadersDirty(snap.Bx, snap.Bz);
            }
            else if (originChanged)
            {
                entry.MeshInst.Position = new Vector3(
                    (float)(entry.OriginXMeters - originXMeters),
                    0f,
                    (float)(entry.OriginZMeters - originZMeters));
            }

            float wantFx = ComputeBlockFxStrength(entry, focusXMeters, focusZMeters);
            if (MathF.Abs(entry.FxStrength - wantFx) > 0.02f
                || (wantFx <= 0.001f && entry.FxStrength > 0.0f)
                || (wantFx >= 0.999f && entry.FxStrength < 1.0f))
            {
                entry.FxStrength = wantFx;
                ApplyBlockFxQuality(entry.Material, wantFx);
            }

            if (entry.HasWater != snap.HasWater)
            {
                entry.HasWater = snap.HasWater;
                entry.MeshInst.Visible = snap.HasWater;
                if (snap.HasWater)
                    entry.BuiltTexBVersion = -1;
                blockSetChanged = true;
                MarkSeamReadersDirty(snap.Bx, snap.Bz);
            }
            entry.IsAwake = snap.IsAwake;
            entry.WetCellCount = snap.WetCellCount;
            entry.LatestVersion = snap.Version;
            entry.LatestBlockBedRevision = snap.BlockBedRevision;

            bool versionDirty = entry.BuiltVersion != snap.Version;
            bool texBDirty = entry.BuiltTexBVersion != snap.Version;
            bool bedDirty = terrain != null && entry.TerrainBedRevision != snap.BlockBedRevision;
            if (versionDirty || texBDirty || bedDirty || entry.NeedsNeighborRefresh)
            {
                if (versionDirty || bedDirty)
                    MarkSeamReadersDirty(snap.Bx, snap.Bz);

                if (!snap.HasWater)
                {
                    entry.BuiltVersion = snap.Version;
                    entry.BuiltTexBVersion = snap.Version;
                    if (terrain != null)
                        entry.TerrainBedRevision = snap.BlockBedRevision;
                    entry.NeedsNeighborRefresh = false;
                    continue;
                }

                bool needsImmediate = entry.BuiltVersion < 0 || bedDirty || !entry.HasTexBInitialized;
                bool onlyTexBDirty = !versionDirty && !bedDirty && !entry.NeedsNeighborRefresh && texBDirty;
                TryQueueBlockRebuild(
                    key, entry, snap.Version, focusXMeters, focusZMeters,
                    needsImmediate, onlyTexBDirty, markNeighborRefreshOnSkip: false);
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
            if (_blocks.TryGetValue(key, out BlockVisual removed))
            {
                removed.MeshInst.QueueFree();
                _blocks.Remove(key);
                blockSetChanged = true;
                MarkSeamReadersDirty(key.Bx, key.Bz);
            }
        }

        // Refresh blocks whose East/South/SouthEast neighbor changed so shared 16 m border texels stay continuous.
        foreach (var nbKey in _dirtyNeighborBlocks)
        {
            if (_queuedThisFrame.Contains(nbKey))
                continue;
            if (!_blocks.TryGetValue(nbKey, out BlockVisual nbEntry) || !nbEntry.HasWater)
                continue;

            bool needsImmediate = nbEntry.BuiltVersion < 0 || !nbEntry.HasTexBInitialized;
            TryQueueBlockRebuild(
                nbKey, nbEntry, nbEntry.LatestVersion, focusXMeters, focusZMeters,
                needsImmediate, onlyTexBDirty: false, markNeighborRefreshOnSkip: true);
        }

        if (_rebuildQueue.Count > 0)
        {
            bool hasTerrainGrid = terrain != null;
            if (hasTerrainGrid)
            {
                int solvedBasinCount = terrain!.LocalFluvialErosion.StageBCoverage?.CachedSubBasinCount ?? 0;
                for (int i = 0; i < _rebuildQueue.Count; i++)
                {
                    BlockVisual entry = _rebuildQueue[i].Entry;
                    if (entry.TerrainBedRevision != entry.LatestBlockBedRevision
                        || (entry.TerrainSolvedBasinCount != int.MaxValue && entry.TerrainSolvedBasinCount != solvedBasinCount))
                    {
                        RefreshBlockTerrainGrid(entry, terrain!, entry.LatestBlockBedRevision);
                    }
                }
            }

            long tMesh0 = Stopwatch.GetTimestamp();
            int count = _rebuildQueue.Count;
            if (count == 1)
            {
                BlockPackWorkItem item = _rebuildQueue[0];
                bool updateTexB = item.UpdateTexB;
                item.PackedOk = PackBlockVisual(item.Entry, dynamicWater, hasTerrainGrid, ref updateTexB);
                item.UpdateTexB = updateTexB;
                _rebuildQueue[0] = item;
            }
            else
            {
                Parallel.For(0, count, i =>
                {
                    BlockPackWorkItem item = _rebuildQueue[i];
                    bool updateTexB = item.UpdateTexB;
                    item.PackedOk = PackBlockVisual(item.Entry, dynamicWater, hasTerrainGrid, ref updateTexB);
                    item.UpdateTexB = updateTexB;
                    _rebuildQueue[i] = item;
                });
            }

            for (int i = 0; i < count; i++)
            {
                BlockPackWorkItem item = _rebuildQueue[i];
                if (!item.PackedOk) continue;

                BlockVisual entry = item.Entry;
                entry.ImgA.SetData(GridVertsSide, GridVertsSide, false, Image.Format.Rgbaf, entry.BytesA);
                entry.TexA.Update(entry.ImgA);
                if (item.UpdateTexB)
                {
                    entry.ImgB.SetData(GridVertsSide, GridVertsSide, false, Image.Format.Rgbah, entry.BytesB);
                    entry.TexB.Update(entry.ImgB);
                    entry.HasTexBInitialized = true;
                    entry.BuiltTexBVersion = item.TargetVersion;
                    entry.NeedsNeighborRefresh = false;
                }
                entry.BuiltVersion = item.TargetVersion;
                rebuiltCount++;
            }
            meshRebuildTotalTicks += Stopwatch.GetTimestamp() - tMesh0;
        }
        _frameIndex++;

        AwakeBlockCount = awakeCount;
        RebuiltBlocksLastFrame = rebuiltCount;

        // Sync player-placed 3D obstacle meshes (SourceTag == 0) + live exhumed geology boulders or rebase positions.
        // Only count rendered non-static geology boulders so routine 16 m block evictions of static cell lag boulders
        // never tear down and rebuild _obstaclesRoot while walking along a creek.
        long tObs0 = Stopwatch.GetTimestamp();
        IReadOnlyList<DynamicWaterBoulderObstacle> geoBoulders = dynamicWater.GeologyBoulders;
        int renderedGeoCount = 0;
        for (int i = 0; i < geoBoulders.Count; i++)
        {
            if (!geoBoulders[i].IsStaticCellLagBoulder)
                renderedGeoCount++;
        }
        if (_syncedObstacleRevision != dynamicWater.ObstacleRevision || _syncedGeologyCount != renderedGeoCount)
        {
            RebuildPlayerObstacleMeshes(dynamicWater, originXMeters, originZMeters);
            _syncedObstacleRevision = dynamicWater.ObstacleRevision;
            _syncedGeologyCount = renderedGeoCount;
        }
        else if (originChanged)
        {
            RepositionObstacleRoot(originXMeters, originZMeters);
        }
        long obstaclesTicks = Stopwatch.GetTimestamp() - tObs0;

        // Update 32×32 static hydrology clip mask centered on player block.
        long tMask0 = Stopwatch.GetTimestamp();
        UpdateDynamicCoverageMask(focusXMeters, focusZMeters, originXMeters, originZMeters, blockSetChanged);
        long maskTicks = Stopwatch.GetTimestamp() - tMask0;

        // Update 128×128 RGBA8 live snow/seepage/armor/deposit surface-state texture (throttled <= 4 Hz).
        long tSurf0 = Stopwatch.GetTimestamp();
        UpdateDynamicSurfaceStateTexture(dynamicWater, focusXMeters, focusZMeters, originXMeters, originZMeters);
        long surfaceTicks = Stopwatch.GetTimestamp() - tSurf0;

        LastTerrainGridMs = GodotMath.TicksToMs(_frameTerrainGridTicks);
        LastMeshRebuildMs = GodotMath.TicksToMs(Math.Max(0L, meshRebuildTotalTicks - _frameTerrainGridTicks));
        LastObstaclesMs = GodotMath.TicksToMs(obstaclesTicks);
        LastMaskTexMs = GodotMath.TicksToMs(maskTicks);
        LastSurfaceTexMs = GodotMath.TicksToMs(surfaceTicks);

        // Update optional F8 debug wireframe overlay.
        if (_debugOverlayVisible)
            RebuildDebugOverlay(originXMeters, originZMeters);
    }

    private void TryQueueBlockRebuild(
        (int Bx, int Bz) key,
        BlockVisual entry,
        int targetVersion,
        double focusXMeters,
        double focusZMeters,
        bool needsImmediate,
        bool onlyTexBDirty,
        bool markNeighborRefreshOnSkip)
    {
        double distSq = BlockCenterDistSq(entry, focusXMeters, focusZMeters);
        bool isNear = distSq <= 24.0 * 24.0;
        bool isStaggerTurn = ((entry.Bx + entry.Bz + _frameIndex) & 1) == 0;
        bool updateTexB = needsImmediate || distSq <= 16.0 * 16.0 || isStaggerTurn;
        bool canQueue = onlyTexBDirty ? updateTexB : (needsImmediate || isNear || isStaggerTurn);

        if (canQueue)
        {
            _rebuildQueue.Add(new BlockPackWorkItem
            {
                Entry = entry,
                TargetVersion = targetVersion,
                UpdateTexB = updateTexB,
            });
            _queuedThisFrame.Add(key);
            if (markNeighborRefreshOnSkip && !updateTexB)
                entry.NeedsNeighborRefresh = true;
        }
        else if (markNeighborRefreshOnSkip)
        {
            entry.NeedsNeighborRefresh = true;
        }
    }

    private static double BlockCenterDistSq(BlockVisual entry, double focusXMeters, double focusZMeters)
    {
        double cx = entry.OriginXMeters + DynamicWaterField.BlockSpanMeters * 0.5;
        double cz = entry.OriginZMeters + DynamicWaterField.BlockSpanMeters * 0.5;
        double dx = cx - focusXMeters;
        double dz = cz - focusZMeters;
        return dx * dx + dz * dz;
    }

    private void RefreshBlockTerrainGrid(BlockVisual entry, TerrainField terrain, int blockBedRevision)
    {
        long tGrid0 = Stopwatch.GetTimestamp();
        double ox = entry.OriginXMeters;
        double oz = entry.OriginZMeters;
        StageBCoverageManager stageB = terrain.LocalFluvialErosion.StageBCoverage;
        DynamicWaterField dynWater = terrain.DynamicWater;
        bool hasBedEdits = dynWater.HasBedEdits;
        bool allSolved = true;

        for (int gz = 0; gz < TerrainGridSide; gz++)
        {
            Meter zm = Meter.Create(oz + gz);
            int row = gz * TerrainGridSide;
            for (int gx = 0; gx < TerrainGridSide; gx++)
            {
                Meter xm = Meter.Create(ox + gx);
                double hMeters;
                if (stageB != null
                    && stageB.TrySampleSolvedAt(xm, zm, includeGeology: false, flowScaleFrac: Fraction.One, out LocalFluvialSample solved))
                {
                    hMeters = solved.SurfaceElevMeters.Meters().ToDisplayDouble();
                }
                else
                {
                    allSolved = false;
                    hMeters = terrain.SampleMacroElevationMeters(xm, zm).Meters().ToDisplayDouble();
                }

                if (hasBedEdits)
                {
                    hMeters = Math.Clamp(
                        hMeters + dynWater.SampleBedDeltaMeters(xm, zm).Meters().ToDisplayDouble(),
                        1.0,
                        20000.0);
                }
                entry.TerrainGridHeights[row + gx] = (float)hMeters;
            }
        }
        entry.TerrainBedRevision = blockBedRevision;
        entry.TerrainSolvedBasinCount = allSolved
            ? int.MaxValue
            : (stageB?.CachedSubBasinCount ?? 0);
        _frameTerrainGridTicks += Stopwatch.GetTimestamp() - tGrid0;
    }

    private static bool PackBlockVisual(
        BlockVisual entry,
        DynamicWaterField dynamicWater,
        bool hasTerrainGrid,
        ref bool updateTexB)
    {
        if (!dynamicWater.FillBlockVisualGrid65(
                entry.Bx, entry.Bz,
                entry.BufGridSurfY, entry.BufGridDepth, entry.BufGridVelX, entry.BufGridVelZ,
                entry.BufGridFroude, entry.BufGridTurb, entry.BufGridIce))
        {
            return false;
        }

        const float dx = DynamicWaterField.CellSizeMeters; // 0.25 m
        const float halfCell = dx * 0.5f;                  // 0.125 m cell-center offset matching WaterBlock
        float[] surfYArr = entry.BufGridSurfY;
        float[] depthArr = entry.BufGridDepth;
        float[] velXArr = entry.BufGridVelX;
        float[] velZArr = entry.BufGridVelZ;
        float[] froudeArr = entry.BufGridFroude;
        float[] turbArr = entry.BufGridTurb;
        float[] iceArr = entry.BufGridIce;

        bool hasAnyIce = false;
        for (int i = 0; i < VertCount; i++)
        {
            if (iceArr[i] > 1e-4f)
            {
                hasAnyIce = true;
                break;
            }
        }
        if (hasAnyIce || entry.HadIce)
            updateTexB = true;
        entry.HadIce = hasAnyIce;

        Span<float> dstA = MemoryMarshal.Cast<byte, float>(entry.BytesA.AsSpan());
        Span<ushort> dstB = updateTexB ? MemoryMarshal.Cast<byte, ushort>(entry.BytesB.AsSpan()) : default;

        float sumWetY = 0f;
        int wetYCount = 0;

        for (int vz = 0; vz < GridVertsSide; vz++)
        {
            float lz = vz * dx;
            int rowBase = vz * GridVertsSide;
            for (int vx = 0; vx < GridVertsSide; vx++)
            {
                int idx = rowBase + vx;
                float rawSurfY = surfYArr[idx];
                float depth = depthArr[idx];
                float velX = velXArr[idx];
                float velZ = velZArr[idx];

                float lx = vx * dx;
                float terrainTriY = hasTerrainGrid ? SampleBlockTerrainTriangleHeight(entry, lx + halfCell, lz + halfCell) : 0f;

                float renderedY;
                float edgeAlpha;
                float outIce = iceArr[idx];
                if (depth > 0.004f)
                {
                    if (hasTerrainGrid && depth > 0.015f && rawSurfY > terrainTriY - 0.04f)
                    {
                        float fade = GodotMath.SmoothStep01(0.015f, 0.055f, depth);
                        float clearance = (0.006f + MathF.Min(depth, 0.06f) * 0.12f) * fade;
                        renderedY = MathF.Max(rawSurfY, terrainTriY + clearance);
                    }
                    else
                    {
                        renderedY = rawSurfY;
                    }
                    edgeAlpha = GodotMath.SmoothStep01(0.004f, 0.045f, depth);
                    sumWetY += renderedY;
                    wetYCount++;
                }
                else
                {
                    // Tuck dry / near-dry shore vertices cleanly below local terrain and never uphill above
                    // adjacent water surfaces so zero flat water triangle can pierce sloped dry banks.
                    float bankTuckY = (hasTerrainGrid ? terrainTriY : rawSurfY) - 0.08f;
                    float wetRefY = float.PositiveInfinity;
                    if (vx > 0 && depthArr[idx - 1] > 0.004f)
                        wetRefY = MathF.Min(wetRefY, surfYArr[idx - 1]);
                    if (vx + 1 < GridVertsSide && depthArr[idx + 1] > 0.004f)
                        wetRefY = MathF.Min(wetRefY, surfYArr[idx + 1]);
                    if (vz > 0 && depthArr[idx - GridVertsSide] > 0.004f)
                        wetRefY = MathF.Min(wetRefY, surfYArr[idx - GridVertsSide]);
                    if (vz + 1 < GridVertsSide && depthArr[idx + GridVertsSide] > 0.004f)
                        wetRefY = MathF.Min(wetRefY, surfYArr[idx + GridVertsSide]);
                    renderedY = float.IsFinite(wetRefY) ? MathF.Min(bankTuckY, wetRefY) : bankTuckY;
                    depth = 0.0f;
                    outIce = 0.0f;
                    edgeAlpha = 0.0f;
                }

                int p = idx * 4;
                dstA[p + 0] = renderedY;
                dstA[p + 1] = depth;
                dstA[p + 2] = velX;
                dstA[p + 3] = velZ;

                if (updateTexB)
                {
                    dstB[p + 0] = BitConverter.HalfToUInt16Bits((Half)froudeArr[idx]);
                    dstB[p + 1] = BitConverter.HalfToUInt16Bits((Half)turbArr[idx]);
                    dstB[p + 2] = BitConverter.HalfToUInt16Bits((Half)edgeAlpha);
                    dstB[p + 3] = BitConverter.HalfToUInt16Bits((Half)outIce);
                }
            }
        }

        if (wetYCount > 0)
            entry.DebugApproxY = sumWetY / wetYCount;
        return true;
    }

    private void MarkSeamReadersDirty(int bx, int bz)
    {
        // FillVisualGrid65 reads East (bx+1, bz), South (bx, bz+1), and South-East (bx+1, bz+1),
        // so only those three adjacent blocks depend on (bx, bz)'s border cells.
        _dirtyNeighborBlocks.Add((bx - 1, bz));
        _dirtyNeighborBlocks.Add((bx, bz - 1));
        _dirtyNeighborBlocks.Add((bx - 1, bz - 1));
    }

    private static float SampleBlockTerrainTriangleHeight(BlockVisual entry, float lx, float lz)
    {
        int ix = Math.Clamp((int)MathF.Floor(lx), 0, TerrainGridSide - 2);
        int iz = Math.Clamp((int)MathF.Floor(lz), 0, TerrainGridSide - 2);
        float fx = Math.Clamp(lx - ix, 0f, 1f);
        float fz = Math.Clamp(lz - iz, 0f, 1f);
        int i00 = iz * TerrainGridSide + ix;
        int i10 = i00 + 1;
        int i01 = i00 + TerrainGridSide;
        int i11 = i01 + 1;
        float h00 = entry.TerrainGridHeights[i00];
        float h10 = entry.TerrainGridHeights[i10];
        float h01 = entry.TerrainGridHeights[i01];
        float h11 = entry.TerrainGridHeights[i11];
        return TerrainStreamer3D.InterpolateQuadTriangleHeight(h00, h10, h01, h11, fx, fz);
    }

    private void BuildStaticWaterMesh()
    {
        const float dx = DynamicWaterField.CellSizeMeters; // 0.25 m
        const float halfCell = dx * 0.5f;                  // 0.125 m cell-center alignment
        var verts = new Vector3[VertCount];
        var normals = new Vector3[VertCount];
        var uvs = new Vector2[VertCount];
        var indices = new int[BlockCells * BlockCells * 6];

        for (int vz = 0; vz < GridVertsSide; vz++)
        {
            float lz = vz * dx + halfCell;
            float v = vz / (float)BlockCells;
            int rowBase = vz * GridVertsSide;
            for (int vx = 0; vx < GridVertsSide; vx++)
            {
                int idx = rowBase + vx;
                verts[idx] = new Vector3(vx * dx + halfCell, 0f, lz);
                normals[idx] = Vector3.Up;
                uvs[idx] = new Vector2(vx / (float)BlockCells, v);
            }
        }

        int ptr = 0;
        for (int iz = 0; iz < BlockCells; iz++)
        {
            int row0 = iz * GridVertsSide;
            int row1 = (iz + 1) * GridVertsSide;
            for (int ix = 0; ix < BlockCells; ix++)
            {
                int a = row0 + ix;
                int b = row0 + ix + 1;
                int c = row1 + ix;
                int d = row1 + ix + 1;
                indices[ptr++] = a;
                indices[ptr++] = b;
                indices[ptr++] = c;
                indices[ptr++] = b;
                indices[ptr++] = d;
                indices[ptr++] = c;
            }
        }

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        _staticWaterMesh = new ArrayMesh();
        _staticWaterMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _staticWaterMesh.CustomAabb = new Aabb(new Vector3(-1f, -500f, -1f), new Vector3(18f, 3500f, 18f));
    }

    private void UpdateDynamicCoverageMask(
        double focusXMeters,
        double focusZMeters,
        double originXMeters,
        double originZMeters,
        bool blockSetChanged)
    {
        int centerBx = (int)Math.Floor(focusXMeters / DynamicWaterField.BlockSpanMeters);
        int centerBz = (int)Math.Floor(focusZMeters / DynamicWaterField.BlockSpanMeters);
        int baseBx = centerBx - (MaskGridSize / 2);
        int baseBz = centerBz - (MaskGridSize / 2);

        if (baseBx != _maskBaseBx || baseBz != _maskBaseBz)
        {
            _maskBaseBx = baseBx;
            _maskBaseBz = baseBz;
            _maskDirty = true;
        }
        else if (blockSetChanged)
        {
            _maskDirty = true;
        }
        else
        {
            // Check if wet block membership changed even without allocations.
            int wetCount = 0;
            foreach (var kv in _blocks)
            {
                if (!kv.Value.HasWater) continue;
                wetCount++;
                if (!_previousMaskBlocks.Contains(kv.Key))
                {
                    _maskDirty = true;
                    break;
                }
            }
            if (!_maskDirty && wetCount != _previousMaskBlocks.Count)
                _maskDirty = true;
        }

        if (_maskDirty)
        {
            Array.Clear(_maskBytes, 0, _maskBytes.Length);
            _previousMaskBlocks.Clear();
            foreach (var kv in _blocks)
            {
                if (!kv.Value.HasWater) continue;
                _previousMaskBlocks.Add(kv.Key);
                int mx = kv.Key.Bx - _maskBaseBx;
                int mz = kv.Key.Bz - _maskBaseBz;
                if ((uint)mx < MaskGridSize && (uint)mz < MaskGridSize)
                    _maskBytes[mz * MaskGridSize + mx] = 255;
            }
            _maskImage.SetData(MaskGridSize, MaskGridSize, false, Image.Format.R8, _maskBytes);
            _maskTexture.Update(_maskImage);
            _maskDirty = false;
        }

        const double halfCellM = DynamicWaterField.CellSizeMeters * 0.5;
        float maskOriginLocalX = (float)(_maskBaseBx * DynamicWaterField.BlockSpanMeters + halfCellM - originXMeters);
        float maskOriginLocalZ = (float)(_maskBaseBz * DynamicWaterField.BlockSpanMeters + halfCellM - originZMeters);
        var maskOrigin = new Vector2(maskOriginLocalX, maskOriginLocalZ);
        const float maskSpanMeters = MaskGridSize * DynamicWaterField.BlockSpanMeters; // 512 m

        SetHydrologyMaskUniforms(WildernessAssets.HydrologyWaterMaterial, maskOrigin, maskSpanMeters);
    }

    private void SetHydrologyMaskUniforms(ShaderMaterial mat, Vector2 maskOrigin, float maskSpanMeters)
    {
        if (mat == null) return;
        mat.SetShaderParameter("u_dyn_mask_tex", _maskTexture);
        mat.SetShaderParameter("u_dyn_mask_origin_xz", maskOrigin);
        mat.SetShaderParameter("u_dyn_mask_span_m", maskSpanMeters);
    }

    private void RepositionObstacleRoot(double originXMeters, double originZMeters)
    {
        _obstaclesRoot.Position = Vector3.Zero;
        for (int i = 0; i < _obstacleNodes.Count; i++)
        {
            var obs = _obstacleNodes[i];
            obs.Node.Position = new Vector3(
                (float)(obs.WorldX - originXMeters),
                (float)obs.WorldY,
                (float)(obs.WorldZ - originZMeters));
        }
    }

    private void RebuildPlayerObstacleMeshes(DynamicWaterField dynamicWater, double originXMeters, double originZMeters)
    {
        foreach (Node child in _obstaclesRoot.GetChildren())
            child.QueueFree();
        _obstacleNodes.Clear();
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
            float lengthMeters = Math.Max(0.1f, diff.Length());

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
            Vector3 dir = diff / lengthMeters;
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
            AddBoulderObstacleMesh(b, "DynBoulder", castShadow: false, originXMeters, originZMeters);
        }

        IReadOnlyList<DynamicWaterBoulderObstacle> geoBoulders = dynamicWater.GeologyBoulders;
        for (int i = 0; i < geoBoulders.Count; i++)
        {
            DynamicWaterBoulderObstacle gb = geoBoulders[i];
            if (gb.IsStaticCellLagBoulder)
                continue;
            bool castShadow = gb.HeightMeters.Meters().ToDisplayDouble() >= 0.25;
            AddBoulderObstacleMesh(gb, "GeoBoulder", castShadow: castShadow, originXMeters, originZMeters);
        }
    }

    private void AddBoulderObstacleMesh(
        DynamicWaterBoulderObstacle boulder,
        string namePrefix,
        bool castShadow,
        double originXMeters,
        double originZMeters)
    {
        double bx = boulder.CenterXMeters.Meters().ToDisplayDouble();
        double by = boulder.BaseBedMeters.Meters().ToDisplayDouble();
        double bz = boulder.CenterZMeters.Meters().ToDisplayDouble();
        var inst = new MeshInstance3D
        {
            Name = $"{namePrefix}_{boulder.Id}",
            Mesh = BuildBoulderDomeMesh(boulder),
            MaterialOverride = _boulderMat,
            Position = new Vector3(
                (float)(bx - originXMeters),
                (float)by,
                (float)(bz - originZMeters)),
        };
        inst.CastShadow = castShadow
            ? GeometryInstance3D.ShadowCastingSetting.On
            : GeometryInstance3D.ShadowCastingSetting.Off;
        _obstaclesRoot.AddChild(inst);
        _obstacleNodes.Add((inst, bx, by, bz));
    }

    private void UpdateDynamicSurfaceStateTexture(
        DynamicWaterField dynamicWater,
        double focusXMeters,
        double focusZMeters,
        double originXMeters,
        double originZMeters)
    {
        if (_terrainMat == null || _surfTexture == null)
            return;

        ulong nowUsec = Time.GetTicksUsec();
        float elapsedSec = _lastSurfaceCheckTicksUsec == 0UL
            ? 0f
            : (float)((nowUsec - _lastSurfaceCheckTicksUsec) * 1e-6);
        _lastSurfaceCheckTicksUsec = nowUsec;
        _surfaceTexCooldownSec = Math.Max(0f, _surfaceTexCooldownSec - Math.Min(elapsedSec, 0.25f));

        int centerBx = (int)Math.Floor(focusXMeters / DynamicWaterField.BlockSpanMeters);
        int centerBz = (int)Math.Floor(focusZMeters / DynamicWaterField.BlockSpanMeters);
        int baseBx = centerBx - (SurfBlocksSide / 2);
        int baseBz = centerBz - (SurfBlocksSide / 2);

        bool revChanged = _syncedSurfaceRevision != dynamicWater.SurfaceStateRevision;
        bool movedAtLeast2m = double.IsNaN(_lastSurfaceFocusXMeters)
            || Math.Abs(focusXMeters - _lastSurfaceFocusXMeters) >= 2.0
            || Math.Abs(focusZMeters - _lastSurfaceFocusZMeters) >= 2.0;

        if (_syncedSurfaceRevision >= 0 && !revChanged && !movedAtLeast2m)
        {
            PushDynamicSurfaceUniforms(originXMeters, originZMeters);
            return;
        }

        bool windowMoved = baseBx != _surfBaseBx || baseBz != _surfBaseBz;
        bool throttleReady = _syncedSurfaceRevision < 0 || _surfaceTexCooldownSec <= 0f;

        if ((windowMoved || revChanged) && throttleReady)
        {
            Array.Clear(_surfFloat, 0, _surfFloat.Length);
            const float inv16 = 1.0f / 16.0f;

            for (int bzOff = 0; bzOff < SurfBlocksSide; bzOff++)
            {
                int bz = baseBz + bzOff;
                int dstBlockZ = bzOff * SurfTexelsPerBlock;
                for (int bxOff = 0; bxOff < SurfBlocksSide; bxOff++)
                {
                    int bx = baseBx + bxOff;
                    if (!dynamicWater.FillBlockSurfaceStateArrays(
                            bx, bz, _bufSnow, _bufSoil, _bufArmor, _bufSubWet, _bufDeposit))
                    {
                        continue;
                    }

                    // Identify any unallocated neighbor blocks in the 3x3 ring so values feather
                    // smoothly to zero before reaching an unallocated 16 m block boundary.
                    int unallocMask = 0;
                    int bit = 0;
                    for (int ndz = -1; ndz <= 1; ndz++)
                    {
                        for (int ndx = -1; ndx <= 1; ndx++)
                        {
                            if (ndx == 0 && ndz == 0) continue;
                            if (!_seenBlocks.Contains((bx + ndx, bz + ndz)))
                                unallocMask |= 1 << bit;
                            bit++;
                        }
                    }

                    int dstBlockX = bxOff * SurfTexelsPerBlock;
                    for (int tz = 0; tz < SurfTexelsPerBlock; tz++)
                    {
                        int cz0 = tz * 4;
                        int dstRow = ((dstBlockZ + tz) * SurfTexSize + dstBlockX) * 4;
                        for (int tx = 0; tx < SurfTexelsPerBlock; tx++)
                        {
                            float feather = 1.0f;
                            if (unallocMask != 0)
                            {
                                float minDistSq = 1e6f;
                                int nb = 0;
                                for (int ndz = -1; ndz <= 1; ndz++)
                                {
                                    float ez = ndz < 0 ? (tz + 0.5f) : (ndz > 0 ? (15.5f - tz) : 0f);
                                    for (int ndx = -1; ndx <= 1; ndx++)
                                    {
                                        if (ndx == 0 && ndz == 0) continue;
                                        if ((unallocMask & (1 << nb)) != 0)
                                        {
                                            float ex = ndx < 0 ? (tx + 0.5f) : (ndx > 0 ? (15.5f - tx) : 0f);
                                            float dSq = ex * ex + ez * ez;
                                            if (dSq < minDistSq) minDistSq = dSq;
                                        }
                                        nb++;
                                    }
                                }
                                float dist = MathF.Sqrt(minDistSq);
                                feather = GodotMath.SmoothStep01(0.5f, 4.0f, dist);
                            }

                            int cx0 = tx * 4;
                            float sumSnow = 0f, sumSub = 0f, sumArm = 0f, sumDep = 0f;
                            for (int dz = 0; dz < 4; dz++)
                            {
                                int srcRow = (cz0 + dz) * BlockCells + cx0;
                                for (int dx = 0; dx < 4; dx++)
                                {
                                    int si = srcRow + dx;
                                    sumSnow += _bufSnow[si];
                                    sumSub += _bufSubWet[si];
                                    sumArm += _bufArmor[si];
                                    sumDep += _bufDeposit[si];
                                }
                            }

                            int p = dstRow + tx * 4;
                            _surfFloat[p + 0] = Math.Clamp(sumSnow * inv16 / 1.2f, 0f, 1f) * feather;
                            _surfFloat[p + 1] = Math.Clamp(sumSub * inv16, 0f, 1f) * feather;
                            _surfFloat[p + 2] = Math.Clamp(sumArm * inv16, 0f, 1f) * feather;
                            _surfFloat[p + 3] = Math.Clamp(sumDep * inv16 / 0.35f, 0f, 1f) * feather;
                        }
                    }
                }
            }

            // Separable [0.25, 0.50, 0.25] blur eliminates remaining 1 m texel stepping along creek edges.
            for (int y = 0; y < SurfTexSize; y++)
            {
                int rowOff = y * SurfTexSize * 4;
                for (int x = 0; x < SurfTexSize; x++)
                {
                    int xL = x > 0 ? x - 1 : 0;
                    int xR = x < SurfTexSize - 1 ? x + 1 : SurfTexSize - 1;
                    int pC = rowOff + x * 4;
                    int pL = rowOff + xL * 4;
                    int pR = rowOff + xR * 4;
                    for (int c = 0; c < 4; c++)
                        _surfBlur[pC + c] = 0.25f * _surfFloat[pL + c] + 0.50f * _surfFloat[pC + c] + 0.25f * _surfFloat[pR + c];
                }
            }

            int stride = SurfTexSize * 4;
            for (int y = 0; y < SurfTexSize; y++)
            {
                int yU = y > 0 ? y - 1 : 0;
                int yD = y < SurfTexSize - 1 ? y + 1 : SurfTexSize - 1;
                int rowC = y * stride;
                int rowU = yU * stride;
                int rowD = yD * stride;
                for (int x = 0; x < SurfTexSize; x++)
                {
                    int off = x * 4;
                    for (int c = 0; c < 4; c++)
                    {
                        float v = 0.25f * _surfBlur[rowU + off + c] + 0.50f * _surfBlur[rowC + off + c] + 0.25f * _surfBlur[rowD + off + c];
                        _surfBytes[rowC + off + c] = GodotMath.ClampByte(v);
                    }
                }
            }

            _surfImage.SetData(SurfTexSize, SurfTexSize, false, Image.Format.Rgba8, _surfBytes);
            _surfTexture.Update(_surfImage);
            _surfBaseBx = baseBx;
            _surfBaseBz = baseBz;
            _syncedSurfaceRevision = dynamicWater.SurfaceStateRevision;
            _lastSurfaceFocusXMeters = focusXMeters;
            _lastSurfaceFocusZMeters = focusZMeters;
            _surfaceTexCooldownSec = SurfaceUploadIntervalSec;
        }

        if (_surfBaseBx != int.MinValue)
            PushDynamicSurfaceUniforms(originXMeters, originZMeters);
    }

    private void PushDynamicSurfaceUniforms(double originXMeters, double originZMeters)
    {
        float surfOriginLocalX = (float)(_surfBaseBx * DynamicWaterField.BlockSpanMeters - originXMeters);
        float surfOriginLocalZ = (float)(_surfBaseBz * DynamicWaterField.BlockSpanMeters - originZMeters);
        _terrainMat.SetShaderParameter("u_dyn_surface_tex", _surfTexture);
        _terrainMat.SetShaderParameter("u_dyn_surface_origin_xz", new Vector2(surfOriginLocalX, surfOriginLocalZ));
        _terrainMat.SetShaderParameter("u_dyn_surface_span_m", SurfBlocksSide * DynamicWaterField.BlockSpanMeters);
    }

    private static ArrayMesh BuildBoulderDomeMesh(DynamicWaterBoulderObstacle boulder)
    {
        const int rings = 10;
        const int totalRings = rings + 1;
        const int segs = 20;
        float rMax = (float)boulder.RadiusMeters.Meters().ToDisplayDouble();
        float hMax = (float)boulder.HeightMeters.Meters().ToDisplayDouble();

        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);

        float skirtDepth = -MathF.Max(0.08f, MathF.Min(0.45f, hMax * 0.55f));
        float crownBump = MathF.Min(0.015f, hMax * 0.08f);
        var verts = new Vector3[(totalRings + 1) * (segs + 1)];
        for (int ir = 0; ir <= totalRings; ir++)
        {
            bool isSkirt = ir == totalRings;
            float frac = isSkirt ? 1.0f : ir / (float)rings;
            float r = isSkirt ? rMax * 1.02f : rMax * frac;
            float u = Math.Max(0f, 1.0f - frac * frac);
            float baseH = hMax * MathF.Sqrt(u);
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
                verts[ir * (segs + 1) + iseg] = new Vector3(x, y, z);
            }
        }

        for (int ir = 0; ir < totalRings; ir++)
        {
            for (int iseg = 0; iseg < segs; iseg++)
            {
                int a = ir * (segs + 1) + iseg;
                int b = a + 1;
                int c = a + (segs + 1);
                int d = c + 1;
                st.AddVertex(verts[a]);
                st.AddVertex(verts[b]);
                st.AddVertex(verts[c]);
                st.AddVertex(verts[b]);
                st.AddVertex(verts[d]);
                st.AddVertex(verts[c]);
            }
        }
        st.GenerateNormals();
        return st.Commit();
    }

    private void RebuildDebugOverlay(double originXMeters, double originZMeters)
    {
        if (_debugMeshInst.Mesh is not ImmediateMesh im) return;
        im.ClearSurfaces();
        if (_blocks.Count == 0) return;

        im.SurfaceBegin(Mesh.PrimitiveType.Lines);
        foreach (BlockVisual blk in _blocks.Values)
        {
            Color col = blk.IsAwake
                ? new Color(0.15f, 0.96f, 0.45f, 0.92f)
                : new Color(0.28f, 0.62f, 0.98f, 0.72f);

            float x0 = (float)(blk.OriginXMeters - originXMeters);
            float z0 = (float)(blk.OriginZMeters - originZMeters);
            float x1 = x0 + DynamicWaterField.BlockSpanMeters;
            float z1 = z0 + DynamicWaterField.BlockSpanMeters;

            float y0 = blk.HasWater ? blk.DebugApproxY - 0.1f : 0f;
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
        Texture2D barkAlbedo = null!;
        Texture2D barkNormal = null!;

        if (assets.DeadTreeTrunk?.Parts.Count > 0)
        {
            Mesh m = assets.DeadTreeTrunk.Parts[0].Mesh;
            if (m != null && m.GetSurfaceCount() > 0)
            {
                Material src = m.SurfaceGetMaterial(0);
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
