using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

/// <summary>
/// Production standalone Vulkan GPU compute host (Silk.NET.Vulkan + Shaderc) for the
/// Unified 2 m Full-Watershed Hydrology Engine.
/// - Owns a dedicated background thread (<c>Watershed2m-GPU</c>) that creates and exclusively uses its
///   own <see cref="VulkanComputeDevice"/> (zero cross-thread Vulkan calls, zero VRAM leaks, zero main-thread
///   sync stalls during live play).
/// - Supports multi-subbasin VRAM residency (active sub-basin + all overlapping solved sub-basins within
///   the <c>Real Trees &amp; Real Water</c> radius, bounded by a configurable VRAM cap) and composites ALL
///   overlapping resident sub-basins seamlessly into the shared 512 m RGBA16F clipmap and 50 m local window.
/// - Preserves strict Vulkan indirect-dispatch barrier rules: BufIndirectTile is NEVER bound
///   as SHADER_READ inside any indirectly-dispatched ComputeList.
/// </summary>
public sealed class GpuWatershedCompute : IDisposable, IUnified2mHydrologySource
{
    public const int ClipmapSizePx = 256; // 256 x 256 @ 2.0 m/texel = 512 x 512 m world-locked clipmap
    public const int LocalWindowMaxRadius = 12; // 25 x 25 = 625 cells x 32 B = 20 KB staging readback
    public const int LocalWindowMaxSide = LocalWindowMaxRadius * 2 + 1;
    public const int MaxUpstreamEntries = 32;
    public const uint DiskCacheMagic = 0x4D534757u; // "MSGW"
    public const int DiskCacheVersion = 5;
    public const long DefaultMaxResidentVramBytes = 2_500_000_000L; // 2.5 GB VRAM cap for Infinite radius

    private const float LapseCPerM = 0.0065f;
    private const float WiltingPointSatFrac = 0.095f / 0.412f; // Rawls et al. (1983) sandy loam (0.230583)

    public sealed class LiveClipmapSnapshot
    {
        public long Revision { get; init; }
        public byte[] Rgba16fBytes { get; init; } = Array.Empty<byte>();
        public Vector2 OriginWorldXZ { get; init; }
        public float SpanMeters { get; init; }
        public int CompositedBasinCount { get; init; }
        public int ResidentBasinCount { get; init; }
        public double LastTickMs { get; init; }
    }

    private sealed class LocalWindowSnapshot
    {
        public double OriginWorldX;
        public double OriginWorldZ;
        public int Size;
        public float[] Swe = Array.Empty<float>();
        public float[] SoilSat = Array.Empty<float>();
        public float[] SurfH = Array.Empty<float>();
        public float[] BedAsl = Array.Empty<float>();
        public float[] FlowSpeed = Array.Empty<float>();
        public float[] FlowDirX = Array.Empty<float>();
        public float[] FlowDirZ = Array.Empty<float>();
    }

    private sealed class ResidentSubBasin
    {
        public UnifiedSubBasinDescriptor Descriptor = null!;
        public GpuStaticCell[] CpuStatics = null!;
        public double OriginX;
        public double OriginZ;
        public double MaxX;
        public double MaxZ;
        public int Width;
        public int Height;
        public int CellCount;
        public int TilesX;
        public int TilesY;
        public int TileCount;
        public uint InBasinTileCount;
        public byte[] InBasinTileFlagsBytes = null!;
        public int CurrBuf;
        public int PrevBuf = 2;
        public long VramBytes;
        public long LastCanonicalMinute = long.MinValue;

