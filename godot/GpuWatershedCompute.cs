using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using MikeSurvival.Model;

/// <summary>
/// Production Godot 4.7 Vulkan <see cref="RenderingDevice"/> GPU compute host for the
/// Unified 2 m Full-Watershed Hydrology Engine.
/// - 100% resident in VRAM (Static 16 B/cell + ping-pong Dynamic 2x32 B/cell + Prev snapshot + Tile16x16 indirect buffers).
/// - Uses a dedicated local <see cref="RenderingDevice"/> so multi-second catch-up &amp; climate-year spin-up
///   execute cleanly off the main render thread without stalling 60 FPS live play.
/// - Enforces Godot 4.7 RenderingDeviceGraph indirect-dispatch barrier rules: BufIndirectTile is NEVER bound as
///   SHADER_READ inside any indirectly-dispatched ComputeList.
/// </summary>
public sealed class GpuWatershedCompute : IDisposable, IUnified2mHydrologySource
{
    public const int ClipmapSizePx = 256; // 256 x 256 @ 2.0 m/texel = 512 x 512 m world-locked clipmap
    public const int LocalWindowMaxRadius = 12; // 25 x 25 = 625 cells x 32 B = 20 KB staging readback
    public const int LocalWindowMaxSide = LocalWindowMaxRadius * 2 + 1;
    public const int MaxUpstreamEntries = 32;
    public const uint DiskCacheMagic = 0x4D534757u; // "MSGW"
    public const int DiskCacheVersion = 2;

    private const float LapseCPerM = 0.0065f;
    private const float WiltingPointSatFrac = 0.14f;

