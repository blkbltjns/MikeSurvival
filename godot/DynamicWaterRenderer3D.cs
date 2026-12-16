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
/// updates the <c>32×32</c> <c>u_dyn_mask_tex</c> handoff mask on watershed shaders, and provides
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
    private const int MaskGridSize = 32;                         // 32×32 blocks = 512×512 m

    private const int SurfBlocksSide = 8;                        // 8×8 blocks = 128×128 m rolling window
    private const int SurfTexelsPerBlock = 16;                   // 1.0 m texels (4×4 cell average)
    private const int SurfTexSize = SurfBlocksSide * SurfTexelsPerBlock; // 128×128
    private const float SurfaceUploadIntervalSec = 0.25f;        // <= 4 Hz throttled upload
    private const int PlaneByteCount = CellTextureSide * CellTextureSide * 4 * sizeof(float);
    private const int BlockTexBByteCount = TexelCount * 4 * sizeof(ushort);

    private sealed class BlockVisual
    {
        public int Bx;
        public int Bz;
        public double OriginXMeters;
        public double OriginZMeters;
        public int BuiltVersion = -1;
        public int LatestVersion;
        public int TerrainBedRevision = -1;
        public int LatestBlockBedRevision = -1;
        public bool HasWater;
        public float FxStrength = 1.0f;
        public float DebugApproxY;
        public MeshInstance3D MeshInst = null!;
        public ShaderMaterial Material = null!;
        public Image ImgA = null!;
        public ImageTexture TexA = null!;
        public Image ImgB = null!;
        public ImageTexture TexB = null!;
        public Image ImgC = null!;
        public ImageTexture TexC = null!;
        public byte[] BytesA = new byte[PlaneByteCount];
        public byte[] BytesC = new byte[PlaneByteCount];
        public byte[] BytesB = new byte[BlockTexBByteCount];
    }

    private struct BlockPackWorkItem
    {
        public BlockVisual Entry;
        public int TargetVersion;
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
    private ArrayMesh _waterGridMesh = null!;

    private readonly byte[] _maskBytes = new byte[MaskGridSize * MaskGridSize];
    private Image _maskImage = null!;
    private ImageTexture _maskTexture = null!;
    private int _maskBaseBx = int.MinValue;
    private int _maskBaseBz = int.MinValue;
    private bool _maskDirty = true;

    private sealed class SurfaceScratch
    {
        public readonly Meter[] Snow = new Meter[BlockCells * BlockCells];
        public readonly Fraction[] Wetness = new Fraction[BlockCells * BlockCells];
        public readonly Meter[] Deposit = new Meter[BlockCells * BlockCells];
    }

    // Each column writes its own texels. Godot resources stay on the main thread.
    private readonly SurfaceScratch[] _surfaceColumns =
        Array.ConvertAll(new int[SurfBlocksSide], _ => new SurfaceScratch());
    private int _nextSurfaceRow, _buildingBaseBx, _buildingBaseBz, _buildingRevision;
    private bool _surfaceBlocksDirty;
    private readonly byte[] _surfBytes = new byte[SurfTexSize * SurfTexSize * 3];
    private readonly float[] _surfFloat = new float[SurfTexSize * SurfTexSize * 3];
    private readonly float[] _surfBlur = new float[SurfTexSize * SurfTexSize * 3];
    private Image _surfImage = null!;
    private ImageTexture _surfTexture = null!;
    private int _surfBaseBx = int.MinValue;
    private int _surfBaseBz = int.MinValue;
    private int _syncedSurfaceRevision = -1;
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
    private double _lastOriginXMeters = double.NaN;
    private double _lastOriginZMeters = double.NaN;
    private double _lastFocusXMeters = double.NaN;
    private double _lastFocusZMeters = double.NaN;
    private float _waterFxLodDistanceMeters = 162.0f;
    private bool _debugOverlayVisible;

    public ShaderMaterial WaterMaterial => _waterMat;
    public float WaterFxLodDistanceMeters => _waterFxLodDistanceMeters;
    public int ActiveBlockCount => _blocks.Count;
    public int WetBlockCount { get; private set; }
    public int RebuiltBlocksLastFrame { get; private set; }
    public double LastTerrainGridMs => 0.0;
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

        _surfImage = Image.CreateEmpty(SurfTexSize, SurfTexSize, false, Image.Format.Rgb8);
        _surfTexture = ImageTexture.CreateFromImage(_surfImage);

        Shader waterShader = GD.Load<Shader>("res://Shaders/dynamic_water.gdshader");
        _waterMat = new ShaderMaterial { Shader = waterShader };
        _waterMat.SetShaderParameter("u_water_normal_a", WildernessAssets.WaterNormalMapA);
        _waterMat.SetShaderParameter("u_water_normal_b", WildernessAssets.WaterNormalMapB);
        _waterMat.SetShaderParameter("u_foam_caustics", WildernessAssets.WaterFoamCausticsMap);
        _waterMat.SetShaderParameter("u_normal_scale", 0.24f);
        _waterMat.SetShaderParameter("u_refract_strength", 0.036f);
        _waterMat.SetShaderParameter("u_ssr_strength", 1.0f);
    }

    public void InitializeMaterials(WildernessAssets assets)
    {
        if (assets == null) return;

        if (_waterMat != null)
        {
            assets.DynamicWaterShader = _waterMat.Shader;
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
            _terrainMat.SetShaderParameter("u_dyn_surface_span_m", SurfBlocksSide * BlockSpanMeters);
        }
    }

    public void SetFlowTime(double elapsedWorldSeconds)
    {
        // Retain the fractional part of each half-second interval even in
        // long sessions. The outer lake frequencies are 11 and 13 times 0.15.
        double intervals = elapsedWorldSeconds * 2.0;
        double index = Math.Floor(intervals);
        var phase = new Vector4(
            (float)(index % 65521), (float)(index % 65519),
            (float)(intervals - index), (float)(elapsedWorldSeconds % (Math.Tau / 0.15)));
        if (_waterMat != null)
            SetAllWaterParam("u_water_motion", phase);
        WildernessAssets.HydrologyWaterMaterial?.SetShaderParameter("u_water_motion", phase);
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
        float fadeEnd = _waterFxLodDistanceMeters + BlockSpanMeters * 0.5f;
        return 1.0f - GodotMath.SmoothStep01(fadeStart, fadeEnd, dist);
    }

    private static void ApplyBlockFxQuality(ShaderMaterial mat, float strength)
    {
        if (mat == null) return;
        float t = Math.Clamp(strength, 0.0f, 1.0f);
        mat.SetShaderParameter("u_normal_scale", Mathf.Lerp(0.08f, 0.24f, t));
        mat.SetShaderParameter("u_refract_strength", 0.036f * t);
        mat.SetShaderParameter("u_ssr_strength", t);
    }

    /// <summary>
    /// Lock-free floating-origin rebase of all block meshes, obstacles, and shader origin uniforms.
    /// Called unconditionally when the world floating origin shifts.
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
            float maskOriginLocalX = (float)(_maskBaseBx * BlockSpanMeters - originXMeters);
            float maskOriginLocalZ = (float)(_maskBaseBz * BlockSpanMeters - originZMeters);
            SetHydrologyMaskUniforms(
                WildernessAssets.HydrologyWaterMaterial,
                new Vector2(maskOriginLocalX, maskOriginLocalZ),
                MaskGridSize * BlockSpanMeters);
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

        int wetCount = 0;
        int rebuiltCount = 0;
        bool blockSetChanged = false;

        for (int i = 0; i < _snapshots.Count; i++)
        {
            DynamicWaterBlockSnapshot snap = _snapshots[i];
            var key = (snap.Bx, snap.Bz);
            _seenBlocks.Add(key);
            // The outer watershed remains visible unless a published control
            // field is available for the entire near block.
            bool hasSurface = snap.HasWater && dynamicWater.TryGetBlockVisualCells(snap.Bx, snap.Bz, out _);
            if (hasSurface)
                wetCount++;

            if (!_blocks.TryGetValue(key, out BlockVisual entry))
            {
                var imgA = Image.CreateEmpty(CellTextureSide, CellTextureSide, false, Image.Format.Rgbaf);
                var imgC = Image.CreateEmpty(CellTextureSide, CellTextureSide, false, Image.Format.Rgbaf);
                var texC = ImageTexture.CreateFromImage(imgC);
                var texA = ImageTexture.CreateFromImage(imgA);
                var imgB = Image.CreateEmpty(TextureSide, TextureSide, false, Image.Format.Rgbah);
                var texB = ImageTexture.CreateFromImage(imgB);
                var blockMat = (ShaderMaterial)_waterMat.Duplicate();
                blockMat.SetShaderParameter("u_block_tex_a", texA);
                blockMat.SetShaderParameter("u_block_tex_b", texB);
                blockMat.SetShaderParameter("u_block_tex_c", texC);

                double snapOriginX = snap.OriginXMeters.Meters().ToDisplayDouble();
                double snapOriginZ = snap.OriginZMeters.Meters().ToDisplayDouble();
                var meshInst = new MeshInstance3D
                {
                    Name = $"DynWater_{snap.Bx}_{snap.Bz}",
                    Mesh = _waterGridMesh,
                    MaterialOverride = blockMat,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    CustomAabb = new Aabb(new Vector3(-1f, -500f, -1f), new Vector3(18f, 3500f, 18f)),
                    Position = new Vector3(
                        (float)(snapOriginX - originXMeters),
                        0f,
                        (float)(snapOriginZ - originZMeters)),
                    Visible = hasSurface,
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
                    ImgC = imgC,
                    TexC = texC,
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

            if (entry.HasWater != hasSurface)
            {
                entry.HasWater = hasSurface;
                entry.MeshInst.Visible = hasSurface;
                if (hasSurface)
                    entry.BuiltVersion = -1;
                blockSetChanged = true;
                MarkSeamReadersDirty(snap.Bx, snap.Bz);
            }
            entry.LatestVersion = snap.Version;
            entry.LatestBlockBedRevision = snap.BlockBedRevision;

            bool versionDirty = entry.BuiltVersion != snap.Version;
            bool bedDirty = terrain != null && entry.TerrainBedRevision != snap.BlockBedRevision;
            if (versionDirty || bedDirty)
            {
                MarkSeamReadersDirty(snap.Bx, snap.Bz);

                if (!hasSurface)
                {
                    entry.BuiltVersion = snap.Version;
                    if (terrain != null)
                        entry.TerrainBedRevision = snap.BlockBedRevision;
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
            if (_blocks.TryGetValue(key, out BlockVisual removed))
            {
                removed.MeshInst.QueueFree();
                _blocks.Remove(key);
                blockSetChanged = true;
                MarkSeamReadersDirty(key.Bx, key.Bz);
            }
        }

        // Refresh halo readers for the shared traces along each 16 m block boundary.
        foreach (var nbKey in _dirtyNeighborBlocks)
        {
            if (_queuedThisFrame.Contains(nbKey))
                continue;
            if (!_blocks.TryGetValue(nbKey, out BlockVisual nbEntry) || !nbEntry.HasWater)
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
                entry.ImgA.SetData(CellTextureSide, CellTextureSide, false, Image.Format.Rgbaf, entry.BytesA);
                entry.ImgC.SetData(CellTextureSide, CellTextureSide, false, Image.Format.Rgbaf, entry.BytesC);
                entry.TexC.Update(entry.ImgC);
                entry.TexA.Update(entry.ImgA);
                entry.ImgB.SetData(TextureSide, TextureSide, false, Image.Format.Rgbah, entry.BytesB);
                entry.TexB.Update(entry.ImgB);
                entry.BuiltVersion = item.TargetVersion;
                entry.TerrainBedRevision = entry.LatestBlockBedRevision;
                rebuiltCount++;
            }
            meshRebuildTotalTicks += Stopwatch.GetTimestamp() - tMesh0;
        }


        WetBlockCount = wetCount;
        RebuiltBlocksLastFrame = rebuiltCount;

        // The terrain streamer owns geological deposits.
        long tObs0 = Stopwatch.GetTimestamp();
        if (_syncedObstacleRevision != dynamicWater.ObstacleRevision)
        {
            RebuildPlayerObstacleMeshes(dynamicWater, originXMeters, originZMeters);
            _syncedObstacleRevision = dynamicWater.ObstacleRevision;
        }
        else if (originChanged)
        {
            RepositionObstacleRoot(originXMeters, originZMeters);
        }
        long obstaclesTicks = Stopwatch.GetTimestamp() - tObs0;

        // Update 32×32 watershed clip mask centered on player block.
        long tMask0 = Stopwatch.GetTimestamp();
        UpdateDynamicCoverageMask(focusXMeters, focusZMeters, originXMeters, originZMeters, blockSetChanged);
        long maskTicks = Stopwatch.GetTimestamp() - tMask0;

        // Update 128×128 RGB8 live snow/seepage/deposit surface-state texture (throttled <= 4 Hz).
        long tSurf0 = Stopwatch.GetTimestamp();
        if (blockSetChanged)
        {
            _surfaceBlocksDirty = true;
            _nextSurfaceRow = 0;
        }
        UpdateDynamicSurfaceStateTexture(dynamicWater, focusXMeters, focusZMeters, originXMeters, originZMeters);
        long surfaceTicks = Stopwatch.GetTimestamp() - tSurf0;

        LastMeshRebuildMs = GodotMath.TicksToMs(meshRebuildTotalTicks);
        LastObstaclesMs = GodotMath.TicksToMs(obstaclesTicks);
        LastMaskTexMs = GodotMath.TicksToMs(maskTicks);
        LastSurfaceTexMs = GodotMath.TicksToMs(surfaceTicks);

        // Update optional F8 debug wireframe overlay.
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


    private static bool PackBlockVisual(
        BlockVisual entry,
        DynamicWaterField dynamicWater)
    {
        if (!dynamicWater.TryGetBlockVisualData(entry.Bx, entry.Bz, out var memory, out var grid, out var ice))
            return false;

        ReadOnlySpan<WaterVisualCell> cells = memory.Span;
        ReadOnlySpan<DynamicWaterSample> points = grid.Span;
        ReadOnlySpan<Meter> iceMeters = ice.Span;
        Span<float> offsets = stackalloc float[CellTextureSide * CellTextureSide];
        Span<float> stage = MemoryMarshal.Cast<byte, float>(entry.BytesA.AsSpan());
        Span<float> depth = MemoryMarshal.Cast<byte, float>(entry.BytesC.AsSpan());
        float sumWetY = 0f;
        int wetCount = 0;
        bool hasBedEdits = dynamicWater.HasBedEdits;
        for (int i = 0; i < cells.Length; i++)
        {
            ref readonly WaterVisualCell cell = ref cells[i];
            int p = i * 4;
            stage[p] = (float)cell.CenterStageMeters.Meters().ToDisplayDouble();
            stage[p + 1] = (float)cell.StageRiseXMeters.Meters().ToDisplayDouble();
            stage[p + 2] = (float)cell.StageRiseZMeters.Meters().ToDisplayDouble();
            stage[p + 3] = (float)cell.VelXMps.Mps().ToDisplayDouble();
            depth[p] = (float)cell.CenterSignedDepthMeters.Meters().ToDisplayDouble();
            depth[p + 1] = (float)cell.DepthRiseXMeters.Meters().ToDisplayDouble();
            depth[p + 2] = (float)cell.DepthRiseZMeters.Meters().ToDisplayDouble();
            depth[p + 3] = (float)cell.VelZMps.Mps().ToDisplayDouble();
            // The half-metre centres are the even texels of the quarter-metre
            // lattice including its halo. Match ShoreMesh.Height at each post.
            int center = 2 * ((i / CellTextureSide) * TextureSide + i % CellTextureSide);
            ref readonly var point = ref points[center];
            Meter unedited = point.BedElevMeters - point.ObstacleLiftMeters;
            if (hasBedEdits && cell.RegisterPointBed)
                unedited -= dynamicWater.SampleBedDeltaMeters(
                    Meter.Create(entry.Bx * (double)BlockSpanMeters + (i % CellTextureSide - 0.5) * 0.5),
                    Meter.Create(entry.Bz * (double)BlockSpanMeters + (i / CellTextureSide - 0.5) * 0.5));
            offsets[i] = (float)cell.BedRegistrationOffsetMeters(unedited).Meters().ToDisplayDouble();
            if (cell.MeanDepthMeters.Meters() > Fraction.Zero)
            {
                sumWetY += stage[p];
                wetCount++;
            }
        }
        if (wetCount != 0)
            entry.DebugApproxY = sumWetY / wetCount;

        Span<ushort> fx = MemoryMarshal.Cast<byte, ushort>(entry.BytesB.AsSpan());
        for (int i = 0; i < TexelCount; i++)
        {
            int p = i * 4;
            int x = i % TextureSide, z = i / TextureSide;
            int k = (z / 2) * CellTextureSide + x / 2;
            int dx = x & 1, dz = (z & 1) * CellTextureSide;
            float shift = 0.25f * (offsets[k] + offsets[k + dx] + offsets[k + dz] + offsets[k + dx + dz]);
            float y = (float)((points[i].BedElevMeters - points[i].ObstacleLiftMeters)
                .Meters().ToDisplayDouble() + shift);
            Half whole = (Half)y;
            fx[p] = BitConverter.HalfToUInt16Bits(whole);
            fx[p + 1] = BitConverter.HalfToUInt16Bits((Half)(y - (float)whole));
            fx[p + 2] = 0;
            fx[p + 3] = BitConverter.HalfToUInt16Bits((Half)iceMeters[i].Meters().ToDisplayDouble());
        }
        return true;
    }

    private void MarkSeamReadersDirty(int bx, int bz)
    {
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                if (dx != 0 || dz != 0)
                    _dirtyNeighborBlocks.Add((bx + dx, bz + dz));
    }


    private void BuildWaterGridMesh()
    {
        // UV2 holds the 1-based control indices, already including the halo.
        // A negative coordinate marks that axis's positive boundary strip.
        // UV is the corner coordinate on top and (along, high side) on strips.
        int side = CellTextureSide - 2;
        int controls = side * side;
        float spacing = BlockSpanMeters / side;
        var verts = new Vector3[controls * (9 + 2 * 10)];
        var normals = new Vector3[verts.Length];
        var uvs = new Vector2[verts.Length];
        var addresses = new Vector2[verts.Length];
        var indices = new int[controls * (4 + 2 * 4) * 6];
        int v = 0;
        int e = 0;

        void AddVertex(Vector2 point, Vector2 uv, Vector2 address)
        {
            verts[v] = new Vector3(point.X, 0f, point.Y);
            normals[v] = Vector3.Up;
            uvs[v] = uv;
            addresses[v++] = address;
        }

        void AddQuad(int a, int b, int c, int d)
        {
            indices[e++] = a;
            indices[e++] = b;
            indices[e++] = c;
            indices[e++] = b;
            indices[e++] = d;
            indices[e++] = c;
        }

        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            var address = new Vector2(x + 1, z + 1);
            var origin = new Vector2(x, z) * spacing;
            int first = v;
            for (int j = 0; j <= 2; j++)
            for (int i = 0; i <= 2; i++)
            {
                var uv = new Vector2(i, j) * 0.5f;
                AddVertex(origin + uv * spacing, uv, address);
                if (i < 2 && j < 2)
                {
                    int a = first + j * 3 + i;
                    AddQuad(a, a + 1, a + 3, a + 4);
                }
            }

            for (int axis = 0; axis < 2; axis++)
            {
                var marker = axis == 0 ? new Vector2(-address.X, address.Y) : new Vector2(address.X, -address.Y);
                first = v;
                // Each half-edge can have an independent trace crossing.
                for (int k = 0; k < 5; k++)
                {
                    float along = k * 0.25f;
                    var edge = axis == 0 ? new Vector2(1f, along) : new Vector2(along, 1f);
                    AddVertex(origin + edge * spacing, new Vector2(along, 0f), marker);
                    AddVertex(origin + edge * spacing, new Vector2(along, 1f), marker);
                }
                for (int a = first; a < first + 8; a += 2)
                    AddQuad(a, a + 2, a + 1, a + 3);
            }
        }

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.TexUV2] = addresses;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        _waterGridMesh = new ArrayMesh();
        _waterGridMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _waterGridMesh.CustomAabb = new Aabb(new Vector3(-1f, -500f, -1f), new Vector3(18f, 3500f, 18f));
    }

    private void UpdateDynamicCoverageMask(
        double focusXMeters,
        double focusZMeters,
        double originXMeters,
        double originZMeters,
        bool blockSetChanged)
    {
        int centerBx = (int)Math.Floor(focusXMeters / BlockSpanMeters);
        int centerBz = (int)Math.Floor(focusZMeters / BlockSpanMeters);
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

        float maskOriginLocalX = (float)(_maskBaseBx * BlockSpanMeters - originXMeters);
        float maskOriginLocalZ = (float)(_maskBaseBz * BlockSpanMeters - originZMeters);
        var maskOrigin = new Vector2(maskOriginLocalX, maskOriginLocalZ);
        float maskSpanMeters = MaskGridSize * BlockSpanMeters; // 512 m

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
        };
        inst.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        _obstaclesRoot.AddChild(inst);
        _obstacleNodes.Add((inst, bx, by, bz));
    }

    private void PackSurfaceBlock(DynamicWaterField dynamicWater, int baseBx, int baseBz, int bxOff, int bzOff)
    {
        const float inv16 = 1.0f / 16.0f;
        var scratch = _surfaceColumns[bxOff];
        int bz = baseBz + bzOff;
        int dstBlockZ = bzOff * SurfTexelsPerBlock;
        int bx = baseBx + bxOff;
        if (!dynamicWater.FillBlockSurfaceStateArrays(
                bx, bz, scratch.Snow, scratch.Wetness, scratch.Deposit))
        {
            return;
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
            int dstRow = ((dstBlockZ + tz) * SurfTexSize + dstBlockX) * 3;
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
                float sumSnow = 0f, sumSub = 0f, sumDep = 0f;
                for (int dz = 0; dz < 4; dz++)
                {
                    int srcRow = (cz0 + dz) * BlockCells + cx0;
                    for (int dx = 0; dx < 4; dx++)
                    {
                        int si = srcRow + dx;
                        sumSnow += (float)scratch.Snow[si].Meters().ToDisplayDouble();
                        sumSub += (float)scratch.Wetness[si].ToDisplayDouble();
                        sumDep += (float)scratch.Deposit[si].Meters().ToDisplayDouble();
                    }
                }

                int p = dstRow + tx * 3;
                _surfFloat[p + 0] = Math.Clamp(sumSnow * inv16 / 1.2f, 0f, 1f) * feather;
                _surfFloat[p + 1] = Math.Clamp(sumSub * inv16, 0f, 1f) * feather;
                _surfFloat[p + 2] = Math.Clamp(sumDep * inv16 / 0.35f, 0f, 1f) * feather;
            }
        }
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

        int centerBx = (int)Math.Floor(focusXMeters / BlockSpanMeters);
        int centerBz = (int)Math.Floor(focusZMeters / BlockSpanMeters);
        int baseBx = centerBx - (SurfBlocksSide / 2);
        int baseBz = centerBz - (SurfBlocksSide / 2);

        int revision = dynamicWater.SurfaceStateRevision;
        bool changed = _surfaceBlocksDirty || revision != _syncedSurfaceRevision ||
                       baseBx != _surfBaseBx || baseBz != _surfBaseBz;
        if (_buildingBaseBx != baseBx || _buildingBaseBz != baseBz || _buildingRevision != revision)
            _nextSurfaceRow = 0;

        if (changed && _surfaceTexCooldownSec <= 0f)
        {
            if (_nextSurfaceRow == 0)
            {
                _buildingBaseBx = baseBx;
                _buildingBaseBz = baseBz;
                _buildingRevision = revision;
                Array.Clear(_surfFloat, 0, _surfFloat.Length);
            }
            int row = _nextSurfaceRow++;
            Parallel.For(0, SurfBlocksSide, column => PackSurfaceBlock(dynamicWater, baseBx, baseBz, column, row));
            if (dynamicWater.SurfaceStateRevision != revision)
                _nextSurfaceRow = 0;
        }

        if (_nextSurfaceRow == SurfBlocksSide)
        {
            _nextSurfaceRow = 0;
            // Separable [0.25, 0.50, 0.25] blur eliminates remaining 1 m texel stepping along creek edges.
            for (int y = 0; y < SurfTexSize; y++)
            {
                int rowOff = y * SurfTexSize * 3;
                for (int x = 0; x < SurfTexSize; x++)
                {
                    int xL = x > 0 ? x - 1 : 0;
                    int xR = x < SurfTexSize - 1 ? x + 1 : SurfTexSize - 1;
                    int pC = rowOff + x * 3;
                    int pL = rowOff + xL * 3;
                    int pR = rowOff + xR * 3;
                    for (int c = 0; c < 3; c++)
                        _surfBlur[pC + c] = 0.25f * _surfFloat[pL + c] + 0.50f * _surfFloat[pC + c] + 0.25f * _surfFloat[pR + c];
                }
            }

            int stride = SurfTexSize * 3;
            for (int y = 0; y < SurfTexSize; y++)
            {
                int yU = y > 0 ? y - 1 : 0;
                int yD = y < SurfTexSize - 1 ? y + 1 : SurfTexSize - 1;
                int rowC = y * stride;
                int rowU = yU * stride;
                int rowD = yD * stride;
                for (int x = 0; x < SurfTexSize; x++)
                {
                    int off = x * 3;
                    for (int c = 0; c < 3; c++)
                    {
                        float v = 0.25f * _surfBlur[rowU + off + c] + 0.50f * _surfBlur[rowC + off + c] + 0.25f * _surfBlur[rowD + off + c];
                        _surfBytes[rowC + off + c] = GodotMath.ClampByte(v);
                    }
                }
            }

            _surfImage.SetData(SurfTexSize, SurfTexSize, false, Image.Format.Rgb8, _surfBytes);
            _surfTexture.Update(_surfImage);
            _surfBaseBx = baseBx;
            _surfBaseBz = baseBz;
            _syncedSurfaceRevision = revision;
            _surfaceBlocksDirty = false;
            _surfaceTexCooldownSec = SurfaceUploadIntervalSec;
        }

        if (_surfBaseBx != int.MinValue)
            PushDynamicSurfaceUniforms(originXMeters, originZMeters);
    }

    private void PushDynamicSurfaceUniforms(double originXMeters, double originZMeters)
    {
        float surfOriginLocalX = (float)(_surfBaseBx * BlockSpanMeters - originXMeters);
        float surfOriginLocalZ = (float)(_surfBaseBz * BlockSpanMeters - originZMeters);
        _terrainMat.SetShaderParameter("u_dyn_surface_tex", _surfTexture);
        _terrainMat.SetShaderParameter("u_dyn_surface_origin_xz", new Vector2(surfOriginLocalX, surfOriginLocalZ));
        _terrainMat.SetShaderParameter("u_dyn_surface_span_m", SurfBlocksSide * BlockSpanMeters);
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

    private void RebuildDebugOverlay(double originXMeters, double originZMeters, TerrainField terrain)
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

            float y0 = blk.DebugApproxY - 0.1f;
            if (!blk.HasWater && terrain != null)
                y0 = (float)terrain.ElevationAt(Meter.Create(blk.OriginXMeters + BlockSpanMeters * 0.5),
                    Meter.Create(blk.OriginZMeters + BlockSpanMeters * 0.5)).Meters().ToDisplayDouble();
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