        public VulkanComputeDevice.GpuBuffer? BufStatic;
        public readonly VulkanComputeDevice.GpuBuffer?[] BufDyn = new VulkanComputeDevice.GpuBuffer?[3];
        public VulkanComputeDevice.GpuBuffer? BufTileFlags, BufTileList, BufIndirectTile, BufInBasinTiles;
        public VulkanComputeDevice.GpuBuffer? BufClimateAccum, BufEntryInflow, BufMouthOutflow;
        public VulkanComputeDevice.GpuBuffer? BufVertParams, BufSweParams, BufSizeParams, BufTileParams, BufEntryMeta, BufClipParams;

        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] UsVert = new VulkanComputeDevice.GpuDescriptorSet?[3, 3];
        public VulkanComputeDevice.GpuDescriptorSet? UsResetInd, UsBuildTiles, UsResetMouth, UsMarkEntries;
        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] UsSwe = new VulkanComputeDevice.GpuDescriptorSet?[3, 3];
        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] UsCopy = new VulkanComputeDevice.GpuDescriptorSet?[3, 3];
        public readonly VulkanComputeDevice.GpuDescriptorSet?[,] UsPackClip = new VulkanComputeDevice.GpuDescriptorSet?[3, 3];

        public bool OverlapsWorldBox(double minX, double maxX, double minZ, double maxZ)
            => OriginX < maxX && MaxX > minX && OriginZ < maxZ && MaxZ > minZ;

        public double DistanceSqToPoint(double wx, double wz)
        {
            double dx = wx < OriginX ? (OriginX - wx) : (wx > MaxX ? (wx - MaxX) : 0.0);
            double dz = wz < OriginZ ? (OriginZ - wz) : (wz > MaxZ ? (wz - MaxZ) : 0.0);
            return dx * dx + dz * dz;
        }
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
        public float HoodSublBaseMpsPerKpa;
        public float CanStorePerLaiM;
        public float HoodSublWindCoeff;
        public float HoodSublMaxRateMps;
        public float RelHumidityFrac;
        public float PadExtra0;
        public float PadExtra1;
        public float PadExtra2;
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

    public sealed class GpuInvariantResult
    {
        public bool Passed { get; set; }
        public double RelMassErr { get; set; }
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

    public struct CoalescedLiveRequest
    {
        public Meter PlayerX;
        public Meter PlayerZ;
        public double WorldX;
        public double WorldZ;
        public float InterpAlpha;
        public int DeltaMinutes;
        public long StartMinuteForTick;
        public bool SyncResidents;
        public bool DoWindow;
        public bool DoClip;
        public float LiveWaterRadiusMeters;
        public int TargetDayOfYear;
        public double CurrentHour;
        public int EpochDayOfYear;
        public double EpochHour;
        public double CurrentSimSec;
        public RockiesWeatherOverride WeatherOverride;
        public bool BypassCache;
        public TerrainField Terrain;
    }

    private sealed class SyncWorkItem
    {
        public readonly Action Work;
        public readonly ManualResetEventSlim Done;
        public ExceptionDispatchInfo? Captured;

        public SyncWorkItem(Action work, ManualResetEventSlim done)
        {
            Work = work;
            Done = done;
        }
    }

    private static readonly byte[] s_clipmapSentinelClearBytes = BuildClipmapSentinelBytes();

    private static byte[] BuildClipmapSentinelBytes()
    {
        // IEEE-754 binary16 -1.0f = 0xBC00 (little-endian: 0x00, 0xBC), G/B/A = 0.0f.
        // Marks uncovered clipmap texels so terrain shaders fall back to u_snow_lut_tex without erasing winter snow.
        var bytes = new byte[ClipmapSizePx * ClipmapSizePx * 8];
        for (int i = 0; i < bytes.Length; i += 8)
            bytes[i + 1] = 0xBC;
        return bytes;
    }

    // Dedicated GPU worker thread & prioritized queues synchronized with _disposed and _wakeEvent under _queueLock
    private readonly Thread _gpuThread;
    private readonly ManualResetEventSlim _initReady = new ManualResetEventSlim(false);
    private readonly ManualResetEventSlim _wakeEvent = new ManualResetEventSlim(false);
    private readonly object _queueLock = new object();
    private readonly Queue<SyncWorkItem> _syncQueue = new Queue<SyncWorkItem>();
    private readonly Queue<Action> _bgQueue = new Queue<Action>();
    private bool _hasPendingLiveRequest;
    private CoalescedLiveRequest _pendingLiveRequest;
    private Action<CoalescedLiveRequest>? _pendingLiveHandler;
    private ExceptionDispatchInfo? _initError;
    private volatile ExceptionDispatchInfo? _backgroundFault;
    private int _disposed;

    // Exclusive to Watershed2m-GPU thread
    private VulkanComputeDevice? _vk;
    private VulkanComputeDevice.GpuComputePipeline? _plVert;
    private VulkanComputeDevice.GpuComputePipeline? _plBuildTiles;
    private VulkanComputeDevice.GpuComputePipeline? _plSweTile;
    private VulkanComputeDevice.GpuComputePipeline? _plCopyTiles;
    private VulkanComputeDevice.GpuComputePipeline? _plResetInd;
    private VulkanComputeDevice.GpuComputePipeline? _plResetMouth;
    private VulkanComputeDevice.GpuComputePipeline? _plMarkEntries;
    private VulkanComputeDevice.GpuComputePipeline? _plPackClip;
    private VulkanComputeDevice.GpuBuffer? _bufClipmapHalf, _bufLocalWin;
    private long _sharedStagingVramBytes;

    private readonly Dictionary<UnifiedSubBasinId, ResidentSubBasin> _residentBasins = new();
    private readonly ConcurrentDictionary<UnifiedSubBasinId, byte> _residentIdSet = new();
    private ResidentSubBasin? _primaryBasin;
    private readonly GpuEntryInflow[] _entryScratch = new GpuEntryInflow[MaxUpstreamEntries];

    // Cross-thread published read-only state (atomically swapped by worker, read lock-free by main thread)
    private volatile UnifiedSubBasinDescriptor? _publishedActiveDescriptor;
    private volatile LocalWindowSnapshot? _localWindow;
    private volatile UnifiedCell2mClimateSummary[]? _climateSummary;
    private volatile LiveClipmapSnapshot? _latestClipmapSnapshot;
    private long _clipmapRevisionCounter;
    private long _lastConsumedClipmapRevision;
    private long _allocatedVramBytes;
    private int _residentCount;
    private int _primaryTotalTileCount;

    public int TotalTileCount => Volatile.Read(ref _primaryTotalTileCount);
    public bool HasLoadedBasin => Volatile.Read(ref _residentCount) > 0 && _publishedActiveDescriptor != null;
    public int ResidentSubBasinCount => Volatile.Read(ref _residentCount);
    public UnifiedSubBasinDescriptor? ActiveDescriptor => _publishedActiveDescriptor;
    public long AllocatedVramBytes => Volatile.Read(ref _allocatedVramBytes);
    public string DeviceName { get; private set; } = "";
    public Vector2 ClipmapOriginWorldXZ { get; private set; }
    public float ClipmapSpanMeters { get; private set; } = ClipmapSizePx * 2.0f;
    public int LastCompositedBasinCount { get; private set; }
    public double LastAsyncTickMs { get; private set; }

    public GpuWatershedCompute()
    {
        string vertGlsl = EmbeddedShaders.Load("watershed_2m_vertical.glsl");
        string buildGlsl = EmbeddedShaders.Load("watershed_2m_build_tiles.glsl");
        string sweGlsl = EmbeddedShaders.Load("watershed_2m_surface_swe.glsl");
        string clipGlsl = EmbeddedShaders.Load("watershed_2m_pack_clipmap.glsl");

        _gpuThread = new Thread(() => GpuWorkerLoop(vertGlsl, buildGlsl, sweGlsl, clipGlsl))
        {
            IsBackground = true,
            Name = "Watershed2m-GPU",
        };
        _gpuThread.Start();
        _initReady.Wait();
        _initReady.Dispose();

        if (_initError != null)
        {
            try { _gpuThread.Join(TimeSpan.FromSeconds(2.0)); }
            catch (Exception joinEx) { Console.Error.WriteLine($"[GpuWatershedCompute] Worker join after init error failed: {joinEx.Message}"); }
            _wakeEvent.Dispose();
            _initError.Throw();
        }
    }

    public bool HasResidentSubBasin(UnifiedSubBasinId id) => _residentIdSet.ContainsKey(id);

    public void ThrowIfBackgroundFaulted()
    {
        ExceptionDispatchInfo? fault = _backgroundFault;
        if (fault != null)
            fault.Throw();
    }

    private void GpuWorkerLoop(string vertGlsl, string buildGlsl, string sweGlsl, string clipGlsl)
    {
        try
        {
            _vk = new VulkanComputeDevice();
            DeviceName = $"{_vk.VendorName} / {_vk.DeviceName}";
            CompileAllShadersOnWorker(vertGlsl, buildGlsl, sweGlsl, clipGlsl);

            uint clipBytes = (uint)(ClipmapSizePx * ClipmapSizePx * 8);
            uint localWinBytes = (uint)(LocalWindowMaxSide * LocalWindowMaxSide * Marshal.SizeOf<GpuDynCell>());
            _bufClipmapHalf = _vk.CreateStorageBuffer(clipBytes);
            _bufLocalWin = _vk.CreateStorageBuffer(localWinBytes);
            _sharedStagingVramBytes = clipBytes + localWinBytes;
            RecalcVramStatsOnWorker();
        }
        catch (Exception ex)
        {
            _initError = ExceptionDispatchInfo.Capture(ex);
            CleanupAllResourcesOnWorker();
            _initReady.Set();
            return;
        }

        _initReady.Set();

        try
        {
            while (true)
            {
                SyncWorkItem? syncItem = null;
                bool runLive = false;
                CoalescedLiveRequest liveReq = default;
                Action<CoalescedLiveRequest>? liveHandler = null;
                Action? bgWork = null;

                lock (_queueLock)
                {
                    if (_syncQueue.Count > 0)
                    {
                        syncItem = _syncQueue.Dequeue();
                    }
                    else if (_hasPendingLiveRequest)
                    {
                        runLive = true;
                        liveReq = _pendingLiveRequest;
                        liveHandler = _pendingLiveHandler;
                        _hasPendingLiveRequest = false;
                        _pendingLiveRequest = default;
                        _pendingLiveHandler = null;
                    }
                    else if (Volatile.Read(ref _disposed) != 0)
                    {
                        break;
                    }
                    else if (_bgQueue.Count > 0)
                    {
                        bgWork = _bgQueue.Dequeue();
                    }
                    else
                    {
                        _wakeEvent.Reset();
                    }
                }

                if (syncItem != null)
                {
                    try
                    {
                        syncItem.Work();
                    }
                    catch (Exception ex)
                    {
                        syncItem.Captured = ExceptionDispatchInfo.Capture(ex);
                    }
                    finally
                    {
                        syncItem.Done.Set();
                    }
                    continue;
                }

                if (runLive)
                {
                    try
                    {
                        liveHandler?.Invoke(liveReq);
                    }
                    catch (Exception ex)
                    {
                        _backgroundFault = ExceptionDispatchInfo.Capture(ex);
                    }
                    continue;
                }

                if (bgWork != null)
                {
                    try
                    {
                        bgWork();
                    }
                    catch (Exception ex)
                    {
                        _backgroundFault = ExceptionDispatchInfo.Capture(ex);
                    }
                    continue;
                }

                _wakeEvent.Wait();
            }
        }
        finally
        {
            List<SyncWorkItem>? abandoned = null;
            lock (_queueLock)
            {
                Volatile.Write(ref _disposed, 1);
                _hasPendingLiveRequest = false;
                _pendingLiveRequest = default;
                _pendingLiveHandler = null;
                _bgQueue.Clear();
                if (_syncQueue.Count > 0)
                {
                    abandoned = new List<SyncWorkItem>(_syncQueue.Count);
                    while (_syncQueue.Count > 0)
                        abandoned.Add(_syncQueue.Dequeue());
                }
            }
            if (abandoned != null)
            {
                for (int i = 0; i < abandoned.Count; i++)
                {
                    abandoned[i].Captured = ExceptionDispatchInfo.Capture(
                        new ObjectDisposedException(nameof(GpuWatershedCompute)));
                    abandoned[i].Done.Set();
                }
            }
            CleanupAllResourcesOnWorker();
        }
    }

    private void RunOnGpuThread(Action action)
    {
        ThrowIfDisposed();
        if (Thread.CurrentThread == _gpuThread)
        {
            action();
            return;
        }

        using var done = new ManualResetEventSlim(false);
        var item = new SyncWorkItem(action, done);
        lock (_queueLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(GpuWatershedCompute));
            _syncQueue.Enqueue(item);
            _wakeEvent.Set();
        }
        done.Wait();
        item.Captured?.Throw();
    }

    private T RunOnGpuThread<T>(Func<T> func)
    {
        T result = default!;
        RunOnGpuThread(() => { result = func(); });
        return result;
    }

    /// <summary>
    /// Non-blocking submission of a merged, coalesced live-play request onto the <c>Watershed2m-GPU</c> worker thread.
    /// Merges <see cref="CoalescedLiveRequest.DeltaMinutes"/> (preserving earliest start minute) and ORs resident-sync,
    /// local-window, and clipmap flags so no tick or synchronization flag is ever dropped.
    /// </summary>
    public void PostCoalescedLiveRequest(in CoalescedLiveRequest request, Action<CoalescedLiveRequest> handler)
    {
        if (handler == null)
            return;

        lock (_queueLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            if (!_hasPendingLiveRequest)
            {
                _pendingLiveRequest = request;
                _hasPendingLiveRequest = true;
            }
            else
            {
                int prevDelta = _pendingLiveRequest.DeltaMinutes;
                long prevStart = _pendingLiveRequest.StartMinuteForTick;
                int addDelta = request.DeltaMinutes;
                long mergedStart = prevDelta > 0
                    ? (addDelta > 0 ? Math.Min(prevStart, request.StartMinuteForTick) : prevStart)
                    : request.StartMinuteForTick;

                _pendingLiveRequest = new CoalescedLiveRequest
                {
                    PlayerX = request.PlayerX,
                    PlayerZ = request.PlayerZ,
                    WorldX = request.WorldX,
                    WorldZ = request.WorldZ,
                    InterpAlpha = request.InterpAlpha,
                    DeltaMinutes = prevDelta + addDelta,
                    StartMinuteForTick = mergedStart,
                    SyncResidents = _pendingLiveRequest.SyncResidents || request.SyncResidents,
                    DoWindow = _pendingLiveRequest.DoWindow || request.DoWindow,
                    DoClip = _pendingLiveRequest.DoClip || request.DoClip,
                    LiveWaterRadiusMeters = request.LiveWaterRadiusMeters,
                    TargetDayOfYear = request.TargetDayOfYear,
                    CurrentHour = request.CurrentHour,
                    EpochDayOfYear = request.EpochDayOfYear,
                    EpochHour = request.EpochHour,
                    CurrentSimSec = request.CurrentSimSec,
                    WeatherOverride = request.WeatherOverride,
                    BypassCache = request.BypassCache,
                    Terrain = request.Terrain,
                };
            }

            _pendingLiveHandler = handler;
            _wakeEvent.Set();
        }
    }

    /// <summary>
    /// Non-blocking submission of a low-priority background work item (e.g., Stage 3 pre-spin to disk cache)
    /// onto the <c>Watershed2m-GPU</c> worker thread (yields to sync and live-play requests).
    /// </summary>
    public void EnqueueLowPriorityWork(Action work)
    {
        if (work == null)
            return;
        lock (_queueLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            _bgQueue.Enqueue(work);
            _wakeEvent.Set();
        }
    }

    /// <summary>
    /// Main-thread non-blocking check for the newest composited 512 m RGBA16F clipmap snapshot produced by
    /// <c>Watershed2m-GPU</c>. Returns <c>true</c> when a newer revision is available.
    /// </summary>
    public bool TryConsumeLatestLiveClipmap(out LiveClipmapSnapshot? snapshot)
    {
        ThrowIfBackgroundFaulted();
        LiveClipmapSnapshot? snap = _latestClipmapSnapshot;
        if (snap == null || snap.Revision <= _lastConsumedClipmapRevision)
        {
            snapshot = null;
            return false;
        }

        _lastConsumedClipmapRevision = snap.Revision;
        ClipmapOriginWorldXZ = snap.OriginWorldXZ;
        ClipmapSpanMeters = snap.SpanMeters;
        LastCompositedBasinCount = snap.CompositedBasinCount;
        LastAsyncTickMs = snap.LastTickMs;

        snapshot = snap;
        return true;
    }

    public string ProfileOneCanonicalMinute(RockiesWeatherModel weather, WorldTimeSeconds worldTimeSec)
    {
        return RunOnGpuThread(() =>
        {
            VulkanComputeDevice vk = _vk!;
            ResidentSubBasin b = EnsurePrimaryBasinOnWorker();
            float dtVert = (float)UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble();
            float dtSwe = (float)UnifiedWatershedConstants.CanonicalSweSubDtSec.Seconds().ToDisplayDouble();
            Meter centerX = b.Descriptor.CellCenterWorldXMeters(b.Width / 2);
            Meter centerZ = b.Descriptor.CellCenterWorldZMeters(b.Height / 2);
            Meter refElevUnit = b.Descriptor.PourPointElevAslMeters;

            var sw = Stopwatch.StartNew();
            ComputeWeatherEpoch(weather, out int epochDoy, out double epochHour);
            UnifiedWatershedForcing forcing = SampleWeatherForcing(
                weather, centerX, centerZ, refElevUnit, worldTimeSec, epochDoy, epochHour,
                weatherOverride: null, out float rhFrac);
            GpuVertParams vp = BuildVertParamsFromForcing(b, in forcing, rhFrac, dtVert, climateFlags: 0u);
            double cpuPrepMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            FreezePrevBeforeVertical(b);
            vk.BufferUpdate(b.BufVertParams!, 0UL, StructToBytes(vp));
            vk.ComputeListBegin();
            RecordVerticalPass(b);
            vk.ComputeListEnd();
            vk.Submit();
            vk.Sync();
            double vertMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            RecordBuildTileListSplit(b);
            vk.Submit();
            vk.Sync();
            double buildMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            RecordSweSubstepsWithDrySkip(b, dtSwe, 0u, UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute);
            vk.Submit();
            vk.Sync();
            double sweMs = sw.Elapsed.TotalMilliseconds;

            return $"cpuPrep={cpuPrepMs:F2}ms vert={vertMs:F2}ms(inBasinTiles={b.InBasinTileCount}) buildTiles={buildMs:F2}ms swe12={sweMs:F2}ms";
        });
    }

    public uint ReadActiveTileCount()
    {
        return RunOnGpuThread(() =>
        {
            if (_primaryBasin == null) return 0u;
            uint[] ind = FromBytes<uint>(_vk!.BufferGetData(_primaryBasin.BufIndirectTile!, 0UL, 16UL));
            return ind.Length >= 4 ? ind[3] : 0u;
        });
    }

    private void CompileAllShadersOnWorker(string vertGlsl, string buildGlsl, string sweGlsl, string clipGlsl)
    {
        VulkanComputeDevice vk = _vk!;
        _plVert = vk.CompileComputeShader(vertGlsl, storageBindingCount: 7, pushConstantBytes: 0u, debugName: "watershed_2m_vertical.glsl");
        _plBuildTiles = vk.CompileComputeShader(buildGlsl, storageBindingCount: 4, pushConstantBytes: 0u, debugName: "watershed_2m_build_tiles.glsl");
        _plSweTile = vk.CompileComputeShader(sweGlsl, storageBindingCount: 8, pushConstantBytes: 0u, debugName: "watershed_2m_surface_swe.glsl");
        _plPackClip = vk.CompileComputeShader(clipGlsl, storageBindingCount: 6, pushConstantBytes: 0u, debugName: "watershed_2m_pack_clipmap.glsl");
        _plResetInd = vk.CompileComputeShader(ResetIndirectGlsl, storageBindingCount: 1, pushConstantBytes: 0u, debugName: "reset_indirect");
        _plCopyTiles = vk.CompileComputeShader(CopyTilesGlsl, storageBindingCount: 4, pushConstantBytes: 0u, debugName: "copy_tiles");
        _plResetMouth = vk.CompileComputeShader(ResetMouthGlsl, storageBindingCount: 1, pushConstantBytes: 0u, debugName: "reset_mouth");
        _plMarkEntries = vk.CompileComputeShader(MarkEntryTilesGlsl, storageBindingCount: 3, pushConstantBytes: 0u, debugName: "mark_entry_tiles");
    }

    /// <summary>
    /// Loads a sub-basin into VRAM and sets it as the active primary sub-basin.
    /// When <paramref name="clearOthers"/> is true (default), frees all previously resident sub-basins first.
    /// </summary>
    public void LoadSubBasin(
        UnifiedBasinStaticGrid staticGrid,
        UnifiedCell2mDynamic[]? initialState = null,
        bool clearOthers = true)
    {
        if (staticGrid == null) throw new ArgumentNullException(nameof(staticGrid));
        RunOnGpuThread(() => LoadSubBasinOnWorker(staticGrid, initialState, makePrimary: true, clearOthers: clearOthers));
    }

    /// <summary>
    /// Loads an additional neighboring sub-basin into VRAM without unloading existing resident sub-basins.
    /// </summary>
    public void LoadAdditionalSubBasin(
        UnifiedBasinStaticGrid staticGrid,
        UnifiedCell2mDynamic[]? initialState = null)
    {
        if (staticGrid == null) throw new ArgumentNullException(nameof(staticGrid));
        RunOnGpuThread(() => LoadSubBasinOnWorker(staticGrid, initialState, makePrimary: false, clearOthers: false));
    }

    /// <summary>
    /// Switches the active primary sub-basin in O(1) if it is already resident in VRAM.
    /// </summary>
    public bool TrySetPrimaryResidentSubBasin(UnifiedSubBasinId id)
    {
        return RunOnGpuThread(() =>
        {
            if (!_residentBasins.TryGetValue(id, out ResidentSubBasin? found))
                return false;
            _primaryBasin = found;
            _publishedActiveDescriptor = found.Descriptor;
            Volatile.Write(ref _primaryTotalTileCount, found.TileCount);
            return true;
        });
    }

    /// <summary>
    /// Evicts resident non-primary sub-basins outside <paramref name="keepIds"/> and enforces
    /// <paramref name="maxVramBytes"/> by evicting the farthest non-primary sub-basins first.
    /// </summary>
    public void TrimResidentBasins(
        HashSet<UnifiedSubBasinId> keepIds,
        double playerX,
        double playerZ,
        long maxVramBytes = DefaultMaxResidentVramBytes)
    {
        RunOnGpuThread(() => TrimResidentBasinsOnWorker(keepIds, playerX, playerZ, maxVramBytes));
    }

    private void TrimResidentBasinsOnWorker(
        HashSet<UnifiedSubBasinId> keepIds,
        double playerX,
        double playerZ,
        long maxVramBytes)
    {
        var toRemove = new List<UnifiedSubBasinId>();
        foreach (var kv in _residentBasins)
        {
            if (_primaryBasin != null && kv.Key == _primaryBasin.Descriptor.Id)
                continue;
            if (keepIds != null && !keepIds.Contains(kv.Key))
                toRemove.Add(kv.Key);
        }
        for (int i = 0; i < toRemove.Count; i++)
            RemoveResidentBasinOnWorker(toRemove[i]);

        while (_allocatedVramBytes > maxVramBytes && _residentBasins.Count > 1)
        {
            UnifiedSubBasinId farthestId = default;
            double farthestDistSq = -1.0;
            bool found = false;
            foreach (var kv in _residentBasins)
            {
                if (_primaryBasin != null && kv.Key == _primaryBasin.Descriptor.Id)
                    continue;
                double dSq = kv.Value.DistanceSqToPoint(playerX, playerZ);
                if (dSq > farthestDistSq)
                {
                    farthestDistSq = dSq;
                    farthestId = kv.Key;
                    found = true;
                }
            }
            if (!found) break;
            RemoveResidentBasinOnWorker(farthestId);
        }
    }

    private ResidentSubBasin LoadSubBasinOnWorker(
        UnifiedBasinStaticGrid staticGrid,
        UnifiedCell2mDynamic[]? initialState,
        bool makePrimary,
        bool clearOthers)
    {
        ThrowIfDisposed();
        if (clearOthers)
            FreeAllBasinsOnWorker();
        else if (_residentBasins.ContainsKey(staticGrid.Descriptor.Id))
            RemoveResidentBasinOnWorker(staticGrid.Descriptor.Id);

        UnifiedSubBasinDescriptor desc = staticGrid.Descriptor;
        int width = desc.GridWidth;
        int height = desc.GridHeight;
        int cellCount = width * height;
        int tilesX = (width + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
        int tilesY = (height + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
        int tileCount = tilesX * tilesY;

        var cpuStatics = new GpuStaticCell[cellCount];
        int pourIdx = desc.PourPointCellZ * width + desc.PourPointCellX;
        UnifiedCell2mStatic[] srcCells = staticGrid.Cells;
        for (int i = 0; i < cellCount; i++)
        {
            UnifiedCell2mStatic c = srcCells[i];
            uint flags = (c.InBasin ? 1u : 0u) | (i == pourIdx ? 2u : 0u);
            cpuStatics[i] = new GpuStaticCell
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

        var initDyn = new GpuDynCell[cellCount];
        var initTileFlags = new uint[tileCount];
        if (initialState != null)
        {
            int copyLen = Math.Min(cellCount, initialState.Length);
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
                    int x = i % width;
                    int y = i / width;
                    initTileFlags[(y >> 4) * tilesX + (x >> 4)] = 1u;
                }
            }
        }

        byte[] bStatic = ToBytes(cpuStatics);
        byte[] bDyn = ToBytes(initDyn);
        byte[] bTileFlags = ToBytes(initTileFlags);
        ResidentSubBasin b = CreateResidentBasinBuffersOnWorker(desc, cpuStatics, bStatic, bDyn, bTileFlags);

        _residentBasins[desc.Id] = b;
        _residentIdSet[desc.Id] = 1;
        if (makePrimary || _primaryBasin == null)
        {
            _primaryBasin = b;
            _publishedActiveDescriptor = desc;
            Volatile.Write(ref _primaryTotalTileCount, b.TileCount);
        }
        RecalcVramStatsOnWorker();
        if (clearOthers)
        {
            _localWindow = null;
            _climateSummary = null;
        }
        return b;
    }

    private ResidentSubBasin CreateResidentBasinBuffersOnWorker(
        UnifiedSubBasinDescriptor desc,
        GpuStaticCell[] cpuStatics,
        byte[] bStatic,
        byte[] bDyn,
        byte[] bTileFlags)
    {
        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double ox = desc.OriginXMeters.Meters().ToDisplayDouble();
        double oz = desc.OriginZMeters.Meters().ToDisplayDouble();
        int w = desc.GridWidth;
        int h = desc.GridHeight;
        int tilesX = (w + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
        int tilesY = (h + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
        int tileCount = tilesX * tilesY;

        var b = new ResidentSubBasin
        {
            Descriptor = desc,
            CpuStatics = cpuStatics,
            OriginX = ox,
            OriginZ = oz,
            MaxX = ox + w * dx,
            MaxZ = oz + h * dx,
            Width = w,
            Height = h,
            CellCount = w * h,
            TilesX = tilesX,
            TilesY = tilesY,
            TileCount = tileCount,
            CurrBuf = 0,
            PrevBuf = 2,
        };

        try
        {
            VulkanComputeDevice vk = _vk!;
            b.BufStatic = vk.CreateStorageBuffer((ulong)bStatic.Length, bStatic);
            b.BufDyn[0] = vk.CreateStorageBuffer((ulong)bDyn.Length, bDyn);
            b.BufDyn[1] = vk.CreateStorageBuffer((ulong)bDyn.Length, bDyn);
            b.BufDyn[2] = vk.CreateStorageBuffer((ulong)bDyn.Length, bDyn);

            uint tileBytes = (uint)tileCount * 4u;
            b.BufTileFlags = vk.CreateStorageBuffer(tileBytes, bTileFlags);
            b.BufTileList = vk.CreateStorageBuffer(tileBytes);
            b.BufIndirectTile = vk.CreateStorageBuffer(
                16UL,
                StructToBytes(new GpuUint4 { A = 0u, B = 1u, C = 1u, D = 0u }),
                indirect: true);

            var inBasinList = new List<uint>(tileCount);
            var inBasinFlags = new uint[tileCount];
            uint[] mergedFlags = FromBytes<uint>(bTileFlags);
            for (int ty = 0; ty < tilesY; ty++)
            {
                int yStart = ty << 4;
                int yEnd = Math.Min(h, yStart + 16);
                for (int tx = 0; tx < tilesX; tx++)
                {
                    int xStart = tx << 4;
                    int xEnd = Math.Min(w, xStart + 16);
                    bool hasAny = false;
                    for (int y = yStart; y < yEnd && !hasAny; y++)
                    {
                        int row = y * w;
                        for (int x = xStart; x < xEnd; x++)
                        {
                            if ((cpuStatics[row + x].PackedBioFlags & 0x01000000u) != 0u)
                            {
                                hasAny = true;
                                break;
                            }
                        }
                    }
                    if (hasAny)
                    {
                        int tidx = ty * tilesX + tx;
                        inBasinList.Add(((uint)ty << 16) | (uint)tx);
                        inBasinFlags[tidx] = 4u;
                        if (tidx < mergedFlags.Length)
                            mergedFlags[tidx] |= 4u;
                    }
                }
            }

            b.InBasinTileCount = (uint)inBasinList.Count;
            b.InBasinTileFlagsBytes = ToBytes(inBasinFlags);
            byte[] bMergedTileFlags = ToBytes(mergedFlags);
            vk.BufferUpdate(b.BufTileFlags, 0UL, bMergedTileFlags);
            uint[] inBasinArr = inBasinList.Count > 0 ? inBasinList.ToArray() : new uint[1];
            byte[] bInBasin = ToBytes(inBasinArr);
            b.BufInBasinTiles = vk.CreateStorageBuffer((ulong)bInBasin.Length, bInBasin);

            uint climateBytes = (uint)b.CellCount * (uint)Marshal.SizeOf<GpuClimateAccumCell>();
            b.BufClimateAccum = vk.CreateStorageBuffer(climateBytes);

            uint entryBytes = (uint)MaxUpstreamEntries * (uint)Marshal.SizeOf<GpuEntryInflow>();
            b.BufEntryInflow = vk.CreateStorageBuffer(entryBytes);
            b.BufMouthOutflow = vk.CreateStorageBuffer(16UL, StructToBytes(new GpuUint4()));

            b.BufVertParams = vk.CreateStorageBuffer((ulong)Marshal.SizeOf<GpuVertParams>());
            b.BufSweParams = vk.CreateStorageBuffer((ulong)Marshal.SizeOf<GpuSweParams>());
            b.BufSizeParams = vk.CreateStorageBuffer(16UL, StructToBytes(new GpuUint4 { A = (uint)w, B = (uint)h }));
            b.BufTileParams = vk.CreateStorageBuffer(16UL, StructToBytes(new GpuUint4 { A = (uint)tilesX, B = (uint)tilesY }));
            b.BufEntryMeta = vk.CreateStorageBuffer(16UL, StructToBytes(new GpuUint4 { A = (uint)w, B = (uint)tilesX }));
            b.BufClipParams = vk.CreateStorageBuffer((ulong)Marshal.SizeOf<GpuClipParams>());

            b.VramBytes = bStatic.Length + (long)bDyn.Length * 3L + climateBytes + tileBytes * 2L + bInBasin.Length + 4096L;
            CreateBasinUniformSetsOnWorker(b);
            return b;
        }
        catch
        {
            FreeSingleBasinOnWorker(b);
            throw;
        }
    }

    private void CreateBasinUniformSetsOnWorker(ResidentSubBasin b)
    {
        VulkanComputeDevice vk = _vk!;
        for (int s = 0; s < 3; s++)
        {
            for (int d = 0; d < 3; d++)
            {
                if (s == d) continue;
                b.UsVert[s, d] = vk.CreateDescriptorSet(_plVert!,
                    b.BufStatic!, b.BufDyn[s]!, b.BufDyn[d]!,
                    b.BufVertParams!, b.BufTileFlags!, b.BufClimateAccum!, b.BufInBasinTiles!);
                b.UsSwe[s, d] = vk.CreateDescriptorSet(_plSweTile!,
                    b.BufStatic!, b.BufDyn[s]!, b.BufDyn[d]!,
                    b.BufTileList!, b.BufTileFlags!, b.BufSweParams!,
                    b.BufEntryInflow!, b.BufMouthOutflow!);
                b.UsCopy[s, d] = vk.CreateDescriptorSet(_plCopyTiles!,
                    b.BufDyn[s]!, b.BufDyn[d]!, b.BufTileList!, b.BufSizeParams!);
                b.UsPackClip[s, d] = vk.CreateDescriptorSet(_plPackClip!,
                    b.BufStatic!, b.BufDyn[s]!, b.BufDyn[d]!,
                    _bufClipmapHalf!, b.BufClipParams!, _bufLocalWin!);
            }
        }

        b.UsResetInd = vk.CreateDescriptorSet(_plResetInd!, b.BufIndirectTile!);
        b.UsResetMouth = vk.CreateDescriptorSet(_plResetMouth!, b.BufMouthOutflow!);
        b.UsMarkEntries = vk.CreateDescriptorSet(_plMarkEntries!, b.BufEntryInflow!, b.BufTileFlags!, b.BufEntryMeta!);
        b.UsBuildTiles = vk.CreateDescriptorSet(_plBuildTiles!, b.BufTileFlags!, b.BufTileList!, b.BufIndirectTile!, b.BufTileParams!);
    }

    public static int QuantizeCacheHourMinutes(double hourOfDay)
        => Math.Clamp((int)Math.Round(Math.Clamp(hourOfDay, 0.0, 23.99) * 60.0), 0, 1439);

    public bool SaveToDiskCache(
        string cachePath,
        int seed,
        int targetDayOfYear,
        double targetHourOfDay = 8.0,
        RockiesWeatherOverride weatherOverride = RockiesWeatherOverride.Auto,
        SubBasinMouthHydrograph? mouthHydrograph = null,
        double cachedWorldTimeSec = 0.0,
        UnifiedSubBasinId? basinId = null)
    {
        if (string.IsNullOrWhiteSpace(cachePath))
            return false;
        return RunOnGpuThread(() =>
        {
            ResidentSubBasin? b = basinId.HasValue
                ? (_residentBasins.TryGetValue(basinId.Value, out ResidentSubBasin? found) ? found : null)
                : _primaryBasin;
            if (b == null) return false;
            return SaveBasinToDiskCacheOnWorker(
                b, cachePath, seed, targetDayOfYear, targetHourOfDay, weatherOverride, mouthHydrograph, cachedWorldTimeSec);
        });
    }

    private bool SaveBasinToDiskCacheOnWorker(
        ResidentSubBasin b,
        string cachePath,
        int seed,
        int targetDayOfYear,
        double targetHourOfDay,
        RockiesWeatherOverride weatherOverride,
        SubBasinMouthHydrograph? mouthHydrograph,
        double cachedWorldTimeSec)
    {
        string? dir = Path.GetDirectoryName(cachePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        byte[] bStatic = ToBytes(b.CpuStatics);
        byte[] bDyn = _vk!.BufferGetData(b.BufDyn[b.CurrBuf]!);

        string tmpPath = cachePath + ".tmp";
        using (var fs = new FileStream(tmpPath, FileMode.Create, System.IO.FileAccess.Write, FileShare.None, 262144))
        using (var bw = new BinaryWriter(fs))
        {
            UnifiedSubBasinDescriptor d = b.Descriptor;
            bw.Write(DiskCacheMagic);
            bw.Write(DiskCacheVersion);
            bw.Write(seed);
            bw.Write(targetDayOfYear);
            bw.Write(QuantizeCacheHourMinutes(targetHourOfDay));
            bw.Write((int)weatherOverride);
            bw.Write(cachedWorldTimeSec);

            bw.Write(d.Id.Value);
            bw.Write(d.DownstreamSubBasinId.Value);
            bw.Write(d.OriginXMeters.Meters().ToDisplayDouble());
            bw.Write(d.OriginZMeters.Meters().ToDisplayDouble());
            bw.Write(d.GridWidth);
            bw.Write(d.GridHeight);
            bw.Write(d.CellSizeMeters.Meters().ToDisplayDouble());
            bw.Write(d.DrainageAreaM2.SquareMeters().ToDisplayDouble());
            bw.Write(d.TotalUpstreamDrainageAreaM2.SquareMeters().ToDisplayDouble());
            bw.Write(d.InBasinCellCount);
            bw.Write(d.PourPointCellX);
            bw.Write(d.PourPointCellZ);
            bw.Write(d.MinElevAslMeters.Meters().ToDisplayDouble());
            bw.Write(d.MaxElevAslMeters.Meters().ToDisplayDouble());
            bw.Write(d.PourPointElevAslMeters.Meters().ToDisplayDouble());

            UnifiedSubBasinId[] upIds = d.UpstreamSubBasinIds ?? Array.Empty<UnifiedSubBasinId>();
            bw.Write(upIds.Length);
            for (int i = 0; i < upIds.Length; i++)
                bw.Write(upIds[i].Value);

            UnifiedUpstreamEntryCell[] entries = d.UpstreamEntryCells ?? Array.Empty<UnifiedUpstreamEntryCell>();
            bw.Write(entries.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                bw.Write(entries[i].CellX);
                bw.Write(entries[i].CellZ);
                bw.Write(entries[i].UpstreamId.Value);
            }

            WriteHydrograph(bw, mouthHydrograph);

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

    private static void WriteHydrograph(BinaryWriter bw, SubBasinMouthHydrograph? hydrograph)
    {
        if (hydrograph == null || !hydrograph.HasSamples || hydrograph.SampleCount <= 0)
        {
            bw.Write((byte)0);
            return;
        }
        double stepSec = hydrograph.StepIntervalSec.Seconds().ToDisplayDouble();
        double earliestSec = hydrograph.EarliestTimeSec.Seconds().ToDisplayDouble();
        int count = Math.Min(hydrograph.SampleCount, hydrograph.CapacityMinutes);
        bw.Write((byte)1);
        bw.Write(earliestSec);
        bw.Write(count);
        for (int i = 0; i < count; i++)
        {
            WorldTimeSeconds wt = WorldTimeSeconds.Seconds(earliestSec + i * stepSec);
            float q = (float)hydrograph.SampleOutflow(wt).CubicMetersPerSec().ToDisplayDouble();
            bw.Write(q);
        }
    }

    private static SubBasinMouthHydrograph? ReadHydrograph(BinaryReader br, UnifiedSubBasinId basinId)
    {
        byte hasFlag = br.ReadByte();
        var hydro = new SubBasinMouthHydrograph(basinId);
        if (hasFlag == 0)
            return hydro;
        double earliestSec = br.ReadDouble();
        int count = br.ReadInt32();
        if (count < 0 || count > SubBasinMouthHydrograph.DefaultCapacityMinutes)
            return null;
        double stepSec = hydro.StepIntervalSec.Seconds().ToDisplayDouble();
        for (int i = 0; i < count; i++)
        {
            float q = br.ReadSingle();
            if (!float.IsFinite(q) || q < 0f)
                q = 0f;
            hydro.RecordOutflow(
                WorldTimeSeconds.Seconds(earliestSec + i * stepSec),
                DischargeM3PerSec.M3PerSec(Fraction.Of(q)));
        }
        return hydro;
    }

    /// <summary>
    /// Fast metadata-only cache check that validates header key (seed, DOY, canonical hour, weather override)
    /// and restores the serialized <see cref="SubBasinMouthHydrograph"/> without uploading VRAM buffers.
    /// </summary>
    public static bool TryReadMouthHydrographFromDiskCache(
        string cachePath,
        int seed,
        int targetDayOfYear,
        double targetHourOfDay,
        RockiesWeatherOverride weatherOverride,
        out SubBasinMouthHydrograph? hydrograph,
        out double cachedWorldTimeSec)
    {
        hydrograph = null;
        cachedWorldTimeSec = 0.0;
        if (string.IsNullOrWhiteSpace(cachePath) || !File.Exists(cachePath))
            return false;

        try
        {
            using var fs = new FileStream(cachePath, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read, 4096);
            using var br = new BinaryReader(fs);

            uint magic = br.ReadUInt32();
            int ver = br.ReadInt32();
            int cSeed = br.ReadInt32();
            int cDoy = br.ReadInt32();
            int cHourMin = br.ReadInt32();
            int cOverride = br.ReadInt32();
            cachedWorldTimeSec = br.ReadDouble();
            if (magic != DiskCacheMagic
                || ver != DiskCacheVersion
                || cSeed != seed
                || cDoy != targetDayOfYear
                || cHourMin != QuantizeCacheHourMinutes(targetHourOfDay)
                || cOverride != (int)weatherOverride)
            {
                return false;
            }

            UnifiedSubBasinId id = UnifiedSubBasinId.FromRaw(br.ReadInt64());
            _ = br.ReadInt64(); // downId
            _ = br.ReadDouble(); _ = br.ReadDouble(); // origX, origZ
            int w = br.ReadInt32();
            int h = br.ReadInt32();
            if (w <= 0 || h <= 0 || (long)w * h > 40_000_000L)
                return false;
            _ = br.ReadDouble(); _ = br.ReadDouble(); _ = br.ReadDouble(); // cellSize, drainArea, totalArea
            _ = br.ReadInt64(); // inBasinCount
            _ = br.ReadInt32(); _ = br.ReadInt32(); // pourX, pourZ
            _ = br.ReadDouble(); _ = br.ReadDouble(); _ = br.ReadDouble(); // min/max/pour elev

            int upCount = br.ReadInt32();
            if (upCount < 0 || upCount > 256) return false;
            for (int i = 0; i < upCount; i++) _ = br.ReadInt64();

            int entryCount = br.ReadInt32();
            if (entryCount < 0 || entryCount > 256) return false;
            for (int i = 0; i < entryCount; i++)
            {
                _ = br.ReadInt32(); _ = br.ReadInt32(); _ = br.ReadInt64();
            }

            hydrograph = ReadHydrograph(br, id);
            return hydrograph != null;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public bool TryLoadFromDiskCache(
        string cachePath,
        int seed,
        int targetDayOfYear,
        Meter focusX,
        Meter focusZ,
        out UnifiedSubBasinDescriptor? descriptor,
        bool clearOthers = true,
        double targetHourOfDay = 8.0,
        RockiesWeatherOverride weatherOverride = RockiesWeatherOverride.Auto)
    {
        return TryLoadFromDiskCache(
            cachePath, seed, targetDayOfYear, targetHourOfDay, weatherOverride,
            focusX, focusZ, out descriptor, out _, out _, clearOthers);
    }

    public bool TryLoadFromDiskCache(
        string cachePath,
        int seed,
        int targetDayOfYear,
        double targetHourOfDay,
        RockiesWeatherOverride weatherOverride,
        Meter focusX,
        Meter focusZ,
        out UnifiedSubBasinDescriptor? descriptor,
        out SubBasinMouthHydrograph? restoredHydrograph,
        out double cachedWorldTimeSec,
        bool clearOthers = true)
    {
        descriptor = null;
        restoredHydrograph = null;
        cachedWorldTimeSec = 0.0;
        if (string.IsNullOrWhiteSpace(cachePath) || !File.Exists(cachePath))
            return false;

        UnifiedSubBasinDescriptor? loaded = null;
        SubBasinMouthHydrograph? loadedHydro = null;
        double loadedWt = 0.0;
        bool ok = RunOnGpuThread(() => TryLoadBasinFromDiskCacheOnWorker(
            cachePath, seed, targetDayOfYear, targetHourOfDay, weatherOverride,
            checkFocus: true, focusX, focusZ,
            makePrimary: true, clearOthers: clearOthers, out loaded, out loadedHydro, out loadedWt));
        descriptor = loaded;
        restoredHydrograph = loadedHydro;
        cachedWorldTimeSec = loadedWt;
        return ok;
    }

    public bool TryLoadAdditionalFromDiskCache(
        string cachePath,
        int seed,
        int targetDayOfYear,
        double targetHourOfDay,
        RockiesWeatherOverride weatherOverride,
        out UnifiedSubBasinDescriptor? descriptor,
        out SubBasinMouthHydrograph? restoredHydrograph,
        out double cachedWorldTimeSec)
    {
        descriptor = null;
        restoredHydrograph = null;
        cachedWorldTimeSec = 0.0;
        if (string.IsNullOrWhiteSpace(cachePath) || !File.Exists(cachePath))
            return false;

        UnifiedSubBasinDescriptor? loaded = null;
        SubBasinMouthHydrograph? loadedHydro = null;
        double loadedWt = 0.0;
        bool ok = RunOnGpuThread(() => TryLoadBasinFromDiskCacheOnWorker(
            cachePath, seed, targetDayOfYear, targetHourOfDay, weatherOverride,
            checkFocus: false, Meter.Zero, Meter.Zero,
            makePrimary: false, clearOthers: false, out loaded, out loadedHydro, out loadedWt));
        descriptor = loaded;
        restoredHydrograph = loadedHydro;
        cachedWorldTimeSec = loadedWt;
        return ok;
    }

    private bool TryLoadBasinFromDiskCacheOnWorker(
        string cachePath,
        int seed,
        int targetDayOfYear,
        double targetHourOfDay,
        RockiesWeatherOverride weatherOverride,
        bool checkFocus,
        Meter focusX,
        Meter focusZ,
        bool makePrimary,
        bool clearOthers,
        out UnifiedSubBasinDescriptor? descriptor,
        out SubBasinMouthHydrograph? restoredHydrograph,
        out double cachedWorldTimeSec)
    {
        descriptor = null;
        restoredHydrograph = null;
        cachedWorldTimeSec = 0.0;
        ThrowIfDisposed();
        if (!File.Exists(cachePath))
            return false;

        try
        {
            using var fs = new FileStream(cachePath, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read, 262144);
            using var br = new BinaryReader(fs);

            uint magic = br.ReadUInt32();
            int ver = br.ReadInt32();
            int cSeed = br.ReadInt32();
            int cDoy = br.ReadInt32();
            int cHourMin = br.ReadInt32();
            int cOverride = br.ReadInt32();
            cachedWorldTimeSec = br.ReadDouble();
            if (magic != DiskCacheMagic
                || ver != DiskCacheVersion
                || cSeed != seed
                || cDoy != targetDayOfYear
                || cHourMin != QuantizeCacheHourMinutes(targetHourOfDay)
                || cOverride != (int)weatherOverride)
            {
                return false;
            }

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

            if (checkFocus && !desc.TryWorldToCell(focusX, focusZ, out _, out _))
                return false;

            SubBasinMouthHydrograph? loadedHydro = ReadHydrograph(br, id);
            if (loadedHydro == null)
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

            if (clearOthers)
                FreeAllBasinsOnWorker();
            else if (_residentBasins.ContainsKey(desc.Id))
                RemoveResidentBasinOnWorker(desc.Id);

            int cellCount = w * h;
            int tilesX = (w + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
            int tilesY = (h + UnifiedWatershedConstants.TileSize - 1) / UnifiedWatershedConstants.TileSize;
            var cpuStatics = new GpuStaticCell[cellCount];
            MemoryMarshal.Cast<byte, GpuStaticCell>(bStatic.AsSpan()).CopyTo(cpuStatics);

            var initTileFlags = new uint[tilesX * tilesY];
            Parallel.For(0, tilesY, ty =>
            {
                int yStart = ty << 4;
                int yEnd = Math.Min(h, yStart + 16);
                ReadOnlySpan<GpuDynCell> dynSpan = MemoryMarshal.Cast<byte, GpuDynCell>(bDyn.AsSpan());
                for (int tx = 0; tx < tilesX; tx++)
                {
                    int xStart = tx << 4;
                    int xEnd = Math.Min(w, xStart + 16);
                    bool wet = false;
                    for (int y = yStart; y < yEnd && !wet; y++)
                    {
                        int row = y * w;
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
                        initTileFlags[ty * tilesX + tx] = 1u;
                }
            });

            ResidentSubBasin b = CreateResidentBasinBuffersOnWorker(desc, cpuStatics, bStatic, bDyn, ToBytes(initTileFlags));
            _residentBasins[desc.Id] = b;
            _residentIdSet[desc.Id] = 1;
            if (makePrimary || _primaryBasin == null)
            {
                _primaryBasin = b;
                _publishedActiveDescriptor = desc;
                Volatile.Write(ref _primaryTotalTileCount, b.TileCount);
            }
            RecalcVramStatsOnWorker();
            if (clearOthers)
            {
                _localWindow = null;
                _climateSummary = null;
            }
            descriptor = desc;
            restoredHydrograph = loadedHydro;
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Fast GPU-only zero clear of dynamic state + wet tile flags on all resident basins (0.5 ms in VRAM).
    /// </summary>
    public void ResetDynamicStateToZero()
    {
        lock (_queueLock)
        {
            _hasPendingLiveRequest = false;
            _pendingLiveRequest = default;
            _pendingLiveHandler = null;
        }
        RunOnGpuThread(() =>
        {
            VulkanComputeDevice vk = _vk!;
            EnsurePrimaryBasinOnWorker();
            foreach (ResidentSubBasin b in _residentBasins.Values)
            {
                uint dynBytes = (uint)b.CellCount * (uint)Marshal.SizeOf<GpuDynCell>();
                uint tileBytes = (uint)b.TileCount * 4u;
                for (int i = 0; i < 3; i++)
                    vk.BufferClear(b.BufDyn[i]!, 0UL, dynBytes);
                if (b.InBasinTileFlagsBytes != null && b.InBasinTileFlagsBytes.Length == tileBytes)
                    vk.BufferUpdate(b.BufTileFlags!, 0UL, b.InBasinTileFlagsBytes);
                else
                    vk.BufferClear(b.BufTileFlags!, 0UL, tileBytes);
                b.CurrBuf = 0;
                b.PrevBuf = 2;
            }
            vk.Submit();
            vk.Sync();
            _localWindow = null;
            _climateSummary = null;
        });
    }

    public UnifiedCell2mClimateSummary[] BuildClimateSummary2mGpu(
        RockiesWeatherModel weather,
        int startDayOfYear = 274,
        int totalDays = 365)
    {
        return RunOnGpuThread(() =>
            RunSeasonalSpinupOnWorker(
                EnsurePrimaryBasinOnWorker(),
                weather, startDayOfYear, totalDays, targetHourOfDay: 0.0,
                readbackClimateSummary: true, runStage2CanonicalSwe: false) ?? Array.Empty<UnifiedCell2mClimateSummary>());
    }

    public void RunWinterSpinupGpu(
        RockiesWeatherModel weather,
        int startDayOfYear = 274,
        int targetDayOfYear = 121,
        double targetHourOfDay = 8.0,
        UnifiedSubBasinId? basinId = null,
        double targetWorldTimeSec = double.NaN)
    {
        int days = targetDayOfYear >= startDayOfYear
            ? targetDayOfYear - startDayOfYear
            : (365 - startDayOfYear) + targetDayOfYear;
        if (days <= 0) return;

        RunOnGpuThread(() =>
        {
            ResidentSubBasin target = basinId.HasValue
                ? (_residentBasins.TryGetValue(basinId.Value, out ResidentSubBasin? found)
                    ? found
                    : throw new InvalidOperationException($"Sub-basin {basinId.Value} is not resident in GpuWatershedCompute."))
                : EnsurePrimaryBasinOnWorker();
            RunSeasonalSpinupOnWorker(
                target, weather, startDayOfYear, days, targetHourOfDay,
                readbackClimateSummary: false, runStage2CanonicalSwe: true, targetWorldTimeSec: targetWorldTimeSec);
        });
    }

    public void RunWinterSpinupAllResidentGpu(
        RockiesWeatherModel weather,
        int startDayOfYear = 274,
        int targetDayOfYear = 121,
        double targetHourOfDay = 8.0,
        double targetWorldTimeSec = double.NaN)
    {
        int days = targetDayOfYear >= startDayOfYear
            ? targetDayOfYear - startDayOfYear
            : (365 - startDayOfYear) + targetDayOfYear;
        if (days <= 0) return;

        RunOnGpuThread(() =>
        {
            EnsurePrimaryBasinOnWorker();
            foreach (ResidentSubBasin b in GetResidentBasinsUpstreamFirstOnWorker())
            {
                RunSeasonalSpinupOnWorker(
                    b, weather, startDayOfYear, days, targetHourOfDay,
                    readbackClimateSummary: false, runStage2CanonicalSwe: true, targetWorldTimeSec: targetWorldTimeSec);
            }
        });
    }

    /// <summary>
    /// Spins up a non-resident sub-basin in temporary VRAM on <c>Watershed2m-GPU</c>, records its
    /// 15-minute mouth hydrograph, saves to disk cache, and frees the temporary VRAM immediately.
    /// </summary>
    public void PrespinBasinToDiskCache(
        UnifiedBasinStaticGrid staticGrid,
        RockiesWeatherModel weather,
        int seed,
        int targetDayOfYear,
        double targetHourOfDay,
        double simSec,
        SubBasinMouthHydrograph[] upstreams,
        SubBasinMouthHydrograph mouthRecorder,
        string cachePath)
    {
        if (staticGrid == null) throw new ArgumentNullException(nameof(staticGrid));
        if (weather == null) throw new ArgumentNullException(nameof(weather));

        RunOnGpuThread(() =>
        {
            if (_residentBasins.ContainsKey(staticGrid.Descriptor.Id))
                return;

            ResidentSubBasin temp = LoadSubBasinOnWorker(staticGrid, null, makePrimary: false, clearOthers: false);
            try
            {
                int days = targetDayOfYear >= 274 ? targetDayOfYear - 274 : (365 - 274) + targetDayOfYear;
                if (days > 0)
                {
                    RunSeasonalSpinupOnWorker(
                        temp, weather, startDayOfYear: 274, days, targetHourOfDay,
                        readbackClimateSummary: false, runStage2CanonicalSwe: true, targetWorldTimeSec: simSec);
                }
                AdvanceSingleBasinMinutesOnWorker(
                    temp,
                    minuteCount: 15,
                    weather: weather,
                    startWorldTimeSec: WorldTimeSeconds.Seconds(simSec - 900.0),
                    sweSubStepsPerMinute: UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute,
                    upstreamHydrographs: upstreams,
                    mouthOutflowRecorder: mouthRecorder);
                if (!string.IsNullOrWhiteSpace(cachePath))
                {
                    SaveBasinToDiskCacheOnWorker(
                        temp, cachePath, seed, targetDayOfYear, targetHourOfDay,
                        weather.Override, mouthRecorder, simSec);
                }
            }
            finally
            {
                RemoveResidentBasinOnWorker(staticGrid.Descriptor.Id);
            }
        });
    }

    private UnifiedCell2mClimateSummary[]? RunSeasonalSpinupOnWorker(
        ResidentSubBasin b,
        RockiesWeatherModel weather,
        int startDayOfYear,
        int totalDays,
        double targetHourOfDay,
        bool readbackClimateSummary,
        bool runStage2CanonicalSwe,
        double targetWorldTimeSec = double.NaN)
    {
        if (weather == null) throw new ArgumentNullException(nameof(weather));
        ThrowIfDisposed();

        if (readbackClimateSummary)
        {
            var initAccum = new GpuClimateAccumCell[b.CellCount];
            for (int i = 0; i < b.CellCount; i++)
                initAccum[i].MinSummerSat = 1.0f;
            byte[] bAccum = ToBytes(initAccum);
            _vk!.BufferUpdate(b.BufClimateAccum!, 0UL, bAccum);
        }

        int growingTicks = 0;
        int totalClimateTicks = 0;
        Meter centerX = b.Descriptor.CellCenterWorldXMeters(b.Width / 2);
        Meter centerZ = b.Descriptor.CellCenterWorldZMeters(b.Height / 2);
        Meter refElevUnit = b.Descriptor.PourPointElevAslMeters;

        const uint DrainSurfaceExcessBit = 8u;
        double totalSec = totalDays * 86400.0 + Math.Clamp(targetHourOfDay, 0.0, 23.99) * 3600.0;
        double stage2DurationSec = runStage2CanonicalSwe ? Math.Min(6.0 * 3600.0, totalSec) : 0.0;
        double stage1EndSec = Math.Max(0.0, totalSec - stage2DurationSec);

        double curSimSec = double.IsNaN(targetWorldTimeSec)
            ? weather.SimTimeSeconds.Seconds().ToDisplayDouble()
            : targetWorldTimeSec;
        double spinupStartWtSec = runStage2CanonicalSwe ? (curSimSec - totalSec) : curSimSec;
        ComputeWeatherEpoch(weather, out int solarAnchorDoy, out double solarAnchorHour);
        if (!runStage2CanonicalSwe)
        {
            solarAnchorDoy = startDayOfYear;
            solarAnchorHour = 0.0;
        }

        // Never mutate weather.Override on worker threads — pass explicit stateless weatherOverride to SampleAt!
        RockiesWeatherOverride? stage1Override = runStage2CanonicalSwe ? RockiesWeatherOverride.Auto : (RockiesWeatherOverride?)null;

        int pendingVertical = 0;
        double cursorSec = 0.0;
        while (cursorSec + 1.0 < stage1EndSec)
        {
            int dayIdx = (int)Math.Floor(cursorSec / 86400.0);
            int doy = ((startDayOfYear - 1 + dayIdx) % 365) + 1;
            bool isDormantWinter = doy >= 320 || doy <= 60;
            bool isGrowing = doy >= 120 && doy <= 275;
            bool isSummer = doy >= 165 && doy <= 250;

            double stepSec = isDormantWinter ? 43200.0 : 21600.0;
            if (cursorSec + stepSec > stage1EndSec)
                stepSec = stage1EndSec - cursorSec;

            double sampleMidSec = cursorSec + 0.5 * stepSec;
            WorldTimeSeconds wt = WorldTimeSeconds.Seconds(spinupStartWtSec + sampleMidSec);
            UnifiedWatershedForcing forcing = SampleWeatherForcing(
                weather, centerX, centerZ, refElevUnit, wt, solarAnchorDoy, solarAnchorHour, stage1Override, out float rhFrac);
            uint cFlags = DrainSurfaceExcessBit
                | (readbackClimateSummary ? (1u | (isGrowing ? 2u : 0u) | (isSummer ? 4u : 0u)) : 0u);
            GpuVertParams vp = BuildVertParamsFromForcing(b, in forcing, rhFrac, (float)stepSec, cFlags);
            VulkanComputeDevice vk = _vk!;
            vk.BufferUpdate(b.BufVertParams!, 0UL, StructToBytes(vp));

            vk.ComputeListBegin();
            RecordVerticalPass(b);
            vk.ComputeListEnd();

            pendingVertical++;
            if (pendingVertical >= 32)
            {
                vk.Submit();
                vk.Sync();
                pendingVertical = 0;
            }

            totalClimateTicks++;
            if (isGrowing) growingTicks++;
            cursorSec += stepSec;
        }

        if (pendingVertical > 0)
        {
            _vk!.Submit();
            _vk!.Sync();
            pendingVertical = 0;
        }

        if (runStage2CanonicalSwe && stage2DurationSec >= 60.0)
        {
            VulkanComputeDevice vk = _vk!;
            int stage2Minutes = (int)Math.Round(stage2DurationSec / 60.0);
            float dtVert = (float)UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble();
            float dtSwe = (float)UnifiedWatershedConstants.CanonicalSweSubDtSec.Seconds().ToDisplayDouble();
            GpuSweParams sp = BuildSweParams(b, dtSwe, entryCount: 0u, substepsPerPass: ChooseSubstepsPerPass(UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute));
            vk.BufferUpdate(b.BufSweParams!, 0UL, StructToBytes(sp));

            int batchCount = 0;
            for (int m = 0; m < stage2Minutes; m++)
            {
                if (m == stage2Minutes - 1)
                    FreezePrevBeforeVertical(b);

                WorldTimeSeconds wt = WorldTimeSeconds.Seconds(spinupStartWtSec + stage1EndSec + m * dtVert);
                UnifiedWatershedForcing forcing = SampleWeatherForcing(
                    weather, centerX, centerZ, refElevUnit, wt, solarAnchorDoy, solarAnchorHour,
                    weatherOverride: null, out float rhFrac);
                GpuVertParams vp = BuildVertParamsFromForcing(b, in forcing, rhFrac, dtVert, climateFlags: 0u);
                vk.BufferUpdate(b.BufVertParams!, 0UL, StructToBytes(vp));

                vk.ComputeListBegin();
                RecordVerticalPass(b);
                vk.ComputeListEnd();

                RecordBuildTileListSplit(b);
                RecordSweSubstepsWithDrySkip(b, dtSwe, 0u, UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute);

                batchCount++;
                if (batchCount >= 30 || m == stage2Minutes - 1)
                {
                    vk.Submit();
                    vk.Sync();
                    batchCount = 0;
                }
            }
        }
        else
        {
            uint bytes = (uint)b.CellCount * (uint)Marshal.SizeOf<GpuDynCell>();
            _vk!.BufferCopy(b.BufDyn[b.CurrBuf]!, b.BufDyn[b.PrevBuf]!, 0UL, 0UL, bytes);
            _vk!.Submit();
            _vk!.Sync();
        }

        if (!readbackClimateSummary)
            return null;

        GpuClimateAccumCell[] raw = FromBytes<GpuClimateAccumCell>(_vk!.BufferGetData(b.BufClimateAccum!));
        var summary = new UnifiedCell2mClimateSummary[b.CellCount];
        double invGrow = growingTicks > 0 ? 1.0 / growingTicks : 0.0;
        double invTot = totalClimateTicks > 0 ? 1.0 / totalClimateTicks : 0.0;
        for (int i = 0; i < b.CellCount; i++)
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

    /// <summary>
    /// Advances the active primary 2 m sub-basin using ONE fixed canonical cadence (1-minute vertical +
    /// sparse Tile16x16 0.25 s SWE sub-steps).
    /// </summary>
    public void AdvanceCanonicalMinutes(
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int sweSubStepsPerMinute = UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute,
        SubBasinMouthHydrograph[]? upstreamHydrographs = null,
        SubBasinMouthHydrograph? mouthOutflowRecorder = null,
        UnifiedSubBasinId? basinId = null)
    {
        if (minuteCount <= 0) return;
        if (weather == null) throw new ArgumentNullException(nameof(weather));

        RunOnGpuThread(() =>
        {
            ResidentSubBasin target = basinId.HasValue
                ? (_residentBasins.TryGetValue(basinId.Value, out ResidentSubBasin? found)
                    ? found
                    : throw new InvalidOperationException($"Sub-basin {basinId.Value} is not resident in GpuWatershedCompute."))
                : EnsurePrimaryBasinOnWorker();
            AdvanceSingleBasinMinutesOnWorker(
                target, minuteCount, weather, startWorldTimeSec,
                sweSubStepsPerMinute, upstreamHydrographs, mouthOutflowRecorder);
        });
    }

    /// <summary>
    /// Steps ALL resident sub-basins in topological upstream-to-downstream order for
    /// <paramref name="minuteCount"/> canonical minutes, exchanging mouth hydrographs across sub-basins.
    /// </summary>
    public void AdvanceAllResidentCanonicalMinutes(
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int sweSubStepsPerMinute,
        ConcurrentDictionary<UnifiedSubBasinId, SubBasinMouthHydrograph> hydrographs)
    {
        if (minuteCount <= 0) return;
        if (weather == null) throw new ArgumentNullException(nameof(weather));

        RunOnGpuThread(() => AdvanceAllResidentCanonicalMinutesOnWorker(
            minuteCount, weather, startWorldTimeSec, sweSubStepsPerMinute, hydrographs));
    }

    private void AdvanceAllResidentCanonicalMinutesOnWorker(
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int sweSubStepsPerMinute,
        ConcurrentDictionary<UnifiedSubBasinId, SubBasinMouthHydrograph>? hydrographs)
    {
        if (_residentBasins.Count == 0) return;
        List<ResidentSubBasin> ordered = GetResidentBasinsUpstreamFirstOnWorker();
        double dtVert = UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble();
        double startSec = startWorldTimeSec.Seconds().ToDisplayDouble();

        for (int m = 0; m < minuteCount; m++)
        {
            WorldTimeSeconds wt = WorldTimeSeconds.Seconds(startSec + m * dtVert);
            for (int i = 0; i < ordered.Count; i++)
            {
                ResidentSubBasin b = ordered[i];
                SubBasinMouthHydrograph[]? upstreams = CollectUpstreams(b.Descriptor, hydrographs);
                SubBasinMouthHydrograph? mouth = hydrographs != null
                    ? hydrographs.GetOrAdd(b.Descriptor.Id, id => new SubBasinMouthHydrograph(id))
                    : null;
                AdvanceSingleBasinMinutesOnWorker(
                    b, minuteCount: 1, weather: weather, startWorldTimeSec: wt,
                    sweSubStepsPerMinute: sweSubStepsPerMinute,
                    upstreamHydrographs: upstreams,
                    mouthOutflowRecorder: mouth);
            }
        }
    }

    private static SubBasinMouthHydrograph[]? CollectUpstreams(
        UnifiedSubBasinDescriptor basin,
        ConcurrentDictionary<UnifiedSubBasinId, SubBasinMouthHydrograph>? hydrographs)
    {
        if (hydrographs == null || basin.UpstreamSubBasinIds.Length == 0)
            return null;
        List<SubBasinMouthHydrograph>? list = null;
        for (int i = 0; i < basin.UpstreamSubBasinIds.Length; i++)
        {
            if (hydrographs.TryGetValue(basin.UpstreamSubBasinIds[i], out SubBasinMouthHydrograph? h))
            {
                list ??= new List<SubBasinMouthHydrograph>(basin.UpstreamSubBasinIds.Length);
                list.Add(h);
            }
        }
        return list?.ToArray();
    }

    private List<ResidentSubBasin> GetResidentBasinsUpstreamFirstOnWorker()
    {
        var list = new List<ResidentSubBasin>(_residentBasins.Values);
        // Upstream sub-basins always have strictly smaller TotalUpstreamDrainageAreaM2 than downstream ones.
        list.Sort((a, b) => a.Descriptor.TotalUpstreamDrainageAreaM2.SquareMeters().ToDisplayDouble()
            .CompareTo(b.Descriptor.TotalUpstreamDrainageAreaM2.SquareMeters().ToDisplayDouble()));
        return list;
    }

    private void AdvanceSingleBasinMinutesOnWorker(
        ResidentSubBasin b,
        int minuteCount,
        RockiesWeatherModel weather,
        WorldTimeSeconds startWorldTimeSec,
        int sweSubStepsPerMinute,
        SubBasinMouthHydrograph[]? upstreamHydrographs,
        SubBasinMouthHydrograph? mouthOutflowRecorder)
    {
        float dtVert = (float)UnifiedWatershedConstants.CanonicalVerticalDtSec.Seconds().ToDisplayDouble();
        float dtSwe = (float)UnifiedWatershedConstants.CanonicalSweSubDtSec.Seconds().ToDisplayDouble();
        Meter centerX = b.Descriptor.CellCenterWorldXMeters(b.Width / 2);
        Meter centerZ = b.Descriptor.CellCenterWorldZMeters(b.Height / 2);
        Meter refElevUnit = b.Descriptor.PourPointElevAslMeters;
        double startSec = startWorldTimeSec.Seconds().ToDisplayDouble();
        ComputeWeatherEpoch(weather, out int solarAnchorDoy, out double solarAnchorHour);

        for (int m = 0; m < minuteCount; m++)
        {
            if (m == minuteCount - 1)
                FreezePrevBeforeVertical(b);

            double tSec = startSec + m * dtVert;
            WorldTimeSeconds wt = WorldTimeSeconds.Seconds(tSec);
            UnifiedWatershedForcing forcing = SampleWeatherForcing(
                weather, centerX, centerZ, refElevUnit, wt, solarAnchorDoy, solarAnchorHour,
                weatherOverride: null, out float rhFrac);

            VulkanComputeDevice vk = _vk!;
            GpuVertParams vp = BuildVertParamsFromForcing(b, in forcing, rhFrac, dtVert, climateFlags: 0u);
            vk.BufferUpdate(b.BufVertParams!, 0UL, StructToBytes(vp));

            uint entryCount = UploadUpstreamEntries(b, upstreamHydrographs, wt, dtSwe);
            uint subPerPass = ChooseSubstepsPerPass(sweSubStepsPerMinute);
            GpuSweParams sp = BuildSweParams(b, dtSwe, entryCount, subPerPass);
            vk.BufferUpdate(b.BufSweParams!, 0UL, StructToBytes(sp));

            vk.ComputeListBegin();
            RecordVerticalPass(b);
            if (mouthOutflowRecorder != null)
            {
                vk.BindPipeline(_plResetMouth!);
                vk.BindDescriptorSet(b.UsResetMouth!);
                vk.Dispatch(1u, 1u, 1u);
                vk.ComputeListAddBarrier();
            }
            if (entryCount > 0u)
            {
                vk.BindPipeline(_plMarkEntries!);
                vk.BindDescriptorSet(b.UsMarkEntries!);
                vk.Dispatch(1u, 1u, 1u);
                vk.ComputeListAddBarrier();
            }
            vk.ComputeListEnd();

            RecordBuildTileListSplit(b);
            RecordSweSubstepsWithDrySkip(b, dtSwe, entryCount, sweSubStepsPerMinute);

            vk.Submit();
            vk.Sync();

            if (mouthOutflowRecorder != null)
            {
                uint[] mouthRaw = FromBytes<uint>(vk.BufferGetData(b.BufMouthOutflow!));
                double volM3 = mouthRaw[0] * 1.0e-6;
                double qM3ps = volM3 / Math.Max(sweSubStepsPerMinute * dtSwe, 1e-4);
                mouthOutflowRecorder.RecordOutflow(WorldTimeSeconds.Seconds(tSec + dtVert), DischargeM3PerSec.M3PerSec(Fraction.Of(qM3ps)));
            }
        }
    }

    public bool UploadTerrainDelta2m(Meter worldXMeters, Meter worldZMeters, Meter deltaElevMeters)
    {
        return RunOnGpuThread(() =>
        {
            VulkanComputeDevice vk = _vk!;
            foreach (ResidentSubBasin b in _residentBasins.Values)
            {
                if (!b.Descriptor.TryWorldToCell(worldXMeters, worldZMeters, out int cx, out int cz))
                    continue;
                int idx = cz * b.Width + cx;
                if ((b.CpuStatics[idx].PackedBioFlags & 0x01000000u) == 0u)
                    continue;

                b.CpuStatics[idx].Elev += (float)deltaElevMeters.Meters().ToDisplayDouble();
                ulong byteOffset = (ulong)idx * (ulong)Marshal.SizeOf<GpuStaticCell>();
                byte[] patch = StructToBytes(b.CpuStatics[idx]);
                vk.BufferUpdate(b.BufStatic!, byteOffset, patch);

                int tidx = (cz >> 4) * b.TilesX + (cx >> 4);
                // Preserve in-basin bit 2 (4u) while marking tile wet (1u -> 5u).
                byte[] wetInBasin = StructToBytes(5u);
                vk.BufferUpdate(b.BufTileFlags!, (ulong)(tidx * 4), wetInBasin);
                return true;
            }
            return false;
        });
    }

    /// <summary>
    /// Packs a composited 256x256 (512x512 m @ 2.0 m/texel) RGBA16F clipmap across ALL overlapping
    /// resident sub-basins on <c>Watershed2m-GPU</c> and returns the packed snapshot.
    /// Used on startup and in CLI verification; during live play use <see cref="ExecuteAsyncLiveTickAndPack"/>
    /// via <see cref="PostCoalescedLiveRequest"/> + <see cref="TryConsumeLatestLiveClipmap"/>!
    /// </summary>
    public LiveClipmapSnapshot PackClipmap256Snapshot(
        double centerWorldXMeters,
        double centerWorldZMeters,
        float interpAlpha)
    {
        LiveClipmapSnapshot snap = RunOnGpuThread(() =>
            PackCompositedClipmapOnWorker(centerWorldXMeters, centerWorldZMeters, interpAlpha, lastTickMs: 0.0));

        _latestClipmapSnapshot = snap;
        _lastConsumedClipmapRevision = snap.Revision;
        ClipmapOriginWorldXZ = snap.OriginWorldXZ;
        ClipmapSpanMeters = snap.SpanMeters;
        LastCompositedBasinCount = snap.CompositedBasinCount;
        return snap;
    }

    /// <summary>
    /// Executes an asynchronous live-play step on <c>Watershed2m-GPU</c>: advances all resident sub-basins
    /// by <paramref name="canonicalMinutesToAdvance"/> (if &gt; 0), refreshes the 25x25 foot window (if requested),
    /// and packs the composited multi-subbasin 512 m RGBA16F clipmap into a lock-free snapshot.
    /// </summary>
    public void ExecuteAsyncLiveTickAndPack(
        double playerX,
        double playerZ,
        float interpAlpha,
        int canonicalMinutesToAdvance,
        RockiesWeatherModel weatherSnapshot,
        WorldTimeSeconds startWorldTimeSec,
        ConcurrentDictionary<UnifiedSubBasinId, SubBasinMouthHydrograph> hydrographs,
        bool refreshLocalWindow,
        bool repackClipmap)
    {
        if (Thread.CurrentThread != _gpuThread)
            throw new InvalidOperationException("ExecuteAsyncLiveTickAndPack must run on Watershed2m-GPU worker thread.");

        if (_residentBasins.Count == 0)
            return;

        var sw = Stopwatch.StartNew();
        if (canonicalMinutesToAdvance > 0 && weatherSnapshot != null)
        {
            AdvanceAllResidentCanonicalMinutesOnWorker(
                canonicalMinutesToAdvance,
                weatherSnapshot,
                startWorldTimeSec,
                UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute,
                hydrographs);
        }

        if (refreshLocalWindow)
            RefreshLocalWindowCacheOnWorker(playerX, playerZ, radiusCells: 12);

        if (repackClipmap)
        {
            LiveClipmapSnapshot snap = PackCompositedClipmapOnWorker(playerX, playerZ, interpAlpha, sw.Elapsed.TotalMilliseconds);
            _latestClipmapSnapshot = snap;
        }
    }

    private LiveClipmapSnapshot PackCompositedClipmapOnWorker(
        double centerWorldXMeters,
        double centerWorldZMeters,
        float interpAlpha,
        double lastTickMs)
    {
        EnsurePrimaryBasinOnWorker();
        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        long centerL0X = (long)Math.Floor(centerWorldXMeters / dx);
        long centerL0Z = (long)Math.Floor(centerWorldZMeters / dx);
        long originL0X = centerL0X - (ClipmapSizePx / 2);
        long originL0Z = centerL0Z - (ClipmapSizePx / 2);
        double clipOriginWorldX = originL0X * dx;
        double clipOriginWorldZ = originL0Z * dx;
        double clipSpanM = ClipmapSizePx * dx;
        double clipMaxX = clipOriginWorldX + clipSpanM;
        double clipMaxZ = clipOriginWorldZ + clipSpanM;

        VulkanComputeDevice vk = _vk!;
        vk.BufferUpdate(_bufClipmapHalf!, 0UL, s_clipmapSentinelClearBytes);

        float alpha = Math.Clamp(interpAlpha, 0.0f, 1.0f);
        float invSnowDensity = (float)(1000.0 / UnifiedWatershedConstants.SnowDensityKgM3.KgPerM3().ToDisplayDouble());
        float thetaE = (float)UnifiedWatershedConstants.ThetaE.ToDisplayDouble();

        var overlapping = new List<ResidentSubBasin>(_residentBasins.Count);
        foreach (ResidentSubBasin b in _residentBasins.Values)
        {
            if (!b.OverlapsWorldBox(clipOriginWorldX, clipMaxX, clipOriginWorldZ, clipMaxZ))
                continue;

            int relOriginCx = (int)Math.Round((clipOriginWorldX - b.OriginX) / dx);
            int relOriginCz = (int)Math.Round((clipOriginWorldZ - b.OriginZ) / dx);
            var cp = new GpuClipParams
            {
                GridWidth = (uint)b.Width,
                GridHeight = (uint)b.Height,
                OriginCellX = relOriginCx,
                OriginCellY = relOriginCz,
                ClipSize = ClipmapSizePx,
                InterpAlpha = alpha,
                InvSnowDensity = invSnowDensity,
                ThetaE = thetaE,
                LocalOriginX = 0,
                LocalOriginY = 0,
                LocalSize = 0u,
                LocalPad = 0u,
            };
            vk.BufferUpdate(b.BufClipParams!, 0UL, StructToBytes(cp));
            overlapping.Add(b);
        }

        if (overlapping.Count > 0)
        {
            uint groups = (uint)(ClipmapSizePx / 16);
            vk.ComputeListBegin();
            vk.BindPipeline(_plPackClip!);
            for (int i = 0; i < overlapping.Count; i++)
            {
                if (i > 0)
                    vk.ComputeListAddBarrier();
                ResidentSubBasin b = overlapping[i];
                vk.BindDescriptorSet(b.UsPackClip[b.PrevBuf, b.CurrBuf]!);
                vk.Dispatch(groups, groups, 1u);
            }
            vk.ComputeListEnd();
        }

        vk.Submit();
        vk.Sync();

        byte[] rgba16fBytes = vk.BufferGetData(_bufClipmapHalf!);
        long rev = Interlocked.Increment(ref _clipmapRevisionCounter);
        return new LiveClipmapSnapshot
        {
            Revision = rev,
            Rgba16fBytes = rgba16fBytes,
            OriginWorldXZ = new Vector2((float)clipOriginWorldX, (float)clipOriginWorldZ),
            SpanMeters = (float)clipSpanM,
            CompositedBasinCount = overlapping.Count,
            ResidentBasinCount = _residentBasins.Count,
            LastTickMs = lastTickMs,
        };
    }

    public void RefreshLocalWindowCache(double centerWorldXMeters, double centerWorldZMeters, int radiusCells = 12)
    {
        RunOnGpuThread(() => RefreshLocalWindowCacheOnWorker(centerWorldXMeters, centerWorldZMeters, radiusCells));
    }

    private void RefreshLocalWindowCacheOnWorker(double centerWorldXMeters, double centerWorldZMeters, int radiusCells)
    {
        EnsurePrimaryBasinOnWorker();
        int r = Math.Clamp(radiusCells, 1, LocalWindowMaxRadius);
        int size = r * 2 + 1;
        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        long centerL0X = (long)Math.Floor(centerWorldXMeters / dx);
        long centerL0Z = (long)Math.Floor(centerWorldZMeters / dx);
        long originL0X = centerL0X - r;
        long originL0Z = centerL0Z - r;
        double winOriginWorldX = originL0X * dx;
        double winOriginWorldZ = originL0Z * dx;
        double winMaxX = winOriginWorldX + size * dx;
        double winMaxZ = winOriginWorldZ + size * dx;

        VulkanComputeDevice vk = _vk!;
        int count = size * size;
        uint byteLen = (uint)(count * Marshal.SizeOf<GpuDynCell>());
        vk.BufferClear(_bufLocalWin!, 0UL, byteLen);

        float thetaE = (float)UnifiedWatershedConstants.ThetaE.ToDisplayDouble();
        var overlapping = new List<ResidentSubBasin>(4);
        foreach (ResidentSubBasin b in _residentBasins.Values)
        {
            if (!b.OverlapsWorldBox(winOriginWorldX, winMaxX, winOriginWorldZ, winMaxZ))
                continue;
            int relOx = (int)Math.Round((winOriginWorldX - b.OriginX) / dx);
            int relOz = (int)Math.Round((winOriginWorldZ - b.OriginZ) / dx);
            var cp = new GpuClipParams
            {
                GridWidth = (uint)b.Width,
                GridHeight = (uint)b.Height,
                OriginCellX = 0,
                OriginCellY = 0,
                ClipSize = 0u,
                InterpAlpha = 1.0f,
                InvSnowDensity = 1.0f,
                ThetaE = thetaE,
                LocalOriginX = relOx,
                LocalOriginY = relOz,
                LocalSize = (uint)size,
                LocalPad = 0u,
            };
            vk.BufferUpdate(b.BufClipParams!, 0UL, StructToBytes(cp));
            overlapping.Add(b);
        }

        if (overlapping.Count > 0)
        {
            uint groups = ((uint)size + 15u) / 16u;
            vk.ComputeListBegin();
            vk.BindPipeline(_plPackClip!);
            for (int i = 0; i < overlapping.Count; i++)
            {
                if (i > 0)
                    vk.ComputeListAddBarrier();
                ResidentSubBasin b = overlapping[i];
                vk.BindDescriptorSet(b.UsPackClip[b.PrevBuf, b.CurrBuf]!);
                vk.Dispatch(groups, groups, 1u);
            }
            vk.ComputeListEnd();
        }
        vk.Submit();
        vk.Sync();

        GpuDynCell[] packed = FromBytes<GpuDynCell>(vk.BufferGetData(_bufLocalWin!, 0UL, byteLen));
        var snap = new LocalWindowSnapshot
        {
            OriginWorldX = winOriginWorldX,
            OriginWorldZ = winOriginWorldZ,
            Size = size,
            Swe = new float[count],
            SoilSat = new float[count],
            SurfH = new float[count],
            BedAsl = new float[count],
            FlowSpeed = new float[count],
            FlowDirX = new float[count],
            FlowDirZ = new float[count],
        };

        for (int lz = 0; lz < size; lz++)
        {
            double cellCenterZ = winOriginWorldZ + (lz + 0.5) * dx;
            for (int lx = 0; lx < size; lx++)
            {
                double cellCenterX = winOriginWorldX + (lx + 0.5) * dx;
                int dst = lz * size + lx;
                GpuDynCell d = packed[dst];
                float swe = d.Swe;
                float soilW = d.SoilWater;
                float surfH = d.SurfaceDepth;
                float qx = d.QxE;
                float qz = d.QzS;

                float reg = 0f;
                float bedAsl = 0f;
                for (int bi = 0; bi < overlapping.Count; bi++)
                {
                    ResidentSubBasin b = overlapping[bi];
                    int gx = (int)Math.Floor((cellCenterX - b.OriginX) / dx);
                    int gz = (int)Math.Floor((cellCenterZ - b.OriginZ) / dx);
                    if ((uint)gx < (uint)b.Width && (uint)gz < (uint)b.Height)
                    {
                        GpuStaticCell sc = b.CpuStatics[gz * b.Width + gx];
                        if ((sc.PackedBioFlags & 0x01000000u) != 0u)
                        {
                            reg = sc.Regolith;
                            bedAsl = sc.Elev;
                            break;
                        }
                    }
                }

                float soilSat = 0f;
                float cap = reg * thetaE;
                if (cap > 1e-5f)
                    soilSat = Math.Clamp(soilW / cap, 0f, 1f);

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
                snap.BedAsl[dst] = bedAsl;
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

        LocalWindowSnapshot? win = _localWindow;
        if (win == null || Volatile.Read(ref _residentCount) <= 0)
            return false;

        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double fx = (xMeters.Meters().ToDisplayDouble() - win.OriginWorldX) / dx - 0.5;
        double fz = (zMeters.Meters().ToDisplayDouble() - win.OriginWorldZ) / dx - 0.5;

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

    /// <summary>
    /// Interpolated water-surface stage (elevation ASL) at (x, z): the bilinear-weighted mean of the cell stages
    /// <c>bed_i + h_i</c> over the wet corners only (<c>h_i</c> above the surface-wet threshold). Callers form depth
    /// against the bed at the sample point (<c>max(0, eta - bed)</c>), so water never climbs a dry bank as corner
    /// depths taper to zero. Returns false when no corner is wet or the point is outside the resident window.
    /// </summary>
    public bool TrySampleSurfaceStageAt(Meter xMeters, Meter zMeters, out Meter waterSurfaceAslMeters)
    {
        waterSurfaceAslMeters = Meter.Zero;

        LocalWindowSnapshot? win = _localWindow;
        if (win == null || Volatile.Read(ref _residentCount) <= 0)
            return false;

        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        double fx = (xMeters.Meters().ToDisplayDouble() - win.OriginWorldX) / dx - 0.5;
        double fz = (zMeters.Meters().ToDisplayDouble() - win.OriginWorldZ) / dx - 0.5;

        int maxCoord = win.Size - 1;
        if (fx < 0.0 || fz < 0.0 || fx > maxCoord || fz > maxCoord)
            return false;

        int x0 = Math.Clamp((int)Math.Floor(fx), 0, maxCoord);
        int z0 = Math.Clamp((int)Math.Floor(fz), 0, maxCoord);
        int x1 = Math.Min(x0 + 1, maxCoord);
        int z1 = Math.Min(z0 + 1, maxCoord);
        double tx = Math.Clamp(fx - x0, 0.0, 1.0);
        double tz = Math.Clamp(fz - z0, 0.0, 1.0);

        float wetMin = (float)UnifiedWatershedConstants.SurfaceWetThresholdMeters.Meters().ToDisplayDouble();
        double sumW = 0.0, sumStage = 0.0;
        void Accumulate(int ix, int iz, double weight)
        {
            if (weight <= 0.0) return;
            int i = iz * win.Size + ix;
            float h = win.SurfH[i];
            if (h <= wetMin) return;
            sumW += weight;
            sumStage += weight * (win.BedAsl[i] + h);
        }

        Accumulate(x0, z0, (1.0 - tx) * (1.0 - tz));
        Accumulate(x1, z0, tx * (1.0 - tz));
        Accumulate(x0, z1, (1.0 - tx) * tz);
        Accumulate(x1, z1, tx * tz);

        if (sumW <= 1e-9)
            return false;

        waterSurfaceAslMeters = Meter.Create(sumStage / sumW);
        return true;
    }

    public bool TrySampleClimateSummary(Meter xMeters, Meter zMeters, out UnifiedCell2mClimateSummary summary)
    {
        summary = default;
        UnifiedCell2mClimateSummary[]? clim = _climateSummary;
        UnifiedSubBasinDescriptor? desc = _publishedActiveDescriptor;
        if (clim == null || desc == null)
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
        return RunOnGpuThread(() =>
        {
            ResidentSubBasin b = EnsurePrimaryBasinOnWorker();
            GpuDynCell[] raw = FromBytes<GpuDynCell>(_vk!.BufferGetData(b.BufDyn[b.CurrBuf]!));
            var result = new UnifiedCell2mDynamic[b.CellCount];
            for (int i = 0; i < b.CellCount; i++)
                result[i] = ToModelDynamic(raw[i]);
            return result;
        });
    }

    /// <summary>
    /// Direct GPU mass-conservation &amp; physical-invariant self-test (no CPU reference solver).
    /// Verifies relative volumetric mass error &lt; 1e-5 and finite non-negative states.
    /// </summary>
    public GpuInvariantResult VerifyGpuMassConservation()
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
        GpuSweParams sp = BuildConstantSweParams(
            w, h, 0.25f, entryCount: 0u,
            pourCellIdx: (uint)(pourZ * w + pourX),
            substepsPerPass: ChooseSubstepsPerPass(UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute) | 256u);

        (GpuDynCell[] gpuOut, GpuStaticCell[] cpuStaticsSnap) = RunOnGpuThread(() =>
        {
            VulkanComputeDevice vk = _vk!;
            ResidentSubBasin b = LoadSubBasinOnWorker(staticGrid, initDyn, makePrimary: true, clearOthers: true);
            GpuStaticCell[] staticsSnap = (GpuStaticCell[])b.CpuStatics.Clone();
            vk.BufferUpdate(b.BufVertParams!, 0UL, StructToBytes(vp));
            vk.BufferUpdate(b.BufSweParams!, 0UL, StructToBytes(sp));

            vk.ComputeListBegin();
            RecordVerticalPass(b);
            vk.ComputeListEnd();
            vk.Submit();
            vk.Sync();

            RecordBuildTileListSplit(b);
            vk.ComputeListBegin();
            RecordSweSubsteps(b, UnifiedWatershedConstants.CanonicalSweSubStepsPerMinute);
            vk.ComputeListEnd();
            vk.Submit();
            vk.Sync();
            GpuDynCell[] outCells = FromBytes<GpuDynCell>(vk.BufferGetData(b.BufDyn[b.CurrBuf]!));
            return (outCells, staticsSnap);
        });

        bool allFinite = true;
        double initVol = 0.0, finalVol = 0.0, inRain = 0.0;
        for (int i = 0; i < w * h; i++)
        {
            if ((cpuStaticsSnap[i].PackedBioFlags & 0x01000000u) != 0u)
            {
                if (!float.IsFinite(gpuOut[i].Swe) || gpuOut[i].Swe < 0f
                    || !float.IsFinite(gpuOut[i].SoilWater) || gpuOut[i].SoilWater < 0f
                    || !float.IsFinite(gpuOut[i].SurfaceDepth) || gpuOut[i].SurfaceDepth < 0f)
                {
                    allFinite = false;
                }
                initVol += (initDyn[i].SweMeters.Meters().ToDisplayDouble() + initDyn[i].SoilWaterMeters.Meters().ToDisplayDouble() + initDyn[i].SurfaceDepthMeters.Meters().ToDisplayDouble()) * 4.0;
                inRain += (double)vp.PrecipRateMps * 60.0 * 4.0;
                finalVol += ((double)gpuOut[i].Swe + gpuOut[i].SoilWater + gpuOut[i].SurfaceDepth + gpuOut[i].CanopyStore + gpuOut[i].LossAccum) * 4.0;
            }
        }
        double relMassErr = Math.Abs(finalVol - (initVol + inRain)) / Math.Max(initVol + inRain, 1e-9);
        bool passed = allFinite && relMassErr < 1e-5;

        return new GpuInvariantResult
        {
            Passed = passed,
            RelMassErr = relMassErr,
            Summary = $"GPU Watershed Mass Conservation={(passed ? "PASS" : "FAIL")} relMassErr={relMassErr:E2}",
        };
    }

    /// <summary>
    /// Verifies multi-subbasin ridgeline clipmap compositing across two adjacent synthetic sub-basins
    /// meeting at X = 256 m (standing on the ridgeline sees live snow/water from BOTH sub-basins!).
    /// </summary>
    public bool VerifyMultiSubBasinRidgelineClipmap(out int compositedBasins, out int westNonZeroTexels, out int eastNonZeroTexels)
    {
        const int w = 128, h = 128; // 256 m x 256 m each
        const float dx = 2.0f;

        static UnifiedBasinStaticGrid MakeSideBasin(long idRaw, double originX, out UnifiedCell2mDynamic[] initDyn)
        {
            var cells = new UnifiedCell2mStatic[w * h];
            initDyn = new UnifiedCell2mDynamic[w * h];
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = z * w + x;
                    bool inBasin = true;
                    cells[idx] = new UnifiedCell2mStatic(
                        Meter.Create(2950.0 - z * 0.25),
                        Meter.Create(0.65),
                        Fraction.Zero, Fraction.One, Fraction.Zero,
                        Fraction.Of(0.2), Fraction.Of(0.8), Fraction.One,
                        LeafAreaIndex.Of(Fraction.Of(2.0)), Meter.Create(0.8),
                        inBasin);
                    initDyn[idx] = new UnifiedCell2mDynamic(
                        Meter.Create(0.25),
                        Meter.Create(0.18),
                        Meter.Create(Math.Abs(x - w / 2) <= 3 ? 0.30 : 0.0),
                        Meter.Create(0.01),
                        Fraction.Zero, Fraction.Zero, Meter.Zero, Meter.Zero);
                }
            }
            var desc = new UnifiedSubBasinDescriptor(
                UnifiedSubBasinId.FromPourPoint(idRaw, 1L),
                UnifiedSubBasinId.None,
                Meter.Create(originX), Meter.Zero,
                w, h, UnifiedWatershedConstants.CellSizeMeters,
                AreaM2.SquareMeters(w * h * 4.0),
                AreaM2.SquareMeters(w * h * 4.0),
                w * h,
                w / 2, h - 2,
                Meter.Create(2900.0), Meter.Create(2960.0), Meter.Create(2910.0),
                Array.Empty<UnifiedSubBasinId>(),
                Array.Empty<UnifiedUpstreamEntryCell>());
            return new UnifiedBasinStaticGrid(desc, cells);
        }

        UnifiedBasinStaticGrid westGrid = MakeSideBasin(101L, 0.0, out UnifiedCell2mDynamic[] westDyn);
        UnifiedBasinStaticGrid eastGrid = MakeSideBasin(102L, w * dx, out UnifiedCell2mDynamic[] eastDyn);

        LiveClipmapSnapshot snap = RunOnGpuThread(() =>
        {
            LoadSubBasinOnWorker(westGrid, westDyn, makePrimary: true, clearOthers: true);
            LoadSubBasinOnWorker(eastGrid, eastDyn, makePrimary: false, clearOthers: false);
            return PackCompositedClipmapOnWorker(centerWorldXMeters: w * dx, centerWorldZMeters: h * dx * 0.5, interpAlpha: 1.0f, lastTickMs: 0.0);
        });

        compositedBasins = snap.CompositedBasinCount;
        ReadOnlySpan<ushort> halfs = MemoryMarshal.Cast<byte, ushort>(snap.Rgba16fBytes.AsSpan());
        int westWet = 0, eastWet = 0;
        for (int cy = 0; cy < ClipmapSizePx; cy++)
        {
            for (int cx = 0; cx < ClipmapSizePx; cx++)
            {
                int p = (cy * ClipmapSizePx + cx) * 4;
                float snowM = (float)BitConverter.UInt16BitsToHalf(halfs[p + 0]);
                float waterM = (float)BitConverter.UInt16BitsToHalf(halfs[p + 2]);
                if (snowM > 0.05f && waterM > 0.05f)
                {
                    if (cx < ClipmapSizePx / 2) westWet++;
                    else eastWet++;
                }
            }
        }
        westNonZeroTexels = westWet;
        eastNonZeroTexels = eastWet;
        return compositedBasins == 2 && westWet > 100 && eastWet > 100;
    }

    private static void FreezePrevBeforeVertical(ResidentSubBasin b)
    {
        b.PrevBuf = b.CurrBuf;
    }

    private void RecordVerticalPass(ResidentSubBasin b)
    {
        if (b.InBasinTileCount == 0u) return;
        VulkanComputeDevice vk = _vk!;
        int src = b.CurrBuf;
        int dst = (b.CurrBuf == b.PrevBuf) ? (b.CurrBuf + 1) % 3 : (3 - b.CurrBuf - b.PrevBuf);
        vk.BindPipeline(_plVert!);
        vk.BindDescriptorSet(b.UsVert[src, dst]!);
        vk.Dispatch(b.InBasinTileCount, 1u, 1u);
        vk.ComputeListAddBarrier();
        b.CurrBuf = dst;
    }

    private void RecordBuildTileListSplit(ResidentSubBasin b)
    {
        VulkanComputeDevice vk = _vk!;
        vk.ComputeListBegin();
        vk.BindPipeline(_plResetInd!);
        vk.BindDescriptorSet(b.UsResetInd!);
        vk.Dispatch(1u, 1u, 1u);
        vk.ComputeListAddBarrier();

        vk.BindPipeline(_plBuildTiles!);
        vk.BindDescriptorSet(b.UsBuildTiles!);
        vk.Dispatch((uint)((b.TilesX + 15) >> 4), (uint)((b.TilesY + 15) >> 4), 1u);
        vk.ComputeListEnd();
    }

    private static uint ChooseSubstepsPerPass(int substeps)
    {
        if (substeps >= 3 && (substeps % 3) == 0) return 3u;
        if (substeps >= 2 && (substeps & 1) == 0) return 2u;
        return 1u;
    }

    private void RecordSweSubstepsWithDrySkip(ResidentSubBasin b, float dtSec, uint entryCount, int substeps)
    {
        if (substeps <= 0) return;
        VulkanComputeDevice vk = _vk!;
        int work0 = b.CurrBuf;
        int work1 = 3 - b.PrevBuf - b.CurrBuf;
        uint perPass = ChooseSubstepsPerPass(substeps);
        int passes = substeps / (int)perPass;

        GpuSweParams sp0 = BuildSweParams(b, dtSec, entryCount, perPass | 256u);
        vk.BufferUpdate(b.BufSweParams!, 0UL, StructToBytes(sp0));
        vk.ComputeListBegin();
        vk.BindPipeline(_plSweTile!);
        vk.BindDescriptorSet(b.UsSwe[work0, work1]!);
        vk.DispatchIndirect(b.BufIndirectTile!, 0UL);
        vk.ComputeListAddBarrier();
        vk.ComputeListEnd();

        if (passes > 1)
        {
            GpuSweParams spRest = BuildSweParams(b, dtSec, entryCount, perPass);
            vk.BufferUpdate(b.BufSweParams!, 0UL, StructToBytes(spRest));
            vk.ComputeListBegin();
            for (int p = 1; p < passes; p++)
            {
                int src = (p & 1) == 0 ? work0 : work1;
                int dst = (p & 1) == 0 ? work1 : work0;
                vk.BindPipeline(_plSweTile!);
                vk.BindDescriptorSet(b.UsSwe[src, dst]!);
                vk.DispatchIndirect(b.BufIndirectTile!, 0UL);
                vk.ComputeListAddBarrier();
            }
            if ((passes & 1) == 1)
            {
                vk.BindPipeline(_plCopyTiles!);
                vk.BindDescriptorSet(b.UsCopy[work1, work0]!);
                vk.DispatchIndirect(b.BufIndirectTile!, 0UL);
                vk.ComputeListAddBarrier();
            }
            vk.ComputeListEnd();
        }
        else if ((passes & 1) == 1)
        {
            vk.ComputeListBegin();
            vk.BindPipeline(_plCopyTiles!);
            vk.BindDescriptorSet(b.UsCopy[work1, work0]!);
            vk.DispatchIndirect(b.BufIndirectTile!, 0UL);
            vk.ComputeListAddBarrier();
            vk.ComputeListEnd();
        }
    }

    private void RecordSweSubsteps(ResidentSubBasin b, int substeps)
    {
        if (substeps <= 0) return;
        VulkanComputeDevice vk = _vk!;
        int work0 = b.CurrBuf;
        int work1 = 3 - b.PrevBuf - b.CurrBuf;
        int perPass = (int)ChooseSubstepsPerPass(substeps);
        int passes = substeps / perPass;
        for (int p = 0; p < passes; p++)
        {
            int src = (p & 1) == 0 ? work0 : work1;
            int dst = (p & 1) == 0 ? work1 : work0;
            vk.BindPipeline(_plSweTile!);
            vk.BindDescriptorSet(b.UsSwe[src, dst]!);
            vk.DispatchIndirect(b.BufIndirectTile!, 0UL);
            vk.ComputeListAddBarrier();
        }
        if ((passes & 1) == 1)
        {
            vk.BindPipeline(_plCopyTiles!);
            vk.BindDescriptorSet(b.UsCopy[work1, work0]!);
            vk.DispatchIndirect(b.BufIndirectTile!, 0UL);
            vk.ComputeListAddBarrier();
        }
    }

    private uint UploadUpstreamEntries(ResidentSubBasin b, SubBasinMouthHydrograph[]? upstreamHydrographs, WorldTimeSeconds worldTimeSec, float dtSweSec)
    {
        if (upstreamHydrographs == null || upstreamHydrographs.Length == 0 || b.Descriptor.UpstreamEntryCells.Length == 0)
            return 0u;

        double cellArea = UnifiedWatershedConstants.CellAreaM2.SquareMeters().ToDisplayDouble();
        uint count = 0u;
        UnifiedUpstreamEntryCell[] entryCells = b.Descriptor.UpstreamEntryCells;
        for (int i = 0; i < entryCells.Length && count < MaxUpstreamEntries; i++)
        {
            UnifiedUpstreamEntryCell ec = entryCells[i];
            SubBasinMouthHydrograph? match = null;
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
                CellIdx = (uint)(ec.CellZ * b.Width + ec.CellX),
                AddDepthM = addDepthM,
            };
        }

        if (count > 0u)
        {
            VulkanComputeDevice vk = _vk!;
            byte[] bEntries = ToBytes(_entryScratch);
            int len = (int)(count * (uint)Marshal.SizeOf<GpuEntryInflow>());
            vk.BufferUpdate(b.BufEntryInflow!, 0UL, bEntries.AsSpan(0, len));
            vk.BufferUpdate(b.BufEntryMeta!, 0UL, StructToBytes(new GpuUint4 { A = (uint)b.Width, B = (uint)b.TilesX, C = count }));
        }
        return count;
    }

    private static void ComputeWeatherEpoch(
        RockiesWeatherModel weather,
        out int epochDoy,
        out double epochHour)
    {
        double simSec = weather.SimTimeSeconds.Seconds().ToDisplayDouble();
        double curDoyFloor = Math.Floor(weather.DayOfYear.ToDisplayDouble());
        double curHour = weather.HourOfDay.Hours().ToDisplayDouble();
        double curAbsDays = (curDoyFloor - 1.0) + curHour / 24.0;
        double epochAbsDays = curAbsDays - simSec / 86400.0;
        double epochDayFloor = Math.Floor(epochAbsDays);
        epochHour = (epochAbsDays - epochDayFloor) * 24.0;
        if (epochHour < 0.0 || epochHour >= 24.0)
            epochHour = 0.0;
        double wrappedDay0 = ((epochDayFloor % 365.0) + 365.0) % 365.0;
        epochDoy = Math.Clamp((int)Math.Floor(wrappedDay0) + 1, 1, 365);
    }

    private static UnifiedWatershedForcing SampleWeatherForcing(
        RockiesWeatherModel weather,
        Meter sampleXMeters,
        Meter sampleZMeters,
        Meter refElevAslMeters,
        WorldTimeSeconds worldTime,
        int solarAnchorDoy,
        double solarAnchorHour,
        RockiesWeatherOverride? weatherOverride,
        out float relHumidityFrac)
    {
        RockiesWeatherSample sample = weather.SampleAt(sampleXMeters, sampleZMeters, refElevAslMeters, worldTime, weatherOverride: weatherOverride);
        SpeedMps precipMps = SpeedMps.Mps(Fraction.Max(Fraction.Zero, sample.PrecipRateMmPerHour) / Fraction.Of(3_600_000.0));
        IrradianceWPerM2 solar = IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Zero, sample.SolarRadiationWPerM2));
        PressureKpa esKpa = RockiesWeatherModel.ComputeSaturationVaporPressureWaterKpa(sample.AirTempC);
        Fraction rhClamped = sample.RelativeHumidityFrac.Limit01();
        relHumidityFrac = (float)rhClamped.ToDisplayDouble();
        PressureKpa vpdKpa = PressureKpa.Kpa(esKpa.Kpa() * (Fraction.One - rhClamped).Limit01());

        WorldTimeSeconds solarWt = WorldTimeSeconds.Seconds(worldTime.Seconds().ToDisplayDouble() + solarAnchorHour * 3600.0);
        UnifiedWatershedForcing.ComputeSolarUnitDirection40N(solarWt, solarAnchorDoy, out Fraction sx, out Fraction sy, out Fraction sz);

        return new UnifiedWatershedForcing(
            precipRateMps: precipMps,
            tempRefC: sample.AirTempC,
            refElevAslMeters: refElevAslMeters,
            solarIrradianceWPerM2: solar,
            sunDirX: sx,
            sunDirY: sy,
            sunDirZ: sz,
            windSpeedMps: sample.WindSpeedMps,
            vpdKpa: vpdKpa);
    }

    private static GpuVertParams BuildVertParamsFromForcing(
        ResidentSubBasin b,
        in UnifiedWatershedForcing forcing,
        float relHumidityFrac,
        float dtSec,
        uint climateFlags)
    {
        return BuildConstantVertParams(
            b.Width, b.Height, dtSec,
            (float)forcing.PrecipRateMps.Mps().ToDisplayDouble(),
            (float)forcing.TempRefC.Celsius().ToDisplayDouble(),
            (float)forcing.RefElevAslMeters.Meters().ToDisplayDouble(),
            (float)forcing.SolarIrradianceWPerM2.WPerM2().ToDisplayDouble(),
            (float)forcing.SunDirX.ToDisplayDouble(),
            (float)forcing.SunDirY.ToDisplayDouble(),
            (float)forcing.SunDirZ.ToDisplayDouble(),
            (float)forcing.WindSpeedMps.Mps().ToDisplayDouble(),
            (float)forcing.VpdKpa.Kpa().ToDisplayDouble(),
            climateFlags,
            relHumidityFrac);
    }

    private static GpuVertParams BuildConstantVertParams(
        int width, int height, float dtSec,
        float precipRateMps, float tempRefC, float refElevM, float solarWm2,
        float sunDirX, float sunDirY, float sunDirZ, float windMps, float vpdKpa, uint climateFlags,
        float relHumidityFrac = 0.55f)
    {
        UnifiedWatershedPhysicsParams phys = UnifiedWatershedPhysicsParams.Default;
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
            SWp = (float)UnifiedWatershedConstants.SWp.ToDisplayDouble(),
            LapseCPerM = LapseCPerM,
            HockTMpsPerC = (float)phys.HockTempFactorMpsPerC.ToDisplayDouble(),
            HockRadMpsPerCWm2 = (float)phys.HockRadFactorMpsPerCWm2.ToDisplayDouble(),
            PtAlpha = (float)UnifiedWatershedConstants.PriestleyTaylorAlpha.ToDisplayDouble(),
            ClimateModeFlags = climateFlags,
            HoodSublBaseMpsPerKpa = (float)phys.HoodSublimRateCoeff.ToDisplayDouble(),
            CanStorePerLaiM = (float)UnifiedWatershedConstants.CanopyStoragePerLaiMeters.Meters().ToDisplayDouble(),
            HoodSublWindCoeff = (float)phys.HoodSublimWindCoeff.ToDisplayDouble(),
            HoodSublMaxRateMps = (float)phys.HoodSublimMaxRateMps.Mps().ToDisplayDouble(),
            RelHumidityFrac = Math.Clamp(relHumidityFrac, 0.0f, 1.0f),
        };
    }

    private static GpuSweParams BuildSweParams(ResidentSubBasin b, float dtSec, uint entryCount, uint substepsPerPass = 2u)
    {
        uint pourIdx = (uint)(b.Descriptor.PourPointCellZ * b.Width + b.Descriptor.PourPointCellX);
        return BuildConstantSweParams(b.Width, b.Height, dtSec, entryCount, pourIdx, substepsPerPass);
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

    private ResidentSubBasin EnsurePrimaryBasinOnWorker()
    {
        ThrowIfDisposed();
        if (_primaryBasin == null)
            throw new InvalidOperationException("No sub-basin is loaded in GpuWatershedCompute. Call LoadSubBasin first.");
        return _primaryBasin;
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(GpuWatershedCompute));
    }

    private void RecalcVramStatsOnWorker()
    {
        long total = _sharedStagingVramBytes;
        foreach (ResidentSubBasin b in _residentBasins.Values)
            total += b.VramBytes;
        Volatile.Write(ref _allocatedVramBytes, total);
        Volatile.Write(ref _residentCount, _residentBasins.Count);
    }

    private void RemoveResidentBasinOnWorker(UnifiedSubBasinId id)
    {
        if (!_residentBasins.TryGetValue(id, out ResidentSubBasin? b))
            return;
        _residentBasins.Remove(id);
        _residentIdSet.TryRemove(id, out _);
        FreeSingleBasinOnWorker(b);
        if (ReferenceEquals(_primaryBasin, b))
        {
            _primaryBasin = null;
            _publishedActiveDescriptor = null;
            Volatile.Write(ref _primaryTotalTileCount, 0);
        }
        RecalcVramStatsOnWorker();
    }

    private void FreeAllBasinsOnWorker()
    {
        foreach (ResidentSubBasin b in _residentBasins.Values)
            FreeSingleBasinOnWorker(b);
        _residentBasins.Clear();
        _residentIdSet.Clear();
        _primaryBasin = null;
        _publishedActiveDescriptor = null;
        Volatile.Write(ref _primaryTotalTileCount, 0);
        RecalcVramStatsOnWorker();
    }

    private void FreeSingleBasinOnWorker(ResidentSubBasin b)
    {
        if (_vk == null || b == null) return;
        for (int s = 0; s < 3; s++)
        {
            for (int d = 0; d < 3; d++)
            {
                _vk.FreeDescriptorSet(b.UsVert[s, d]);
                _vk.FreeDescriptorSet(b.UsSwe[s, d]);
                _vk.FreeDescriptorSet(b.UsCopy[s, d]);
                _vk.FreeDescriptorSet(b.UsPackClip[s, d]);
                b.UsVert[s, d] = b.UsSwe[s, d] = b.UsCopy[s, d] = b.UsPackClip[s, d] = null;
            }
        }
        _vk.FreeDescriptorSet(b.UsResetInd);
        _vk.FreeDescriptorSet(b.UsBuildTiles);
        _vk.FreeDescriptorSet(b.UsResetMouth);
        _vk.FreeDescriptorSet(b.UsMarkEntries);
        b.UsResetInd = b.UsBuildTiles = b.UsResetMouth = b.UsMarkEntries = null;

        VulkanComputeDevice.GpuBuffer?[] bufs =
        {
            b.BufStatic, b.BufDyn[0], b.BufDyn[1], b.BufDyn[2],
            b.BufTileFlags, b.BufTileList, b.BufIndirectTile, b.BufInBasinTiles,
            b.BufClimateAccum, b.BufEntryInflow, b.BufMouthOutflow,
            b.BufVertParams, b.BufSweParams, b.BufSizeParams, b.BufTileParams, b.BufEntryMeta, b.BufClipParams,
        };
        for (int i = 0; i < bufs.Length; i++)
            _vk.FreeBuffer(bufs[i]);
    }

    private void CleanupAllResourcesOnWorker()
    {
        if (_vk == null) return;
        FreeAllBasinsOnWorker();
        _vk.FreeBuffer(_bufClipmapHalf);
        _vk.FreeBuffer(_bufLocalWin);
        _bufClipmapHalf = _bufLocalWin = null;

        _vk.FreePipeline(_plVert);
        _vk.FreePipeline(_plBuildTiles);
        _vk.FreePipeline(_plSweTile);
        _vk.FreePipeline(_plCopyTiles);
        _vk.FreePipeline(_plResetInd);
        _vk.FreePipeline(_plResetMouth);
        _vk.FreePipeline(_plMarkEntries);
        _vk.FreePipeline(_plPackClip);
        _plVert = _plBuildTiles = _plSweTile = _plCopyTiles = _plResetInd = _plResetMouth = _plMarkEntries = _plPackClip = null;

        _vk.Dispose();
        _vk = null;
    }

    public void Dispose()
    {
        lock (_queueLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            Volatile.Write(ref _disposed, 1);
            _hasPendingLiveRequest = false;
            _pendingLiveRequest = default;
            _pendingLiveHandler = null;
            _bgQueue.Clear();
            _wakeEvent.Set();
        }

        if (Thread.CurrentThread != _gpuThread && _gpuThread.IsAlive)
            _gpuThread.Join(TimeSpan.FromSeconds(10.0));

        if (!_gpuThread.IsAlive)
        {
            lock (_queueLock)
            {
                _wakeEvent.Dispose();
            }
        }
    }
}