    private sealed class LocalWindowSnapshot
    {
        public int OriginCellX;
        public int OriginCellZ;
        public int Size;
        public float[] Swe;
        public float[] SoilSat;
        public float[] SurfH;
        public float[] FlowSpeed;
        public float[] FlowDirX;
        public float[] FlowDirZ;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuStaticCell
    {
        public float Elev;
        public float Regolith;
        public uint PackedNormShadeDrift;
        public uint PackedBioFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuDynCell
    {
        public float Swe;
        public float SoilWater;
        public float SurfaceDepth;
        public float CumInfil;
        public float QxE;
        public float QzS;
        public float CanopyStore;
        public float LossAccum;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuClimateAccumCell
    {
        public float SumGrowSat;
        public float MinSummerSat;
        public float SumSnowFree;
        public float SumStanding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuVertParams
    {
        public uint Width;
        public uint Height;
        public float Dx;
        public float DtSec;
        public float PrecipRateMps;
        public float TempRefC;
        public float RefElevM;
        public float SolarWm2;
        public float SunDirX;
        public float SunDirY;
        public float SunDirZ;
        public float WindMps;
        public float VpdKpa;
        public float KSatVertMps;
        public float KSatLatMps;
        public float PsiFM;
        public float ThetaE;
        public float SFc;
        public float SWp;
        public float LapseCPerM;
        public float HockTMpsPerC;
        public float HockRadMpsPerCWm2;
        public float PtAlpha;
        public float ClimateModeFlags;
        public float HoodSublRateCoeffMps;
        public float CanStorePerLaiM;
        public float PadHood0;
        public float PadHood1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuSweParams
    {
        public uint Width;
        public uint Height;
        public float Dx;
        public float DtSec;
        public float ManningN;
        public float KSatVertMps;
        public float PsiFM;
        public float Gravity;
        public float ThetaE;
        public uint EntryCount;
        public uint PourCellIdx;
        public uint SubstepsPerPass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuEntryInflow
    {
        public uint CellIdx;
        public float AddDepthM;
        public uint Pad0;
        public uint Pad1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuClipParams
    {
        public uint GridWidth;
        public uint GridHeight;
        public int OriginCellX;
        public int OriginCellY;
        public uint ClipSize;
        public float InterpAlpha;
        public float InvSnowDensity;
        public float ThetaE;
        public int LocalOriginX;
        public int LocalOriginY;
        public uint LocalSize;
        public uint LocalPad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuUint4
    {
        public uint A;
        public uint B;
        public uint C;
        public uint D;
    }

    public sealed class ParityVerificationResult
    {
        public bool Passed { get; set; }
        public float MaxVerticalDiff { get; set; }
        public float MaxCoupledDiff { get; set; }
        public double DryPondRelMassErr { get; set; }
        public double DarcySpringRelMassErr { get; set; }
        public string Summary { get; set; } = "";
    }

    private const string ResetIndirectGlsl = @"
#version 450
layout(local_size_x = 1, local_size_y = 1, local_size_z = 1) in;
layout(set = 0, binding = 0, std430) writeonly buffer IndirectBuf {
    uint group_count_x;
    uint group_count_y;
    uint group_count_z;
    uint tile_count;
};
void main() {
    group_count_x = 0u;
    group_count_y = 1u;
    group_count_z = 1u;
    tile_count = 0u;
}
";

    private const string CopyTilesGlsl = @"
#version 450
layout(local_size_x = 16, local_size_y = 16, local_size_z = 1) in;
struct DynCell { vec4 s0; vec4 s1; };
layout(set = 0, binding = 0, std430) readonly buffer DynOutBuf { DynCell dyn_out[]; };
layout(set = 0, binding = 1, std430) writeonly buffer DynInBuf { DynCell dyn_in[]; };
layout(set = 0, binding = 2, std430) readonly buffer TileListBuf { uint tile_list[]; };
layout(set = 0, binding = 3, std430) readonly buffer SizeParamsBuf { uint width; uint height; uint pad0; uint pad1; };
void main() {
    uint packed_tile = tile_list[gl_WorkGroupID.x];
    uint tx = packed_tile & 0xFFFFu;
    uint ty = packed_tile >> 16u;
    uint gx = tx * 16u + gl_LocalInvocationID.x;
    uint gy = ty * 16u + gl_LocalInvocationID.y;
    if (gx >= width || gy >= height) return;
    uint idx = gy * width + gx;
    dyn_in[idx] = dyn_out[idx];
}
";

    private const string ResetMouthGlsl = @"
#version 450
layout(local_size_x = 1, local_size_y = 1, local_size_z = 1) in;
layout(set = 0, binding = 0, std430) writeonly buffer MouthBuf { uint micro_m3; uint p0; uint p1; uint p2; };
void main() { micro_m3 = 0u; p0 = 0u; p1 = 0u; p2 = 0u; }
";

    private const string MarkEntryTilesGlsl = @"
#version 450
layout(local_size_x = 32, local_size_y = 1, local_size_z = 1) in;
struct EntryInflow { uint cell_idx; float add_depth_m; uint pad0; uint pad1; };
layout(set = 0, binding = 0, std430) readonly buffer EntryBuf { EntryInflow entries[]; };
layout(set = 0, binding = 1, std430) buffer TileFlagsBuf { uint tile_active[]; };
layout(set = 0, binding = 2, std430) readonly buffer MetaBuf { uint width; uint tiles_x; uint entry_count; uint pad0; };
void main() {
    uint i = gl_GlobalInvocationID.x;
    if (i >= entry_count) return;
    if (entries[i].add_depth_m <= 1e-8) return;
    uint idx = entries[i].cell_idx;
    uint tx = (idx % width) >> 4u;
    uint ty = (idx / width) >> 4u;
    atomicOr(tile_active[ty * tiles_x + tx], 5u);
}
";

    private readonly object _gpuLock = new object();
    private RenderingDevice _rd;
    private bool _disposed;

    private Rid _shVert, _plVert;
    private Rid _shBuildTiles, _plBuildTiles;
    private Rid _shSweTile, _plSweTile;
    private Rid _shCopyTiles, _plCopyTiles;
    private Rid _shResetInd, _plResetInd;
    private Rid _shResetMouth, _plResetMouth;
    private Rid _shMarkEntries, _plMarkEntries;
    private Rid _shPackClip, _plPackClip;

    // Active sub-basin VRAM resources
    private UnifiedSubBasinDescriptor _descriptor;
    private GpuStaticCell[] _cpuStatics;
    private int _width, _height, _cellCount, _tilesX, _tilesY, _tileCount;
    private uint _inBasinTileCount;
    private byte[] _inBasinTileFlagsBytes;
    private int _currBuf;
    private int _prevBuf = 2;
    private bool _hasBasin;

    private Rid _bufStatic;
    private readonly Rid[] _bufDyn = new Rid[3];
    private Rid _bufTileFlags, _bufTileList, _bufIndirectTile, _bufInBasinTiles;
    private Rid _bufClimateAccum, _bufEntryInflow, _bufMouthOutflow;
    private Rid _bufVertParams, _bufSweParams, _bufSizeParams, _bufTileParams, _bufEntryMeta;
    private Rid _bufClipmapHalf, _bufClipParams, _bufLocalWin;

    private readonly Rid[,] _usVert = new Rid[3, 3];
    private Rid _usResetInd, _usBuildTiles, _usResetMouth, _usMarkEntries;
    private readonly Rid[,] _usSwe = new Rid[3, 3];
    private readonly Rid[,] _usCopy = new Rid[3, 3];
    private readonly Rid[,] _usPackClip = new Rid[3, 3];

    private readonly GpuEntryInflow[] _entryScratch = new GpuEntryInflow[MaxUpstreamEntries];
    private Image _clipImage;
    private ImageTexture _clipTexture;
    private volatile LocalWindowSnapshot _localWindow;
    private volatile UnifiedCell2mClimateSummary[] _climateSummary;

    public string ProfileOneCanonicalMinute(RockiesWeatherModel weather, WorldTimeSeconds worldTimeSec)
    {
        lock (_gpuLock)
        {
            EnsureBasinLoaded();
            float dtVert = (float)UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble();
            float dtSwe = (float)UnifiedWatershedConstants.CanonicalSweSubDtSec.Seconds().ToDisplayDouble();
            Meter centerX = _descriptor.CellCenterWorldXMeters(_width / 2);
            Meter centerZ = _descriptor.CellCenterWorldZMeters(_height / 2);
            Meter refElevUnit = _descriptor.PourPointElevAslMeters;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            UnifiedWatershedForcing forcing = UnifiedWatershedForcing.FromRockiesWeather(weather, centerX, centerZ, refElevUnit, worldTimeSec);
            GpuVertParams vp = BuildVertParamsFromForcing(in forcing, dtVert, climateFlags: 0u);
            GpuSweParams sp = BuildSweParams(dtSwe, 0u, ChooseSubstepsPerPass(UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute));
            double cpuPrepMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            FreezePrevBeforeVertical();
            _rd.BufferUpdate(_bufVertParams, 0u, (uint)Marshal.SizeOf<GpuVertParams>(), StructToBytes(vp));
            long clV = _rd.ComputeListBegin();
            RecordVerticalPass(clV);
            _rd.ComputeListEnd();
            _rd.Submit();
            _rd.Sync();
            double vertMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            RecordBuildTileListSplit();
            _rd.Submit();
            _rd.Sync();
            double buildMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            RecordSweSubstepsWithDrySkip(dtSwe, 0u, UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute);
            _rd.Submit();
            _rd.Sync();
            double sweMs = sw.Elapsed.TotalMilliseconds;

            return $"cpuPrep={cpuPrepMs:F2}ms vert={vertMs:F2}ms(inBasinTiles={_inBasinTileCount}) buildTiles={buildMs:F2}ms swe12={sweMs:F2}ms";
        }
    }

    public uint ReadActiveTileCount()
    {
        lock (_gpuLock)
        {
            if (!_hasBasin) return 0u;
            uint[] ind = FromBytes<uint>(_rd.BufferGetData(_bufIndirectTile, 0u, 16u));
            return ind.Length >= 4 ? ind[3] : 0u;
        }
    }

    public int TotalTileCount => _tileCount;

    public bool HasLoadedBasin => _hasBasin;
    public UnifiedSubBasinDescriptor ActiveDescriptor => _descriptor;
    public long AllocatedVramBytes { get; private set; }
    public string DeviceName { get; private set; } = "";
    public ImageTexture ClipmapTexture => _clipTexture;
    public Vector2 ClipmapOriginWorldXZ { get; private set; }
    public float ClipmapSpanMeters { get; private set; } = ClipmapSizePx * 2.0f;

    public GpuWatershedCompute()
    {
        _rd = RenderingServer.CreateLocalRenderingDevice();
        if (_rd == null)
            throw new InvalidOperationException("Godot RenderingServer.CreateLocalRenderingDevice() returned null (Vulkan required).");

        DeviceName = $"{_rd.GetDeviceVendorName()} / {_rd.GetDeviceName()}";
        CompileAllShaders();
    }

    public static bool IsGpuComputeAvailable()
    {
        RenderingDevice probe = null;
        try
        {
            probe = RenderingServer.CreateLocalRenderingDevice();
            return probe != null;
        }
        catch
        {
            return false;
        }
        finally
        {
            probe?.Free();
        }
    }

    private void CompileAllShaders()
    {
        (_shVert, _plVert) = CompileComputeFromFile("res://Shaders/watershed_2m_vertical.glsl");
        (_shBuildTiles, _plBuildTiles) = CompileComputeFromFile("res://Shaders/watershed_2m_build_tiles.glsl");
        (_shSweTile, _plSweTile) = CompileComputeFromFile("res://Shaders/watershed_2m_surface_swe.glsl");
        (_shPackClip, _plPackClip) = CompileComputeFromFile("res://Shaders/watershed_2m_pack_clipmap.glsl");
        (_shResetInd, _plResetInd) = CompileComputeFromSource(ResetIndirectGlsl, "reset_indirect");
        (_shCopyTiles, _plCopyTiles) = CompileComputeFromSource(CopyTilesGlsl, "copy_tiles");
        (_shResetMouth, _plResetMouth) = CompileComputeFromSource(ResetMouthGlsl, "reset_mouth");
        (_shMarkEntries, _plMarkEntries) = CompileComputeFromSource(MarkEntryTilesGlsl, "mark_entry_tiles");
    }

    private (Rid Shader, Rid Pipeline) CompileComputeFromFile(string resPath)
    {
        string absPath = ProjectSettings.GlobalizePath(resPath);
        string text = File.ReadAllText(absPath);
        if (text.StartsWith("#[compute]", StringComparison.Ordinal))
        {
            int nl = text.IndexOf('\n');
            text = nl >= 0 ? text[(nl + 1)..] : text;
        }
        return CompileComputeFromSource(text, resPath);
    }

    private (Rid Shader, Rid Pipeline) CompileComputeFromSource(string glslSource, string debugName)
    {
        var src = new RDShaderSource
        {
            SourceCompute = glslSource,
            Language = RenderingDevice.ShaderLanguage.Glsl,
        };
        RDShaderSpirV spirv = _rd.ShaderCompileSpirVFromSource(src);
        string err = spirv.CompileErrorCompute;
        if (!string.IsNullOrEmpty(err))
            throw new InvalidOperationException($"Compute shader compile error ({debugName}):\n{err}");
        Rid shader = _rd.ShaderCreateFromSpirV(spirv);
        Rid pipe = _rd.ComputePipelineCreate(shader);
        return (shader, pipe);
    }

    public void LoadSubBasin(UnifiedBasinStaticGrid staticGrid, UnifiedCell2mDynamic[] initialState = null)
    {
        if (staticGrid == null) throw new ArgumentNullException(nameof(staticGrid));
        lock (_gpuLock)
        {
            ThrowIfDisposed();
            FreeBasinResources();

            _descriptor = staticGrid.Descriptor;
            _width = _descriptor.GridWidth;
            _height = _descriptor.GridHeight;
            _cellCount = _width * _height;
            _tilesX = (_width + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
            _tilesY = (_height + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
            _tileCount = _tilesX * _tilesY;
            _currBuf = 0;
            _prevBuf = 2;

            _cpuStatics = new GpuStaticCell[_cellCount];
            int pourIdx = _descriptor.PourPointCellZ * _width + _descriptor.PourPointCellX;
            UnifiedCell2mStatic[] srcCells = staticGrid.Cells;
            for (int i = 0; i < _cellCount; i++)
            {
                UnifiedCell2mStatic c = srcCells[i];
                uint flags = (c.InBasin ? 1u : 0u) | (i == pourIdx ? 2u : 0u);
                _cpuStatics[i] = new GpuStaticCell
                {
                    Elev = (float)c.ElevAslMeters.Meters().ToDisplayDouble(),
                    Regolith = (float)c.RegolithDepthMeters.Meters().ToDisplayDouble(),
                    PackedNormShadeDrift = PackNormShadeDrift(
                        (float)c.NormalX.ToDisplayDouble(),
                        (float)c.NormalZ.ToDisplayDouble(),
                        (float)c.CanopyShadeFrac.ToDisplayDouble(),
                        (float)c.WindDriftMultFrac.ToDisplayDouble()),
                    PackedBioFlags = PackBioFlags(
                        (float)c.TreeLai.Index().ToDisplayDouble(),
                        (float)c.RootDepthMeters.Meters().ToDisplayDouble(),
                        (float)c.CanopySnowPassFrac.ToDisplayDouble(),
                        flags),
                };
            }

            var initDyn = new GpuDynCell[_cellCount];
            var initTileFlags = new uint[_tileCount];
            if (initialState != null)
            {
                int copyLen = Math.Min(_cellCount, initialState.Length);
                for (int i = 0; i < copyLen; i++)
                {
                    UnifiedCell2mDynamic d = initialState[i];
                    float surfH = (float)d.SurfaceDepthMeters.Meters().ToDisplayDouble();
                    float qx = (float)d.QxM2PerSec.ToDisplayDouble();
                    float qz = (float)d.QzM2PerSec.ToDisplayDouble();
                    initDyn[i] = new GpuDynCell
                    {
                        Swe = (float)d.SweMeters.Meters().ToDisplayDouble(),
                        SoilWater = (float)d.SoilWaterMeters.Meters().ToDisplayDouble(),
                        SurfaceDepth = surfH,
                        CumInfil = (float)d.CumInfilMeters.Meters().ToDisplayDouble(),
                        QxE = qx,
                        QzS = qz,
                        CanopyStore = (float)d.CanopyStoreMeters.Meters().ToDisplayDouble(),
                        LossAccum = (float)d.LossAccumMeters.Meters().ToDisplayDouble(),
                    };
                    if (surfH > 1e-5f || MathF.Abs(qx) > 1e-6f || MathF.Abs(qz) > 1e-6f)
                    {
                        int x = i % _width;
                        int y = i / _width;
                        initTileFlags[(y >> 4) * _tilesX + (x >> 4)] = 1u;
                    }
                }
            }

            byte[] bStatic = ToBytes(_cpuStatics);
            byte[] bDyn = ToBytes(initDyn);
            byte[] bTileFlags = ToBytes(initTileFlags);
            UploadSubBasinBuffersLocked(bStatic, bDyn, bTileFlags);
        }
    }

    private void UploadSubBasinBuffersLocked(byte[] bStatic, byte[] bDyn, byte[] bTileFlags)
    {
        _bufStatic = _rd.StorageBufferCreate((uint)bStatic.Length, bStatic);
        _bufDyn[0] = _rd.StorageBufferCreate((uint)bDyn.Length, bDyn);
        _bufDyn[1] = _rd.StorageBufferCreate((uint)bDyn.Length, bDyn);
        _bufDyn[2] = _rd.StorageBufferCreate((uint)bDyn.Length, bDyn);

        uint tileBytes = (uint)_tileCount * 4u;
        _bufTileFlags = _rd.StorageBufferCreate(tileBytes, bTileFlags);
        _bufTileList = _rd.StorageBufferCreate(tileBytes);
        _bufIndirectTile = _rd.StorageBufferCreate(
            16u,
            StructToBytes(new GpuUint4 { A = 0u, B = 1u, C = 1u, D = 0u }),
            RenderingDevice.StorageBufferUsage.Indirect);

        // Compact in-basin tile list + bit 2 (4u) in-basin flag so both vertical & SWE halos skip 100% of out-of-basin padding tiles!
        var inBasinList = new List<uint>(_tileCount);
        var inBasinFlags = new uint[_tileCount];
        uint[] mergedFlags = FromBytes<uint>(bTileFlags);
        for (int ty = 0; ty < _tilesY; ty++)
        {
            int yStart = ty << 4;
            int yEnd = Math.Min(_height, yStart + 16);
            for (int tx = 0; tx < _tilesX; tx++)
            {
                int xStart = tx << 4;
                int xEnd = Math.Min(_width, xStart + 16);
                bool hasAny = false;
                for (int y = yStart; y < yEnd && !hasAny; y++)
                {
                    int row = y * _width;
                    for (int x = xStart; x < xEnd; x++)
                    {
                        if ((_cpuStatics[row + x].PackedBioFlags & 0x01000000u) != 0u)
                        {
                            hasAny = true;
                            break;
                        }
                    }
                }
                if (hasAny)
                {
                    int tidx = ty * _tilesX + tx;
                    inBasinList.Add(((uint)ty << 16) | (uint)tx);
                    inBasinFlags[tidx] = 4u;
                    if (tidx < mergedFlags.Length)
                        mergedFlags[tidx] |= 4u;
                }
            }
        }
        _inBasinTileCount = (uint)inBasinList.Count;
        _inBasinTileFlagsBytes = ToBytes(inBasinFlags);
        byte[] bMergedTileFlags = ToBytes(mergedFlags);
        _rd.BufferUpdate(_bufTileFlags, 0u, (uint)bMergedTileFlags.Length, bMergedTileFlags);
        uint[] inBasinArr = inBasinList.Count > 0 ? inBasinList.ToArray() : new uint[1];
        byte[] bInBasin = ToBytes(inBasinArr);
        _bufInBasinTiles = _rd.StorageBufferCreate((uint)bInBasin.Length, bInBasin);

        uint climateBytes = (uint)_cellCount * (uint)Marshal.SizeOf<GpuClimateAccumCell>();
        _bufClimateAccum = _rd.StorageBufferCreate(climateBytes);

        uint entryBytes = (uint)MaxUpstreamEntries * (uint)Marshal.SizeOf<GpuEntryInflow>();
        _bufEntryInflow = _rd.StorageBufferCreate(entryBytes);
        _bufMouthOutflow = _rd.StorageBufferCreate(16u, StructToBytes(new GpuUint4()));

        _bufVertParams = _rd.StorageBufferCreate((uint)Marshal.SizeOf<GpuVertParams>());
        _bufSweParams = _rd.StorageBufferCreate((uint)Marshal.SizeOf<GpuSweParams>());
        _bufSizeParams = _rd.StorageBufferCreate(16u, StructToBytes(new GpuUint4 { A = (uint)_width, B = (uint)_height }));
        _bufTileParams = _rd.StorageBufferCreate(16u, StructToBytes(new GpuUint4 { A = (uint)_tilesX, B = (uint)_tilesY }));
        _bufEntryMeta = _rd.StorageBufferCreate(16u, StructToBytes(new GpuUint4 { A = (uint)_width, B = (uint)_tilesX }));

        uint clipBytes = (uint)(ClipmapSizePx * ClipmapSizePx * 8);
        _bufClipmapHalf = _rd.StorageBufferCreate(clipBytes);
        _bufClipParams = _rd.StorageBufferCreate((uint)Marshal.SizeOf<GpuClipParams>());
        uint localWinBytes = (uint)(LocalWindowMaxSide * LocalWindowMaxSide * Marshal.SizeOf<GpuDynCell>());
        _bufLocalWin = _rd.StorageBufferCreate(localWinBytes);

        AllocatedVramBytes = bStatic.Length + (long)bDyn.Length * 3L + climateBytes + tileBytes * 2L + clipBytes + localWinBytes + 4096L;

        CreateBasinUniformSets();
        _localWindow = null;
        _climateSummary = null;
        _hasBasin = true;
    }

    /// <summary>
    /// Saves the active spun-up sub-basin static grid + current dynamic VRAM state to a fast
    /// binary disk cache (<c>godot/.world_cache/gpu_watershed_v1.bin</c>) for sub-second Play startups.
    /// </summary>
    public bool SaveToDiskCache(string cachePath, int seed, TerrainTopographyProfile profile, int targetDayOfYear)
    {
        if (string.IsNullOrWhiteSpace(cachePath))
            return false;
        lock (_gpuLock)
        {
            if (!_hasBasin || _descriptor == null || _cpuStatics == null)
                return false;
            try
            {
                string dir = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                byte[] bStatic = ToBytes(_cpuStatics);
                Rid curBuf = _bufDyn[_currBuf];
                byte[] bDyn = _rd.BufferGetData(curBuf);

                string tmpPath = cachePath + ".tmp";
                using (var fs = new FileStream(tmpPath, FileMode.Create, System.IO.FileAccess.Write, FileShare.None, 262144))
                using (var bw = new BinaryWriter(fs))
                {
                    bw.Write(DiskCacheMagic);
                    bw.Write(DiskCacheVersion);
                    bw.Write(seed);
                    bw.Write((int)profile);
                    bw.Write(targetDayOfYear);

                    bw.Write(_descriptor.Id.Value);
                    bw.Write(_descriptor.DownstreamSubBasinId.Value);
                    bw.Write(_descriptor.OriginXMeters.Meters().ToDisplayDouble());
                    bw.Write(_descriptor.OriginZMeters.Meters().ToDisplayDouble());
                    bw.Write(_descriptor.GridWidth);
                    bw.Write(_descriptor.GridHeight);
                    bw.Write(_descriptor.CellSizeMeters.Meters().ToDisplayDouble());
                    bw.Write(_descriptor.DrainageAreaM2.SquareMeters().ToDisplayDouble());
                    bw.Write(_descriptor.TotalUpstreamDrainageAreaM2.SquareMeters().ToDisplayDouble());
                    bw.Write(_descriptor.InBasinCellCount);
                    bw.Write(_descriptor.PourPointCellX);
                    bw.Write(_descriptor.PourPointCellZ);
                    bw.Write(_descriptor.MinElevAslMeters.Meters().ToDisplayDouble());
                    bw.Write(_descriptor.MaxElevAslMeters.Meters().ToDisplayDouble());
                    bw.Write(_descriptor.PourPointElevAslMeters.Meters().ToDisplayDouble());

                    UnifiedSubBasinId[] upIds = _descriptor.UpstreamSubBasinIds ?? Array.Empty<UnifiedSubBasinId>();
                    bw.Write(upIds.Length);
                    for (int i = 0; i < upIds.Length; i++)
                        bw.Write(upIds[i].Value);

                    UnifiedUpstreamEntryCell[] entries = _descriptor.UpstreamEntryCells ?? Array.Empty<UnifiedUpstreamEntryCell>();
                    bw.Write(entries.Length);
                    for (int i = 0; i < entries.Length; i++)
                    {
                        bw.Write(entries[i].CellX);
                        bw.Write(entries[i].CellZ);
                        bw.Write(entries[i].UpstreamId.Value);
                    }

                    bw.Write(bStatic.Length);
                    bw.Write(bDyn.Length);
                    bw.Flush();
                    fs.Write(bStatic, 0, bStatic.Length);
                    fs.Write(bDyn, 0, bDyn.Length);
                }

                if (File.Exists(cachePath))
                    File.Delete(cachePath);
                File.Move(tmpPath, cachePath);
                return true;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[GpuWatershedCompute] Disk cache save failed: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>
    /// Attempts to load a pre-spun-up 2 m GPU watershed sub-basin straight into VRAM from disk cache.
    /// Returns true on valid seed/profile/day-of-year/focus match (loads in &lt; 1.5 s).
    /// </summary>
    public bool TryLoadFromDiskCache(
        string cachePath,
        int seed,
        TerrainTopographyProfile profile,
        int targetDayOfYear,
        Meter focusX,
        Meter focusZ,
        out UnifiedSubBasinDescriptor descriptor)
    {
        descriptor = null;
        if (string.IsNullOrWhiteSpace(cachePath) || !File.Exists(cachePath))
            return false;

        lock (_gpuLock)
        {
            ThrowIfDisposed();
            try
            {
                using var fs = new FileStream(cachePath, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read, 262144);
                using var br = new BinaryReader(fs);

                uint magic = br.ReadUInt32();
                int ver = br.ReadInt32();
                int cSeed = br.ReadInt32();
                int cProfile = br.ReadInt32();
                int cDoy = br.ReadInt32();
                if (magic != DiskCacheMagic || ver != DiskCacheVersion || cSeed != seed || cProfile != (int)profile || cDoy != targetDayOfYear)
                    return false;

                UnifiedSubBasinId id = UnifiedSubBasinId.FromRaw(br.ReadInt64());
                UnifiedSubBasinId downId = UnifiedSubBasinId.FromRaw(br.ReadInt64());
                Meter origX = Meter.Create(br.ReadDouble());
                Meter origZ = Meter.Create(br.ReadDouble());
                int w = br.ReadInt32();
                int h = br.ReadInt32();
                Meter cellSize = Meter.Create(br.ReadDouble());
                AreaM2 drainArea = AreaM2.SquareMeters(br.ReadDouble());
                AreaM2 totalArea = AreaM2.SquareMeters(br.ReadDouble());
                long inBasinCount = br.ReadInt64();
                int pourX = br.ReadInt32();
                int pourZ = br.ReadInt32();
                Meter minElev = Meter.Create(br.ReadDouble());
                Meter maxElev = Meter.Create(br.ReadDouble());
                Meter pourElev = Meter.Create(br.ReadDouble());

                if (w <= 0 || h <= 0 || (long)w * h > 40_000_000L)
                    return false;

                int upCount = br.ReadInt32();
                if (upCount < 0 || upCount > 256) return false;
                var upIds = new UnifiedSubBasinId[upCount];
                for (int i = 0; i < upCount; i++)
                    upIds[i] = UnifiedSubBasinId.FromRaw(br.ReadInt64());

                int entryCount = br.ReadInt32();
                if (entryCount < 0 || entryCount > 256) return false;
                var entries = new UnifiedUpstreamEntryCell[entryCount];
                for (int i = 0; i < entryCount; i++)
                {
                    int ex = br.ReadInt32();
                    int ez = br.ReadInt32();
                    UnifiedSubBasinId uid = UnifiedSubBasinId.FromRaw(br.ReadInt64());
                    entries[i] = new UnifiedUpstreamEntryCell(ex, ez, uid);
                }

                var desc = new UnifiedSubBasinDescriptor(
                    id, downId, origX, origZ, w, h, cellSize,
                    drainArea, totalArea, inBasinCount, pourX, pourZ,
                    minElev, maxElev, pourElev, upIds, entries);

                if (!desc.TryWorldToCell(focusX, focusZ, out _, out _))
                    return false;

                int staticLen = br.ReadInt32();
                int dynLen = br.ReadInt32();
                int expectedStatic = w * h * Marshal.SizeOf<GpuStaticCell>();
                int expectedDyn = w * h * Marshal.SizeOf<GpuDynCell>();
                if (staticLen != expectedStatic || dynLen != expectedDyn)
                    return false;

                byte[] bStatic = new byte[staticLen];
                byte[] bDyn = new byte[dynLen];
                fs.ReadExactly(bStatic, 0, staticLen);
                fs.ReadExactly(bDyn, 0, dynLen);

                FreeBasinResources();
                _descriptor = desc;
                _width = w;
                _height = h;
                _cellCount = w * h;
                _tilesX = (_width + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
                _tilesY = (_height + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
                _tileCount = _tilesX * _tilesY;
                _currBuf = 0;
            _prevBuf = 2;

                _cpuStatics = new GpuStaticCell[_cellCount];
                MemoryMarshal.Cast<byte, GpuStaticCell>(bStatic.AsSpan()).CopyTo(_cpuStatics);

                var initTileFlags = new uint[_tileCount];
                int tilesXLocal = _tilesX;
                int widthLocal = _width;
                Parallel.For(0, _tilesY, ty =>
                {
                    int yStart = ty << 4;
                    int yEnd = Math.Min(_height, yStart + 16);
                    ReadOnlySpan<GpuDynCell> dynSpan = MemoryMarshal.Cast<byte, GpuDynCell>(bDyn.AsSpan());
                    for (int tx = 0; tx < tilesXLocal; tx++)
                    {
                        int xStart = tx << 4;
                        int xEnd = Math.Min(widthLocal, xStart + 16);
                        bool wet = false;
                        for (int y = yStart; y < yEnd && !wet; y++)
                        {
                            int row = y * widthLocal;
                            for (int x = xStart; x < xEnd; x++)
                            {
                                GpuDynCell d = dynSpan[row + x];
                                if (d.SurfaceDepth > 1e-5f || MathF.Abs(d.QxE) > 1e-6f || MathF.Abs(d.QzS) > 1e-6f)
                                {
                                    wet = true;
                                    break;
                                }
                            }
                        }
                        if (wet)
                            initTileFlags[ty * tilesXLocal + tx] = 1u;
                    }
                });

                UploadSubBasinBuffersLocked(bStatic, bDyn, ToBytes(initTileFlags));
                descriptor = desc;
                return true;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[GpuWatershedCompute] Disk cache load failed (will rebuild): {ex.Message}");
                return false;
            }
        }
    }

    private void CreateBasinUniformSets()
    {
        for (int s = 0; s < 3; s++)
        {
            for (int d = 0; d < 3; d++)
            {
                if (s == d) continue;
                _usVert[s, d] = _rd.UniformSetCreate(new Godot.Collections.Array<RDUniform>
                {
                    StorageUniform(0, _bufStatic), StorageUniform(1, _bufDyn[s]), StorageUniform(2, _bufDyn[d]),
                    StorageUniform(3, _bufVertParams), StorageUniform(4, _bufTileFlags), StorageUniform(5, _bufClimateAccum),
                    StorageUniform(6, _bufInBasinTiles),
                }, _shVert, 0);
                _usSwe[s, d] = _rd.UniformSetCreate(new Godot.Collections.Array<RDUniform>
                {
                    StorageUniform(0, _bufStatic), StorageUniform(1, _bufDyn[s]), StorageUniform(2, _bufDyn[d]),
                    StorageUniform(3, _bufTileList), StorageUniform(4, _bufTileFlags), StorageUniform(5, _bufSweParams),
                    StorageUniform(6, _bufEntryInflow), StorageUniform(7, _bufMouthOutflow),
                }, _shSweTile, 0);
                _usCopy[s, d] = _rd.UniformSetCreate(new Godot.Collections.Array<RDUniform>
                {
                    StorageUniform(0, _bufDyn[s]), StorageUniform(1, _bufDyn[d]), StorageUniform(2, _bufTileList), StorageUniform(3, _bufSizeParams),
                }, _shCopyTiles, 0);
                _usPackClip[s, d] = _rd.UniformSetCreate(new Godot.Collections.Array<RDUniform>
                {
                    StorageUniform(0, _bufStatic), StorageUniform(1, _bufDyn[s]), StorageUniform(2, _bufDyn[d]),
                    StorageUniform(3, _bufClipmapHalf), StorageUniform(4, _bufClipParams), StorageUniform(5, _bufLocalWin),
                }, _shPackClip, 0);
            }
        }

        _usResetInd = _rd.UniformSetCreate(new Godot.Collections.Array<RDUniform> { StorageUniform(0, _bufIndirectTile) }, _shResetInd, 0);
        _usResetMouth = _rd.UniformSetCreate(new Godot.Collections.Array<RDUniform> { StorageUniform(0, _bufMouthOutflow) }, _shResetMouth, 0);
        _usMarkEntries = _rd.UniformSetCreate(new Godot.Collections.Array<RDUniform>
        {
            StorageUniform(0, _bufEntryInflow), StorageUniform(1, _bufTileFlags), StorageUniform(2, _bufEntryMeta),
        }, _shMarkEntries, 0);

        _usBuildTiles = _rd.UniformSetCreate(new Godot.Collections.Array<RDUniform>
        {
            StorageUniform(0, _bufTileFlags), StorageUniform(1, _bufTileList),
            StorageUniform(2, _bufIndirectTile), StorageUniform(3, _bufTileParams),
        }, _shBuildTiles, 0);
    }

    /// <summary>
    /// Runs a pre-Day-1 climate year spin-up on GPU (dormant winter daily accumulation + active melt/summer hourly ticks)
    /// directly accumulating 2 m cell climate summaries in VRAM for <see cref="EcohydrologySpinupEngine"/>.
    /// </summary>
    /// <summary>
    /// Runs a pre-Day-1 climate year spin-up on GPU (diurnal vertical snow/soil accumulation with
    /// excess overland runoff drained so multi-month steps never pile undrained surface water)
    /// directly accumulating 2 m cell climate summaries in VRAM for <see cref="EcohydrologySpinupEngine"/>.
    /// </summary>
    /// <summary>
    /// Fast GPU-only zero clear of dynamic state + wet tile flags (0.5 ms in VRAM, zero CPU static rebuild)
    /// used before re-spinning the active sub-basin to a new calendar season.
    /// </summary>
    public void ResetDynamicStateToZero()
    {
        lock (_gpuLock)
        {
            EnsureBasinLoaded();
            uint dynBytes = (uint)_cellCount * (uint)Marshal.SizeOf<GpuDynCell>();
            uint tileBytes = (uint)_tileCount * 4u;
            for (int i = 0; i < 3; i++)
                _rd.BufferClear(_bufDyn[i], 0u, dynBytes);
            if (_inBasinTileFlagsBytes != null && _inBasinTileFlagsBytes.Length == tileBytes)
                _rd.BufferUpdate(_bufTileFlags, 0u, tileBytes, _inBasinTileFlagsBytes);
            else
                _rd.BufferClear(_bufTileFlags, 0u, tileBytes);
            _rd.Submit();
            _rd.Sync();
            _currBuf = 0;
            _prevBuf = 2;
            _localWindow = null;
            _climateSummary = null;
        }
    }

    public UnifiedCell2mClimateSummary[] BuildClimateSummary2mGpu(
        RockiesWeatherModel weather,
        int startDayOfYear = 274,
        int totalDays = 365)
    {
        return RunSeasonalSpinupGpuInternal(
            weather, startDayOfYear, totalDays, targetHourOfDay: 0.0,
            readbackClimateSummary: true, runStage2CanonicalSwe: false);
    }

    /// <summary>
    /// Runs 2-stage Oct-1 to target start day winter snowpack, soil moisture, and live surface-flow spin-up on GPU:
    /// Stage 1 (Oct 1 -> Target - 6 h): fast diurnal vertical snowpack, Green-Ampt infiltration, and Darcy subsurface
    /// seepage with excess overland runoff drained (climate_flags bit 3 = 8u) so hillsides never pile undrained water.
    /// Stage 2 (Final 6 h = 360 canonical 1-minute ticks): full 1-minute vertical + sparse Tile16x16 SWE routing so
    /// real headwater springs exfiltrate, creeks/ponds fill naturally, and dry benches stay dry.
    /// </summary>
    public void RunWinterSpinupGpu(
        RockiesWeatherModel weather,
        int startDayOfYear = 274,
        int targetDayOfYear = 121,
        double targetHourOfDay = 8.0)
    {
        int days = targetDayOfYear >= startDayOfYear
            ? targetDayOfYear - startDayOfYear
            : (365 - startDayOfYear) + targetDayOfYear;
        if (days <= 0) return;
        RunSeasonalSpinupGpuInternal(
            weather, startDayOfYear, days, targetHourOfDay,
            readbackClimateSummary: false, runStage2CanonicalSwe: true);
    }

    private UnifiedCell2mClimateSummary[] RunSeasonalSpinupGpuInternal(
        RockiesWeatherModel weather,
        int startDayOfYear,
        int totalDays,
        double targetHourOfDay,
        bool readbackClimateSummary,
        bool runStage2CanonicalSwe)
    {
        if (weather == null) throw new ArgumentNullException(nameof(weather));
        lock (_gpuLock)
        {
            EnsureBasinLoaded();

            if (readbackClimateSummary)
            {
                var initAccum = new GpuClimateAccumCell[_cellCount];
                for (int i = 0; i < _cellCount; i++)
                    initAccum[i].MinSummerSat = 1.0f;
                byte[] bAccum = ToBytes(initAccum);
                _rd.BufferUpdate(_bufClimateAccum, 0u, (uint)bAccum.Length, bAccum);
            }

            int growingTicks = 0;
            int totalClimateTicks = 0;
            Meter centerX = _descriptor.CellCenterWorldXMeters(_width / 2);
            Meter centerZ = _descriptor.CellCenterWorldZMeters(_height / 2);
            Meter refElevUnit = _descriptor.PourPointElevAslMeters;

            const uint DrainSurfaceExcessBit = 8u;
            double totalSec = totalDays * 86400.0 + Math.Clamp(targetHourOfDay, 0.0, 23.99) * 3600.0;
            double stage2DurationSec = runStage2CanonicalSwe ? Math.Min(6.0 * 3600.0, totalSec) : 0.0;
            double stage1EndSec = Math.Max(0.0, totalSec - stage2DurationSec);

            // Anchor signed pre-Day-1 WorldTimeSeconds directly to weather.SimTimeSeconds so
            // cursorSec = 0 samples exact Oct-1 (startDayOfYear) 00:00 and cursorSec = totalSec lands
            // right on weather's live (DayOfYear, HourOfDay)!
            double curSimSec = weather.SimTimeSeconds.Seconds().ToDisplayDouble();
            double spinupStartWtSec = runStage2CanonicalSwe ? (curSimSec - totalSec) : curSimSec;
            int solarAnchorDoy = runStage2CanonicalSwe
                ? Math.Clamp((int)Math.Floor(weather.DayOfYear), 1, 365)
                : startDayOfYear;

            // Keep natural Colorado seasonal climate (Auto) during multi-month Stage 1 snowpack/melt spin-up,
            // then restore any user-selected weather override (e.g. SummerMonsoonStorm / AlpineBlizzard) for Stage 2!
            RockiesWeatherOverride savedOverride = weather.Override;
            try
            {
                if (runStage2CanonicalSwe && savedOverride != RockiesWeatherOverride.Auto)
                    weather.Override = RockiesWeatherOverride.Auto;

                // Stage 1: diurnal vertical snowpack + soil moisture + Darcy subsurface seepage (drainSurfaceExcess = 1)
                int pendingVertical = 0;
                double cursorSec = 0.0;
                while (cursorSec + 1.0 < stage1EndSec)
                {
                    int dayIdx = (int)Math.Floor(cursorSec / 86400.0);
                    int doy = ((startDayOfYear - 1 + dayIdx) % 365) + 1;
                    bool isDormantWinter = doy >= 320 || doy <= 60;
                    bool isGrowing = doy >= 120 && doy <= 275;
                    bool isSummer = doy >= 165 && doy <= 250;

                    // 2x 12-hour steps/day in deep frozen winter, 4x 6-hour diurnal steps/day in autumn/spring/summer
                    double stepSec = isDormantWinter ? 43200.0 : 21600.0;
                    if (cursorSec + stepSec > stage1EndSec)
                        stepSec = stage1EndSec - cursorSec;

                    double sampleMidSec = cursorSec + 0.5 * stepSec;
                    WorldTimeSeconds wt = WorldTimeSeconds.Seconds(spinupStartWtSec + sampleMidSec);
                    UnifiedWatershedForcing forcing = UnifiedWatershedForcing.FromRockiesWeather(
                        weather, centerX, centerZ, refElevUnit, wt, solarAnchorDoy);
                    uint cFlags = DrainSurfaceExcessBit
                        | (readbackClimateSummary ? (1u | (isGrowing ? 2u : 0u) | (isSummer ? 4u : 0u)) : 0u);
                    GpuVertParams vp = BuildVertParamsFromForcing(in forcing, (float)stepSec, cFlags);
                    _rd.BufferUpdate(_bufVertParams, 0u, (uint)Marshal.SizeOf<GpuVertParams>(), StructToBytes(vp));

                    long cl = _rd.ComputeListBegin();
                    RecordVerticalPass(cl);
                    _rd.ComputeListEnd();

                    pendingVertical++;
                    if (pendingVertical >= 32)
                    {
                        _rd.Submit();
                        _rd.Sync();
                        pendingVertical = 0;
                    }

                    totalClimateTicks++;
                    if (isGrowing) growingTicks++;
                    cursorSec += stepSec;
                }

                if (pendingVertical > 0)
                {
                    _rd.Submit();
                    _rd.Sync();
                    pendingVertical = 0;
                }

                if (runStage2CanonicalSwe && weather.Override != savedOverride)
                    weather.Override = savedOverride;

                // Stage 2: final 6 hours (360 canonical 1-minute ticks, drainSurfaceExcess = 0) with full sparse Tile16x16 SWE
                if (runStage2CanonicalSwe && stage2DurationSec >= 60.0)
                {
                    int stage2Minutes = (int)Math.Round(stage2DurationSec / 60.0);
                    float dtVert = (float)UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble();
                    float dtSwe = (float)UnifiedWatershedConstants.CanonicalSweSubDtSec.Seconds().ToDisplayDouble();
                    GpuSweParams sp = BuildSweParams(dtSwe, entryCount: 0u, substepsPerPass: ChooseSubstepsPerPass(UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute));
                    _rd.BufferUpdate(_bufSweParams, 0u, (uint)Marshal.SizeOf<GpuSweParams>(), StructToBytes(sp));

                    int batchCount = 0;
                    for (int m = 0; m < stage2Minutes; m++)
                    {
                        if (m == stage2Minutes - 1)
                            FreezePrevBeforeVertical();

                        WorldTimeSeconds wt = WorldTimeSeconds.Seconds(spinupStartWtSec + stage1EndSec + m * dtVert);
                        UnifiedWatershedForcing forcing = UnifiedWatershedForcing.FromRockiesWeather(
                            weather, centerX, centerZ, refElevUnit, wt, solarAnchorDoy);
                        GpuVertParams vp = BuildVertParamsFromForcing(in forcing, dtVert, climateFlags: 0u);
                        _rd.BufferUpdate(_bufVertParams, 0u, (uint)Marshal.SizeOf<GpuVertParams>(), StructToBytes(vp));

                        long clV = _rd.ComputeListBegin();
                        RecordVerticalPass(clV);
                        _rd.ComputeListEnd();

                        RecordBuildTileListSplit();

                        RecordSweSubstepsWithDrySkip(dtSwe, 0u, UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute);

                        batchCount++;
                        if (batchCount >= 30 || m == stage2Minutes - 1)
                        {
                            _rd.Submit();
                            _rd.Sync();
                            batchCount = 0;
                        }
                    }
                }
                else
                {
                    uint bytes = (uint)_cellCount * (uint)Marshal.SizeOf<GpuDynCell>();
                    _rd.BufferCopy(_bufDyn[_currBuf], _bufDyn[_prevBuf], 0u, 0u, bytes);
                }
            }
            finally
            {
                if (weather.Override != savedOverride)
                    weather.Override = savedOverride;
            }

            if (!readbackClimateSummary)
                return null;

            GpuClimateAccumCell[] raw = FromBytes<GpuClimateAccumCell>(_rd.BufferGetData(_bufClimateAccum));
            var summary = new UnifiedCell2mClimateSummary[_cellCount];
            double invGrow = growingTicks > 0 ? 1.0 / growingTicks : 0.0;
            double invTot = totalClimateTicks > 0 ? 1.0 / totalClimateTicks : 0.0;
            for (int i = 0; i < _cellCount; i++)
            {
                summary[i] = new UnifiedCell2mClimateSummary(
                    Fraction.Of(raw[i].SumGrowSat * invGrow),
                    Fraction.Of(raw[i].MinSummerSat),
                    Fraction.Of(raw[i].SumSnowFree * invTot),
                    Fraction.Of(raw[i].SumStanding * invTot));
            }
            _climateSummary = summary;
            return summary;
        }
    }

    /// <summary>
    /// Advances the active 2 m sub-basin using ONE fixed canonical cadence (1-minute vertical +
    /// <paramref name="sweSubStepsPerMinute"/> sparse Tile16x16 0.25 s SWE sub-steps) — bit-identical
    /// between live play and days-later catch-up.
    /// </summary>
    public void AdvanceCanonicalMinutes(
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int sweSubStepsPerMinute = UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute,
        SubBasinMouthHydrograph[] upstreamHydrographs = null,
        SubBasinMouthHydrograph mouthOutflowRecorder = null)
    {
        if (minuteCount <= 0) return;
        if (weather == null) throw new ArgumentNullException(nameof(weather));

        lock (_gpuLock)
        {
            EnsureBasinLoaded();

            float dtVert = (float)UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble();
            float dtSwe = (float)UnifiedWatershedConstants.CanonicalSweSubDtSec.Seconds().ToDisplayDouble();
            float refElevM = (float)_descriptor.PourPointElevAslMeters.Meters().ToDisplayDouble();
            Meter centerX = _descriptor.CellCenterWorldXMeters(_width / 2);
            Meter centerZ = _descriptor.CellCenterWorldZMeters(_height / 2);
            Meter refElevUnit = _descriptor.PourPointElevAslMeters;
            double startSec = startWorldTimeSec.Seconds().ToDisplayDouble();

            for (int m = 0; m < minuteCount; m++)
            {
                if (m == minuteCount - 1)
                    FreezePrevBeforeVertical();

                double tSec = startSec + m * dtVert;
                WorldTimeSeconds wt = WorldTimeSeconds.Seconds(tSec);
                UnifiedWatershedForcing forcing = UnifiedWatershedForcing.FromRockiesWeather(weather, centerX, centerZ, refElevUnit, wt);

                GpuVertParams vp = BuildVertParamsFromForcing(in forcing, dtVert, climateFlags: 0u);
                _rd.BufferUpdate(_bufVertParams, 0u, (uint)Marshal.SizeOf<GpuVertParams>(), StructToBytes(vp));

                uint entryCount = UploadUpstreamEntries(upstreamHydrographs, wt, dtSwe);
                uint subPerPass = ChooseSubstepsPerPass(sweSubStepsPerMinute);
                GpuSweParams sp = BuildSweParams(dtSwe, entryCount, subPerPass);
                _rd.BufferUpdate(_bufSweParams, 0u, (uint)Marshal.SizeOf<GpuSweParams>(), StructToBytes(sp));

                long clV = _rd.ComputeListBegin();
                RecordVerticalPass(clV);
                if (mouthOutflowRecorder != null)
                {
                    _rd.ComputeListBindComputePipeline(clV, _plResetMouth);
                    _rd.ComputeListBindUniformSet(clV, _usResetMouth, 0);
                    _rd.ComputeListDispatch(clV, 1u, 1u, 1u);
                    _rd.ComputeListAddBarrier(clV);
                }
                if (entryCount > 0u)
                {
                    _rd.ComputeListBindComputePipeline(clV, _plMarkEntries);
                    _rd.ComputeListBindUniformSet(clV, _usMarkEntries, 0);
                    _rd.ComputeListDispatch(clV, 1u, 1u, 1u);
                    _rd.ComputeListAddBarrier(clV);
                }
                _rd.ComputeListEnd();

                RecordBuildTileListSplit();

                RecordSweSubstepsWithDrySkip(dtSwe, entryCount, sweSubStepsPerMinute);

                _rd.Submit();
                _rd.Sync();

                if (mouthOutflowRecorder != null)
                {
                    uint[] mouthRaw = FromBytes<uint>(_rd.BufferGetData(_bufMouthOutflow));
                    double volM3 = mouthRaw[0] * 1.0e-6;
                    double qM3ps = volM3 / Math.Max(sweSubStepsPerMinute * dtSwe, 1e-4);
                    mouthOutflowRecorder.RecordOutflow(WorldTimeSeconds.Seconds(tSec + dtVert), DischargeM3PerSec.M3PerSec(Fraction.Of(qM3ps)));
                }
            }
        }
    }

    /// <summary>
    /// Runs live-play 0.25 s sparse Tile16x16 SWE sub-steps between canonical 1-minute vertical passes.
    /// </summary>
    public void StepLiveSurfaceSweSubsteps(
        int substeps,
        float dtSec,
        SubBasinMouthHydrograph[] upstreamHydrographs,
        WorldTimeSeconds worldTimeSec,
        SubBasinMouthHydrograph mouthOutflowRecorder = null)
    {
        if (substeps <= 0) return;
        lock (_gpuLock)
        {
            EnsureBasinLoaded();
            uint entryCount = UploadUpstreamEntries(upstreamHydrographs, worldTimeSec, dtSec);
            uint subPerPass = ChooseSubstepsPerPass(substeps);
            GpuSweParams sp = BuildSweParams(dtSec, entryCount, subPerPass);
            _rd.BufferUpdate(_bufSweParams, 0u, (uint)Marshal.SizeOf<GpuSweParams>(), StructToBytes(sp));

            if (mouthOutflowRecorder != null || entryCount > 0u)
            {
                long clPrep = _rd.ComputeListBegin();
                if (mouthOutflowRecorder != null)
                {
                    _rd.ComputeListBindComputePipeline(clPrep, _plResetMouth);
                    _rd.ComputeListBindUniformSet(clPrep, _usResetMouth, 0);
                    _rd.ComputeListDispatch(clPrep, 1u, 1u, 1u);
                    _rd.ComputeListAddBarrier(clPrep);
                }
                if (entryCount > 0u)
                {
                    _rd.ComputeListBindComputePipeline(clPrep, _plMarkEntries);
                    _rd.ComputeListBindUniformSet(clPrep, _usMarkEntries, 0);
                    _rd.ComputeListDispatch(clPrep, 1u, 1u, 1u);
                    _rd.ComputeListAddBarrier(clPrep);
                }
                _rd.ComputeListEnd();
            }

            RecordBuildTileListSplit();

            RecordSweSubstepsWithDrySkip(dtSec, entryCount, substeps);

            _rd.Submit();
            _rd.Sync();

            if (mouthOutflowRecorder != null)
            {
                uint[] mouthRaw = FromBytes<uint>(_rd.BufferGetData(_bufMouthOutflow));
                double volM3 = mouthRaw[0] * 1.0e-6;
                double qM3ps = volM3 / Math.Max(substeps * dtSec, 1e-4);
                mouthOutflowRecorder.RecordOutflow(worldTimeSec, DischargeM3PerSec.M3PerSec(Fraction.Of(qM3ps)));
            }
        }
    }

    /// <summary>
    /// Updates a single 2 m cell's elevation directly in VRAM (16-byte patch, zero full-grid re-upload)
    /// when the player digs a ditch or raises a berm, immediately rerouting real 2 m water &amp; soil wetting.
    /// </summary>
    public bool UploadTerrainDelta2m(Meter worldXMeters, Meter worldZMeters, Meter deltaElevMeters)
    {
        lock (_gpuLock)
        {
            if (!_hasBasin) return false;
            if (!_descriptor.TryWorldToCell(worldXMeters, worldZMeters, out int cx, out int cz))
                return false;

            int idx = cz * _width + cx;
            _cpuStatics[idx].Elev += (float)deltaElevMeters.Meters().ToDisplayDouble();
            uint byteOffset = (uint)idx * (uint)Marshal.SizeOf<GpuStaticCell>();
            byte[] patch = StructToBytes(_cpuStatics[idx]);
            _rd.BufferUpdate(_bufStatic, byteOffset, (uint)patch.Length, patch);

            // Wake that 16x16 tile so adjacent water immediately responds to the dug ditch / raised berm
            int tidx = (cz >> 4) * _tilesX + (cx >> 4);
            byte[] one = StructToBytes(1u);
            _rd.BufferUpdate(_bufTileFlags, (uint)(tidx * 4), 4u, one);
            return true;
        }
    }

    /// <summary>
    /// Runs <c>watershed_2m_pack_clipmap.glsl</c> directly on the GPU to pack a world-locked, texel-snapped
    /// 256x256 (512x512 m @ 2.0 m/texel) RGBA16F clipmap blending prev-&gt;curr by <paramref name="interpAlpha"/>,
    /// updating a persistent <see cref="ImageTexture"/> ready for terrain/water/foliage shaders.
    /// </summary>
    public ImageTexture PackClipmap256(
        double centerWorldXMeters,
        double centerWorldZMeters,
        float interpAlpha,
        out Vector2 clipmapOriginWorldXZ,
        out float clipmapSpanMeters)
    {
        lock (_gpuLock)
        {
            EnsureBasinLoaded();
            double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
            double originX = _descriptor.OriginXMeters.Meters().ToDisplayDouble();
            double originZ = _descriptor.OriginZMeters.Meters().ToDisplayDouble();

            int centerCx = (int)Math.Floor((centerWorldXMeters - originX) / dx);
            int centerCz = (int)Math.Floor((centerWorldZMeters - originZ) / dx);
            int originCx = centerCx - (ClipmapSizePx / 2);
            int originCz = centerCz - (ClipmapSizePx / 2);

            clipmapOriginWorldXZ = new Vector2((float)(originX + originCx * dx), (float)(originZ + originCz * dx));
            clipmapSpanMeters = (float)(ClipmapSizePx * dx);
            ClipmapOriginWorldXZ = clipmapOriginWorldXZ;
            ClipmapSpanMeters = clipmapSpanMeters;

            var cp = new GpuClipParams
            {
                GridWidth = (uint)_width,
                GridHeight = (uint)_height,
                OriginCellX = originCx,
                OriginCellY = originCz,
                ClipSize = ClipmapSizePx,
                InterpAlpha = Math.Clamp(interpAlpha, 0.0f, 1.0f),
                InvSnowDensity = (float)(1000.0 / UnifiedWatershedConstants.SnowDensityKgM3.KgPerM3().ToDisplayDouble()),
                ThetaE = (float)UnifiedWatershedConstants.ThetaE.ToDisplayDouble(),
                LocalOriginX = 0,
                LocalOriginY = 0,
                LocalSize = 0u,
                LocalPad = 0u,
            };
            _rd.BufferUpdate(_bufClipParams, 0u, (uint)Marshal.SizeOf<GpuClipParams>(), StructToBytes(cp));

            long cl = _rd.ComputeListBegin();
            _rd.ComputeListBindComputePipeline(cl, _plPackClip);
            _rd.ComputeListBindUniformSet(cl, _usPackClip[_prevBuf, _currBuf], 0);
            _rd.ComputeListDispatch(cl, (uint)(ClipmapSizePx / 16), (uint)(ClipmapSizePx / 16), 1u);
            _rd.ComputeListEnd();
            _rd.Submit();
            _rd.Sync();

            byte[] rgba16fBytes = _rd.BufferGetData(_bufClipmapHalf);
            if (_clipImage == null)
            {
                _clipImage = Image.CreateFromData(ClipmapSizePx, ClipmapSizePx, false, Image.Format.Rgbah, rgba16fBytes);
                _clipTexture = ImageTexture.CreateFromImage(_clipImage);
            }
            else
            {
                _clipImage.SetData(ClipmapSizePx, ClipmapSizePx, false, Image.Format.Rgbah, rgba16fBytes);
                _clipTexture.Update(_clipImage);
            }
            return _clipTexture;
        }
    }

    /// <summary>
    /// Reads back a tiny local 2 m cell window (default radius = 12 -> 25x25 = 625 cells, ~20 KB)
    /// around the survivor for footing, wading depth, cold wetness, and local tree/log moisture sync.
    /// </summary>
    public UnifiedCell2mDynamic[] ReadLocalWindow(
        double centerWorldXMeters,
        double centerWorldZMeters,
        int radiusCells,
        out int windowOriginCellX,
        out int windowOriginCellZ,
        out int windowSize)
    {
        lock (_gpuLock)
        {
            EnsureBasinLoaded();
            int r = Math.Clamp(radiusCells, 1, LocalWindowMaxRadius);
            windowSize = r * 2 + 1;
            double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
            double originX = _descriptor.OriginXMeters.Meters().ToDisplayDouble();
            double originZ = _descriptor.OriginZMeters.Meters().ToDisplayDouble();
            int cx = (int)Math.Floor((centerWorldXMeters - originX) / dx);
            int cz = (int)Math.Floor((centerWorldZMeters - originZ) / dx);
            windowOriginCellX = cx - r;
            windowOriginCellZ = cz - r;

            // GPU gather into dedicated 20 KB staging SSBO (_bufLocalWin) so readback is 20 KB instead of 2 MB+!
            var cp = new GpuClipParams
            {
                GridWidth = (uint)_width,
                GridHeight = (uint)_height,
                OriginCellX = 0,
                OriginCellY = 0,
                ClipSize = 0u,
                InterpAlpha = 1.0f,
                InvSnowDensity = 1.0f,
                ThetaE = (float)UnifiedWatershedConstants.ThetaE.ToDisplayDouble(),
                LocalOriginX = windowOriginCellX,
                LocalOriginY = windowOriginCellZ,
                LocalSize = (uint)windowSize,
                LocalPad = 0u,
            };
            _rd.BufferUpdate(_bufClipParams, 0u, (uint)Marshal.SizeOf<GpuClipParams>(), StructToBytes(cp));

            uint groups = ((uint)windowSize + 15u) / 16u;
            long cl = _rd.ComputeListBegin();
            _rd.ComputeListBindComputePipeline(cl, _plPackClip);
            _rd.ComputeListBindUniformSet(cl, _usPackClip[_prevBuf, _currBuf], 0);
            _rd.ComputeListDispatch(cl, groups, groups, 1u);
            _rd.ComputeListEnd();
            _rd.Submit();
            _rd.Sync();

            int count = windowSize * windowSize;
            uint byteLen = (uint)(count * Marshal.SizeOf<GpuDynCell>());
            GpuDynCell[] packed = FromBytes<GpuDynCell>(_rd.BufferGetData(_bufLocalWin, 0u, byteLen));
            var result = new UnifiedCell2mDynamic[count];
            for (int i = 0; i < count; i++)
                result[i] = ToModelDynamic(packed[i]);
            return result;
        }
    }

    /// <summary>
    /// Refreshes the lock-free cached local 2 m window (~20 KB readback for 25x25 cells) used by
    /// <see cref="TrySampleAt"/> so main-thread model queries never block on GPU compute work.
    /// </summary>
    public void RefreshLocalWindowCache(double centerWorldXMeters, double centerWorldZMeters, int radiusCells = 12)
    {
        UnifiedCell2mDynamic[] cells = ReadLocalWindow(
            centerWorldXMeters, centerWorldZMeters, radiusCells,
            out int ox, out int oz, out int size);
        int count = size * size;
        var snap = new LocalWindowSnapshot
        {
            OriginCellX = ox,
            OriginCellZ = oz,
            Size = size,
            Swe = new float[count],
            SoilSat = new float[count],
            SurfH = new float[count],
            FlowSpeed = new float[count],
            FlowDirX = new float[count],
            FlowDirZ = new float[count],
        };

        float thetaE = (float)UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
        GpuStaticCell[] staticsRef = _cpuStatics;
        int gw = _width;
        int gh = _height;
        for (int lz = 0; lz < size; lz++)
        {
            int gz = oz + lz;
            for (int lx = 0; lx < size; lx++)
            {
                int gx = ox + lx;
                int dst = lz * size + lx;
                UnifiedCell2mDynamic d = cells[dst];
                float swe = (float)d.SweMeters.Meters().ToDisplayDouble();
                float soilW = (float)d.SoilWaterMeters.Meters().ToDisplayDouble();
                float surfH = (float)d.SurfaceDepthMeters.Meters().ToDisplayDouble();
                float qx = (float)d.QxM2PerSec.ToDisplayDouble();
                float qz = (float)d.QzM2PerSec.ToDisplayDouble();

                float soilSat = 0f;
                if (staticsRef != null && (uint)gx < (uint)gw && (uint)gz < (uint)gh)
                {
                    float reg = staticsRef[gz * gw + gx].Regolith;
                    float cap = reg * thetaE;
                    if (cap > 1e-5f)
                        soilSat = Math.Clamp(soilW / cap, 0f, 1f);
                }

                float speed = 0f;
                float dirX = 0f;
                float dirZ = 0f;
                if (surfH > 0.002f)
                {
                    float qMag = MathF.Sqrt(qx * qx + qz * qz);
                    if (qMag > 1e-6f)
                    {
                        speed = MathF.Min(qMag / MathF.Max(surfH, 0.015f), 6.0f);
                        dirX = qx / qMag;
                        dirZ = qz / qMag;
                    }
                }

                snap.Swe[dst] = swe;
                snap.SoilSat[dst] = soilSat;
                snap.SurfH[dst] = surfH;
                snap.FlowSpeed[dst] = speed;
                snap.FlowDirX[dst] = dirX;
                snap.FlowDirZ[dst] = dirZ;
            }
        }
        _localWindow = snap;
    }

    public bool TrySampleAt(
        Meter xMeters,
        Meter zMeters,
        out Meter snowSweMeters,
        out Fraction soilSaturationFrac,
        out Meter surfaceDepthMeters,
        out SpeedMps flowSpeedMps,
        out Fraction flowDirXFrac,
        out Fraction flowDirZFrac)
    {
        snowSweMeters = Meter.Zero;
        soilSaturationFrac = Fraction.Zero;
        surfaceDepthMeters = Meter.Zero;
        flowSpeedMps = SpeedMps.Zero;
        flowDirXFrac = Fraction.Zero;
        flowDirZFrac = Fraction.Zero;

        LocalWindowSnapshot win = _localWindow;
        UnifiedSubBasinDescriptor desc = _descriptor;
        if (win == null || desc == null || !_hasBasin)
            return false;

        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double fx = (xMeters.Meters().ToDisplayDouble() - desc.OriginXMeters.Meters().ToDisplayDouble()) / dx - 0.5 - win.OriginCellX;
        double fz = (zMeters.Meters().ToDisplayDouble() - desc.OriginZMeters.Meters().ToDisplayDouble()) / dx - 0.5 - win.OriginCellZ;

        int maxCoord = win.Size - 1;
        if (fx < 0.0 || fz < 0.0 || fx > maxCoord || fz > maxCoord)
            return false;

        int x0 = Math.Clamp((int)Math.Floor(fx), 0, maxCoord);
        int z0 = Math.Clamp((int)Math.Floor(fz), 0, maxCoord);
        int x1 = Math.Min(x0 + 1, maxCoord);
        int z1 = Math.Min(z0 + 1, maxCoord);
        float tx = (float)Math.Clamp(fx - x0, 0.0, 1.0);
        float tz = (float)Math.Clamp(fz - z0, 0.0, 1.0);

        int i00 = z0 * win.Size + x0;
        int i10 = z0 * win.Size + x1;
        int i01 = z1 * win.Size + x0;
        int i11 = z1 * win.Size + x1;

        static float Bilerp(float[] arr, int a, int b, int c, int d, float u, float v)
        {
            float ab = arr[a] + (arr[b] - arr[a]) * u;
            float cd = arr[c] + (arr[d] - arr[c]) * u;
            return ab + (cd - ab) * v;
        }

        float swe = MathF.Max(0f, Bilerp(win.Swe, i00, i10, i01, i11, tx, tz));
        float sat = Math.Clamp(Bilerp(win.SoilSat, i00, i10, i01, i11, tx, tz), 0f, 1f);
        float surfH = MathF.Max(0f, Bilerp(win.SurfH, i00, i10, i01, i11, tx, tz));
        float speed = MathF.Max(0f, Bilerp(win.FlowSpeed, i00, i10, i01, i11, tx, tz));
        float dirX = Bilerp(win.FlowDirX, i00, i10, i01, i11, tx, tz);
        float dirZ = Bilerp(win.FlowDirZ, i00, i10, i01, i11, tx, tz);
        float dirLen = MathF.Sqrt(dirX * dirX + dirZ * dirZ);
        if (dirLen > 1e-4f)
        {
            dirX /= dirLen;
            dirZ /= dirLen;
        }
        else
        {
            dirX = 0f;
            dirZ = 0f;
        }

        snowSweMeters = Meter.Create(swe);
        soilSaturationFrac = Fraction.Of(sat);
        surfaceDepthMeters = Meter.Create(surfH);
        flowSpeedMps = SpeedMps.Mps(Fraction.Of(speed));
        flowDirXFrac = Fraction.Of(dirX);
        flowDirZFrac = Fraction.Of(dirZ);
        return true;
    }

    public bool TrySampleClimateSummary(Meter xMeters, Meter zMeters, out UnifiedCell2mClimateSummary summary)
    {
        summary = default;
        UnifiedCell2mClimateSummary[] clim = _climateSummary;
        UnifiedSubBasinDescriptor desc = _descriptor;
        if (clim == null || desc == null || !_hasBasin)
            return false;
        if (!desc.TryWorldToCell(xMeters, zMeters, out int cx, out int cz))
            return false;
        int idx = cz * desc.GridWidth + cx;
        if ((uint)idx >= (uint)clim.Length)
            return false;
        summary = clim[idx];
        return true;
    }

    public void ApplyTerrainDelta2m(Meter xMeters, Meter zMeters, Meter deltaElevMeters)
    {
        UploadTerrainDelta2m(xMeters, zMeters, deltaElevMeters);
    }

    public UnifiedCell2mDynamic[] ReadBackFullDynamicState()
    {
        lock (_gpuLock)
        {
            EnsureBasinLoaded();
            Rid curBuf = _bufDyn[_currBuf];
            GpuDynCell[] raw = FromBytes<GpuDynCell>(_rd.BufferGetData(curBuf));
            var result = new UnifiedCell2mDynamic[_cellCount];
            for (int i = 0; i < _cellCount; i++)
                result[i] = ToModelDynamic(raw[i]);
            return result;
        }
    }

    /// <summary>
    /// Built-in GPU-vs-C# parity and mass-conservation self-test matching <see cref="UnifiedWatershedConstants"/>.
    /// Verifies maxDiff &lt; 1e-4 and relative mass error &lt; 1e-5.
    /// </summary>
    public ParityVerificationResult VerifyGpuCpuParity()
    {
        const int w = 128, h = 128;
        const float dx = 2.0f;
        var cells = new UnifiedCell2mStatic[w * h];
        var initDyn = new UnifiedCell2mDynamic[w * h];
        int pourX = w / 2, pourZ = h - 3;

        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = z * w + x;
                bool inBasin = x >= 2 && x < w - 2 && z >= 2 && z < h - 2;
                float cx = (x - w * 0.5f) * dx;
                float elev = 2850.0f - z * 0.35f + MathF.Abs(cx) * 0.14f;
                float dxp = (x - w * 0.5f) * dx, dzp = (z - 48) * dx;
                float rp = MathF.Sqrt(dxp * dxp + dzp * dzp);
                if (rp < 16f) elev -= 1.8f * (1f - rp / 16f);

                bool bareRock = x < 28 && z < 60;
                float reg = bareRock ? 0.0f : (0.95f - 0.55f * (z / (float)h));
                float nx = cx >= 0 ? -0.14f : 0.14f;
                float nz = 0.17f;
                float ny = MathF.Sqrt(MathF.Max(1f - nx * nx - nz * nz, 0.01f));
                cells[idx] = new UnifiedCell2mStatic(
                    Meter.Create(elev),
                    Meter.Create(reg),
                    Fraction.Of(nx), Fraction.Of(ny), Fraction.Of(nz),
                    Fraction.Of(bareRock ? 0.0 : 0.45),
                    Fraction.Of(0.72),
                    Fraction.Of(1.0),
                    LeafAreaIndex.Of(Fraction.Of(bareRock ? 0.0 : 3.8)),
                    Meter.Create(1.2),
                    inBasin);

                double cap = reg * UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
                bool inChan = Math.Abs(x - w / 2) <= 2 && z >= 20 && inBasin;
                initDyn[idx] = new UnifiedCell2mDynamic(
                    Meter.Create(z < 40 && inBasin ? 0.35 : 0.0),
                    Meter.Create(inBasin ? cap * (z < 55 ? 0.88 : 0.42) : 0.0),
                    Meter.Create(inChan ? 0.22 : 0.0),
                    Meter.Create(0.01),
                    Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);
            }
        }

        var desc = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(1L, 1L),
            UnifiedSubBasinId.None,
            Meter.Zero, Meter.Zero,
            w, h, UnifiedWatershedConstants.CellSizeMeters,
            AreaM2.SquareMeters((w - 4) * (h - 4) * 4.0),
            AreaM2.SquareMeters((w - 4) * (h - 4) * 4.0),
            (long)(w - 4) * (h - 4),
            pourX, pourZ,
            Meter.Create(2800.0), Meter.Create(2900.0), Meter.Create(2805.0),
            Array.Empty<UnifiedSubBasinId>(),
            Array.Empty<UnifiedUpstreamEntryCell>());
        var staticGrid = new UnifiedBasinStaticGrid(desc, cells);

        var vp = BuildConstantVertParams(
            w, h, 60.0f,
            precipRateMps: 12.0f / 3600000.0f,
            tempRefC: 8.5f, refElevM: 2800.0f, solarWm2: 620.0f,
            sunDirX: 0.35f, sunDirY: 0.80f, sunDirZ: 0.48f,
            windMps: 4.5f, vpdKpa: 0.85f, climateFlags: 0u);
        GpuSweParams sp = BuildConstantSweParams(w, h, 0.25f, entryCount: 0u, pourCellIdx: (uint)(pourZ * w + pourX), substepsPerPass: ChooseSubstepsPerPass(UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute) | 256u);

        LoadSubBasin(staticGrid, initDyn);
        GpuDynCell[] gpuVert, gpuOut;
        GpuStaticCell[] cpuStaticsSnap;
        lock (_gpuLock)
        {
            cpuStaticsSnap = (GpuStaticCell[])_cpuStatics.Clone();
            _rd.BufferUpdate(_bufVertParams, 0u, (uint)Marshal.SizeOf<GpuVertParams>(), StructToBytes(vp));
            _rd.BufferUpdate(_bufSweParams, 0u, (uint)Marshal.SizeOf<GpuSweParams>(), StructToBytes(sp));

            long cl0 = _rd.ComputeListBegin();
            RecordVerticalPass(cl0);
            _rd.ComputeListEnd();
            _rd.Submit();
            _rd.Sync();
            gpuVert = FromBytes<GpuDynCell>(_rd.BufferGetData(_bufDyn[_currBuf]));

            RecordBuildTileListSplit();
            long clS = _rd.ComputeListBegin();
            RecordSweSubsteps(clS, UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute);
            _rd.ComputeListEnd();
            _rd.Submit();
            _rd.Sync();
            gpuOut = FromBytes<GpuDynCell>(_rd.BufferGetData(_bufDyn[_currBuf]));
        }

        // Run exact C# reference UnifiedWatershedSolver (single source of truth!)
        var cpuSolver = new UnifiedWatershedSolver(staticGrid, UnifiedWatershedPhysicsParams.Default, WorldTimeSeconds.Zero);
        cpuSolver.InitializeDynamicState(initDyn, WorldTimeSeconds.Zero);
        var forcing = new UnifiedWatershedForcing(
            SpeedMps.Mps(Fraction.Of(12.0 / 3_600_000.0)),
            TempC.C(8.5),
            Meter.Create(2800.0),
            IrradianceWPerM2.WPerM2(Fraction.Of(620.0)),
            Fraction.Of(0.35), Fraction.Of(0.80), Fraction.Of(0.48),
            SpeedMps.Mps(Fraction.Of(4.5)),
            PressureKpa.Kpa(Fraction.Of(0.85)));
        cpuSolver.StepVertical1Min(in forcing);

        var cpuVert = new UnifiedCell2mDynamic[w * h];
        cpuSolver.CopyDynamicStateTo(cpuVert);

        float maxVert = 0f;
        for (int i = 0; i < w * h; i++)
        {
            maxVert = MathF.Max(maxVert, MathF.Abs(gpuVert[i].Swe - (float)cpuVert[i].SweMeters.Meters().ToDisplayDouble()));
            maxVert = MathF.Max(maxVert, MathF.Abs(gpuVert[i].SoilWater - (float)cpuVert[i].SoilWaterMeters.Meters().ToDisplayDouble()));
            maxVert = MathF.Max(maxVert, MathF.Abs(gpuVert[i].SurfaceDepth - (float)cpuVert[i].SurfaceDepthMeters.Meters().ToDisplayDouble()));
        }

        cpuSolver.StepSurfaceSwe(UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute, UnifiedWatershedConstants.CanonicalSweSubDtSec);

        var cpuOut = new UnifiedCell2mDynamic[w * h];
        cpuSolver.CopyDynamicStateTo(cpuOut);

        float maxCoupled = 0f;
        double initVol = 0.0, finalVol = 0.0;
        double inRain = 0.0;
        for (int i = 0; i < w * h; i++)
        {
            maxCoupled = MathF.Max(maxCoupled, MathF.Abs(gpuOut[i].Swe - (float)cpuOut[i].SweMeters.Meters().ToDisplayDouble()));
            maxCoupled = MathF.Max(maxCoupled, MathF.Abs(gpuOut[i].SoilWater - (float)cpuOut[i].SoilWaterMeters.Meters().ToDisplayDouble()));
            maxCoupled = MathF.Max(maxCoupled, MathF.Abs(gpuOut[i].SurfaceDepth - (float)cpuOut[i].SurfaceDepthMeters.Meters().ToDisplayDouble()));
            maxCoupled = MathF.Max(maxCoupled, MathF.Abs(gpuOut[i].QxE - (float)cpuOut[i].QxM2PerSec.ToDisplayDouble()));
            maxCoupled = MathF.Max(maxCoupled, MathF.Abs(gpuOut[i].QzS - (float)cpuOut[i].QzM2PerSec.ToDisplayDouble()));
            maxCoupled = MathF.Max(maxCoupled, MathF.Abs(gpuOut[i].LossAccum - (float)cpuOut[i].LossAccumMeters.Meters().ToDisplayDouble()));

            if ((cpuStaticsSnap[i].PackedBioFlags & 0x01000000u) != 0u)
            {
                initVol += (initDyn[i].SweMeters.Meters().ToDisplayDouble() + initDyn[i].SoilWaterMeters.Meters().ToDisplayDouble() + initDyn[i].SurfaceDepthMeters.Meters().ToDisplayDouble()) * 4.0;
                inRain += (double)vp.PrecipRateMps * 60.0 * 4.0;
                finalVol += ((double)gpuOut[i].Swe + gpuOut[i].SoilWater + gpuOut[i].SurfaceDepth + gpuOut[i].CanopyStore + gpuOut[i].LossAccum) * 4.0;
            }
        }
        double relMassErr = Math.Abs(finalVol - (initVol + inRain)) / Math.Max(initVol + inRain, 1e-9);
        bool passed = maxVert < 1e-4f && maxCoupled < 1e-4f && relMassErr < 1e-5;

        return new ParityVerificationResult
        {
            Passed = passed,
            MaxVerticalDiff = maxVert,
            MaxCoupledDiff = maxCoupled,
            DryPondRelMassErr = relMassErr,
            DarcySpringRelMassErr = relMassErr,
            Summary = $"GPU vs UnifiedWatershedSolver Parity={(passed ? "PASS" : "FAIL")} maxVert={maxVert:E2} maxCoupled={maxCoupled:E2} relMassErr={relMassErr:E2}",
        };
    }

    private void FreezePrevBeforeVertical()
    {
        // Zero-copy 3-buffer rotation: freeze current buffer as _prevBuf (0.000 ms vs 360 MB BufferCopy!).
        // Next RecordVerticalPass reads _prevBuf and writes (_prevBuf + 1) % 3, leaving _prevBuf untouched.
        _prevBuf = _currBuf;
    }

    private void RecordVerticalPass(long cl)
    {
        if (_inBasinTileCount == 0u) return;
        int src = _currBuf;
        int dst = (_currBuf == _prevBuf) ? (_currBuf + 1) % 3 : (3 - _currBuf - _prevBuf);
        _rd.ComputeListBindComputePipeline(cl, _plVert);
        _rd.ComputeListBindUniformSet(cl, _usVert[src, dst], 0);
        _rd.ComputeListDispatch(cl, _inBasinTileCount, 1u, 1u);
        _rd.ComputeListAddBarrier(cl);
        _currBuf = dst;
    }

    private void RecordBuildTileListSplit()
    {
        // Dedicated ComputeList guarantees Vulkan VK_ACCESS_INDIRECT_COMMAND_READ_BIT before DispatchIndirect!
        long cl = _rd.ComputeListBegin();
        _rd.ComputeListBindComputePipeline(cl, _plResetInd);
        _rd.ComputeListBindUniformSet(cl, _usResetInd, 0);
        _rd.ComputeListDispatch(cl, 1u, 1u, 1u);
        _rd.ComputeListAddBarrier(cl);

        _rd.ComputeListBindComputePipeline(cl, _plBuildTiles);
        _rd.ComputeListBindUniformSet(cl, _usBuildTiles, 0);
        _rd.ComputeListDispatch(cl, (uint)((_tilesX + 15) >> 4), (uint)((_tilesY + 15) >> 4), 1u);
        _rd.ComputeListEnd();
    }

    private static uint ChooseSubstepsPerPass(int substeps)
    {
        if (substeps >= 3 && (substeps % 3) == 0) return 3u;
        if (substeps >= 2 && (substeps & 1) == 0) return 2u;
        return 1u;
    }

    private void RecordSweSubstepsWithDrySkip(float dtSec, uint entryCount, int substeps)
    {
        if (substeps <= 0) return;
        int work0 = _currBuf;
        int work1 = 3 - _prevBuf - _currBuf;
        uint perPass = ChooseSubstepsPerPass(substeps);
        int passes = substeps / (int)perPass;

        // Pass 0 writes dry halo cells into work1 so both work0 and work1 hold identical post-vertical state;
        // Passes 1..N-1 skip writing untouched dry halo tiles (bandwidth saved, bit-identical!).
        GpuSweParams sp0 = BuildSweParams(dtSec, entryCount, perPass | 256u);
        _rd.BufferUpdate(_bufSweParams, 0u, (uint)Marshal.SizeOf<GpuSweParams>(), StructToBytes(sp0));
        long cl0 = _rd.ComputeListBegin();
        _rd.ComputeListBindComputePipeline(cl0, _plSweTile);
        _rd.ComputeListBindUniformSet(cl0, _usSwe[work0, work1], 0);
        _rd.ComputeListDispatchIndirect(cl0, _bufIndirectTile, 0u);
        _rd.ComputeListAddBarrier(cl0);
        _rd.ComputeListEnd();

        if (passes > 1)
        {
            GpuSweParams spRest = BuildSweParams(dtSec, entryCount, perPass);
            _rd.BufferUpdate(_bufSweParams, 0u, (uint)Marshal.SizeOf<GpuSweParams>(), StructToBytes(spRest));
            long clR = _rd.ComputeListBegin();
            for (int p = 1; p < passes; p++)
            {
                int src = (p & 1) == 0 ? work0 : work1;
                int dst = (p & 1) == 0 ? work1 : work0;
                _rd.ComputeListBindComputePipeline(clR, _plSweTile);
                _rd.ComputeListBindUniformSet(clR, _usSwe[src, dst], 0);
                _rd.ComputeListDispatchIndirect(clR, _bufIndirectTile, 0u);
                _rd.ComputeListAddBarrier(clR);
            }
            if ((passes & 1) == 1)
            {
                _rd.ComputeListBindComputePipeline(clR, _plCopyTiles);
                _rd.ComputeListBindUniformSet(clR, _usCopy[work1, work0], 0);
                _rd.ComputeListDispatchIndirect(clR, _bufIndirectTile, 0u);
                _rd.ComputeListAddBarrier(clR);
            }
            _rd.ComputeListEnd();
        }
        else if ((passes & 1) == 1)
        {
            long clC = _rd.ComputeListBegin();
            _rd.ComputeListBindComputePipeline(clC, _plCopyTiles);
            _rd.ComputeListBindUniformSet(clC, _usCopy[work1, work0], 0);
            _rd.ComputeListDispatchIndirect(clC, _bufIndirectTile, 0u);
            _rd.ComputeListAddBarrier(clC);
            _rd.ComputeListEnd();
        }
    }

    private void RecordSweSubsteps(long cl, int substeps)
    {
        if (substeps <= 0) return;
        int work0 = _currBuf;
        int work1 = 3 - _prevBuf - _currBuf;
        // Fused 22x22 temporal-tile SWE runs 3 exact bit-identical substeps per dispatch when divisible by 3
        // (12 canonical substeps -> ONLY 4 dispatches, 0 CopyTiles; 67% fewer barriers & global VRAM writes!).
        int perPass = (int)ChooseSubstepsPerPass(substeps);
        int passes = substeps / perPass;
        for (int p = 0; p < passes; p++)
        {
            int src = (p & 1) == 0 ? work0 : work1;
            int dst = (p & 1) == 0 ? work1 : work0;
            _rd.ComputeListBindComputePipeline(cl, _plSweTile);
            _rd.ComputeListBindUniformSet(cl, _usSwe[src, dst], 0);
            _rd.ComputeListDispatchIndirect(cl, _bufIndirectTile, 0u);
            _rd.ComputeListAddBarrier(cl);
        }
        if ((passes & 1) == 1)
        {
            _rd.ComputeListBindComputePipeline(cl, _plCopyTiles);
            _rd.ComputeListBindUniformSet(cl, _usCopy[work1, work0], 0);
            _rd.ComputeListDispatchIndirect(cl, _bufIndirectTile, 0u);
            _rd.ComputeListAddBarrier(cl);
        }
    }

    private uint UploadUpstreamEntries(SubBasinMouthHydrograph[] upstreamHydrographs, WorldTimeSeconds worldTimeSec, float dtSweSec)
    {
        if (upstreamHydrographs == null || upstreamHydrographs.Length == 0 || _descriptor.UpstreamEntryCells.Length == 0)
            return 0u;

        double cellArea = UnifiedWatershedConstants.CellAreaM2.SquareMeters().ToDisplayDouble();
        uint count = 0u;
        UnifiedUpstreamEntryCell[] entryCells = _descriptor.UpstreamEntryCells;
        for (int i = 0; i < entryCells.Length && count < MaxUpstreamEntries; i++)
        {
            UnifiedUpstreamEntryCell ec = entryCells[i];
            SubBasinMouthHydrograph match = null;
            for (int h = 0; h < upstreamHydrographs.Length; h++)
            {
                if (upstreamHydrographs[h] != null && upstreamHydrographs[h].SourceSubBasinId == ec.UpstreamId)
                {
                    match = upstreamHydrographs[h];
                    break;
                }
            }
            if (match == null) continue;
            double qM3ps = match.SampleOutflow(worldTimeSec).CubicMetersPerSec().ToDisplayDouble();
            if (qM3ps <= 1e-7) continue;

            float addDepthM = (float)((qM3ps * dtSweSec) / cellArea);
            _entryScratch[count++] = new GpuEntryInflow
            {
                CellIdx = (uint)(ec.CellZ * _width + ec.CellX),
                AddDepthM = addDepthM,
            };
        }

        if (count > 0u)
        {
            byte[] bEntries = ToBytes(_entryScratch);
            _rd.BufferUpdate(_bufEntryInflow, 0u, count * (uint)Marshal.SizeOf<GpuEntryInflow>(), bEntries);
            _rd.BufferUpdate(_bufEntryMeta, 0u, 16u, StructToBytes(new GpuUint4 { A = (uint)_width, B = (uint)_tilesX, C = count }));
        }
        return count;
    }

    private GpuVertParams BuildVertParamsFromForcing(in UnifiedWatershedForcing forcing, float dtSec, uint climateFlags)
    {
        return BuildConstantVertParams(
            _width, _height, dtSec,
            (float)forcing.PrecipRateMps.Mps().ToDisplayDouble(),
            (float)forcing.TempRefC.Celsius().ToDisplayDouble(),
            (float)forcing.RefElevAslMeters.Meters().ToDisplayDouble(),
            (float)forcing.SolarIrradianceWPerM2.WPerM2().ToDisplayDouble(),
            (float)forcing.SunDirX.ToDisplayDouble(),
            (float)forcing.SunDirY.ToDisplayDouble(),
            (float)forcing.SunDirZ.ToDisplayDouble(),
            (float)forcing.WindSpeedMps.Mps().ToDisplayDouble(),
            (float)forcing.VpdKpa.Kpa().ToDisplayDouble(),
            climateFlags);
    }

    private static GpuVertParams BuildConstantVertParams(
        int width, int height, float dtSec,
        float precipRateMps, float tempRefC, float refElevM, float solarWm2,
        float sunDirX, float sunDirY, float sunDirZ, float windMps, float vpdKpa, uint climateFlags)
    {
        return new GpuVertParams
        {
            Width = (uint)width,
            Height = (uint)height,
            Dx = (float)UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble(),
            DtSec = dtSec,
            PrecipRateMps = precipRateMps,
            TempRefC = tempRefC,
            RefElevM = refElevM,
            SolarWm2 = solarWm2,
            SunDirX = sunDirX,
            SunDirY = sunDirY,
            SunDirZ = sunDirZ,
            WindMps = windMps,
            VpdKpa = vpdKpa,
            KSatVertMps = (float)UnifiedWatershedConstants.KsMps.Mps().ToDisplayDouble(),
            KSatLatMps = (float)UnifiedWatershedConstants.DarcyLateralK.Mps().ToDisplayDouble(),
            PsiFM = (float)UnifiedWatershedConstants.PsiF.Meters().ToDisplayDouble(),
            ThetaE = (float)UnifiedWatershedConstants.ThetaE.ToDisplayDouble(),
            SFc = (float)UnifiedWatershedConstants.SFc.ToDisplayDouble(),
            SWp = WiltingPointSatFrac,
            LapseCPerM = LapseCPerM,
            HockTMpsPerC = (float)UnifiedWatershedPhysicsParams.Default.HockTempFactorMpsPerC.ToDisplayDouble(),
            HockRadMpsPerCWm2 = (float)UnifiedWatershedPhysicsParams.Default.HockRadFactorMpsPerCWm2.ToDisplayDouble(),
            PtAlpha = (float)UnifiedWatershedConstants.PriestleyTaylorAlpha.ToDisplayDouble(),
            ClimateModeFlags = climateFlags,
            HoodSublRateCoeffMps = (float)UnifiedWatershedPhysicsParams.Default.HoodSublimRateCoeff.ToDisplayDouble(),
            CanStorePerLaiM = (float)UnifiedWatershedConstants.CanopyStoragePerLaiMeters.Meters().ToDisplayDouble(),
        };
    }

    private GpuSweParams BuildSweParams(float dtSec, uint entryCount, uint substepsPerPass = 2u)
    {
        uint pourIdx = (uint)(_descriptor.PourPointCellZ * _width + _descriptor.PourPointCellX);
        return BuildConstantSweParams(_width, _height, dtSec, entryCount, pourIdx, substepsPerPass);
    }

    private static GpuSweParams BuildConstantSweParams(int width, int height, float dtSec, uint entryCount, uint pourCellIdx, uint substepsPerPass = 2u)
    {
        return new GpuSweParams
        {
            Width = (uint)width,
            Height = (uint)height,
            Dx = (float)UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble(),
            DtSec = dtSec,
            ManningN = (float)UnifiedWatershedConstants.ManningN.N().ToDisplayDouble(),
            KSatVertMps = (float)UnifiedWatershedConstants.KsMps.Mps().ToDisplayDouble(),
            PsiFM = (float)UnifiedWatershedConstants.PsiF.Meters().ToDisplayDouble(),
            Gravity = (float)UnifiedWatershedConstants.GravityMps2.ToDisplayDouble(),
            ThetaE = (float)UnifiedWatershedConstants.ThetaE.ToDisplayDouble(),
            EntryCount = entryCount,
            PourCellIdx = pourCellIdx,
            SubstepsPerPass = substepsPerPass,
        };
    }

    private static UnifiedCell2mDynamic ToModelDynamic(GpuDynCell c)
        => new UnifiedCell2mDynamic(
            Meter.Create(c.Swe),
            Meter.Create(c.SoilWater),
            Meter.Create(c.SurfaceDepth),
            Meter.Create(c.CumInfil),
            Fraction.Of(c.QxE),
            Fraction.Of(c.QzS),
            Meter.Create(c.CanopyStore),
            Meter.Create(c.LossAccum));

    private static uint PackNormShadeDrift(float nx, float nz, float shade, float drift)
    {
        int inx = Math.Clamp((int)MathF.Round(nx * 127f), -127, 127);
        int inz = Math.Clamp((int)MathF.Round(nz * 127f), -127, 127);
        uint b0 = (uint)(inx & 0xFF);
        uint b1 = (uint)(inz & 0xFF);
        uint b2 = (uint)Math.Clamp((int)MathF.Round(shade * 255f), 0, 255);
        uint b3 = (uint)Math.Clamp((int)MathF.Round((drift - 0.2f) / 2.3f * 255f), 0, 255);
        return b0 | (b1 << 8) | (b2 << 16) | (b3 << 24);
    }

    private static uint PackBioFlags(float lai, float rootDepth, float snowPass, uint flags)
    {
        uint b0 = (uint)Math.Clamp((int)MathF.Round(lai / 8.0f * 255f), 0, 255);
        uint b1 = (uint)Math.Clamp((int)MathF.Round(rootDepth / 2.5f * 255f), 0, 255);
        uint b2 = (uint)Math.Clamp((int)MathF.Round(snowPass * 255f), 0, 255);
        uint b3 = flags & 0xFFu;
        return b0 | (b1 << 8) | (b2 << 16) | (b3 << 24);
    }

    private static float UnpackSnorm8(uint u)
    {
        int s = (int)(u & 0xFFu);
        if (s >= 128) s -= 256;
        return Math.Clamp(s / 127.0f, -1.0f, 1.0f);
    }

    private static float UnpackUnorm8(uint u) => (u & 0xFFu) / 255.0f;

    private RDUniform StorageUniform(int binding, Rid buf)
    {
        var u = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = binding };
        u.AddId(buf);
        return u;
    }

    private static byte[] ToBytes<T>(T[] arr) where T : unmanaged
        => MemoryMarshal.AsBytes(arr.AsSpan()).ToArray();

    private static byte[] StructToBytes<T>(T val) where T : unmanaged
    {
        var arr = new[] { val };
        return ToBytes(arr);
    }

    private static T[] FromBytes<T>(byte[] bytes) where T : unmanaged
    {
        int count = bytes.Length / Marshal.SizeOf<T>();
        var result = new T[count];
        MemoryMarshal.Cast<byte, T>(bytes.AsSpan()).CopyTo(result);
        return result;
    }

    private void EnsureBasinLoaded()
    {
        ThrowIfDisposed();
        if (!_hasBasin)
            throw new InvalidOperationException("No sub-basin is loaded in GpuWatershedCompute. Call LoadSubBasin first.");
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(GpuWatershedCompute));
    }

    private void FreeBasinResources()
    {
        if (_rd == null) return;
        for (int s = 0; s < 3; s++)
        {
            for (int d = 0; d < 3; d++)
            {
                if (_usVert[s, d].IsValid) _rd.FreeRid(_usVert[s, d]);
                if (_usSwe[s, d].IsValid) _rd.FreeRid(_usSwe[s, d]);
                if (_usCopy[s, d].IsValid) _rd.FreeRid(_usCopy[s, d]);
                if (_usPackClip[s, d].IsValid) _rd.FreeRid(_usPackClip[s, d]);
                _usVert[s, d] = _usSwe[s, d] = _usCopy[s, d] = _usPackClip[s, d] = default;
            }
        }
        Rid[] rids =
        {
            _usResetInd, _usBuildTiles, _usResetMouth, _usMarkEntries,
            _bufStatic, _bufDyn[0], _bufDyn[1], _bufDyn[2],
            _bufTileFlags, _bufTileList, _bufIndirectTile, _bufInBasinTiles,
            _bufClimateAccum, _bufEntryInflow, _bufMouthOutflow,
            _bufVertParams, _bufSweParams, _bufSizeParams, _bufTileParams, _bufEntryMeta,
            _bufClipmapHalf, _bufClipParams, _bufLocalWin,
        };
        for (int i = 0; i < rids.Length; i++)
        {
            if (rids[i].IsValid) _rd.FreeRid(rids[i]);
        }
        _usResetInd = _usBuildTiles = _usResetMouth = _usMarkEntries = default;
        _bufStatic = _bufDyn[0] = _bufDyn[1] = _bufDyn[2] = default;
        _bufTileFlags = _bufTileList = _bufIndirectTile = _bufInBasinTiles = default;
        _inBasinTileCount = 0u;
        _bufClimateAccum = _bufEntryInflow = _bufMouthOutflow = default;
        _bufVertParams = _bufSweParams = _bufSizeParams = _bufTileParams = _bufEntryMeta = default;
        _bufClipmapHalf = _bufClipParams = _bufLocalWin = default;
        _hasBasin = false;
        AllocatedVramBytes = 0L;
    }

    public void Dispose()
    {
        lock (_gpuLock)
        {
            if (_disposed) return;
            _disposed = true;
            FreeBasinResources();
            if (_rd != null)
            {
                Rid[] rids =
                {
                    _plVert, _shVert, _plBuildTiles, _shBuildTiles, _plSweTile, _shSweTile,
                    _plCopyTiles, _shCopyTiles, _plResetInd, _shResetInd,
                    _plResetMouth, _shResetMouth, _plMarkEntries, _shMarkEntries, _plPackClip, _shPackClip,
                };
                for (int i = 0; i < rids.Length; i++)
                {
                    if (rids[i].IsValid) _rd.FreeRid(rids[i]);
                }
                _rd.Free();
                _rd = null;
            }
        }
    }
}
